namespace SprintEngine;

/// <summary>
/// Launcher state lives under %AppData%\PvPPractice. Minecraft game data lives in
/// "&lt;drive&gt;:\PvPPracticeData" on the fixed drive with the most free space.
/// The selected game folder is saved in config.json ("game_dir").
/// </summary>
public static class AppPaths
{
    public const string GameFolderName = "PvPPracticeData";

    /// <summary>For tests: a folder that holds everything (launcher state and game), so the real ones stay untouched.</summary>
    private static readonly string? TestHome = Environment.GetEnvironmentVariable("SPRINTENGINE_TEST_HOME");

    public static string Root { get; } = string.IsNullOrWhiteSpace(TestHome)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PvPPractice")
        : Path.Combine(Path.GetFullPath(TestHome), "launcher");

    public static string ConfigPath => Path.Combine(Root, "config.json");
    public static string AccountsPath => Path.Combine(Root, "accounts.json");
    public static string ManagedFilesPath => Path.Combine(Root, "managed_files.json");
    public static string ExtraModsPath => Path.Combine(Root, "extra_mods.json");
    public static string LastRepairPath => Path.Combine(Root, "last_repair.json");
    public static string LogsDir => Path.Combine(Root, "logs");
    public static string LogPath => Path.Combine(LogsDir, "bootstrapper.log");
    public static string TmpDir => Path.Combine(Root, "tmp");
    public static string WebDir => Path.Combine(Root, "web");
    public static string WebViewDataDir => Path.Combine(Root, "webview");
    public static string UserFilesDir => Path.Combine(Root, "userfiles");
    public static string SkinsDir => Path.Combine(UserFilesDir, "skins");
    public static string CapesDir => Path.Combine(UserFilesDir, "capes");
    public static string BackgroundsDir => Path.Combine(UserFilesDir, "backgrounds");
    public static string RepairBackupDir => Path.Combine(Root, "repair-backup");
    public static string DiagnosticsDir => Path.Combine(Root, "diagnostics");

    /// <summary>Folder where the launcher exe lives (chosen by the installer).</summary>
    public static string InstallDir => AppContext.BaseDirectory;

    /// <summary>Selected Minecraft game folder. Set by <see cref="ConfigureGameDir"/> at startup.</summary>
    public static string GameDir { get; private set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), GameFolderName);

    /// <summary>
    /// Picks the fixed local drive with the most free disk space and uses
    /// "&lt;drive&gt;:\PvPPracticeData". Falls back to LocalAppData when the drive root is not writable.
    /// </summary>
    public static string PickDefaultGameDir()
    {
        try
        {
            foreach (DriveInfo drive in DriveInfo.GetDrives()
                         .Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
                         .OrderByDescending(d => d.AvailableFreeSpace))
            {
                string candidate = Path.Combine(drive.RootDirectory.FullName, GameFolderName);
                if (IsWritableDirectory(candidate))
                {
                    Log.Info($"Game data folder picked: {candidate} ({drive.AvailableFreeSpace / (1024L * 1024 * 1024)} GB free on {drive.Name.TrimEnd('\\')})");
                    return candidate;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Could not scan drives for game data: " + ex.Message);
        }

        string fallback = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), GameFolderName);
        Log.Warn("Using fallback game data folder: " + fallback);
        Directory.CreateDirectory(fallback);
        return fallback;
    }

    private static bool IsWritableDirectory(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            string probe = Path.Combine(path, ".write-test-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn($"Game data folder not writable ({path}): {ex.Message}");
            return false;
        }
    }

    public static void ConfigureGameDir(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(TestHome))
            configured = Path.Combine(Path.GetFullPath(TestHome), "game");
        if (!string.IsNullOrWhiteSpace(configured) && Path.IsPathFullyQualified(configured))
        {
            if (IsWritableDirectory(configured))
            {
                GameDir = configured;
                return;
            }
            Log.Warn("Configured game_dir is not usable. Picking a new one: " + configured);
        }
        GameDir = PickDefaultGameDir();
    }

    public static void EnsureGameFolders()
    {
        foreach (string sub in new[] { "mods", "resourcepacks", "shaderpacks", "config", "saves", "screenshots", "versions", "logs" })
            Directory.CreateDirectory(Path.Combine(GameDir, sub));
    }
}
