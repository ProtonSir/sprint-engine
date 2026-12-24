using System.Text.Json.Serialization;

namespace SprintEngine;

public sealed class MrpackIndex
{
    [JsonPropertyName("formatVersion")]
    public int FormatVersion { get; set; }

    [JsonPropertyName("game")]
    public string Game { get; set; } = "";

    [JsonPropertyName("versionId")]
    public string VersionId { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("files")]
    public List<MrpackFile> Files { get; set; } = new();

    [JsonPropertyName("dependencies")]
    public Dictionary<string, string> Dependencies { get; set; } = new();
}

public sealed class MrpackFile
{
    [JsonPropertyName("path")]
    public string Path { get; set; } = "";

    [JsonPropertyName("hashes")]
    public Dictionary<string, string> Hashes { get; set; } = new();

    [JsonPropertyName("env")]
    public MrpackEnv? Env { get; set; }

    [JsonPropertyName("downloads")]
    public List<string> Downloads { get; set; } = new();

    [JsonPropertyName("fileSize")]
    public long FileSize { get; set; }
}

public sealed class MrpackEnv
{
    [JsonPropertyName("client")]
    public string? Client { get; set; }

    [JsonPropertyName("server")]
    public string? Server { get; set; }
}

public static class GamePaths
{
    /// <summary>Files the launcher must never write, overwrite or delete.</summary>
    public static bool IsProtected(string relativePath)
    {
        string p = relativePath.Replace('\\', '/').TrimStart('/').ToLowerInvariant();
        if (p is "options.txt" or "tiers.txt" or "saves" or "screenshots")
            return true;
        return p.StartsWith("saves/", StringComparison.Ordinal)
            || p.StartsWith("screenshots/", StringComparison.Ordinal);
    }

    /// <summary>
    /// Returns a safe relative path with forward slashes, or null when the path
    /// is rooted, escapes the game folder, or contains invalid characters.
    /// </summary>
    public static string? NormalizeRelative(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        string p = raw.Replace('\\', '/').Trim();
        if (p.StartsWith('/') || p.Contains(':'))
            return null;
        if (p.Any(c => c < 32))
            return null;

        string[] parts = p.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return null;

        var invalid = Path.GetInvalidFileNameChars();
        foreach (string part in parts)
        {
            if (part is "." or "..")
                return null;
            if (part.EndsWith(' ') || part.EndsWith('.'))
                return null;
            if (part.IndexOfAny(invalid) >= 0)
                return null;
        }
        return string.Join('/', parts);
    }

    public static string ToFullPath(string relativePath) =>
        Path.Combine(AppPaths.GameDir, relativePath.Replace('/', Path.DirectorySeparatorChar));
}
