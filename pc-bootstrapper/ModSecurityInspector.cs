using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SprintEngine;

public sealed class ModInspectionEntry
{
    public string FileName { get; set; } = "";
    public string ModId { get; set; } = "";
    public string ModName { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public string Bucket { get; set; } = "yellow"; // "green", "yellow", "red"
    public string Reason { get; set; } = "";
}

public sealed class ModSecurityReport
{
    public string OverallBucket { get; set; } = "green"; // "green", "yellow", "red"
    public bool RankedEligible { get; set; } = true;
    public bool LaunchBlocked { get; set; }
    public string Summary { get; set; } = "";
    public List<ModInspectionEntry> Entries { get; set; } = new();
    public List<ModInspectionEntry> RedMods { get; set; } = new();
    public List<ModInspectionEntry> YellowMods { get; set; } = new();
}

public sealed class SecurityModListFile
{
    [JsonPropertyName("version")]
    public int Version { get; set; } = 1;

    [JsonPropertyName("mod_ids")]
    public List<string> ModIds { get; set; } = new();

    [JsonPropertyName("sha256")]
    public List<string> Sha256 { get; set; } = new();
}

/// <summary>
/// Phase A Launcher .jar Bytecode Inspector:
/// Fast pre-launch scan (~150-250ms) classifying every jar in mods/ into:
///   GREEN  = Core pack or verified-mods.json -> Ranked ON
///   YELLOW = Unknown/unverified mod (no cheat signatures) -> Practice Only (Ranked OFF, zero false bans)
///   RED    = Confirmed cheat mod/bytecode or blocked-mods.json -> Launch Blocked
/// Uses local staging JSONs or cached JSONs (0 DB reads).
/// </summary>
public static class ModSecurityInspector
{
    private static readonly string[] CheatPackageTokens =
    {
        "meteordevelopment/meteorclient",
        "net/wurstclient",
        "net/ccbluex/liquidbounce",
        "baritone/api",
        "cabaletta/baritone",
        "me/deftware/aristois",
        "clientapi/impact",
        "org/rusherhack",
        "net/futureclient",
        "thunder/hack",
        "dev/boze",
        "me/earth/phobos",
        "com/lambda/client",
        "me/zeroeightsix/kami",
    };

    private static readonly string[] CheatClassTokens =
    {
        "killaura",
        "autototem",
        "triggerbot",
        "autoclicker",
        "crystal_aura",
        "crystalaura",
        "anchor_aura",
        "anchoraura",
        "reachhack",
        "velocityhack",
        "antiknockback",
        "hitboxexpand",
        "aimassist",
        "freecamhack",
        "xrayhack",
    };

    private static readonly HashSet<string> BuiltinVerifiedModIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "practicebots", "pvp-practice", "pvp-ghost", "fabric-api",
        "sodium", "sodium-extra", "reeses-sodium-options", "lithium",
        "ferritecore", "immediatelyfast", "entityculling", "iris",
        "modmenu", "cloth-config", "yet_another_config_lib_v3", "appleskin",
        "skinlayers3d", "entity_texture_features", "entity_model_features",
        "notenoughanimations", "zoomify", "wi_zoom", "ok_zoomer",
        "flashback", "shieldstatus", "tostraights-shield-status",
        "chat_heads", "fullbright", "gammautils", "betterf3",
        "fpsdisplay", "dynamic-fps", "krypton", "moreculling", "modernfix",
    };

