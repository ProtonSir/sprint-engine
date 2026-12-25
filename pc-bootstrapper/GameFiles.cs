using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.VisualBasic.FileIO;

namespace SprintEngine;

/// <summary>A mod in the mods folder that is not part of the pack.</summary>
public sealed record LocalMod(string Id, string FileName, string FullPath, bool Enabled, string ModId, string Name, string Description, string Icon, bool FromModrinth);

/// <summary>Added mods, screenshots and folders of the game.</summary>
public static class GameFiles
{
    private const string Off = ".disabled";
    private static readonly ConcurrentDictionary<string, (long Ticks, string ModId, string Name, string Description, string Icon)> JarInfo = new(StringComparer.OrdinalIgnoreCase);

    private static string ModsDir => Path.Combine(AppPaths.GameDir, "mods");
    public static string ScreenshotsDir => Path.Combine(AppPaths.GameDir, "screenshots");

    // ------------------------------------------------------------------ mods

    /// <summary>Added mods, on or off. The id is the Modrinth project, or "file:name.jar" for a file the player put there.</summary>
    public static List<LocalMod> AddedMods(ManagedState managed, List<ExtraModRecord> extras)
    {
        var mods = new List<LocalMod>();
        if (!Directory.Exists(ModsDir))
            return mods;
        var pack = new HashSet<string>(managed.Files.Concat(managed.CoreFiles.Select(f => f.Path)).Select(p => Path.GetFileName(p)), StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in Directory.EnumerateFiles(ModsDir).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            string file = Path.GetFileName(path);
            bool enabled = file.EndsWith(".jar", StringComparison.OrdinalIgnoreCase);
            if (!enabled && !file.EndsWith(".jar" + Off, StringComparison.OrdinalIgnoreCase))
                continue;
            string jar = enabled ? file : file[..^Off.Length];
            if (pack.Contains(jar) || !names.Add(jar))
                continue;
            ExtraModRecord? extra = extras.FirstOrDefault(e => JarName(e.Path).Equals(jar, StringComparison.OrdinalIgnoreCase));
            var info = ReadJar(path);
            mods.Add(new LocalMod(extra?.ProjectId ?? "file:" + jar, jar, path, enabled, info.ModId,
                extra?.Title ?? (info.Name.Length > 0 ? info.Name : Path.GetFileNameWithoutExtension(jar)), info.Description, info.Icon, extra != null));
        }
        return mods;
    }

    private static string JarName(string path)
    {
        string file = Path.GetFileName(path);
        return file.EndsWith(Off, StringComparison.OrdinalIgnoreCase) ? file[..^Off.Length] : file;
    }

    private static LocalMod Find(string id) =>
        AddedMods(ManagedFilesStore.Load(), ExtraModsStore.Load()).FirstOrDefault(m => m.Id == id)
        ?? throw new InvalidOperationException("This mod is not in the mods folder anymore.");

    /// <summary>Fabric only loads files that end with .jar, so a mod is switched off by its name.</summary>
    public static LocalMod SetEnabled(string id, bool on)
    {
        LocalMod mod = Find(id);
        if (mod.Enabled == on)
            return mod;
        string target = Path.Combine(ModsDir, mod.FileName + (on ? "" : Off));
        File.Move(mod.FullPath, target, overwrite: true);
        List<ExtraModRecord> extras = ExtraModsStore.Load();
        ExtraModRecord? extra = extras.FirstOrDefault(e => e.ProjectId == id);
        if (extra != null)
        {
            extra.Path = "mods/" + Path.GetFileName(target);
            ExtraModsStore.Save(extras);
        }
        Log.Info($"Mod switched {(on ? "on" : "off")}: {mod.FileName}");
        return mod with { Enabled = on, FullPath = target };
    }

    /// <summary>A file the player put there goes to the Recycle Bin.</summary>
    public static void RemoveOwnFile(string id)
    {
        LocalMod mod = Find(id);
        Recycle(mod.FullPath);
        Log.Info("Own mod file moved to the Recycle Bin: " + mod.FileName);
    }

    private static (long Ticks, string ModId, string Name, string Description, string Icon) ReadJar(string path)
    {
        long ticks = File.GetLastWriteTimeUtc(path).Ticks;
        string key = JarName(path);
        if (JarInfo.TryGetValue(key, out var known) && known.Ticks == ticks)
            return known;
        var info = (Ticks: ticks, ModId: "", Name: "", Description: "", Icon: "");
        try
        {
            using ZipArchive zip = ZipFile.OpenRead(path);
            if (zip.GetEntry("fabric.mod.json") is { } entry)
            {
                using Stream s = entry.Open();
                using JsonDocument doc = JsonDocument.Parse(s, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                string Text(string name) => doc.RootElement.TryGetProperty(name, out JsonElement e) && e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : "";
                info.ModId = Text("id");
                info.Name = Text("name");
                info.Description = Text("description");
                if (Text("icon") is { Length: > 0 } icon && zip.GetEntry(icon.TrimStart('/')) is { Length: > 0 and < 200_000 } image && icon.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                {
                    using Stream i = image.Open();
                    using var copy = new MemoryStream();
                    i.CopyTo(copy);
                    info.Icon = "data:image/png;base64," + Convert.ToBase64String(copy.ToArray());
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Could not read " + key + ": " + ex.Message);
        }
        JarInfo[key] = info;
        return info;
    }

    // ------------------------------------------------------------------ screenshots

    public static object Screenshots() => new
    {
        items = !Directory.Exists(ScreenshotsDir) ? new List<object>() : new DirectoryInfo(ScreenshotsDir).EnumerateFiles("*.png")
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .Select(f => (object)new { name = f.Name, time = new DateTimeOffset(f.LastWriteTimeUtc).ToUnixTimeMilliseconds() }).ToList(),
    };

    private static string Screenshot(string name)
    {
        string path = Path.Combine(ScreenshotsDir, Path.GetFileName(name));
        if (!path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            throw new InvalidOperationException("This screenshot is not there anymore.");
        return path;
    }

    public static string Thumbnail(string name)
    {
        using var stream = new FileStream(Screenshot(name), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using Image image = Image.FromStream(stream, false, false);
        int width = Math.Min(480, image.Width), height = Math.Max(1, image.Height * width / image.Width);
        using var small = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using (Graphics g = Graphics.FromImage(small))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBilinear;
            g.DrawImage(image, 0, 0, width, height);
        }
        using var jpeg = new MemoryStream();
        small.Save(jpeg, ImageFormat.Jpeg);
        return "data:image/jpeg;base64," + Convert.ToBase64String(jpeg.ToArray());
    }

    /// <summary>Must run on the window's thread, as the clipboard needs it.</summary>
    public static void CopyScreenshot(string name)
    {
        using var image = new Bitmap(Screenshot(name));
        Clipboard.SetImage(image);
    }

    public static void ShowScreenshot(string name) => Process.Start("explorer.exe", "/select,\"" + Screenshot(name) + "\"").Dispose();

    public static void DeleteScreenshot(string name) => Recycle(Screenshot(name));

    private static void Recycle(string path) =>
        FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.DoNothing);

    // ------------------------------------------------------------------ folders

    public static void OpenFolder(string which)
    {
        string dir = which switch
        {
            "game" => AppPaths.GameDir,
            "mods" or "resourcepacks" or "shaderpacks" or "screenshots" or "logs" => Path.Combine(AppPaths.GameDir, which),
            _ => throw new InvalidOperationException("Unknown folder: " + which),
        };
        Directory.CreateDirectory(dir);
        Process.Start("explorer.exe", "\"" + dir + "\"").Dispose();
    }
}
