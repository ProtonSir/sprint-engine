using System.Text.Json.Serialization;

namespace SprintEngine;

/// <summary>Contents of launcher-manifest.json, a file of the GitHub release "launcher-pack".</summary>
public sealed class PackManifest
{
    [JsonPropertyName("pack_version")]
    public string PackVersion { get; set; } = "";

    [JsonPropertyName("minecraft_version")]
    public string MinecraftVersion { get; set; } = "";

    [JsonPropertyName("fabric_loader_version")]
    public string FabricLoaderVersion { get; set; } = "";

    [JsonPropertyName("mrpack_url")]
    public string MrpackUrl { get; set; } = "";

    [JsonPropertyName("mrpack_sha256")]
    public string MrpackSha256 { get; set; } = "";

    /// <summary>Optional: Google OAuth client for "Link with Google". Defaults to the website client.</summary>
    [JsonPropertyName("google_client_id")]
    public string GoogleClientId { get; set; } = "";

    [JsonPropertyName("google_client_secret")]
    public string GoogleClientSecret { get; set; } = "";
}

/// <summary>Progress for the game (Minecraft/Fabric/Java) install step.</summary>
public readonly record struct ProgressUpdate(string Status, double? Fraction);

/// <summary>Progress for the modpack step. Shown live in the install modal.</summary>
public readonly record struct PackProgress(string StepLabel, double Pct, int FileCount, int TotalFiles);

public sealed class SyncResult
{
    public string PackVersion { get; init; } = "";
    public string MinecraftVersion { get; init; } = "";
    public string FabricLoaderVersion { get; init; } = "";
    public bool OfflineFallback { get; init; }
    public bool Skipped { get; init; }
    public int CoreFileCount { get; init; }
}

public sealed class RepairReport
{
    public int Checked { get; set; }
    public int Repaired { get; set; }
    public int Failed { get; set; }
    public string Message { get; set; } = "";
}
