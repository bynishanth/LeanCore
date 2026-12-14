using LeanCore.Core.EcoQoS;
using LeanCore.Core.Shield;
using LeanCore.Core.Watcher;
using LeanCore.Services;

namespace LeanCore.Tests;

public sealed class AntiRespawnGuardTests
{
    [Fact]
    public void AntiRespawnGuard_HaltsAfterTwoRespawnsWithin60Seconds_AppliesEcoQoS_AndNotifiesUser()
    {
        var shield = new Tier1OsShield(selfPid: 99999);
        var controller = new FakeProcessController();
        var eco = new EcoQoSEngine(shield, controller);
        var watcher = new OrphanBloatWatcher(shield, controller, eco);

        var notifications = new List<EngineNotification>();
        watcher.NotificationRaised += n => notifications.Add(n);

        string exePath = @"C:\Program Files\BloatVendor\BloatAgent.exe";
        var config = new LeanCoreConfig
        {
            DryRunMode = false,
            ParentChildRules =
            {
                new ParentChildRule { ParentProcessName = "BloatMain.exe", ChildProcessName = "BloatAgent.exe", Enabled = true }
            }
        };

        DateTimeOffset t0 = DateTimeOffset.UtcNow;

        var parent = new ProcessSnapshot { Pid = 5000, SessionId = 1, ProcessName = "BloatMain.exe", ExecutablePath = @"C:\Program Files\BloatVendor\BloatMain.exe" };
        var child1 = new ProcessSnapshot { Pid = 5001, ParentPid = 5000, SessionId = 1, ProcessName = "BloatAgent.exe", ExecutablePath = exePath };
        watcher.Evaluate(new[] { parent, child1 }, foregroundPid: 100, config, t0);
        Assert.Empty(controller.Terminated);

        watcher.Evaluate(new[] { child1 }, foregroundPid: 100, config, t0.AddSeconds(5));
        Assert.Equal(new[] { 5001u }, controller.Terminated);

        var child2 = new ProcessSnapshot
        {
            Pid = 5002,
            ParentPid = 999,
            SessionId = 1,
            ProcessName = "BloatAgent.exe",
            ExecutablePath = exePath,
            CreationTimeUtcFileTime = t0.AddSeconds(10).ToFileTime()
        };
        watcher.Evaluate(new[] { child2 }, foregroundPid: 100, config, t0.AddSeconds(15));
        Assert.Equal(new[] { 5001u, 5002u }, controller.Terminated);
        Assert.False(watcher.IsRespawnGuarded(exePath));

        var child3 = new ProcessSnapshot
        {
            Pid = 5003,
            ParentPid = 999,
            SessionId = 1,
            ProcessName = "BloatAgent.exe",
            ExecutablePath = exePath,
            CreationTimeUtcFileTime = t0.AddSeconds(20).ToFileTime()
        };
        watcher.Evaluate(new[] { child3 }, foregroundPid: 100, config, t0.AddSeconds(25));

        Assert.Equal(2, controller.Terminated.Count);
        Assert.True(watcher.IsRespawnGuarded(exePath));
        Assert.Contains(controller.EcoApplied, x => x.Pid == 5003u);
        Assert.Contains(notifications, n =>
            n.Severity == NotificationSeverity.Warning &&
            n.Message.Contains("Startup", StringComparison.OrdinalIgnoreCase));

        watcher.Evaluate(new[] { child3 }, foregroundPid: 100, config, t0.AddSeconds(35));
        bool manualKilled = watcher.TrySafeManualTerminate(child3, t0.AddSeconds(40), out _);
        Assert.False(manualKilled);
        Assert.Equal(2, controller.Terminated.Count);
    }

    [Fact]
    public void DryRunMode_DetectsGhostAppCandidate_WithoutTerminating()
    {
        var shield = new Tier1OsShield(selfPid: 99999);
        var controller = new FakeProcessController();
        var eco = new EcoQoSEngine(shield, controller);
        var watcher = new OrphanBloatWatcher(shield, controller, eco);

        var notifications = new List<EngineNotification>();
        watcher.NotificationRaised += n => notifications.Add(n);

        var config = new LeanCoreConfig
        {
            DryRunMode = true,
            GhostAppMemoryThresholdMb = 150,
            GhostAppIdleMinutes = 10
        };

        var ghostApp = new ProcessSnapshot
        {
            Pid = 6001,
            SessionId = 1,
            ProcessName = "HeavyTrayHelper.exe",
            ExecutablePath = @"C:\Program Files\Vendor\HeavyTrayHelper.exe",
            HasVisibleWindow = false,
            IsPlayingAudio = false,
            CpuPercent = 0.2,
            WorkingSetBytes = 200L * 1024 * 1024
        };

        DateTimeOffset t0 = DateTimeOffset.UtcNow;
        watcher.Evaluate(new[] { ghostApp }, foregroundPid: 100, config, t0);
        Assert.False(watcher.IsDryRunCandidate(6001));

        watcher.Evaluate(new[] { ghostApp }, foregroundPid: 100, config, t0.AddMinutes(11));
        Assert.True(watcher.IsDryRunCandidate(6001));
        Assert.Empty(controller.Terminated);
        Assert.Contains(notifications, n => n.Title.Contains("Dry-Run", StringComparison.OrdinalIgnoreCase));
    }
}
