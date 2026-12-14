using LeanCore.Core.Shield;
using LeanCore.Services;

namespace LeanCore.Core.EcoQoS;

public sealed class EcoQoSEngine
{
    private sealed class TrackedState
    {
        public DateTimeOffset? UnfocusedSinceUtc;
        public bool IsThrottledByLeanCore;
    }

    private readonly Tier1OsShield _shield;
    private readonly IProcessController _controller;
    private readonly Dictionary<uint, TrackedState> _states = new();

    public EcoQoSEngine(Tier1OsShield shield, IProcessController controller)
    {
        _shield = shield;
        _controller = controller;
    }

    public bool IsThrottled(uint pid) =>
        _states.TryGetValue(pid, out TrackedState? st) && st.IsThrottledByLeanCore;

    public int ThrottledCount
    {
        get
        {
            int count = 0;
            foreach (var st in _states.Values)
            {
                if (st.IsThrottledByLeanCore) count++;
            }
            return count;
        }
    }

    public void OnForegroundChanged(uint newForegroundPid, ProcessSnapshot? snapshot, LeanCoreConfig config)
    {
        if (newForegroundPid == 0) return;

        if (_states.TryGetValue(newForegroundPid, out TrackedState? state))
        {
            state.UnfocusedSinceUtc = null;
            if (state.IsThrottledByLeanCore && !IsAlwaysEcoQoS(snapshot, config))
            {
                _controller.RestoreNormal(newForegroundPid);
                state.IsThrottledByLeanCore = false;
            }
        }
    }

    public void Evaluate(
        IReadOnlyList<ProcessSnapshot> snapshots,
        uint foregroundPid,
        LeanCoreConfig config,
        DateTimeOffset nowUtc,
        bool forceBoostAllBackground = false)
    {
        var activePids = new HashSet<uint>(snapshots.Count);
        TimeSpan gracePeriod = TimeSpan.FromSeconds(Math.Clamp(config.BackgroundThrottleDelaySeconds, 30, 300));

        foreach (ProcessSnapshot proc in snapshots)
        {
            activePids.Add(proc.Pid);
            ShieldEvaluation shieldEval = _shield.Evaluate(proc);

            if (!_states.TryGetValue(proc.Pid, out TrackedState? state))
            {
                state = new TrackedState();
                _states[proc.Pid] = state;
            }

            if (shieldEval.IsShielded)
            {
                state.UnfocusedSinceUtc = null;
                if (state.IsThrottledByLeanCore)
                {
                    _controller.RestoreNormal(proc.Pid);
                    state.IsThrottledByLeanCore = false;
                }
                continue;
            }

            if (IsWhitelisted(proc, config))
            {
                state.UnfocusedSinceUtc = null;
                if (state.IsThrottledByLeanCore)
                {
                    _controller.RestoreNormal(proc.Pid);
                    state.IsThrottledByLeanCore = false;
                }
                continue;
            }

            bool alwaysEco = IsAlwaysEcoQoS(proc, config);
            if (proc.Pid == foregroundPid && !alwaysEco)
            {
                state.UnfocusedSinceUtc = null;
                if (state.IsThrottledByLeanCore)
                {
                    _controller.RestoreNormal(proc.Pid);
                    state.IsThrottledByLeanCore = false;
                }
                continue;
            }

            ManagedPriority targetPriority = shieldEval.Tier == ProcessTier.Tier3BackgroundUpdater
                ? ManagedPriority.Idle
                : ManagedPriority.BelowNormal;

            if (alwaysEco || forceBoostAllBackground)
            {
                if (!state.IsThrottledByLeanCore)
                {
                    if (_controller.ApplyEcoQoS(proc.Pid, targetPriority))
                    {
                        state.IsThrottledByLeanCore = true;
                    }
                }
                continue;
            }

            state.UnfocusedSinceUtc ??= nowUtc;
            if (nowUtc - state.UnfocusedSinceUtc.Value >= gracePeriod)
            {
                if (!state.IsThrottledByLeanCore)
                {
                    if (_controller.ApplyEcoQoS(proc.Pid, targetPriority))
                    {
                        state.IsThrottledByLeanCore = true;
                    }
                }
            }
        }

        PruneExited(activePids);
    }

    public bool ForceThrottleProcess(ProcessSnapshot proc, ShieldEvaluation shieldEval)
    {
        if (shieldEval.IsShielded) return false;

        ManagedPriority prio = shieldEval.Tier == ProcessTier.Tier3BackgroundUpdater
            ? ManagedPriority.Idle
            : ManagedPriority.BelowNormal;

        if (_controller.ApplyEcoQoS(proc.Pid, prio))
        {
            if (!_states.TryGetValue(proc.Pid, out TrackedState? state))
            {
                state = new TrackedState();
                _states[proc.Pid] = state;
            }
            state.IsThrottledByLeanCore = true;
            return true;
        }
        return false;
    }

    public bool ForceRestoreProcess(uint pid)
    {
        bool ok = _controller.RestoreNormal(pid);
        if (_states.TryGetValue(pid, out TrackedState? state))
        {
            state.IsThrottledByLeanCore = false;
            state.UnfocusedSinceUtc = null;
        }
        return ok;
    }

    public void RestoreAll()
    {
        foreach (var kvp in _states)
        {
            if (kvp.Value.IsThrottledByLeanCore)
            {
                _controller.RestoreNormal(kvp.Key);
                kvp.Value.IsThrottledByLeanCore = false;
            }
        }
    }

    private static bool IsAlwaysEcoQoS(ProcessSnapshot? proc, LeanCoreConfig config)
    {
        if (proc == null) return false;
        return MatchesRuleList(proc, config.AlwaysEcoQoSProcesses) ||
               MatchesRuleList(proc, config.RespawnGuardedPaths);
    }

    private static bool IsWhitelisted(ProcessSnapshot proc, LeanCoreConfig config) =>
        MatchesRuleList(proc, config.WhitelistedProcesses);

    private static bool MatchesRuleList(ProcessSnapshot proc, List<string> rules)
    {
        if (rules.Count == 0) return false;
        foreach (string rule in rules)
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

    private void PruneExited(HashSet<uint> activePids)
    {
        if (_states.Count == 0) return;
        List<uint>? dead = null;
        foreach (uint pid in _states.Keys)
        {
            if (!activePids.Contains(pid))
            {
                dead ??= new List<uint>();
                dead.Add(pid);
            }
        }
        if (dead != null)
        {
            foreach (uint pid in dead) _states.Remove(pid);
        }
    }
}
