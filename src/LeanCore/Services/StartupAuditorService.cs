using Microsoft.Win32;

namespace LeanCore.Services;

public sealed class StartupAuditorService
{
    private const string RunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupApprovedRunSubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string StartupApprovedFolderSubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";

    public IReadOnlyList<StartupEntry> GetStartupEntries()
    {
        var entries = new List<StartupEntry>();

        ReadRunKey(Registry.CurrentUser, "HKCU\\Run", isMachineWide: false, entries);
        ReadRunKey(Registry.LocalMachine, "HKLM\\Run", isMachineWide: true, entries);

        ReadStartupFolder(
            Environment.GetFolderPath(Environment.SpecialFolder.Startup),
            Registry.CurrentUser,
            "User Startup Folder",
            isMachineWide: false,
            entries);

        ReadStartupFolder(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
            Registry.LocalMachine,
            "Common Startup Folder",
            isMachineWide: true,
            entries);

        return entries;
    }

    public (bool Success, string Message) SetEntryEnabled(StartupEntry entry, bool enable)
    {
        try
        {
            RegistryKey root = entry.IsMachineWide ? Registry.LocalMachine : Registry.CurrentUser;
            string approvedSubKey = entry.IsStartupFolder ? StartupApprovedFolderSubKey : StartupApprovedRunSubKey;

            using RegistryKey? key = root.CreateSubKey(approvedSubKey, writable: true);
            if (key == null)
            {
                return (false, "Unable to open StartupApproved registry key.");
            }

            byte[] data = new byte[12];
            if (enable)
            {
                data[0] = 0x02;
            }
            else
            {
                data[0] = 0x03;
                long fileTime = DateTime.UtcNow.ToFileTimeUtc();
                BitConverter.GetBytes(fileTime).CopyTo(data, 4);
            }

            key.SetValue(entry.Name, data, RegistryValueKind.Binary);
            entry.IsEnabled = enable;
            return (true, enable ? $"Enabled '{entry.Name}'." : $"Disabled '{entry.Name}'.");
        }
        catch (UnauthorizedAccessException)
        {
            return (false, "Administrator privileges are required to modify HKLM / Common Startup entries.");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private static void ReadRunKey(RegistryKey root, string locationLabel, bool isMachineWide, List<StartupEntry> entries)
    {
        try
        {
            using RegistryKey? runKey = root.OpenSubKey(RunSubKey, writable: false);
            if (runKey == null) return;

            using RegistryKey? approvedKey = root.OpenSubKey(StartupApprovedRunSubKey, writable: false);

            foreach (string name in runKey.GetValueNames())
            {
                if (string.IsNullOrWhiteSpace(name)) continue;
                string command = runKey.GetValue(name)?.ToString() ?? string.Empty;
                bool enabled = IsApprovedEnabled(approvedKey?.GetValue(name) as byte[]);

                entries.Add(new StartupEntry
                {
                    Name = name,
                    Command = command,
                    Location = locationLabel,
                    RegistrySubKeyOrFolder = RunSubKey,
                    IsMachineWide = isMachineWide,
                    IsStartupFolder = false,
                    IsEnabled = enabled
                });
            }
        }
        catch
        {
        }
    }

    private static void ReadStartupFolder(
        string folderPath,
        RegistryKey approvedRoot,
        string locationLabel,
        bool isMachineWide,
        List<StartupEntry> entries)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath)) return;

            using RegistryKey? approvedKey = approvedRoot.OpenSubKey(StartupApprovedFolderSubKey, writable: false);

            foreach (string file in Directory.EnumerateFiles(folderPath))
            {
                string fileName = Path.GetFileName(file);
                if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;

                bool enabled = IsApprovedEnabled(approvedKey?.GetValue(fileName) as byte[]);
                entries.Add(new StartupEntry
                {
                    Name = fileName,
                    Command = file,
                    Location = locationLabel,
                    RegistrySubKeyOrFolder = folderPath,
                    IsMachineWide = isMachineWide,
                    IsStartupFolder = true,
                    IsEnabled = enabled
                });
            }
        }
        catch
        {
        }
    }

    private static bool IsApprovedEnabled(byte[]? data)
    {
        if (data == null || data.Length == 0) return true;
        return (data[0] & 0x01) == 0;
    }
}
