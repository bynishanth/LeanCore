using System.Diagnostics;
using System.Security;
using System.Security.Principal;

namespace LeanCore.Services;

public static class StartupTaskService
{
    public const string TaskName = "LeanCore";

    public static bool IsElevated()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static bool IsTaskRegistered()
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", $"/Query /TN \"{TaskName}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using Process? p = Process.Start(psi);
            if (p == null) return false;
            p.WaitForExit(3000);
            return p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    public static (bool Success, string Message) SetStartOnBoot(bool enable, string? exePathOverride = null)
    {
        string exePath = exePathOverride ?? Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? string.Empty;
        if (string.IsNullOrWhiteSpace(exePath))
        {
            return (false, "Could not resolve executable path.");
        }

        if (!IsElevated())
        {
            try
            {
                string arg = enable ? "--install-startup-task" : "--uninstall-startup-task";
                var psi = new ProcessStartInfo(exePath, arg)
                {
                    UseShellExecute = true,
                    Verb = "runas"
                };
                using Process? p = Process.Start(psi);
                if (p == null) return (false, "Failed to launch elevated helper.");
                p.WaitForExit(10000);
                return p.ExitCode == 0
                    ? (true, enable ? "Startup task installed." : "Startup task removed.")
                    : (false, "Startup task update failed or was cancelled.");
            }
            catch (Exception ex)
            {
                return (false, $"Elevation cancelled or failed: {ex.Message}");
            }
        }

        return enable ? InstallTaskDirect(exePath) : UninstallTaskDirect();
    }

    public static (bool Success, string Message) InstallTaskDirect(string exePath)
    {
        string tempXml = Path.Combine(Path.GetTempPath(), $"LeanCore_Task_{Guid.NewGuid():N}.xml");
        try
        {
            string userId = WindowsIdentity.GetCurrent().Name;
            string escapedUser = SecurityElement.Escape(userId) ?? userId;
            string escapedExe = SecurityElement.Escape(exePath) ?? exePath;
            string workingDir = Path.GetDirectoryName(exePath) ?? string.Empty;
            string escapedDir = SecurityElement.Escape(workingDir) ?? workingDir;

            string xml = $"""
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.3" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo>
    <Description>LeanCore ultra-lightweight CPU &amp; RAM workload optimizer</Description>
  </RegistrationInfo>
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <UserId>{escapedUser}</UserId>
    </LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id="Author">
      <UserId>{escapedUser}</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>true</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <IdleSettings>
      <StopOnIdleEnd>false</StopOnIdleEnd>
      <RestartOnIdle>false</RestartOnIdle>
    </IdleSettings>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
    <RunOnlyIfIdle>false</RunOnlyIfIdle>
    <DisallowStartOnRemoteAppSession>false</DisallowStartOnRemoteAppSession>
    <UseUnifiedSchedulingEngine>true</UseUnifiedSchedulingEngine>
    <WakeToRun>false</WakeToRun>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>7</Priority>
  </Settings>
  <Actions Context="Author">
    <Exec>
      <Command>"{escapedExe}"</Command>
      <WorkingDirectory>{escapedDir}</WorkingDirectory>
    </Exec>
  </Actions>
</Task>
""";

            File.WriteAllText(tempXml, xml, System.Text.Encoding.Unicode);

            var psi = new ProcessStartInfo("schtasks.exe", $"/Create /TN \"{TaskName}\" /XML \"{tempXml}\" /F")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using Process? p = Process.Start(psi);
            if (p == null) return (false, "Failed to invoke schtasks.exe.");
            string err = p.StandardError.ReadToEnd();
            p.WaitForExit(5000);
            return p.ExitCode == 0
                ? (true, "Scheduled task created (Logon, HighestAvailable, AC + Battery).")
                : (false, string.IsNullOrWhiteSpace(err) ? $"schtasks exited with {p.ExitCode}" : err.Trim());
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
        finally
        {
            try { if (File.Exists(tempXml)) File.Delete(tempXml); } catch { }
        }
    }

    public static (bool Success, string Message) UninstallTaskDirect()
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", $"/Delete /TN \"{TaskName}\" /F")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using Process? p = Process.Start(psi);
            if (p == null) return (false, "Failed to invoke schtasks.exe.");
            string err = p.StandardError.ReadToEnd();
            p.WaitForExit(5000);

            if (p.ExitCode == 0 || !IsTaskRegistered())
            {
                return (true, "Scheduled task removed cleanly.");
            }
            return (false, string.IsNullOrWhiteSpace(err) ? $"schtasks exited with {p.ExitCode}" : err.Trim());
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }
}
