using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace SprintEngine;

public sealed class LauncherConfig
{
    [JsonPropertyName("username")]
    public string Username { get; set; } = "";

    /// <summary>Which account and skin the game got last (see GameBridgeSync).</summary>
    [JsonPropertyName("skin_in_game")]
    public string SkinInGame { get; set; } = "";

    [JsonPropertyName("installed_pack_version")]
    public string InstalledPackVersion { get; set; } = "";

    [JsonPropertyName("installed_mc_version")]
    public string InstalledMcVersion { get; set; } = "";

    [JsonPropertyName("installed_fabric_version")]
    public string InstalledFabricVersion { get; set; } = "";

    /// <summary>0 means auto (50% of system RAM, clamped to 2048..4096 MB).</summary>
    [JsonPropertyName("ram_mb")]
    public int RamMb { get; set; } = 0;

    [JsonPropertyName("fullscreen")]
    public bool Fullscreen { get; set; }

    [JsonPropertyName("res_width")]
    public int ResWidth { get; set; } = 1280;

    [JsonPropertyName("res_height")]
    public int ResHeight { get; set; } = 720;

    /// <summary>"minimize" (hide and restore on exit), "close" (low-end PC) or "stay".</summary>
    [JsonPropertyName("launch_behavior")]
    public string LaunchBehavior { get; set; } = "minimize";

    [JsonPropertyName("sim_downloads")]
    public int SimDownloads { get; set; } = 8;

    [JsonPropertyName("custom_cursor")]
    public bool CustomCursor { get; set; } = true;

    [JsonPropertyName("hide_character")]
    public bool HideCharacter { get; set; }

    [JsonPropertyName("preferred_browser")]
    public string PreferredBrowser { get; set; } = "chrome";

    [JsonPropertyName("play_seconds")]
    public long PlaySeconds { get; set; }

    /// <summary>When the running game started (Unix time). Still there at the next start if the launcher closed before the game.</summary>
    [JsonPropertyName("game_started_utc")]
    public long GameStartedUtc { get; set; }

    [JsonPropertyName("game_dir")]
    public string GameDir { get; set; } = "";

    [JsonPropertyName("selected_bg")]
    public string SelectedBg { get; set; } = "arena";

    /// <summary>"adaptive" (True Colors) or "blend" (Blended Monochrome) for a custom background image.</summary>
    [JsonPropertyName("bg_style_mode")]
    public string BgStyleMode { get; set; } = "adaptive";

    [JsonPropertyName("tutorial_done")]
    public bool TutorialDone { get; set; }

    [JsonPropertyName("auto_tune_performance")]
    public bool AutoTunePerformance { get; set; } = true;

    [JsonPropertyName("auto_tune_applied")]
    public bool AutoTuneApplied { get; set; }

    [JsonPropertyName("last_pack_sync_utc")]
    public long LastPackSyncUtc { get; set; }

    public void Normalize()
    {
        Username ??= "";
        InstalledPackVersion ??= "";
        InstalledMcVersion ??= "";
        InstalledFabricVersion ??= "";
        LaunchBehavior = LaunchBehavior is "minimize" or "close" or "stay" ? LaunchBehavior : "minimize";
        SimDownloads = Math.Clamp(SimDownloads, 1, 16);
        ResWidth = Math.Clamp(ResWidth, 320, 7680);
        ResHeight = Math.Clamp(ResHeight, 240, 4320);
        PreferredBrowser = PreferredBrowser is "chrome" or "edge" or "opera" or "system" ? PreferredBrowser : "chrome";
        GameDir ??= "";
        SelectedBg = SelectedBg is "arena" or "end" or "emerald" or "cobalt" or "auto" ? SelectedBg : "arena";
        BgStyleMode = BgStyleMode is "adaptive" or "blend" ? BgStyleMode : "adaptive";
    }
}

public static class UserName
{
    private static readonly Regex Pattern = new("^[a-zA-Z0-9_]{3,16}$", RegexOptions.Compiled);

    public static bool IsValid(string? name) => !string.IsNullOrEmpty(name) && Pattern.IsMatch(name);
}

/// <summary>
/// Writes a file in one step: a reader never sees half of it, and it survives a crash. One write at a time, because the
/// page can send two settings at once.
/// </summary>
public static class SafeFile
{
    private static readonly object Lock = new();

    public static void Write(string path, string text) => Write(path, System.Text.Encoding.UTF8.GetBytes(text));

    public static void Write(string path, byte[] bytes)
    {
        lock (Lock)
        {
            string temp = path + ".tmp";
            // A virus scanner can hold a file for a moment
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    File.WriteAllBytes(temp, bytes);
                    File.Move(temp, path, true);
                    return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 10)
                {
                    Thread.Sleep(50);
                }
            }
        }
    }

    public static void WriteLines(string path, IEnumerable<string> lines) =>
        Write(path, string.Join(Environment.NewLine, lines) + Environment.NewLine);
}

