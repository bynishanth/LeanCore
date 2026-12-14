using LeanCore.Core.EcoQoS;
using LeanCore.Core.Shield;
using LeanCore.Services;

namespace LeanCore.Core.Watcher;

public sealed class OrphanBloatWatcher
{
    private sealed class RespawnHistory
    {
        public readonly Queue<DateTimeOffset> RespawnTimestamps = new();
        public DateTimeOffset? LastTerminatedUtc;
        public bool IsGuarded;
        public bool GuardNotified;
    }

    private readonly Tier1OsShield _shield;
    private readonly IProcessController _controller;
    private readonly EcoQoSEngine _ecoQoS;

    private readonly HashSet<string> _seenParents = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<uint, DateTimeOffset> _headlessIdleSinceUtc = new();
    private readonly Dictionary<string, RespawnHistory> _respawnHistory = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<uint> _dryRunNotifiedPids = new();
    private readonly HashSet<uint> _currentDryRunCandidatePids = new();

    private static readonly TimeSpan RespawnWindow = TimeSpan.FromSeconds(60);

    public event Action<EngineNotification>? NotificationRaised;
    public event Action<string>? ProcessAddedToRespawnGuard;

    public OrphanBloatWatcher(Tier1OsShield shield, IProcessController controller, EcoQoSEngine ecoQoS)
    {
        _shield = shield;
        _controller = controller;
        _ecoQoS = ecoQoS;
    }

    public bool IsDryRunCandidate(uint pid) => _currentDryRunCandidatePids.Contains(pid);

    public bool IsRespawnGuarded(string executablePathOrName)
    {
        string key = NormalizeKey(executablePathOrName);
        return !string.IsNullOrEmpty(key) &&
               _respawnHistory.TryGetValue(key, out RespawnHistory? h) &&
               h.IsGuarded;
    }

    public void SeedGuardedPaths(IEnumerable<string> paths)
    {
        foreach (string p in paths)
        {
            string key = NormalizeKey(p);
            if (string.IsNullOrEmpty(key)) continue;
            if (!_respawnHistory.TryGetValue(key, out RespawnHistory? h))
            {
                h = new RespawnHistory();
                _respawnHistory[key] = h;
            }
            h.IsGuarded = true;
            h.GuardNotified = true;
        }
    }

    public int Evaluate(
        IReadOnlyList<ProcessSnapshot> snapshots,
        uint foregroundPid,
        LeanCoreConfig config,
        DateTimeOffset nowUtc)
    {
        _currentDryRunCandidatePids.Clear();

        var livePids = new HashSet<uint>(snapshots.Count);
        var liveNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (ProcessSnapshot s in snapshots)
        {
            livePids.Add(s.Pid);
            if (!string.IsNullOrWhiteSpace(s.ProcessName))
            {
                liveNames.Add(s.ProcessName);
            }
        }

        foreach (ParentChildRule rule in config.ParentChildRules)
        {
            if (rule.Enabled && !string.IsNullOrWhiteSpace(rule.ParentProcessName) && liveNames.Contains(rule.ParentProcessName))
            {
                _seenParents.Add(rule.ParentProcessName);
            }
        }

        DetectRespawns(snapshots, nowUtc);

        int actionCount = 0;
        long ghostThresholdBytes = (long)config.GhostAppMemoryThresholdMb * 1024L * 1024L;
        TimeSpan ghostIdleWindow = TimeSpan.FromMinutes(Math.Max(1, config.GhostAppIdleMinutes));

        foreach (ProcessSnapshot proc in snapshots)
        {
            if (proc.Pid == foregroundPid)
            {
                _headlessIdleSinceUtc.Remove(proc.Pid);
                continue;
            }

            ShieldEvaluation shieldEval = _shield.Evaluate(proc);
            if (shieldEval.IsShielded || IsWhitelisted(proc, config))
            {
                _headlessIdleSinceUtc.Remove(proc.Pid);
                continue;
            }

            string exeKey = GetProcessKey(proc);
            if (!string.IsNullOrEmpty(exeKey) &&
                _respawnHistory.TryGetValue(exeKey, out RespawnHistory? history) &&
                history.IsGuarded)
            {
                _ecoQoS.ForceThrottleProcess(proc, shieldEval);
                continue;
            }

            string? reason = EvaluateCandidateReason(
                proc, livePids, liveNames, config, ghostThresholdBytes, ghostIdleWindow, nowUtc);

            if (reason == null) continue;

            if (config.DryRunMode)
            {
                _currentDryRunCandidatePids.Add(proc.Pid);
                if (_dryRunNotifiedPids.Add(proc.Pid))
                {
                    NotificationRaised?.Invoke(new EngineNotification
                    {
                        Timestamp = nowUtc,
                        Severity = NotificationSeverity.Info,
                        Title = $"Dry-Run Candidate: {proc.ProcessName}",
                        Message = $"{reason} ({proc.WorkingSetBytes / (1024 * 1024)} MB). Review in Active Optimizations or disable Dry-Run."
                    });
                }
                continue;
            }

            if (TerminateWithGuard(proc, shieldEval, reason, nowUtc))
            {
                actionCount++;
            }
        }

        PruneDeadPids(livePids);
        return actionCount;
    }

