using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SprintEngine;

/// <summary>Why the game crashed, in one line, and the added mod that did it (if one did).</summary>
public sealed record CrashInfo(string Reason, string Detail, string File, string ModId, string ModName);

/// <summary>Reads what Minecraft, Fabric or Java wrote about a crash.</summary>
public static partial class CrashReader
{
    private const int MaxChars = 600_000;
    private static readonly string[] GraphicsDrivers = { "nvoglv", "atio", "amdxx", "ig9icd", "ig11icd", "ig12icd", "igxelp", "igc64", "opengl32" };
    private static readonly string[] GameCode = { "net.minecraft.", "com.mojang.", "net.fabricmc.", "java.", "javax.", "jdk.", "sun.", "org.lwjgl.", "org.spongepowered.", "it.unimi.", "io.netty.", "com.google." };

    /// <summary>Null when nothing was written about a crash since the game started (for example, when it was closed from outside).</summary>
    public static CrashInfo? Read(string gameDir, DateTime startedUtc, IReadOnlyList<LocalMod> addedMods)
    {
        string? report = Newest(Path.Combine(gameDir, "crash-reports"), "*.txt", startedUtc);
        string? java = Newest(gameDir, "hs_err_pid*.log", startedUtc);
        string? log = Newest(Path.Combine(gameDir, "logs"), "latest.log", startedUtc);

        if (report != null)
        {
            string text = ReadText(report);
            string error = FirstError(text);
            if (OutOfMemory(text))
                return new CrashInfo("Minecraft ran out of memory. Give it more in Settings.", error, report, "", "");
            LocalMod? mod = FindMod(text, addedMods);
            return new CrashInfo(mod != null ? mod.Name + " crashed the game." : "Minecraft crashed.", error, report, mod?.Id ?? "", mod?.Name ?? "");
        }

        if (java != null)
        {
            string text = ReadText(java);
            if (text.Contains("insufficient memory", StringComparison.OrdinalIgnoreCase))
                return new CrashInfo("Your PC had no free memory left. Close other programs.", "", java, "", "");
            string frame = ProblemFrame().Match(text).Groups[1].Value.Trim();
            bool graphics = GraphicsDrivers.Any(d => frame.Contains(d, StringComparison.OrdinalIgnoreCase));
            return new CrashInfo(graphics ? "The graphics driver crashed. Update it." : "Java crashed.", frame, java, "", "");
        }

        if (log == null)
            return null;
        string game = ReadText(log);
        if (game.Contains("Incompatible mods found", StringComparison.OrdinalIgnoreCase))
        {
            var lines = FabricReason().Matches(game).Select(m => m.Groups[1].Value.Trim()).ToList();
            LocalMod? mod = addedMods.FirstOrDefault(m => m.ModId.Length > 0 && lines.Any(l => l.Contains("(" + m.ModId + ")", StringComparison.OrdinalIgnoreCase)));
            string why = lines.FirstOrDefault(l => l.StartsWith("Mod ", StringComparison.Ordinal)) ?? lines.FirstOrDefault() ?? "";
            return new CrashInfo(mod != null ? mod.Name + " does not fit the other mods." : "Some mods do not fit together.", why, log, mod?.Id ?? "", mod?.Name ?? "");
        }
        if (game.Contains("does not appear to support OpenGL", StringComparison.OrdinalIgnoreCase) || game.Contains("GLFW error 65542", StringComparison.Ordinal))
            return new CrashInfo("The graphics driver does not support OpenGL. Update it.", "", log, "", "");
        if (OutOfMemory(game))
            return new CrashInfo("Minecraft ran out of memory. Give it more in Settings.", "", log, "", "");
        // Fabric stops before Minecraft can write a report
        if (game.Contains("Could not execute entrypoint stage", StringComparison.Ordinal) || game.Contains("Mixin apply failed", StringComparison.OrdinalIgnoreCase)
            || game.Contains("Failed to start Minecraft", StringComparison.OrdinalIgnoreCase) || game.Contains("Uncaught exception in thread \"main\"", StringComparison.Ordinal))
        {
            LocalMod? mod = FindMod(game, addedMods);
            return new CrashInfo(mod != null ? mod.Name + " crashed the game." : "Minecraft could not start.", FirstError(game), log, mod?.Id ?? "", mod?.Name ?? "");
        }
        return null;
    }

    private static bool OutOfMemory(string text) => text.Contains("java.lang.OutOfMemoryError", StringComparison.Ordinal);

    /// <summary>The added mod that Fabric names, or whose code is in the crash. Mods of the pack are not blamed.</summary>
    private static LocalMod? FindMod(string text, IReadOnlyList<LocalMod> mods)
    {
        int cut = text.IndexOf("-- System Details --", StringComparison.Ordinal); // the list of all mods comes after it
        if (cut > 0) text = text[..cut];

        foreach (Match m in NamedMod().Matches(text))
        {
            string id = m.Groups.Values.Skip(1).First(g => g.Success).Value;
            LocalMod? named = mods.FirstOrDefault(x => x.ModId.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (named != null) return named;
        }

        var classes = StackLine().Matches(text).Select(m => m.Groups[1].Value)
            .Where(c => !GameCode.Any(g => c.StartsWith(g, StringComparison.Ordinal)))
            .Select(c => c.Split('$')[0].Replace('.', '/') + ".class").Distinct().Take(40).ToList();
        if (classes.Count == 0) return null;
        foreach (LocalMod mod in mods)
        {
            try
            {
                using ZipArchive zip = ZipFile.OpenRead(mod.FullPath);
                if (classes.Any(c => zip.GetEntry(c) != null)) return mod;
            }
            catch (Exception ex)
            {
                Log.Warn("Could not look into " + mod.FileName + ": " + ex.Message);
            }
        }
        return null;
    }

    private static string FirstError(string text)
    {
        Match m = ErrorLine().Match(text);
        string line = m.Success ? m.Value.Trim() : "";
        return line.Length > 260 ? line[..260] + "..." : line;
    }

    private static string? Newest(string dir, string pattern, DateTime startedUtc)
    {
        try
        {
            return new DirectoryInfo(dir).EnumerateFiles(pattern)
                .Where(f => f.LastWriteTimeUtc >= startedUtc)
                .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()?.FullName;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }

    private static string ReadText(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        var buffer = new char[MaxChars];
        return new string(buffer, 0, reader.ReadBlock(buffer, 0, MaxChars));
    }

    [GeneratedRegex(@"provided by '([a-z][a-z0-9_-]+)'|from mod ([a-z][a-z0-9_-]+)|\bat .*\$([a-z][a-z0-9_-]+)\$\w+\(")]
    private static partial Regex NamedMod();

    [GeneratedRegex(@"^\s*at (?:[\w.-]+/+)?([\w.$]+)\.[\w$<>]+\(", RegexOptions.Multiline)]
    private static partial Regex StackLine();

    [GeneratedRegex(@"^(?:Caused by: )?(?:[\w$]+\.)+[\w$]*(?:Error|Exception)\b.*$", RegexOptions.Multiline)]
    private static partial Regex ErrorLine();

    [GeneratedRegex(@"# Problematic frame:\s*\n#\s*(.+)")]
    private static partial Regex ProblemFrame();

    [GeneratedRegex(@"^\s*- ((?:Mod|Replace|Remove|Install) .+)$", RegexOptions.Multiline)]
    private static partial Regex FabricReason();
}
