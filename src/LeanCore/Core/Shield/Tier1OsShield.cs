using LeanCore.Services;

namespace LeanCore.Core.Shield;

public sealed record ShieldEvaluation(
    bool IsShielded,
    ProcessTier Tier,
    string? Reason);

public sealed class Tier1OsShield
{
    private readonly uint _selfPid;
    private readonly string _windowsDir;
    private readonly string _system32Dir;
    private readonly string _sysWow64Dir;
    private readonly string _winSxsDir;
    private readonly string _systemAppsDir;

    private static readonly HashSet<string> CoreOsProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "idle", "system", "registry", "smss.exe", "csrss.exe", "wininit.exe",
        "services.exe", "lsass.exe", "lsm.exe", "winlogon.exe", "svchost.exe",
        "dwm.exe", "fontdrvhost.exe", "sihost.exe", "ctfmon.exe", "conhost.exe",
        "explorer.exe", "taskmgr.exe", "audiodg.exe", "runtimebroker.exe",
        "startmenuexperiencehost.exe", "shellexperiencehost.exe", "searchhost.exe",
        "textinputhost.exe", "spoolsv.exe", "dashost.exe", "wlanext.exe",
        "wudfhost.exe", "dllhost.exe", "taskhostw.exe", "searchindexer.exe",
        "wmiprvse.exe", "memory compression", "vmmem", "vmmemwsl"
    };

    private static readonly HashSet<string> SecurityProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "msmpeng.exe", "nissrv.exe", "mpdefendercoreservice.exe",
        "securityhealthservice.exe", "securityhealthsystray.exe",
        "mssense.exe", "senseir.exe", "sensecncproxy.exe", "smartscreen.exe",
        "mpcmdrun.exe"
    };

    private static readonly string[] DriverProcessExactOrPrefixes =
    {
        "nvcontainer", "nvdisplay.container", "nvidia share", "nvidia web helper", "nvtelemetrycontainer",
        "radeonsoftware", "amdrsserv", "amdow", "atiesrxx", "atieclxx",
        "igfx", "igcc", "intelgraphicscontrol",
        "rtkauduservice", "realtek", "wavessvc", "nahimic", "dolby",
        "killernetwork", "killercontrolcenter", "killeranalytics",
        "rzturbo", "logi_lamparray"
    };

    private static readonly string[] AntiCheatExactOrPrefixes =
    {
        "easyanticheat", "vgc.exe", "vgtray.exe", "beservice", "bedaisy",
        "battleye", "faceitservice", "faceitclient", "gameguard", "npggnt",
        "xhunter", "pnkbstr", "ricochet", "mhyprot", "hoyokprotect",
        "ace-tray", "sguard64", "vgk"
    };

    private static readonly string[] KnownUpdatersAndSyncers =
    {
        "onedrive.exe", "onedrivestandaloneupdater.exe", "dropbox.exe", "dropboxupdate.exe",
        "googledrivefs.exe", "googleupdate.exe", "googlecrashhandler.exe", "googlecrashhandler64.exe",
        "microsoftedgeupdate.exe", "braveupdate.exe", "opera_autoupdate.exe",
        "adobearm.exe", "adobeupdateservice.exe", "ccxprocess.exe", "creative cloud.exe",
        "creative cloud helper.exe", "jusched.exe", "jucheck.exe",
        "steamwebhelper.exe", "epicwebhelper.exe", "acrotray.exe",
        "riotclientservices.exe", "discordupdate.exe"
    };

    public Tier1OsShield(uint? selfPid = null, string? windowsRoot = null)
    {
        _selfPid = selfPid ?? NativeMethods.GetCurrentProcessId();
        string root = string.IsNullOrWhiteSpace(windowsRoot)
            ? Environment.GetFolderPath(Environment.SpecialFolder.Windows)
            : windowsRoot;

        _windowsDir = NormalizeDir(root);
        _system32Dir = NormalizeDir(Path.Combine(_windowsDir, "System32"));
        _sysWow64Dir = NormalizeDir(Path.Combine(_windowsDir, "SysWOW64"));
        _winSxsDir = NormalizeDir(Path.Combine(_windowsDir, "WinSxS"));
        _systemAppsDir = NormalizeDir(Path.Combine(_windowsDir, "SystemApps"));
    }

    public ShieldEvaluation Evaluate(ProcessSnapshot process)
    {
        if (process.Pid <= 4 || process.Pid == _selfPid)
        {
            return new ShieldEvaluation(true, ProcessTier.Tier1Shielded, "Kernel / Self");
        }

        if (process.SessionId == 0)
        {
            return new ShieldEvaluation(true, ProcessTier.Tier1Shielded, "Session 0 OS/Service");
        }

        if (process.IsSystemOrServiceAccount || IsProtectedAccount(process.AccountSid, process.AccountName))
        {
            return new ShieldEvaluation(true, ProcessTier.Tier1Shielded, "SYSTEM/SERVICE account");
        }

        string name = process.ProcessName?.Trim() ?? string.Empty;
        string path = process.ExecutablePath?.Trim() ?? string.Empty;

        if (CoreOsProcessNames.Contains(name))
        {
            return new ShieldEvaluation(true, ProcessTier.Tier1Shielded, "Core Windows OS process");
        }

        if (IsProtectedWindowsPath(path))
        {
            return new ShieldEvaluation(true, ProcessTier.Tier1Shielded, "Windows System32/SysWOW64 binary");
        }

        if (SecurityProcessNames.Contains(name) ||
            path.Contains(@"\Windows Defender\", StringComparison.OrdinalIgnoreCase) ||
            path.Contains(@"\Microsoft Defender\", StringComparison.OrdinalIgnoreCase))
        {
            return new ShieldEvaluation(true, ProcessTier.Tier1Shielded, "Windows Defender / Security");
        }

        if (MatchesAnyPrefix(name, DriverProcessExactOrPrefixes))
        {
            return new ShieldEvaluation(true, ProcessTier.Tier1Shielded, "GPU/Audio/Network driver");
        }

        if (MatchesAnyPrefix(name, AntiCheatExactOrPrefixes))
        {
            return new ShieldEvaluation(true, ProcessTier.Tier1Shielded, "Anti-cheat service");
        }

        if (process.IsPlayingAudio)
        {
            return new ShieldEvaluation(true, ProcessTier.Tier1Shielded, "Active audio stream");
        }

        if (IsKnownUpdaterOrSyncer(name))
        {
            return new ShieldEvaluation(false, ProcessTier.Tier3BackgroundUpdater, null);
        }

        return new ShieldEvaluation(false, ProcessTier.Tier2UserApp, null);
    }

    public bool IsWindowsSystemDirectory(string executablePath) => IsProtectedWindowsPath(executablePath);

    private bool IsProtectedWindowsPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;

        if (path.StartsWith(_system32Dir, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(_sysWow64Dir, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(_winSxsDir, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(_systemAppsDir, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (path.Contains(@"\Windows\System32\", StringComparison.OrdinalIgnoreCase) ||
            path.Contains(@"\Windows\SysWOW64\", StringComparison.OrdinalIgnoreCase) ||
            path.Contains(@"\Windows\WinSxS\", StringComparison.OrdinalIgnoreCase) ||
            path.Contains(@"\Windows\SystemApps\", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static bool IsProtectedAccount(string sid, string accountName)
    {
        if (!string.IsNullOrEmpty(sid))
        {
            if (sid is "S-1-5-18" or "S-1-5-19" or "S-1-5-20" ||
                sid.StartsWith("S-1-5-80-", StringComparison.OrdinalIgnoreCase) ||
                sid.StartsWith("S-1-5-90-", StringComparison.OrdinalIgnoreCase) ||
                sid.StartsWith("S-1-5-96-", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (!string.IsNullOrEmpty(accountName))
        {
            if (accountName.StartsWith("NT AUTHORITY\\", StringComparison.OrdinalIgnoreCase) ||
                accountName.StartsWith("NT SERVICE\\", StringComparison.OrdinalIgnoreCase) ||
                accountName.Equals("SYSTEM", StringComparison.OrdinalIgnoreCase) ||
                accountName.Equals("LOCAL SERVICE", StringComparison.OrdinalIgnoreCase) ||
                accountName.Equals("NETWORK SERVICE", StringComparison.OrdinalIgnoreCase) ||
                accountName.Equals("TrustedInstaller", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsKnownUpdaterOrSyncer(string name)
    {
        foreach (string known in KnownUpdatersAndSyncers)
        {
            if (name.Equals(known, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return name.Contains("updater", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("update.exe", StringComparison.OrdinalIgnoreCase);
    }

    private static bool MatchesAnyPrefix(string processName, string[] patterns)
    {
        if (string.IsNullOrEmpty(processName)) return false;

        foreach (string p in patterns)
        {
            if (processName.StartsWith(p, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static string NormalizeDir(string dir)
    {
        return dir.EndsWith(Path.DirectorySeparatorChar)
            ? dir
            : dir + Path.DirectorySeparatorChar;
    }
}
