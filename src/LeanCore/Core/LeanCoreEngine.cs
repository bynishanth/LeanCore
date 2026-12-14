using LeanCore.Core.EcoQoS;
using LeanCore.Core.Memory;
using LeanCore.Core.Shield;
using LeanCore.Core.Watcher;
using LeanCore.Services;

namespace LeanCore.Core;

public sealed class LeanCoreEngine : IDisposable
{
    private readonly ConfigService _configService;
    private readonly IProcessProvider _processProvider;
    private readonly IMemoryStatusProvider _memoryProvider;
    private readonly IAudioSessionDetector _audioDetector;
    private readonly PowerAndSessionService _powerSession;
    private readonly ForegroundTracker _foregroundTracker;

    public Tier1OsShield Shield { get; }
    public EcoQoSEngine EcoQoS { get; }
    public RamTrimmerEngine RamTrimmer { get; }
    public OrphanBloatWatcher Watcher { get; }

    private readonly System.Windows.Forms.Timer _tickTimer;
    private readonly List<EngineNotification> _recentNotifications = new(32);
    private IReadOnlyList<ProcessSnapshot> _lastSnapshots = Array.Empty<ProcessSnapshot>();
    private bool _wasFullscreenBoosted;
    private bool _disposed;

    public Func<bool>? ShouldPopulateProcessList { get; set; }
    public SystemTelemetry LatestTelemetry { get; private set; } = new();
    public IReadOnlyList<EngineNotification> RecentNotifications => _recentNotifications;

    public event Action<SystemTelemetry>? TelemetryUpdated;
    public event Action<EngineNotification>? NotificationReceived;

    public LeanCoreEngine(
        ConfigService configService,
        IProcessProvider processProvider,
        IMemoryStatusProvider memoryProvider,
        IProcessController processController,
        IAudioSessionDetector audioDetector,
        PowerAndSessionService powerSession,
        ForegroundTracker foregroundTracker)
    {
        _configService = configService;
        _processProvider = processProvider;
        _memoryProvider = memoryProvider;
        _audioDetector = audioDetector;
        _powerSession = powerSession;
        _foregroundTracker = foregroundTracker;

        Shield = new Tier1OsShield();
        EcoQoS = new EcoQoSEngine(Shield, processController);
        RamTrimmer = new RamTrimmerEngine(Shield, processController);
        Watcher = new OrphanBloatWatcher(Shield, processController, EcoQoS);

        Watcher.SeedGuardedPaths(_configService.Current.RespawnGuardedPaths);
        Watcher.NotificationRaised += OnWatcherNotification;
        Watcher.ProcessAddedToRespawnGuard += OnRespawnGuarded;

        _foregroundTracker.ForegroundChanged += OnForegroundChanged;
        _powerSession.SessionLockChanged += OnSessionLockChanged;

        _tickTimer = new System.Windows.Forms.Timer { Interval = 5000 };
        _tickTimer.Tick += (_, _) => RunEvaluationTick(forceBoost: false);
    }

    public void Start()
    {
        _foregroundTracker.Start();
        _processProvider.CaptureSystemCpuPercent();
        RunEvaluationTick(forceBoost: false);
        UpdateTimerState();
    }

    public void FocusBoost()
    {
        RunEvaluationTick(forceBoost: true);
        AddNotification(new EngineNotification
        {
            Severity = NotificationSeverity.Info,
            Title = "Focus Boost Complete",
            Message = $"EcoQoS applied to {LatestTelemetry.ThrottledCount} background apps; trimmed {LatestTelemetry.TrimmedCount} idle processes."
        });
    }

    public void AddAlwaysEcoQoS(string processNameOrPath)
    {
        if (string.IsNullOrWhiteSpace(processNameOrPath)) return;
        _configService.Update(cfg =>
        {
            cfg.WhitelistedProcesses.RemoveAll(x => x.Equals(processNameOrPath, StringComparison.OrdinalIgnoreCase));
            if (!cfg.AlwaysEcoQoSProcesses.Any(x => x.Equals(processNameOrPath, StringComparison.OrdinalIgnoreCase)))
            {
                cfg.AlwaysEcoQoSProcesses.Add(processNameOrPath);
            }
        });
        RunEvaluationTick(forceBoost: false);
    }

    public void RemoveAlwaysEcoQoS(string processNameOrPath)
    {
        _configService.Update(cfg =>
            cfg.AlwaysEcoQoSProcesses.RemoveAll(x => x.Equals(processNameOrPath, StringComparison.OrdinalIgnoreCase)));
        RunEvaluationTick(forceBoost: false);
    }