    private static readonly HashSet<string> BuiltinBlockedModIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "meteor-client", "wurst", "liquidbounce", "baritone", "baritone-meteor",
        "aristois", "impact", "rusherhack", "future", "thunderhack", "boze",
        "freecam", "xray", "advanced-xray", "autototem", "killaura", "triggerbot",
        "veinminer", "create", "worldedit", "litematica-printer", "easyplace",
    };

    private static readonly string StagingDir = @"D:\Modpack Wala Launcher\staging-site";
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long Length, long LastWriteTicks, ModInspectionEntry Entry)> JarCache = new(StringComparer.OrdinalIgnoreCase);

    public static ModSecurityReport InspectMods(string gameDir, ManagedState managed)
    {
        var report = new ModSecurityReport();
        string modsDir = Path.Combine(gameDir, "mods");
        if (!Directory.Exists(modsDir))
        {
            report.Summary = "No mods folder yet.";
            return report;
        }

        // Core pack files are always Green by SHA-256 or filename match.
        var coreFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var coreSha256 = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (PackFileRecord rec in managed.CoreFiles)
        {
            string? fn = Path.GetFileName(rec.Path);
            if (!string.IsNullOrWhiteSpace(fn)) coreFileNames.Add(fn);
            if (rec.Hashes.TryGetValue("sha256", out string? h) && !string.IsNullOrWhiteSpace(h))
                coreSha256.Add(h.Trim());
        }

        SecurityModListFile verifiedList = LoadList("verified-mods.json");
        SecurityModListFile blockedList = LoadList("blocked-mods.json");

        var verifiedIds = new HashSet<string>(BuiltinVerifiedModIds, StringComparer.OrdinalIgnoreCase);
        foreach (string id in verifiedList.ModIds) verifiedIds.Add(id);
        var verifiedHashes = new HashSet<string>(verifiedList.Sha256, StringComparer.OrdinalIgnoreCase);
        var blockedIds = new HashSet<string>(BuiltinBlockedModIds, StringComparer.OrdinalIgnoreCase);
        foreach (string id in blockedList.ModIds) blockedIds.Add(id);
        var blockedHashes = new HashSet<string>(blockedList.Sha256, StringComparer.OrdinalIgnoreCase);

        string[] jars = Directory.EnumerateFiles(modsDir, "*.jar", SearchOption.TopDirectoryOnly).ToArray();
        var results = new ModInspectionEntry[jars.Length];
        Parallel.For(0, jars.Length, i =>
        {
            string jarPath = jars[i];
            try
            {
                var fi = new FileInfo(jarPath);
                if (JarCache.TryGetValue(jarPath, out var cached)
                    && cached.Length == fi.Length
                    && cached.LastWriteTicks == fi.LastWriteTimeUtc.Ticks)
                {
                    results[i] = cached.Entry;
                    return;
                }
                ModInspectionEntry scanned = InspectSingleJar(jarPath, coreFileNames, coreSha256, verifiedIds, verifiedHashes, blockedIds, blockedHashes);
                JarCache[jarPath] = (fi.Length, fi.LastWriteTimeUtc.Ticks, scanned);
                results[i] = scanned;
            }
            catch
            {
                results[i] = InspectSingleJar(jarPath, coreFileNames, coreSha256, verifiedIds, verifiedHashes, blockedIds, blockedHashes);
            }
        });

        foreach (ModInspectionEntry entry in results)
        {
            report.Entries.Add(entry);
            if (entry.Bucket == "red") report.RedMods.Add(entry);
            else if (entry.Bucket == "yellow") report.YellowMods.Add(entry);
        }

        if (report.RedMods.Count > 0)
        {
            report.OverallBucket = "red";
            report.RankedEligible = false;
            report.LaunchBlocked = true;
            report.Summary = $"Blocked {report.RedMods.Count} unauthorized/cheat mod(s): " + string.Join(", ", report.RedMods.Select(m => m.FileName));
        }
        else if (report.YellowMods.Count > 0)
        {
            report.OverallBucket = "yellow";
            report.RankedEligible = false;
            report.LaunchBlocked = false;
            report.Summary = $"{report.YellowMods.Count} unverified mod(s) detected — Practice Only (Ranked OFF).";
        }
        else
        {
            report.OverallBucket = "green";
            report.RankedEligible = true;
            report.LaunchBlocked = false;
            report.Summary = $"All {report.Entries.Count} mods verified — Ranked Enabled.";
        }

        Log.Info($"ModSecurityInspector: bucket={report.OverallBucket}, ranked={report.RankedEligible}, blocked={report.LaunchBlocked}, total={report.Entries.Count}, yellow={report.YellowMods.Count}, red={report.RedMods.Count}");
        return report;
    }

    private static ModInspectionEntry InspectSingleJar(
        string jarPath,
        HashSet<string> coreFileNames,
        HashSet<string> coreSha256,
        HashSet<string> verifiedIds,
        HashSet<string> verifiedHashes,
        HashSet<string> blockedIds,
        HashSet<string> blockedHashes)
    {
        string fileName = Path.GetFileName(jarPath);
        string sha = ComputeSha256(jarPath);
        var entry = new ModInspectionEntry { FileName = fileName, Sha256 = sha };

        if (blockedHashes.Contains(sha))
        {
            entry.Bucket = "red";
            entry.Reason = "Matched blocked-mods.json hash.";
            return entry;
        }

        // Fast-path: Core pack mod whose hash matches managed_files.json (or our own mod's jar)
        if (coreSha256.Contains(sha) || (coreFileNames.Contains(fileName)
                && (fileName.StartsWith("PVP-Practice", StringComparison.OrdinalIgnoreCase) || fileName.StartsWith("Sprint-Engine", StringComparison.OrdinalIgnoreCase))))
        {
            entry.Bucket = "green";
            entry.Reason = "Core modpack file.";
            return entry;
        }

        try
        {
            using ZipArchive zip = ZipFile.OpenRead(jarPath);
            ZipArchiveEntry? fmj = zip.GetEntry("fabric.mod.json");
            string env = "";
            if (fmj != null)
            {
                using Stream s = fmj.Open();
                using var doc = JsonDocument.Parse(s);
                JsonElement root = doc.RootElement;
                if (root.TryGetProperty("id", out JsonElement idEl) && idEl.ValueKind == JsonValueKind.String)
                    entry.ModId = idEl.GetString() ?? "";
                if (root.TryGetProperty("name", out JsonElement nameEl) && nameEl.ValueKind == JsonValueKind.String)
                    entry.ModName = nameEl.GetString() ?? "";
                if (root.TryGetProperty("environment", out JsonElement envEl) && envEl.ValueKind == JsonValueKind.String)
                    env = envEl.GetString() ?? "";
            }

            // 1. Blocked Mod ID check
            if (!string.IsNullOrWhiteSpace(entry.ModId) && blockedIds.Contains(entry.ModId))
            {
                entry.Bucket = "red";
                entry.Reason = $"Blocked mod ID '{entry.ModId}'.";
                return entry;
            }

            // 2. Bytecode / ZIP entry class signature scan (fast, zero false positives on normal visual mods)
            foreach (ZipArchiveEntry ze in zip.Entries)
            {
                string norm = ze.FullName.Replace('\\', '/').ToLowerInvariant();
                if (!norm.EndsWith(".class", StringComparison.Ordinal)) continue;

                foreach (string pkg in CheatPackageTokens)
                {
                    if (norm.Contains(pkg, StringComparison.Ordinal))
                    {
                        entry.Bucket = "red";
                        entry.Reason = $"Detected cheat client package ({pkg}).";
                        return entry;
                    }
                }
                string simpleClass = Path.GetFileNameWithoutExtension(norm);
                foreach (string tok in CheatClassTokens)
                {
                    if (simpleClass.Contains(tok, StringComparison.Ordinal))
                    {
                        entry.Bucket = "red";
                        entry.Reason = $"Detected suspicious cheat class ({simpleClass}).";
                        return entry;
                    }
                }
            }

            // 3. Verified allowlist or core pack filename
            if (verifiedHashes.Contains(sha)
                || (!string.IsNullOrWhiteSpace(entry.ModId) && verifiedIds.Contains(entry.ModId))
                || coreFileNames.Contains(fileName))
            {
                entry.Bucket = "green";
                entry.Reason = "Verified safe client mod.";
                return entry;
            }

            // 4. Server-only mod dropped manually into client mods/
            if (env.Equals("server", StringComparison.OrdinalIgnoreCase))
            {
                entry.Bucket = "yellow";
                entry.Reason = "Server/singleplayer-only mod — Ranked disabled.";
                return entry;
            }

            // 5. Unknown mod -> Yellow (Practice Only, never falsely called a cheater!)
            entry.Bucket = "yellow";
            entry.Reason = "Unverified third-party mod — Practice Only (Ranked OFF).";
            return entry;
        }
        catch (Exception ex)
        {
            entry.Bucket = "yellow";
            entry.Reason = "Could not inspect jar cleanly (" + ex.Message + ") — Practice Only.";
            return entry;
        }
    }

    private static SecurityModListFile LoadList(string fileName)
    {
        string[] candidates =
        {
            Path.Combine(StagingDir, fileName),
            Path.Combine(AppPaths.Root, "security-cache", fileName),
        };
        foreach (string p in candidates)
        {
            try
            {
                if (File.Exists(p))
                {
                    var parsed = JsonSerializer.Deserialize<SecurityModListFile>(File.ReadAllText(p));
                    if (parsed != null) return parsed;
                }
            }
            catch { }
        }
        return new SecurityModListFile();
    }

    private static string ComputeSha256(string path)
    {
        try
        {
            using FileStream fs = File.OpenRead(path);
            byte[] hash = SHA256.HashData(fs);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }
        catch
        {
            return "";
        }
    }
}