    public bool TrySafeManualTerminate(ProcessSnapshot proc, DateTimeOffset nowUtc, out string statusMessage)
    {
        ShieldEvaluation shieldEval = _shield.Evaluate(proc);
        if (shieldEval.IsShielded)
        {
            statusMessage = $"Blocked by Tier 1 OS Shield ({shieldEval.Reason}).";
            return false;
        }

        string key = GetProcessKey(proc);
        if (!string.IsNullOrEmpty(key) &&
            _respawnHistory.TryGetValue(key, out RespawnHistory? history) &&
            history.IsGuarded)
        {
            _ecoQoS.ForceThrottleProcess(proc, shieldEval);
            statusMessage = $"{proc.ProcessName} is protected by Anti-Respawn Guard; applied EcoQoS instead.";
            return false;
        }

        if (TerminateWithGuard(proc, shieldEval, "User requested safe termination", nowUtc))
        {
            statusMessage = $"Terminated {proc.ProcessName} (PID {proc.Pid}).";
            return true;
        }

        statusMessage = $"Unable to terminate {proc.ProcessName} (access denied or already exited).";
        return false;
    }

    private string? EvaluateCandidateReason(
        ProcessSnapshot proc,
        HashSet<uint> livePids,
        HashSet<string> liveNames,
        LeanCoreConfig config,
        long ghostThresholdBytes,
        TimeSpan ghostIdleWindow,
        DateTimeOffset nowUtc)
    {
        foreach (ParentChildRule rule in config.ParentChildRules)
        {
            if (!rule.Enabled) continue;
            if (!proc.ProcessName.Equals(rule.ChildProcessName, StringComparison.OrdinalIgnoreCase)) continue;

            bool parentGone = !liveNames.Contains(rule.ParentProcessName);
            bool parentWasObservedOrExited = _seenParents.Contains(rule.ParentProcessName) || !livePids.Contains(proc.ParentPid);
            if (parentGone && parentWasObservedOrExited)
            {
                return $"Orphan child of exited parent '{rule.ParentProcessName}'";
            }
        }

        if (!string.IsNullOrEmpty(proc.ExecutablePath) &&
            !_shield.IsWindowsSystemDirectory(proc.ExecutablePath) &&
            !proc.HasVisibleWindow &&
            !proc.IsPlayingAudio &&
            proc.WorkingSetBytes > ghostThresholdBytes &&
            proc.CpuPercent < 5.0)
        {
            if (!_headlessIdleSinceUtc.TryGetValue(proc.Pid, out DateTimeOffset since))
            {
                _headlessIdleSinceUtc[proc.Pid] = nowUtc;
                return null;
            }

            if (nowUtc - since >= ghostIdleWindow)
            {
                return $"Idle headless Ghost-App > {config.GhostAppMemoryThresholdMb} MB for > {config.GhostAppIdleMinutes}m";
            }
        }
        else
        {
            _headlessIdleSinceUtc.Remove(proc.Pid);
        }

        return null;
    }