    public void AddWhitelist(string processNameOrPath)
    {
        if (string.IsNullOrWhiteSpace(processNameOrPath)) return;
        _configService.Update(cfg =>
        {
            cfg.AlwaysEcoQoSProcesses.RemoveAll(x => x.Equals(processNameOrPath, StringComparison.OrdinalIgnoreCase));
            if (!cfg.WhitelistedProcesses.Any(x => x.Equals(processNameOrPath, StringComparison.OrdinalIgnoreCase)))
            {
                cfg.WhitelistedProcesses.Add(processNameOrPath);
            }
        });
        RunEvaluationTick(forceBoost: false);
    }

    public void RemoveWhitelist(string processNameOrPath)
    {
        _configService.Update(cfg =>
            cfg.WhitelistedProcesses.RemoveAll(x => x.Equals(processNameOrPath, StringComparison.OrdinalIgnoreCase)));
        RunEvaluationTick(forceBoost: false);
    }

    public (bool Success, string Message) TryEndProcessSafely(uint pid)
    {
        ProcessSnapshot? snap = _lastSnapshots.FirstOrDefault(p => p.Pid == pid);
        if (snap == null)
        {
            return (false, "Process is no longer running.");
        }

        bool ok = Watcher.TrySafeManualTerminate(snap, DateTimeOffset.UtcNow, out string msg);
        if (ok)
        {
            RunEvaluationTick(forceBoost: false);
        }
        return (ok, msg);
    }

    public void RefreshNow() => RunEvaluationTick(forceBoost: false);

    private void OnForegroundChanged(ForegroundChangedEventArgs args)
    {
        ProcessSnapshot? snap = _lastSnapshots.FirstOrDefault(p => p.Pid == args.Pid);
        EcoQoS.OnForegroundChanged(args.Pid, snap, _configService.Current);

        if (args.IsFullscreen && _configService.Current.AutoBoostOnFullscreen && !_wasFullscreenBoosted)
        {
            _wasFullscreenBoosted = true;
            RunEvaluationTick(forceBoost: true);
        }
        else if (!args.IsFullscreen)
        {
            _wasFullscreenBoosted = false;
        }
    }

    private void OnSessionLockChanged(bool isLocked)
    {
        UpdateTimerState();
        if (!isLocked)
        {
            RunEvaluationTick(forceBoost: false);
        }
    }

    private void UpdateTimerState()
    {
        if (_powerSession.IsSessionLocked)
        {
            _tickTimer.Stop();
            return;
        }

        int desiredInterval = _powerSession.IsOnBattery() ? 10_000 : 5_000;
        if (_tickTimer.Interval != desiredInterval)
        {
            _tickTimer.Interval = desiredInterval;
        }

        if (!_tickTimer.Enabled)
        {
            _tickTimer.Start();
        }
    }

    private void RunEvaluationTick(bool forceBoost)
    {
        if (_powerSession.IsSessionLocked) return;

        UpdateTimerState();
        DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
        LeanCoreConfig config = _configService.Current;

        IReadOnlySet<uint> activeAudioPids = _audioDetector.GetActiveAudioProcessIds();
        IReadOnlyList<ProcessSnapshot> snapshots = _processProvider.CaptureSnapshots(activeAudioPids);
        _lastSnapshots = snapshots;

        double sysCpu = _processProvider.CaptureSystemCpuPercent();
        (uint ramPct, ulong totalRamMb, ulong availRamMb) = _memoryProvider.GetMemoryStatus();
        uint fgPid = _foregroundTracker.CurrentForegroundPid;

        EcoQoS.Evaluate(snapshots, fgPid, config, nowUtc, forceBoostAllBackground: forceBoost);
        int trimmedNow = RamTrimmer.EvaluateAndTrim(snapshots, ramPct, fgPid, config, nowUtc, forceBoost: forceBoost);
        Watcher.Evaluate(snapshots, fgPid, config, nowUtc);

        bool buildUiList = ShouldPopulateProcessList?.Invoke() ?? false;
        IReadOnlyList<ProcessUiEntry> uiEntries = buildUiList
            ? BuildUiEntries(snapshots, fgPid, config, nowUtc)
            : Array.Empty<ProcessUiEntry>();

        var telemetry = new SystemTelemetry
        {
            CpuPercent = Math.Round(sysCpu, 1),
            RamPercent = ramPct,
            TotalRamMb = totalRamMb,
            AvailableRamMb = availRamMb,
            ThrottledCount = EcoQoS.ThrottledCount,
            TrimmedCount = trimmedNow,
            IsOnBattery = _powerSession.IsOnBattery(),
            IsSessionLocked = _powerSession.IsSessionLocked,
            TopProcesses = uiEntries
        };

        LatestTelemetry = telemetry;
        TelemetryUpdated?.Invoke(telemetry);
    }

