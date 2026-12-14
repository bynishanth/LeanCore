using System.Text.Json;
using System.Text.Json.Serialization;

namespace LeanCore.Services;

public sealed class LeanCoreConfig
{
    public int RamTrimThresholdPercent { get; set; } = 80;
    public int BackgroundThrottleDelaySeconds { get; set; } = 60;
    public bool AutoBoostOnFullscreen { get; set; } = true;
    public bool DryRunMode { get; set; } = true;
    public bool StartOnWindowsBoot { get; set; } = false;
    public bool ShowMiniPill { get; set; } = true;
    public bool PillClickThrough { get; set; } = false;
    public int? PillX { get; set; }
    public int? PillY { get; set; }
    public int GhostAppMemoryThresholdMb { get; set; } = 150;
    public int GhostAppIdleMinutes { get; set; } = 10;
    public int RamTrimCooldownMinutes { get; set; } = 5;

    public List<string> AlwaysEcoQoSProcesses { get; set; } = new();
    public List<string> WhitelistedProcesses { get; set; } = new();
    public List<string> RespawnGuardedPaths { get; set; } = new();

    public List<ParentChildRule> ParentChildRules { get; set; } = new()
    {
        new ParentChildRule { ParentProcessName = "steam.exe", ChildProcessName = "steamwebhelper.exe", Enabled = true },
        new ParentChildRule { ParentProcessName = "steam.exe", ChildProcessName = "gameoverlayui.exe", Enabled = true },
        new ParentChildRule { ParentProcessName = "epicgameslauncher.exe", ChildProcessName = "epicwebhelper.exe", Enabled = true },
        new ParentChildRule { ParentProcessName = "acrobat.exe", ChildProcessName = "acrotray.exe", Enabled = true },
        new ParentChildRule { ParentProcessName = "acrord32.exe", ChildProcessName = "acrotray.exe", Enabled = true }
    };
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(LeanCoreConfig))]
internal sealed partial class LeanCoreJsonContext : JsonSerializerContext
{
}

public sealed class ConfigService
{
    private readonly object _sync = new();
    public string ConfigDirectory { get; }
    public string ConfigPath { get; }
    public LeanCoreConfig Current { get; private set; }

    public ConfigService(string? customDirectory = null)
    {
        ConfigDirectory = customDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "LeanCore");
        ConfigPath = Path.Combine(ConfigDirectory, "config.json");
        Current = LoadInternal();
    }

    public void Update(Action<LeanCoreConfig> mutator)
    {
        lock (_sync)
        {
            mutator(Current);
            ClampValues(Current);
            SaveInternal(Current);
        }
    }

    public void Save()
    {
        lock (_sync)
        {
            ClampValues(Current);
            SaveInternal(Current);
        }
    }

    private LeanCoreConfig LoadInternal()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                string json = File.ReadAllText(ConfigPath);
                LeanCoreConfig? loaded = JsonSerializer.Deserialize(json, LeanCoreJsonContext.Default.LeanCoreConfig);
                if (loaded != null)
                {
                    ClampValues(loaded);
                    return loaded;
                }
            }
        }
        catch
        {
        }

        var defaults = new LeanCoreConfig();
        SaveInternal(defaults);
        return defaults;
    }

    private void SaveInternal(LeanCoreConfig config)
    {
        try
        {
            Directory.CreateDirectory(ConfigDirectory);
            string tempPath = ConfigPath + ".tmp";
            string json = JsonSerializer.Serialize(config, LeanCoreJsonContext.Default.LeanCoreConfig);
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, ConfigPath, overwrite: true);
        }
        catch
        {
        }
    }

    private static void ClampValues(LeanCoreConfig config)
    {
        config.RamTrimThresholdPercent = Math.Clamp(config.RamTrimThresholdPercent, 70, 90);
        config.BackgroundThrottleDelaySeconds = Math.Clamp(config.BackgroundThrottleDelaySeconds, 30, 300);
        config.GhostAppMemoryThresholdMb = Math.Clamp(config.GhostAppMemoryThresholdMb, 50, 4096);
        config.GhostAppIdleMinutes = Math.Clamp(config.GhostAppIdleMinutes, 1, 120);
        config.RamTrimCooldownMinutes = Math.Clamp(config.RamTrimCooldownMinutes, 5, 60);
        config.AlwaysEcoQoSProcesses ??= new List<string>();
        config.WhitelistedProcesses ??= new List<string>();
        config.RespawnGuardedPaths ??= new List<string>();
        config.ParentChildRules ??= new List<ParentChildRule>();
    }
}
