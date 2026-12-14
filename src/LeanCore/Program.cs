using LeanCore.Services;
using LeanCore.UI;

namespace LeanCore;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0)
        {
            string exePath = Environment.ProcessPath ?? string.Empty;
            if (args[0].Equals("--install-startup-task", StringComparison.OrdinalIgnoreCase))
            {
                (bool ok, _) = StartupTaskService.InstallTaskDirect(exePath);
                return ok ? 0 : 1;
            }
            if (args[0].Equals("--uninstall-startup-task", StringComparison.OrdinalIgnoreCase))
            {
                (bool ok, _) = StartupTaskService.UninstallTaskDirect();
                return ok ? 0 : 1;
            }
        }

        using var singleInstance = new SingleInstanceService();
        if (!singleInstance.IsPrimaryInstance)
        {
            return 0;
        }

        ApplicationConfiguration.Initialize();
        var configService = new ConfigService();
        using var trayContext = new TrayApplicationContext(configService);
        Application.Run(trayContext);
        return 0;
    }
}
