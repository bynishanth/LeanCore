namespace LeanCore.Services;

public enum ProcessTier
{
    Tier1Shielded = 1,
    Tier2UserApp = 2,
    Tier3BackgroundUpdater = 3
}

public enum ProcessOptimizationState
{
    Foreground,
    Normal,
    EcoQoS,
    Trimmed,
    Shielded,
    DryRunCandidate,
    RespawnGuarded
}

public sealed class ProcessSnapshot
{
    public uint Pid { get; init; }
    public uint ParentPid { get; init; }
    public uint SessionId { get; init; }
    public string ProcessName { get; init; } = string.Empty;
    public string ExecutablePath { get; init; } = string.Empty;
    public string AccountSid { get; init; } = string.Empty;
    public string AccountName { get; init; } = string.Empty;
    public bool IsSystemOrServiceAccount { get; init; }
    public bool HasVisibleWindow { get; init; }
    public bool IsMinimized { get; init; }
    public bool IsPlayingAudio { get; init; }
    public long WorkingSetBytes { get; init; }
    public double CpuPercent { get; init; }
    public long CreationTimeUtcFileTime { get; init; }
}

public sealed class ProcessUiEntry
{
    public uint Pid { get; init; }
    public string ProcessName { get; init; } = string.Empty;
    public string ExecutablePath { get; init; } = string.Empty;
    public double CpuPercent { get; init; }
    public double RamMb { get; init; }
    public ProcessTier Tier { get; init; }
    public ProcessOptimizationState State { get; init; }
    public string? ShieldReason { get; init; }
    public bool IsAlwaysEcoQoS { get; init; }
    public bool IsWhitelisted { get; init; }
}

public sealed class SystemTelemetry
{
    public double CpuPercent { get; init; }
    public uint RamPercent { get; init; }
    public ulong TotalRamMb { get; init; }
    public ulong AvailableRamMb { get; init; }
    public int ThrottledCount { get; init; }
    public int TrimmedCount { get; init; }
    public bool IsOnBattery { get; init; }
    public bool IsSessionLocked { get; init; }
    public IReadOnlyList<ProcessUiEntry> TopProcesses { get; init; } = Array.Empty<ProcessUiEntry>();
}

public sealed class ParentChildRule
{
    public string ParentProcessName { get; set; } = string.Empty;
    public string ChildProcessName { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
}

public sealed class StartupEntry
{
    public string Name { get; init; } = string.Empty;
    public string Command { get; init; } = string.Empty;
    public string Location { get; init; } = string.Empty;
    public string RegistrySubKeyOrFolder { get; init; } = string.Empty;
    public bool IsMachineWide { get; init; }
    public bool IsStartupFolder { get; init; }
    public bool IsEnabled { get; set; }
}

public enum NotificationSeverity
{
    Info,
    Warning,
    Action
}

public sealed class EngineNotification
{
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;
    public NotificationSeverity Severity { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
}
