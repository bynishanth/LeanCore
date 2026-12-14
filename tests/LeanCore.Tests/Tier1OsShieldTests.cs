using LeanCore.Core.EcoQoS;
using LeanCore.Core.Memory;
using LeanCore.Core.Shield;
using LeanCore.Core.Watcher;
using LeanCore.Services;

namespace LeanCore.Tests;

public sealed class Tier1OsShieldTests
{
    public static IEnumerable<object[]> ShieldedProcessCases()
    {
        yield return new object[]
        {
            "Session 0",
            new ProcessSnapshot { Pid = 500, SessionId = 0, ProcessName = "customsvc.exe", ExecutablePath = @"C:\Apps\customsvc.exe" }
        };
        yield return new object[]
        {
            "SYSTEM account",
            new ProcessSnapshot { Pid = 501, SessionId = 1, ProcessName = "sysproc.exe", AccountSid = "S-1-5-18", AccountName = @"NT AUTHORITY\SYSTEM" }
        };
        yield return new object[]
        {
            "LOCAL SERVICE account",
            new ProcessSnapshot { Pid = 502, SessionId = 1, ProcessName = "svc.exe", AccountSid = "S-1-5-19", AccountName = @"NT AUTHORITY\LOCAL SERVICE" }
        };
        yield return new object[]
        {
            "NETWORK SERVICE account",
            new ProcessSnapshot { Pid = 503, SessionId = 1, ProcessName = "netsvc.exe", AccountSid = "S-1-5-20", AccountName = @"NT AUTHORITY\NETWORK SERVICE" }
        };
        yield return new object[]
        {
            "System32 binary",
            new ProcessSnapshot { Pid = 504, SessionId = 1, ProcessName = "customtool.exe", ExecutablePath = @"C:\Windows\System32\customtool.exe" }
        };
        yield return new object[]
        {
            "SysWOW64 binary",
            new ProcessSnapshot { Pid = 505, SessionId = 1, ProcessName = "legacytool.exe", ExecutablePath = @"C:\Windows\SysWOW64\legacytool.exe" }
        };
        yield return new object[]
        {
            "Windows Defender",
            new ProcessSnapshot { Pid = 506, SessionId = 1, ProcessName = "MsMpEng.exe", ExecutablePath = @"C:\ProgramData\Microsoft\Windows Defender\Platform\MsMpEng.exe" }
        };
        yield return new object[]
        {
            "GPU Driver",
            new ProcessSnapshot { Pid = 507, SessionId = 1, ProcessName = "NVDisplay.Container.exe", ExecutablePath = @"C:\Program Files\NVIDIA Corporation\NVDisplay.Container.exe" }
        };
        yield return new object[]
        {
            "Audio Driver",
            new ProcessSnapshot { Pid = 508, SessionId = 1, ProcessName = "RtkAudUService64.exe", ExecutablePath = @"C:\Program Files\Realtek\RtkAudUService64.exe" }
        };
        yield return new object[]
        {
            "Anti-Cheat",
            new ProcessSnapshot { Pid = 509, SessionId = 1, ProcessName = "vgc.exe", ExecutablePath = @"C:\Program Files\Riot Vanguard\vgc.exe" }
        };
        yield return new object[]
        {
            "Active Audio App",
            new ProcessSnapshot { Pid = 510, SessionId = 1, ProcessName = "spotify.exe", ExecutablePath = @"C:\Users\User\AppData\Roaming\Spotify\Spotify.exe", IsPlayingAudio = true, IsMinimized = true }
        };
    }

    [Theory]
    [MemberData(nameof(ShieldedProcessCases))]
    public void ShieldedProcesses_AreImmuneTo_Throttling_Trimming_And_Termination(string caseName, ProcessSnapshot proc)
    {
        _ = caseName;
        var shield = new Tier1OsShield(selfPid: 99999, windowsRoot: @"C:\Windows");
        var controller = new FakeProcessController();
        var eco = new EcoQoSEngine(shield, controller);
        var trimmer = new RamTrimmerEngine(shield, controller);
        var watcher = new OrphanBloatWatcher(shield, controller, eco);

        var config = new LeanCoreConfig
        {
            DryRunMode = false,
            BackgroundThrottleDelaySeconds = 30,
            RamTrimThresholdPercent = 70,
            GhostAppMemoryThresholdMb = 50,
            GhostAppIdleMinutes = 1,
            AlwaysEcoQoSProcesses = { proc.ProcessName },
            ParentChildRules =
            {
                new ParentChildRule { ParentProcessName = "nonexistent_parent.exe", ChildProcessName = proc.ProcessName, Enabled = true }
            }
        };

        var list = new List<ProcessSnapshot> { proc };
        DateTimeOffset t0 = DateTimeOffset.UtcNow;

        eco.Evaluate(list, foregroundPid: 1234, config, t0, forceBoostAllBackground: true);
        Assert.Empty(controller.EcoApplied);

        int trimmed = trimmer.EvaluateAndTrim(list, memoryLoadPercent: 95, foregroundPid: 1234, config, t0, forceBoost: true);
        Assert.Equal(0, trimmed);
        Assert.Empty(controller.Trimmed);

        watcher.Evaluate(list, foregroundPid: 1234, config, t0);
        watcher.Evaluate(list, foregroundPid: 1234, config, t0.AddMinutes(20));
        bool manualOk = watcher.TrySafeManualTerminate(proc, t0.AddMinutes(21), out _);
        Assert.False(manualOk);
        Assert.Empty(controller.Terminated);
    }

    [Fact]
    public void ProcessStartingAudio_IsImmediatelyUnthrottled()
    {
        var shield = new Tier1OsShield(selfPid: 99999);
        var controller = new FakeProcessController();
        var eco = new EcoQoSEngine(shield, controller);
        var config = new LeanCoreConfig { BackgroundThrottleDelaySeconds = 30 };

        var appSilent = new ProcessSnapshot
        {
            Pid = 2001,
            SessionId = 1,
            ProcessName = "vlc.exe",
            ExecutablePath = @"C:\Program Files\VideoLAN\VLC\vlc.exe",
            IsPlayingAudio = false,
            HasVisibleWindow = true,
            IsMinimized = true
        };

        DateTimeOffset t0 = DateTimeOffset.UtcNow;
        eco.Evaluate(new[] { appSilent }, foregroundPid: 100, config, t0);
        eco.Evaluate(new[] { appSilent }, foregroundPid: 100, config, t0.AddSeconds(35));
        Assert.Single(controller.EcoApplied);
        Assert.True(eco.IsThrottled(2001));

        var appPlayingAudio = new ProcessSnapshot
        {
            Pid = 2001,
            SessionId = 1,
            ProcessName = "vlc.exe",
            ExecutablePath = @"C:\Program Files\VideoLAN\VLC\vlc.exe",
            IsPlayingAudio = true,
            HasVisibleWindow = true,
            IsMinimized = true
        };

        eco.Evaluate(new[] { appPlayingAudio }, foregroundPid: 100, config, t0.AddSeconds(40));
        Assert.Contains(2001u, controller.Restored);
        Assert.False(eco.IsThrottled(2001));
    }
}
