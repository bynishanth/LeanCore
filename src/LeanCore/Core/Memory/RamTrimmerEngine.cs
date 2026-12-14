using LeanCore.Core.Shield;
using LeanCore.Services;

namespace LeanCore.Core.Memory;

public sealed class RamTrimmerEngine
{
    private readonly Tier1OsShield _shield;
    private readonly IProcessController _controller;
    private readonly Dictionary<uint, DateTimeOffset> _lastTrimmedUtc = new();

    public RamTrimmerEngine(Tier1OsShield shield, IProcessController controller)
    {
        _shield = shield;
        _controller = controller;
    }

    public bool WasRecentlyTrimmed(uint pid, DateTimeOffset nowUtc, int cooldownMinutes = 5)
    {
        return _lastTrimmedUtc.TryGetValue(pid, out DateTimeOffset last) &&
               (nowUtc - last) < TimeSpan.FromMinutes(Math.Max(5, cooldownMinutes));
    }

    public int EvaluateAndTrim(
        IReadOnlyList<ProcessSnapshot> snapshots,
        uint memoryLoadPercent,
        uint foregroundPid,
        LeanCoreConfig config,
        DateTimeOffset nowUtc,
        bool forceBoost = false)
    {
        PruneExited(snapshots);

        if (!forceBoost && memoryLoadPercent < config.RamTrimThresholdPercent)
        {
            return 0;
        }

        TimeSpan cooldown = TimeSpan.FromMinutes(Math.Max(5, config.RamTrimCooldownMinutes));
        int trimmedCount = 0;

        foreach (ProcessSnapshot proc in snapshots)
        {
            if (proc.Pid == foregroundPid) continue;

            ShieldEvaluation shieldEval = _shield.Evaluate(proc);
            if (shieldEval.IsShielded) continue;

            if (IsWhitelisted(proc, config)) continue;

            bool isMinimizedOrHeadless = proc.IsMinimized || !proc.HasVisibleWindow;
            bool isIdle = proc.CpuPercent < 15.0;
            if (!isMinimizedOrHeadless || !isIdle) continue;

            if (_lastTrimmedUtc.TryGetValue(proc.Pid, out DateTimeOffset lastTrim) &&
                nowUtc - lastTrim < cooldown)
            {
                continue;
            }

            if (_controller.TrimWorkingSet(proc.Pid))
            {
                _lastTrimmedUtc[proc.Pid] = nowUtc;
                trimmedCount++;
            }
        }

        return trimmedCount;
    }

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

    private void PruneExited(IReadOnlyList<ProcessSnapshot> snapshots)
    {
        if (_lastTrimmedUtc.Count == 0) return;
        var active = new HashSet<uint>(snapshots.Count);
        foreach (var s in snapshots) active.Add(s.Pid);

        List<uint>? dead = null;
        foreach (uint pid in _lastTrimmedUtc.Keys)
        {
            if (!active.Contains(pid))
            {
                dead ??= new List<uint>();
                dead.Add(pid);
            }
        }
        if (dead != null)
        {
            foreach (uint pid in dead) _lastTrimmedUtc.Remove(pid);
        }
    }
}
