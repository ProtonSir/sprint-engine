using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SprintEngine;

/// <summary>
/// Downloads the .mrpack (or uses a local test file), installs the mods from the
/// Modrinth CDN, extracts overrides, removes stale managed files, patches options.txt
/// (narrator:0, onboardAccessibility:false) and updates managed_files.json.
/// Skips all downloads when the installed pack version and core mod hashes match.
/// </summary>
public sealed class PackSyncer
{
    private const string IndexEntryName = "modrinth.index.json";
    private static readonly string[] OverridePrefixes = { "overrides/", "client-overrides/" };

    private readonly HttpClient _http;
    private readonly int _parallelDownloads;

    public PackSyncer(HttpClient http, int parallelDownloads)
    {
        _http = http;
        _parallelDownloads = Math.Clamp(parallelDownloads, 1, 16);
    }

    public async Task<SyncResult> SyncAsync(
        string? localMrpack,
        PackManifest? manifest,
        LauncherConfig config,
        ManagedState previous,
        bool forceSync,
        IProgress<PackProgress> progress,
        CancellationToken ct)
    {
        CleanTempDir();

        if (!string.IsNullOrWhiteSpace(localMrpack))
        {
            string full = Path.GetFullPath(localMrpack);
            if (!File.Exists(full))
                throw new FileNotFoundException("The local .mrpack file was not found: " + full, full);
            Log.Info("Using local mrpack: " + full);
            return await ApplyPackAsync(full, manifest, config, previous, forceSync, progress, ct);
        }

        manifest ??= await FetchManifestAsync(ct);
        if (manifest == null)
        {
            if (CanUseOfflineFallback(config, previous))
            {
                Log.Warn("Update server is unreachable or returned an error. Using installed pack " + config.InstalledPackVersion + ".");
                progress.Report(new PackProgress("Update server unreachable. Using installed pack...", 100, previous.CoreFiles.Count, previous.CoreFiles.Count));
                return OfflineResult(config, previous);
            }
            throw new InvalidOperationException("Could not reach the update server. Check your internet connection and try again.");
        }

        Log.Info($"Manifest: pack={manifest.PackVersion} mc={manifest.MinecraftVersion} fabric={manifest.FabricLoaderVersion} url={manifest.MrpackUrl}");

        // INSTANT LAUNCH: same versions + every core file exists with the right hash -> no downloads at all.
        if (!forceSync
            && string.Equals(manifest.PackVersion, config.InstalledPackVersion, StringComparison.OrdinalIgnoreCase)
            && string.Equals(manifest.MinecraftVersion, config.InstalledMcVersion, StringComparison.OrdinalIgnoreCase)
            && string.Equals(manifest.FabricLoaderVersion, config.InstalledFabricVersion, StringComparison.OrdinalIgnoreCase)
            && string.Equals(previous.PackVersion, manifest.PackVersion, StringComparison.OrdinalIgnoreCase)
            && (manifest.MrpackSha256.Length == 0 || IsSamePackFile(previous, manifest.MrpackSha256))
            && Directory.Exists(AppPaths.GameDir)
            && CoreHashesMatch(previous))
        {
            Log.Info($"Pack {manifest.PackVersion} is installed and all {previous.CoreFiles.Count} core mod hashes match. Skipping all downloads.");
            GameOptions.EnsureNarratorOff(AppPaths.GameDir);
            progress.Report(new PackProgress("Pack is up to date.", 100, previous.CoreFiles.Count, previous.CoreFiles.Count));
            return new SyncResult
            {
                PackVersion = manifest.PackVersion,
                MinecraftVersion = manifest.MinecraftVersion,
                FabricLoaderVersion = manifest.FabricLoaderVersion,
                Skipped = true,
                CoreFileCount = previous.CoreFiles.Count,
            };
        }

        Directory.CreateDirectory(AppPaths.TmpDir);
        string tempMrpack = Path.Combine(AppPaths.TmpDir, "pack-" + Guid.NewGuid().ToString("N") + ".mrpack");

        try
        {
            progress.Report(new PackProgress("Looking for modpack updates...", 0, 0, 0));
            progress.Report(new PackProgress("Downloading pack update...", 0, 0, 0));
            var downloadProgress = new Progress<double>(r =>
                progress.Report(new PackProgress("Downloading pack update...", Math.Clamp(r * 10, 0, 10), 0, 0)));
            Dictionary<string, string>? mrpackHashes = string.IsNullOrWhiteSpace(manifest.MrpackSha256)
                ? null
                : new Dictionary<string, string> { ["sha256"] = manifest.MrpackSha256.Trim() };

            await Downloader.DownloadAsync(_http, manifest.MrpackUrl, tempMrpack, mrpackHashes, downloadProgress, ct);
            if (mrpackHashes != null)
                Log.Info("mrpack SHA-256 OK.");

            return await ApplyPackAsync(tempMrpack, manifest, config, previous, forceSync, progress, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && CanUseOfflineFallback(config, previous))
        {
            Log.Warn("Pack update failed (" + ex.Message + "). Using installed pack " + config.InstalledPackVersion + ".");
            progress.Report(new PackProgress("Update failed. Using installed pack...", 100, previous.CoreFiles.Count, previous.CoreFiles.Count));
            return OfflineResult(config, previous);
        }
        finally
        {
            TryDelete(tempMrpack);
        }
    }

    public async Task<PackManifest?> FetchManifestAsync(CancellationToken ct)
    {
        try
        {
            string json;
            using (var cts = Net.WithTimeout(TimeSpan.FromSeconds(20), ct))
            {
                using HttpResponseMessage response = await _http.GetAsync(CliOptions.ManifestUrl, cts.Token);
                response.EnsureSuccessStatusCode();
                string contentType = response.Content.Headers.ContentType?.MediaType ?? "";
                json = await response.Content.ReadAsStringAsync(cts.Token);
                if (!contentType.Contains("json", StringComparison.OrdinalIgnoreCase) && json.TrimStart().StartsWith("<", StringComparison.Ordinal))
                    throw new InvalidDataException("The update server returned a web page instead of launcher-manifest.json (manifest not uploaded yet).");
            }
            var manifest = JsonSerializer.Deserialize<PackManifest>(json)
                ?? throw new InvalidDataException("launcher-manifest.json is empty.");
            if (string.IsNullOrWhiteSpace(manifest.PackVersion)
                || string.IsNullOrWhiteSpace(manifest.MinecraftVersion)
                || string.IsNullOrWhiteSpace(manifest.FabricLoaderVersion)
                || string.IsNullOrWhiteSpace(manifest.MrpackUrl))
            {
                throw new InvalidDataException("launcher-manifest.json is missing required fields.");
            }
            manifest.PackVersion = manifest.PackVersion.Trim();
            manifest.MinecraftVersion = manifest.MinecraftVersion.Trim();
            manifest.FabricLoaderVersion = manifest.FabricLoaderVersion.Trim();
            manifest.MrpackUrl = manifest.MrpackUrl.Trim();
            manifest.MrpackSha256 = manifest.MrpackSha256?.Trim() ?? "";
            manifest.GoogleClientId = manifest.GoogleClientId?.Trim() ?? "";
            manifest.GoogleClientSecret = manifest.GoogleClientSecret?.Trim() ?? "";
            return manifest;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            Log.Warn("Could not fetch launcher-manifest.json: " + ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Packs installed by launcher 2.0.1 and older have no saved hash. They count as the same file, so nothing is applied again.
    /// </summary>
    private static bool IsSamePackFile(ManagedState previous, string sha256) =>
        string.IsNullOrEmpty(previous.PackSha256) || string.Equals(previous.PackSha256, sha256, StringComparison.OrdinalIgnoreCase);

    /// <summary>"Sprint Engine 7.6.2" is the pack "Sprint Engine".</summary>
    private static string PackNameOf(string? indexName, string version)
    {
        string name = (indexName ?? "").Trim();
        return name.EndsWith(" " + version, StringComparison.Ordinal) ? name[..^(version.Length + 1)].Trim() : name;
    }

    private static SyncResult OfflineResult(LauncherConfig config, ManagedState previous) => new()
    {
        PackVersion = string.IsNullOrWhiteSpace(previous.PackVersion) ? config.InstalledPackVersion : previous.PackVersion,
        MinecraftVersion = FirstNonEmpty(previous.MinecraftVersion, config.InstalledMcVersion),
        FabricLoaderVersion = FirstNonEmpty(previous.FabricLoaderVersion, config.InstalledFabricVersion),
        OfflineFallback = true,
        CoreFileCount = previous.CoreFiles.Count,
    };

    private static bool CanUseOfflineFallback(LauncherConfig config, ManagedState previous) =>
        !string.IsNullOrWhiteSpace(config.InstalledPackVersion)
        && !string.IsNullOrWhiteSpace(previous.MinecraftVersion)
        && !string.IsNullOrWhiteSpace(previous.FabricLoaderVersion)
        && Directory.Exists(AppPaths.GameDir);

    public static bool CoreHashesMatch(ManagedState state)
    {
        if (state.CoreFiles.Count == 0)
            return false;
        foreach (PackFileRecord record in state.CoreFiles)
        {
            string? rel = GamePaths.NormalizeRelative(record.Path);
            if (rel == null)
                return false;
            string path = GamePaths.ToFullPath(rel);
            if (!File.Exists(path) || !Downloader.HashesMatch(path, record.Hashes))
                return false;
        }
        return true;
    }

    private async Task<SyncResult> ApplyPackAsync(
        string mrpackPath,
        PackManifest? manifest,
        LauncherConfig config,
        ManagedState previous,
        bool forceSync,
        IProgress<PackProgress> progress,
        CancellationToken ct)
    {
        Directory.CreateDirectory(AppPaths.GameDir);
        AppPaths.EnsureGameFolders();

        string packSha256;
        using (FileStream packFile = File.OpenRead(mrpackPath))
            packSha256 = Convert.ToHexString(await SHA256.HashDataAsync(packFile, ct)).ToLowerInvariant();
        bool samePackFile = IsSamePackFile(previous, packSha256);

        using ZipArchive zip = ZipFile.OpenRead(mrpackPath);
        ZipArchiveEntry indexEntry = zip.GetEntry(IndexEntryName)
            ?? throw new InvalidDataException("The pack file does not contain modrinth.index.json.");

        MrpackIndex index;
        using (Stream indexStream = indexEntry.Open())
        {
            index = await JsonSerializer.DeserializeAsync<MrpackIndex>(indexStream, cancellationToken: ct)
                ?? throw new InvalidDataException("The pack index is empty.");
        }

        if (!string.Equals(index.Game, "minecraft", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The pack file is not a Minecraft modpack.");

        string minecraftVersion = FirstNonEmpty(
            manifest?.MinecraftVersion,
            index.Dependencies.TryGetValue("minecraft", out string? mc) ? mc : null);
        string fabricVersion = FirstNonEmpty(
            manifest?.FabricLoaderVersion,
            index.Dependencies.TryGetValue("fabric-loader", out string? fl) ? fl : null);
        string packVersion = FirstNonEmpty(manifest?.PackVersion, index.VersionId);

        if (string.IsNullOrWhiteSpace(minecraftVersion) || string.IsNullOrWhiteSpace(fabricVersion) || string.IsNullOrWhiteSpace(packVersion))
            throw new InvalidDataException("The pack index is missing Minecraft, Fabric, or pack version information.");

        Log.Info($"Pack '{index.Name}' version {packVersion}: Minecraft {minecraftVersion}, Fabric {fabricVersion}");

        // INSTANT LAUNCH: same versions + every core file exists with the right hash -> no downloads at all.
        if (!forceSync
            && samePackFile
            && string.Equals(previous.PackVersion, packVersion, StringComparison.OrdinalIgnoreCase)
            && string.Equals(config.InstalledPackVersion, packVersion, StringComparison.OrdinalIgnoreCase)
            && string.Equals(previous.MinecraftVersion, minecraftVersion, StringComparison.OrdinalIgnoreCase)
            && string.Equals(previous.FabricLoaderVersion, fabricVersion, StringComparison.OrdinalIgnoreCase)
            && Directory.Exists(AppPaths.GameDir)
            && CoreHashesMatch(previous))
        {
            Log.Info($"Pack {packVersion} is already installed and all {previous.CoreFiles.Count} core mod hashes match. Skipping all downloads.");
            GameOptions.EnsureNarratorOff(AppPaths.GameDir);
            progress.Report(new PackProgress("Pack is up to date.", 100, previous.CoreFiles.Count, previous.CoreFiles.Count));
            return new SyncResult
            {
                PackVersion = packVersion,
                MinecraftVersion = minecraftVersion,
                FabricLoaderVersion = fabricVersion,
                Skipped = true,
                CoreFileCount = previous.CoreFiles.Count,
            };
        }

        bool skipOverrides = !forceSync
            && samePackFile
            && string.Equals(previous.PackVersion, packVersion, StringComparison.OrdinalIgnoreCase)
            && Directory.Exists(AppPaths.GameDir)
            && previous.Files.Count > 0
            && AllManagedFilesExist(previous.Files);

        if (skipOverrides)
            Log.Info($"Pack {packVersion} was already applied and all managed files exist. Skipping override extraction.");
        else if (forceSync)
            Log.Info("Force sync requested: applying pack files again.");

        // 1. Wanted file set + CDN download list.
        var desired = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var mods = new List<(string RelativePath, MrpackFile File)>();

        foreach (MrpackFile file in index.Files)
        {
            if (string.Equals(file.Env?.Client, "unsupported", StringComparison.OrdinalIgnoreCase))
                continue;

            string? rel = GamePaths.NormalizeRelative(file.Path);
            if (rel == null)
                throw new InvalidDataException("The pack contains an unsafe file path: " + file.Path);
            if (GamePaths.IsProtected(rel))
            {
                Log.Warn("Skipping protected path from pack: " + rel);
                continue;
            }
            if (file.Downloads.Count == 0 || string.IsNullOrWhiteSpace(file.Downloads[0]))
            {
                Log.Warn("Skipping file without download URL: " + rel);
                continue;
            }

            desired.Add(rel);
            mods.Add((rel, file));
        }

        // 2. Download missing or damaged mods in parallel (Simultaneous Downloads setting).
        int total = mods.Count;
        int done = 0;
        progress.Report(new PackProgress($"Checking mods (0/{total})...", 10, 0, total));

        using var gate = new SemaphoreSlim(_parallelDownloads);
        var tasks = new List<Task>(total);
        foreach (var (rel, file) in mods)
        {
            tasks.Add(Task.Run(async () =>
            {
                await gate.WaitAsync(ct);
                try
                {
                    string target = GamePaths.ToFullPath(rel);
                    if (File.Exists(target) && Downloader.HashesMatch(target, file.Hashes))
                    {
                        TryDelete(target + ".part");
                        Log.Info("Mod OK: " + rel);
                    }
                    else
                    {
                        Exception? lastError = null;
                        bool downloaded = false;
                        foreach (string url in file.Downloads)
                        {
                            try
                            {
                                await Downloader.DownloadAsync(_http, url, target, file.Hashes, null, ct);
                                lastError = null;
                                downloaded = true;
                                break;
                            }
                            catch (Exception ex) when (ex is not OperationCanceledException)
                            {
                                lastError = ex;
                                Log.Warn($"Download failed for {rel} from {url}: {ex.Message}");
                            }
                        }

                        if (!downloaded || lastError != null)
                            throw new IOException("Could not download " + rel + ". " + lastError?.Message, lastError);

                        Log.Info("Downloaded: " + rel);
                    }

                    int n = Interlocked.Increment(ref done);
                    double pct = 10 + (total == 0 ? 0 : 85.0 * n / total);
                    progress.Report(new PackProgress($"Downloading verified Modrinth mods ({n}/{total})...", Math.Clamp(pct, 10, 95), n, total));
                }
                finally
                {
                    gate.Release();
                }
            }, ct));
        }
        await Task.WhenAll(tasks);

        // 3. Extract overrides.
        int overrideCount = 0;
        var packConfigs = new Dictionary<string, string>();
        if (skipOverrides)
        {
            foreach (ZipArchiveEntry entry in zip.Entries)
            {
                string entryName = entry.FullName.Replace('\\', '/');
                string? prefix = OverridePrefixes.FirstOrDefault(p => entryName.StartsWith(p, StringComparison.OrdinalIgnoreCase));
                if (prefix == null || entryName.EndsWith('/'))
                    continue;
                string? rel = GamePaths.NormalizeRelative(entryName.Substring(prefix.Length));
                if (rel == null || GamePaths.IsProtected(rel))
                    continue;
                desired.Add(rel);
                if (IsConfig(rel))
                    packConfigs[rel] = HashOf(entry);
            }
        }
        else
        {
            progress.Report(new PackProgress("Installing pack files...", 95, total, total));
            int overrideUnchanged = 0, overrideKept = 0;
            var installed = new HashSet<string>(previous.Files, StringComparer.OrdinalIgnoreCase);
            foreach (ZipArchiveEntry entry in zip.Entries)
            {
                string entryName = entry.FullName.Replace('\\', '/');
                string? prefix = OverridePrefixes.FirstOrDefault(p => entryName.StartsWith(p, StringComparison.OrdinalIgnoreCase));
                if (prefix == null || entryName.EndsWith('/'))
                    continue;

                string rawRel = entryName.Substring(prefix.Length);
                string? rel = GamePaths.NormalizeRelative(rawRel);
                if (rel == null)
                {
                    Log.Warn("Skipping unsafe override path: " + entryName);
                    continue;
                }
                if (GamePaths.IsProtected(rel))
                {
                    Log.Warn("Skipping protected override path: " + rel);
                    continue;
                }

                ct.ThrowIfCancellationRequested();
                string target = GamePaths.ToFullPath(rel);
                desired.Add(rel);
                if (IsConfig(rel))
                    packConfigs[rel] = HashOf(entry);
                // Delta update: only write a pack override when its content changed.
                if (File.Exists(target) && EntryMatchesFile(entry, target))
                {
                    overrideUnchanged++;
                    continue;
                }
                // The player changed this file and the pack did not (launchers up to 2.0.3 saved no hash to tell): it stays.
                if (!forceSync && IsConfig(rel) && File.Exists(target) && installed.Contains(rel)
                    && (!previous.PackConfigs.TryGetValue(rel, out string? before) || before == packConfigs[rel]))
                {
                    overrideKept++;
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target, overwrite: true);
                overrideCount++;
            }
            Log.Info($"Extracted overrides: {overrideCount} files updated, {overrideUnchanged} already up to date, {overrideKept} kept as the player set them.");
        }

        // 4. Delete stale files from the previous pack version.
        int removed = 0;
        foreach (string oldRaw in previous.Files)
        {
            string? oldRel = GamePaths.NormalizeRelative(oldRaw);
            if (oldRel == null || GamePaths.IsProtected(oldRel) || desired.Contains(oldRel))
                continue;

            string oldPath = GamePaths.ToFullPath(oldRel);
            if (!File.Exists(oldPath))
                continue;
            try
            {
                File.Delete(oldPath);
                removed++;
                Log.Info("Removed stale file: " + oldRel);
            }
            catch (Exception ex)
            {
                Log.Warn("Could not remove stale file " + oldRel + ": " + ex.Message);
            }
        }
        Log.Info($"Pack sync done: {mods.Count} mods checked, {overrideCount} overrides extracted, {removed} stale files removed (parallel={_parallelDownloads}).");

        // 5. options.txt: narrator off + skip the accessibility onboarding screen.
        GameOptions.EnsureNarratorOff(AppPaths.GameDir);

        // 6. Save the managed file list + core file hashes only after everything succeeded.
        var state = new ManagedState
        {
            PackName = PackNameOf(index.Name, packVersion),
            PackSha256 = packSha256,
            PackVersion = packVersion,
            MinecraftVersion = minecraftVersion,
            FabricLoaderVersion = fabricVersion,
            PackConfigs = packConfigs,
            Files = desired.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList(),
            CoreFiles = mods.Select(m => new PackFileRecord
            {
                Path = m.RelativePath,
                Url = m.File.Downloads[0],
                Hashes = m.File.Hashes,
            }).ToList(),
        };
        ManagedFilesStore.Save(state);
        progress.Report(new PackProgress("Modpack ready.", 100, total, total));

        return new SyncResult
        {
            PackVersion = packVersion,
            MinecraftVersion = minecraftVersion,
            FabricLoaderVersion = fabricVersion,
            CoreFileCount = mods.Count,
        };
    }

    /// <summary>Checks every core pack file against its stored SHA hash and re-downloads damaged ones.</summary>
    public async Task<RepairReport> RepairAsync(IProgress<PackProgress> progress, CancellationToken ct)
    {
        var report = new RepairReport();
        ManagedState state = ManagedFilesStore.Load();
        if (state.CoreFiles.Count == 0)
        {
            report.Message = "Install the modpack first.";
            return report;
        }

        AppPaths.EnsureGameFolders();
        string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
        string backupDir = Path.Combine(AppPaths.RepairBackupDir, stamp);
        var repairRecords = new List<RepairRecord>();
        int total = state.CoreFiles.Count;
        int index = 0;

        foreach (PackFileRecord record in state.CoreFiles)
        {
            ct.ThrowIfCancellationRequested();
            index++;
            report.Checked++;
            string? rel = GamePaths.NormalizeRelative(record.Path);
            if (rel == null)
                continue;
            string target = GamePaths.ToFullPath(rel);
            progress.Report(new PackProgress($"Checking core mods ({index}/{total})...", 100.0 * index / total, index, total));

            if (File.Exists(target) && Downloader.HashesMatch(target, record.Hashes))
                continue;

            Log.Warn("Repair needed: " + rel + (File.Exists(target) ? " (hash mismatch)" : " (missing)"));
            try
            {
                if (File.Exists(target))
                {
                    string backupPath = Path.Combine(backupDir, rel.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(backupPath)!);
                    File.Copy(target, backupPath, true);
                    repairRecords.Add(new RepairRecord { Backup = backupPath, Original = rel });
                }
                if (string.IsNullOrWhiteSpace(record.Url))
                    throw new InvalidOperationException("No download URL was saved for " + rel + ".");
                await Downloader.DownloadAsync(_http, record.Url, target, record.Hashes, null, ct);
                report.Repaired++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                report.Failed++;
                Log.Error("Repair failed for " + rel, ex);
            }
        }

        if (repairRecords.Count > 0)
        {
            var last = new LastRepairFile { Stamp = stamp, Files = repairRecords };
            Directory.CreateDirectory(AppPaths.Root);
            File.WriteAllText(AppPaths.LastRepairPath, JsonSerializer.Serialize(last, new JsonSerializerOptions { WriteIndented = true }));
        }

        report.Message = report.Repaired == 0 && report.Failed == 0
            ? $"All {report.Checked} mods are fine."
            : $"Repaired {report.Repaired} of {report.Checked} mods" + (report.Failed > 0 ? $", {report.Failed} failed." : ".");
        Log.Info("Repair: " + report.Message);
        progress.Report(new PackProgress("Repair finished.", 100, total, total));
        return report;
    }

    /// <summary>Restores the files that the last repair replaced or removed.</summary>
    public static int UndoLastRepair()
    {
        var options = new JsonSerializerOptions { WriteIndented = true };
        if (!File.Exists(AppPaths.LastRepairPath))
            throw new InvalidOperationException("There is no repair backup to restore.");
        LastRepairFile? last = JsonSerializer.Deserialize<LastRepairFile>(File.ReadAllText(AppPaths.LastRepairPath), options);
        if (last == null || last.Files.Count == 0)
            throw new InvalidOperationException("The repair backup is empty.");

        int restored = 0;
        foreach (RepairRecord record in last.Files)
        {
            if (!File.Exists(record.Backup))
                continue;
            string target = GamePaths.ToFullPath(record.Original);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(record.Backup, target, true);
            restored++;
        }
        try
        {
            string backupDir = Path.Combine(AppPaths.RepairBackupDir, last.Stamp);
            if (Directory.Exists(backupDir))
                Directory.Delete(backupDir, true);
            File.Delete(AppPaths.LastRepairPath);
        }
        catch (Exception ex)
        {
            Log.Warn("Could not clean the repair backup: " + ex.Message);
        }
        Log.Info("Undo last repair: restored " + restored + " files.");
        return restored;
    }

    private static bool IsConfig(string rel) => rel.StartsWith("config/", StringComparison.OrdinalIgnoreCase);

    private static string HashOf(ZipArchiveEntry entry)
    {
        using Stream stream = entry.Open();
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    /// <summary>True when the zip entry and the file on disk have the same bytes (same length + SHA-256).</summary>
    private static bool EntryMatchesFile(ZipArchiveEntry entry, string filePath)
    {
        try
        {
            if (entry.Length != new FileInfo(filePath).Length)
                return false;
            using Stream entryStream = entry.Open();
            byte[] entryHash = SHA256.HashData(entryStream);
            using FileStream fileStream = File.OpenRead(filePath);
            byte[] fileHash = SHA256.HashData(fileStream);
            return entryHash.AsSpan().SequenceEqual(fileHash);
        }
        catch
        {
            return false;
        }
    }

    private static bool AllManagedFilesExist(IEnumerable<string> files)
    {
        foreach (string raw in files)
        {
            string? rel = GamePaths.NormalizeRelative(raw);
            if (rel == null || !File.Exists(GamePaths.ToFullPath(rel)))
                return false;
        }
        return true;
    }

    private static string FirstNonEmpty(params string?[] values)
    {
        foreach (string? value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
                return value.Trim();
        }
        return "";
    }

    /// <summary>Removes leftover temp files (used by Clear All Data).</summary>
    public static void TryCleanTemp() => CleanTempDir();

    private static void CleanTempDir()
    {
        try
        {
            if (!Directory.Exists(AppPaths.TmpDir))
                return;
            foreach (string file in Directory.EnumerateFiles(AppPaths.TmpDir))
                TryDelete(file);
        }
        catch (Exception ex)
        {
            Log.Warn("Could not clean temp folder: " + ex.Message);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Best effort only.
        }
    }
}

public sealed class RepairRecord
{
    [JsonPropertyName("backup")]
    public string Backup { get; set; } = "";

    [JsonPropertyName("original")]
    public string Original { get; set; } = "";
}

public sealed class LastRepairFile
{
    [JsonPropertyName("stamp")]
    public string Stamp { get; set; } = "";

    [JsonPropertyName("files")]
    public List<RepairRecord> Files { get; set; } = new();
}
