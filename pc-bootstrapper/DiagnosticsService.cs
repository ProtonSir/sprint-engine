using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SprintEngine;

/// <summary>Builds a redacted diagnostic zip (logs, Java info, network info, system info).</summary>
public static class DiagnosticsService
{
    public static string CreateReport(LauncherConfig config, AccountManager accounts)
    {
        Directory.CreateDirectory(AppPaths.DiagnosticsDir);
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        string zipPath = Path.Combine(AppPaths.DiagnosticsDir, "sprintengine-diagnostics-" + stamp + ".zip");
        using ZipArchive zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);

        if (File.Exists(AppPaths.LogPath))
            AddText(zip, "logs/bootstrapper.log", Redact(File.ReadAllText(AppPaths.LogPath), config, accounts));

        string gameLog = Path.Combine(AppPaths.GameDir, "logs", "latest.log");
        if (File.Exists(gameLog))
            AddText(zip, "logs/minecraft.log", Redact(NoChat(ReadShared(gameLog)), config, accounts));
        var crashDir = new DirectoryInfo(Path.Combine(AppPaths.GameDir, "crash-reports"));
        if (crashDir.Exists && crashDir.EnumerateFiles("*.txt").MaxBy(f => f.LastWriteTimeUtc) is { } crash)
            AddText(zip, "logs/last-crash.txt", Redact(ReadShared(crash.FullName), config, accounts));

        // Redacted config: drop user names, e-mails and tokens.
        var redactedConfig = new Dictionary<string, object?>
        {
            ["installed_pack_version"] = config.InstalledPackVersion,
            ["installed_mc_version"] = config.InstalledMcVersion,
            ["installed_fabric_version"] = config.InstalledFabricVersion,
            ["ram_mb"] = config.RamMb,
            ["fullscreen"] = config.Fullscreen,
            ["res_width"] = config.ResWidth,
            ["res_height"] = config.ResHeight,
            ["launch_behavior"] = config.LaunchBehavior,
            ["sim_downloads"] = config.SimDownloads,
            ["preferred_browser"] = config.PreferredBrowser,
            ["game_dir"] = config.GameDir,
            ["username"] = "REDACTED",
        };
        AddText(zip, "config.redacted.json", JsonSerializer.Serialize(redactedConfig, new JsonSerializerOptions { WriteIndented = true }));

        var accountInfo = accounts.List().Select(a => new
        {
            type = a.Type,
            name = "REDACTED",
            uuid = "REDACTED",
            google_linked = a.GoogleLinked,
            skin = a.Skin,
            cape = a.Cape,
            has_custom_bg = !string.IsNullOrEmpty(a.CustomBg),
        });
        AddText(zip, "accounts.redacted.json", JsonSerializer.Serialize(accountInfo, new JsonSerializerOptions { WriteIndented = true }));

        var system = new StringBuilder();
        system.AppendLine("OS: " + Environment.OSVersion);
        system.AppendLine("64-bit: " + Environment.Is64BitOperatingSystem);
        system.AppendLine("CPU cores: " + Environment.ProcessorCount);
        system.AppendLine("Date (UTC): " + DateTime.UtcNow.ToString("o"));
        system.AppendLine("Launcher version: " + AppInfo.Version);
        system.AppendLine("Install dir: " + AppPaths.InstallDir);
        system.AppendLine("Game dir: " + AppPaths.GameDir);
        system.AppendLine();
        system.AppendLine("Drives:");
        try
        {
            foreach (DriveInfo d in DriveInfo.GetDrives().Where(d => d.IsReady))
                system.AppendLine($"  {d.Name} {d.DriveType} free={d.AvailableFreeSpace / (1024L * 1024 * 1024)} GB total={d.TotalSize / (1024L * 1024 * 1024)} GB");
        }
        catch (Exception ex)
        {
            system.AppendLine("  could not read drives: " + ex.Message);
        }
        system.AppendLine();
        system.AppendLine("Java 21 test:");
        try
        {
            var (code, output) = GameRunner.TestJava();
            system.AppendLine("  exit code: " + code);
            system.AppendLine("  " + output.Replace("\n", "\n  "));
        }
        catch (Exception ex)
        {
            system.AppendLine("  failed: " + ex.Message);
        }
        system.AppendLine();
        system.AppendLine("Pack files:");
        ManagedState state = ManagedFilesStore.Load();
        system.AppendLine($"  pack={state.PackVersion} mc={state.MinecraftVersion} fabric={state.FabricLoaderVersion} files={state.Files.Count} core={state.CoreFiles.Count}");
        AddText(zip, "system.txt", Redact(system.ToString(), config, accounts));

        Log.Info("Diagnostic report saved: " + zipPath);
        return zipPath;
    }

    private static string NoChat(string log) => string.Join('\n', log.Split('\n').Where(l => !l.Contains("[CHAT]", StringComparison.Ordinal)));

    /// <summary>The game can still be writing to its log.</summary>
    private static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static string Redact(string text, LauncherConfig config, AccountManager accounts)
    {
        foreach (Account a in accounts.List())
        {
            if (!string.IsNullOrWhiteSpace(a.Name) && a.Name.Length >= 3)
                text = text.Replace(a.Name, "REDACTED", StringComparison.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(a.Uuid))
                text = text.Replace(a.Uuid, "REDACTED", StringComparison.OrdinalIgnoreCase);
        }
        text = Regex.Replace(text, @"(?i)([\\/]Users[\\/]+)[^\\/\s""]+", "$1REDACTED");
        text = Regex.Replace(text, @"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}", "REDACTED");
        text = Regex.Replace(text, @"(?i)(authorization|token|password|secret)\s*[:=]\s*\S+", "$1=REDACTED");
        return text;
    }

    private static void AddText(ZipArchive zip, string name, string content)
    {
        ZipArchiveEntry entry = zip.CreateEntry(name);
        using Stream stream = entry.Open();
        byte[] bytes = Encoding.UTF8.GetBytes(content);
        stream.Write(bytes, 0, bytes.Length);
    }
}