    private void DetectRespawns(IReadOnlyList<ProcessSnapshot> snapshots, DateTimeOffset nowUtc)
    {
        foreach (ProcessSnapshot proc in snapshots)
        {
            string key = GetProcessKey(proc);
            if (string.IsNullOrEmpty(key)) continue;

            if (!_respawnHistory.TryGetValue(key, out RespawnHistory? history)) continue;
            if (history.LastTerminatedUtc == null) continue;

            TimeSpan sinceKill = nowUtc - history.LastTerminatedUtc.Value;
            if (sinceKill >= TimeSpan.Zero && sinceKill <= RespawnWindow)
            {
                if (proc.CreationTimeUtcFileTime == 0 ||
                    DateTimeOffset.FromFileTime(proc.CreationTimeUtcFileTime) >= history.LastTerminatedUtc.Value.AddSeconds(-1))
                {
                    history.LastTerminatedUtc = null;
                    history.RespawnTimestamps.Enqueue(nowUtc);

                    while (history.RespawnTimestamps.Count > 0 &&
                           nowUtc - history.RespawnTimestamps.Peek() > RespawnWindow)
                    {
                        history.RespawnTimestamps.Dequeue();
                    }

                    if (history.RespawnTimestamps.Count >= 2 && !history.IsGuarded)
                    {
                        history.IsGuarded = true;
                        ShieldEvaluation shieldEval = _shield.Evaluate(proc);
                        _ecoQoS.ForceThrottleProcess(proc, shieldEval);

                        ProcessAddedToRespawnGuard?.Invoke(key);

                        if (!history.GuardNotified)
                        {
                            history.GuardNotified = true;
                            NotificationRaised?.Invoke(new EngineNotification
                            {
                                Timestamp = nowUtc,
                                Severity = NotificationSeverity.Warning,
                                Title = $"Anti-Respawn Guard: {proc.ProcessName}",
                                Message = $"{proc.ProcessName} restarted twice within 60s after termination. Stopped killing it, applied EcoQoS instead. Consider disabling it in Startup Auditor."
                            });
                        }
                    }
                }
            }
            else if (sinceKill > RespawnWindow)
            {
                history.LastTerminatedUtc = null;
            }
        }
    }

    private bool TerminateWithGuard(ProcessSnapshot proc, ShieldEvaluation shieldEval, string reason, DateTimeOffset nowUtc)
    {
        if (shieldEval.IsShielded) return false;

        string key = GetProcessKey(proc);
        if (!string.IsNullOrEmpty(key) &&
            _respawnHistory.TryGetValue(key, out RespawnHistory? existing) &&
            existing.IsGuarded)
        {
            _ecoQoS.ForceThrottleProcess(proc, shieldEval);
            return false;
        }

        if (!_controller.TerminateProcess(proc.Pid))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(key))
        {
            if (!_respawnHistory.TryGetValue(key, out RespawnHistory? history))
            {
                history = new RespawnHistory();
                _respawnHistory[key] = history;
            }
            history.LastTerminatedUtc = nowUtc;
        }

        _headlessIdleSinceUtc.Remove(proc.Pid);

        NotificationRaised?.Invoke(new EngineNotification
        {
            Timestamp = nowUtc,
            Severity = NotificationSeverity.Action,
            Title = $"Ended {proc.ProcessName}",
            Message = $"{reason} (freed ~{proc.WorkingSetBytes / (1024 * 1024)} MB)."
        });

        return true;
    }

    private static string GetProcessKey(ProcessSnapshot proc)
    {
        string raw = !string.IsNullOrWhiteSpace(proc.ExecutablePath) ? proc.ExecutablePath : proc.ProcessName;
        return NormalizeKey(raw);
    }

    private static string NormalizeKey(string value) => value.Trim().ToLowerInvariant();

    private static bool IsWhitelisted(ProcessSnapshot proc, LeanCoreConfig config)
    {
        foreach (string rule in config.WhitelistedProcesses)
        {
            if (string.IsNullOrWhiteSpace(rule)) continue;
            if (rule.Equals(proc.ProcessName, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrEmpty(proc.ExecutablePath) &&
                 rule.Equals(proc.ExecutablePath, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }
        return false;
    }

    private void PruneDeadPids(HashSet<uint> livePids)
    {
        if (_headlessIdleSinceUtc.Count > 0)
        {
            List<uint>? dead = null;
            foreach (uint pid in _headlessIdleSinceUtc.Keys)
            {
                if (!livePids.Contains(pid))
                {
                    dead ??= new List<uint>();
                    dead.Add(pid);
                }
            }
            if (dead != null)
            {
                foreach (uint pid in dead) _headlessIdleSinceUtc.Remove(pid);
            }
        }

        if (_dryRunNotifiedPids.Count > 0)
        {
            _dryRunNotifiedPids.RemoveWhere(pid => !livePids.Contains(pid));
        }
    }
}