    private List<ProcessUiEntry> BuildUiEntries(
        IReadOnlyList<ProcessSnapshot> snapshots,
        uint fgPid,
        LeanCoreConfig config,
        DateTimeOffset nowUtc)
    {
        var list = new List<ProcessUiEntry>(snapshots.Count);
        foreach (ProcessSnapshot proc in snapshots)
        {
            if (proc.Pid <= 4) continue;

            ShieldEvaluation shieldEval = Shield.Evaluate(proc);
            bool isAlways = MatchesList(proc, config.AlwaysEcoQoSProcesses);
            bool isWhite = MatchesList(proc, config.WhitelistedProcesses);

            ProcessOptimizationState state;
            if (proc.Pid == fgPid)
            {
                state = ProcessOptimizationState.Foreground;
            }
            else if (shieldEval.IsShielded)
            {
                state = ProcessOptimizationState.Shielded;
            }
            else if (Watcher.IsRespawnGuarded(!string.IsNullOrEmpty(proc.ExecutablePath) ? proc.ExecutablePath : proc.ProcessName))
            {
                state = ProcessOptimizationState.RespawnGuarded;
            }
            else if (Watcher.IsDryRunCandidate(proc.Pid))
            {
                state = ProcessOptimizationState.DryRunCandidate;
            }
            else if (EcoQoS.IsThrottled(proc.Pid))
            {
                state = ProcessOptimizationState.EcoQoS;
            }
            else if (RamTrimmer.WasRecentlyTrimmed(proc.Pid, nowUtc, config.RamTrimCooldownMinutes))
            {
                state = ProcessOptimizationState.Trimmed;
            }
            else
            {
                state = ProcessOptimizationState.Normal;
            }

            list.Add(new ProcessUiEntry
            {
                Pid = proc.Pid,
                ProcessName = proc.ProcessName,
                ExecutablePath = proc.ExecutablePath,
                CpuPercent = Math.Round(proc.CpuPercent, 1),
                RamMb = Math.Round(proc.WorkingSetBytes / (1024.0 * 1024.0), 1),
                Tier = shieldEval.Tier,
                State = state,
                ShieldReason = shieldEval.Reason,
                IsAlwaysEcoQoS = isAlways,
                IsWhitelisted = isWhite
            });
        }

        list.Sort((a, b) =>
        {
            double scoreB = (b.CpuPercent * 10.0) + (b.RamMb / 100.0);
            double scoreA = (a.CpuPercent * 10.0) + (a.RamMb / 100.0);
            return scoreB.CompareTo(scoreA);
        });

        if (list.Count > 45)
        {
            list.RemoveRange(45, list.Count - 45);
        }

        return list;
    }

    private static bool MatchesList(ProcessSnapshot proc, List<string> list)
    {
        foreach (string item in list)
        {
            if (item.Equals(proc.ProcessName, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrEmpty(proc.ExecutablePath) &&
                 item.Equals(proc.ExecutablePath, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }
        return false;
    }

    private void OnWatcherNotification(EngineNotification note) => AddNotification(note);

    private void OnRespawnGuarded(string key)
    {
        _configService.Update(cfg =>
        {
            if (!cfg.RespawnGuardedPaths.Any(p => p.Equals(key, StringComparison.OrdinalIgnoreCase)))
            {
                cfg.RespawnGuardedPaths.Add(key);
            }
        });
    }

    private void AddNotification(EngineNotification note)
    {
        _recentNotifications.Insert(0, note);
        if (_recentNotifications.Count > 25)
        {
            _recentNotifications.RemoveAt(_recentNotifications.Count - 1);
        }
        NotificationReceived?.Invoke(note);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _tickTimer.Stop();
        _tickTimer.Dispose();
        _foregroundTracker.ForegroundChanged -= OnForegroundChanged;
        _powerSession.SessionLockChanged -= OnSessionLockChanged;
        EcoQoS.RestoreAll();
    }
}
