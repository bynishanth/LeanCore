using LeanCore.Core.EcoQoS;
using LeanCore.Core.Memory;
using LeanCore.Core.Shield;
using LeanCore.Services;

namespace LeanCore.Tests;

public sealed class EcoQoSAndMemoryTests
{
    [Fact]
    public void EcoQoS_ThrottlesAfterGracePeriod_AndRestoresImmediatelyOnForeground()
    {
        var shield = new Tier1OsShield(selfPid: 99999);
        var controller = new FakeProcessController();
        var eco = new EcoQoSEngine(shield, controller);
        var config = new LeanCoreConfig { BackgroundThrottleDelaySeconds = 60 };

        var updater = new ProcessSnapshot
        {
            Pid = 3001,
            SessionId = 1,
            ProcessName = "OneDrive.exe",
            ExecutablePath = @"C:\Users\User\AppData\Local\Microsoft\OneDrive\OneDrive.exe",
            HasVisibleWindow = false
        };
        var userApp = new ProcessSnapshot
        {
            Pid = 3002,
            SessionId = 1,
            ProcessName = "notepad++.exe",
            ExecutablePath = @"C:\Program Files\Notepad++\notepad++.exe",
            HasVisibleWindow = true,
            IsMinimized = true
        };

        DateTimeOffset t0 = DateTimeOffset.UtcNow;
        eco.Evaluate(new[] { updater, userApp }, foregroundPid: 900, config, t0);
        Assert.Empty(controller.EcoApplied);

        eco.Evaluate(new[] { updater, userApp }, foregroundPid: 900, config, t0.AddSeconds(61));
        Assert.Contains((3001u, ManagedPriority.Idle), controller.EcoApplied);
        Assert.Contains((3002u, ManagedPriority.BelowNormal), controller.EcoApplied);

        eco.OnForegroundChanged(3002u, userApp, config);
        Assert.Contains(3002u, controller.Restored);
        Assert.False(eco.IsThrottled(3002u));
    }

    [Fact]
    public void RamTrimmer_OnlyTrimsAboveThreshold_SkipsForeground_AndEnforces5MinCooldown()
    {
        var shield = new Tier1OsShield(selfPid: 99999);
        var controller = new FakeProcessController();
        var trimmer = new RamTrimmerEngine(shield, controller);
        var config = new LeanCoreConfig { RamTrimThresholdPercent = 80, RamTrimCooldownMinutes = 5 };

        var fgApp = new ProcessSnapshot
        {
            Pid = 4001,
            SessionId = 1,
            ProcessName = "game.exe",
            ExecutablePath = @"C:\Games\game.exe",
            HasVisibleWindow = true,
            IsMinimized = false,
            WorkingSetBytes = 2_000_000_000
        };
        var bgMinimized = new ProcessSnapshot
        {
            Pid = 4002,
            SessionId = 1,
            ProcessName = "slack.exe",
            ExecutablePath = @"C:\Users\User\AppData\Local\slack\slack.exe",
            HasVisibleWindow = true,
            IsMinimized = true,
            CpuPercent = 0.5,
            WorkingSetBytes = 400_000_000
        };

        DateTimeOffset t0 = DateTimeOffset.UtcNow;

        int count = trimmer.EvaluateAndTrim(new[] { fgApp, bgMinimized }, 75, foregroundPid: 4001, config, t0);
        Assert.Equal(0, count);
        Assert.Empty(controller.Trimmed);

        count = trimmer.EvaluateAndTrim(new[] { fgApp, bgMinimized }, 82, foregroundPid: 4001, config, t0);
        Assert.Equal(1, count);
        Assert.Single(controller.Trimmed);
        Assert.Equal(4002u, controller.Trimmed[0]);

        count = trimmer.EvaluateAndTrim(new[] { fgApp, bgMinimized }, 88, foregroundPid: 4001, config, t0.AddMinutes(2));
        Assert.Equal(0, count);

        count = trimmer.EvaluateAndTrim(new[] { fgApp, bgMinimized }, 88, foregroundPid: 4001, config, t0.AddMinutes(6));
        Assert.Equal(1, count);
        Assert.Equal(2, controller.Trimmed.Count);
    }
}