public static class ConfigStore
{
    private static readonly object SaveLock = new();
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static LauncherConfig Load()
    {
        try
        {
            if (File.Exists(AppPaths.ConfigPath))
            {
                var config = JsonSerializer.Deserialize<LauncherConfig>(File.ReadAllText(AppPaths.ConfigPath), Options);
                if (config != null)
                {
                    config.Normalize();
                    return config;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Could not read config.json: " + ex.Message);
        }
        return new LauncherConfig();
    }

    public static void Save(LauncherConfig config)
    {
        // Read and written as one step: of two saves at the same time, the older values could land in the file last.
        lock (SaveLock)
        {
            config.Normalize();
            Directory.CreateDirectory(AppPaths.Root);
            SafeFile.Write(AppPaths.ConfigPath, JsonSerializer.Serialize(config, Options));
        }
    }
}

public sealed class PackFileRecord
{
    [JsonPropertyName("path")]
    public string Path { get; set; } = "";

    [JsonPropertyName("url")]
    public string Url { get; set; } = "";

    [JsonPropertyName("hashes")]
    public Dictionary<string, string> Hashes { get; set; } = new();
}

public sealed class ManagedState
{
    [JsonPropertyName("pack_version")]
    public string PackVersion { get; set; } = "";

    [JsonPropertyName("minecraft_version")]
    public string MinecraftVersion { get; set; } = "";

    [JsonPropertyName("fabric_loader_version")]
    public string FabricLoaderVersion { get; set; } = "";

    /// <summary>The pack's own name, for example "Sprint Engine".</summary>
    [JsonPropertyName("pack_name")]
    public string PackName { get; set; } = "";

    /// <summary>SHA-256 of the installed .mrpack: another pack file with the same version is still an update.</summary>
    [JsonPropertyName("pack_sha256")]
    public string PackSha256 { get; set; } = "";

    /// <summary>SHA-256 of each settings file as the pack has it: a file the player changed is only replaced when the pack changes it too.</summary>
    [JsonPropertyName("pack_configs")]
    public Dictionary<string, string> PackConfigs { get; set; } = new();

    /// <summary>All files the pack installed (mods + overrides). Used to clean stale files.</summary>
    [JsonPropertyName("files")]
    public List<string> Files { get; set; } = new();

    /// <summary>Core pack mods with their download URL and hashes. Used for the skip check and repair.</summary>
    [JsonPropertyName("core_files")]
    public List<PackFileRecord> CoreFiles { get; set; } = new();
}

public static class ManagedFilesStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static ManagedState Load()
    {
        try
        {
            if (File.Exists(AppPaths.ManagedFilesPath))
            {
                var state = JsonSerializer.Deserialize<ManagedState>(File.ReadAllText(AppPaths.ManagedFilesPath), Options);
                if (state != null)
                {
                    state.PackVersion ??= "";
                    state.MinecraftVersion ??= "";
                    state.FabricLoaderVersion ??= "";
                    state.PackConfigs ??= new Dictionary<string, string>();
                    state.Files ??= new List<string>();
                    state.CoreFiles ??= new List<PackFileRecord>();
                    foreach (PackFileRecord f in state.CoreFiles)
                    {
                        f.Path ??= "";
                        f.Url ??= "";
                        f.Hashes ??= new Dictionary<string, string>();
                    }
                    return state;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Could not read managed_files.json: " + ex.Message);
        }
        return new ManagedState();
    }

    public static void Save(ManagedState state)
    {
        Directory.CreateDirectory(AppPaths.Root);
        SafeFile.Write(AppPaths.ManagedFilesPath, JsonSerializer.Serialize(state, Options));
    }
}

public sealed class ExtraModRecord
{
    [JsonPropertyName("project_id")]
    public string ProjectId { get; set; } = "";

    [JsonPropertyName("title")]
    public string Title { get; set; } = "";

    [JsonPropertyName("category")]
    public string Category { get; set; } = "mods";

    [JsonPropertyName("path")]
    public string Path { get; set; } = "";

    [JsonPropertyName("url")]
    public string Url { get; set; } = "";

    [JsonPropertyName("hashes")]
    public Dictionary<string, string> Hashes { get; set; } = new();

    [JsonPropertyName("installed_at")]
    public string InstalledAt { get; set; } = "";
}

public static class ExtraModsStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static List<ExtraModRecord> Load()
    {
        try
        {
            if (File.Exists(AppPaths.ExtraModsPath))
                return JsonSerializer.Deserialize<List<ExtraModRecord>>(File.ReadAllText(AppPaths.ExtraModsPath), Options) ?? new();
        }
        catch (Exception ex)
        {
            Log.Warn("Could not read extra_mods.json: " + ex.Message);
        }
        return new List<ExtraModRecord>();
    }

    public static void Save(List<ExtraModRecord> records)
    {
        Directory.CreateDirectory(AppPaths.Root);
        SafeFile.Write(AppPaths.ExtraModsPath, JsonSerializer.Serialize(records, Options));
    }
}
