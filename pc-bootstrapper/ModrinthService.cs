using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SprintEngine;

public sealed class ModrinthHit
{
    public string ProjectId { get; set; } = "";
    public string Slug { get; set; } = "";
    public string Title { get; set; } = "";
    public string Author { get; set; } = "";
    public string Description { get; set; } = "";
    public string Category { get; set; } = "mods";
    public long Downloads { get; set; }
    public string IconUrl { get; set; } = "";
}

public sealed class ModrinthSearchPage
{
    public List<ModrinthHit> Hits { get; set; } = new();
    public int TotalHits { get; set; }
    public int Offset { get; set; }
    public bool HasMore { get; set; }
}

public sealed class ModrinthGalleryItem
{
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public bool Featured { get; set; }
}

public sealed class ModrinthProjectDetails
{
    public string ProjectId { get; set; } = "";
    public string Slug { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string Body { get; set; } = "";
    public string ProjectType { get; set; } = "mod";
    public string Category { get; set; } = "mods";
    public string IconUrl { get; set; } = "";
    public long Downloads { get; set; }
    public long Followers { get; set; }
    public List<string> Categories { get; set; } = new();
    public List<string> Loaders { get; set; } = new();
    public List<string> GameVersions { get; set; } = new();
    public string License { get; set; } = "";
    public string Updated { get; set; } = "";
    public string Published { get; set; } = "";
    public string SourceUrl { get; set; } = "";
    public string IssuesUrl { get; set; } = "";
    public string WikiUrl { get; set; } = "";
    public string ProjectUrl { get; set; } = "";
    public List<ModrinthGalleryItem> Gallery { get; set; } = new();
}

/// <summary>Modrinth v2 API access, filtered per category for Minecraft 1.21.11 + Fabric. CurseForge and local .jar uploads are not supported.</summary>
public sealed class ModrinthService
{
    private const string ApiBase = "https://api.modrinth.com/v2";
    public const string GameVersion = "1.21.11";
    public const string Loader = "fabric";

    private readonly HttpClient _http;

    public ModrinthService(HttpClient http)
    {
        _http = http;
    }

    /// <summary>Returns the exact installed modpack Minecraft version (defaults to 1.21.11).</summary>
    private static string GetTargetGameVersion()
    {
        try
        {
            string mv = ManagedFilesStore.Load().MinecraftVersion;
            if (!string.IsNullOrWhiteSpace(mv)) return mv.Trim();
        }
        catch { }
        return GameVersion;
    }

    private static string NormalizeCategory(string category) => category switch
    {
        "resourcepacks" => "resourcepacks",
        "shaders" => "shaders",
        _ => "mods",
    };

    public async Task<List<ModrinthHit>> SearchAsync(string query, string category, CancellationToken ct)
    {
        ModrinthSearchPage page = await SearchPageAsync(query, category, 0, 24, ct).ConfigureAwait(false);
        return page.Hits;
    }

    public async Task<ModrinthSearchPage> SearchPageAsync(string query, string category, int offset, int limit, CancellationToken ct)
    {
        category = NormalizeCategory(category);
        offset = Math.Max(0, offset);
        limit = Math.Clamp(limit, 1, 50);
        string mcVersion = GetTargetGameVersion();
        var facets = new List<string>();
        if (category == "mods")
        {
            facets.Add("[\"project_type:mod\"]");
            facets.Add("[\"categories:" + Loader + "\"]");
            facets.Add("[\"versions:" + mcVersion + "\"]");
            // Block singleplayer-only / server-required gameplay mods while keeping client-safe (unsupported/optional) mods visible.
            facets.Add("[\"server_side:unsupported\",\"server_side:optional\"]");
            facets.Add("[\"client_side:required\",\"client_side:optional\"]");
        }
        else if (category == "resourcepacks")
        {
            facets.Add("[\"project_type:resourcepack\"]");
            facets.Add("[\"versions:" + mcVersion + "\"]");
        }
        else
        {
            facets.Add("[\"project_type:shader\"]");
            facets.Add("[\"categories:iris\"]");
            facets.Add("[\"versions:" + mcVersion + "\"]");
        }

        string url = ApiBase + "/search?query=" + Uri.EscapeDataString(query ?? "") +
                     "&limit=" + limit + "&offset=" + offset + "&index=downloads&facets=" +
                     Uri.EscapeDataString("[" + string.Join(",", facets) + "]");

        using var cts = Net.WithTimeout(TimeSpan.FromSeconds(20), ct);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", AppInfo.UserAgent);
        using HttpResponseMessage response = await _http.SendAsync(request, cts.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        string json = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);

        var results = new List<ModrinthHit>();
        int totalHits = 0;
        using JsonDocument doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("total_hits", out JsonElement th) && th.TryGetInt32(out int thVal))
            totalHits = thVal;
        if (doc.RootElement.TryGetProperty("hits", out JsonElement hits))
        {
            foreach (JsonElement hit in hits.EnumerateArray())
            {
                // Modrinth /v2/search returns "author" as a string, not an "authors" array.
                string author = GetString(hit, "author");
                if (string.IsNullOrWhiteSpace(author) && hit.TryGetProperty("authors", out JsonElement authors) && authors.ValueKind == JsonValueKind.Array && authors.GetArrayLength() > 0)
                {
                    JsonElement first = authors[0];
                    author = first.ValueKind == JsonValueKind.String
                        ? first.GetString() ?? ""
                        : first.TryGetProperty("username", out JsonElement u) ? u.GetString() ?? "" : "";
                }
                results.Add(new ModrinthHit
                {
                    ProjectId = GetString(hit, "project_id"),
                    Slug = GetString(hit, "slug"),
                    Title = GetString(hit, "title"),
                    Author = author,
                    Description = GetString(hit, "description"),
                    Category = category,
                    Downloads = hit.TryGetProperty("downloads", out JsonElement d) && d.TryGetInt64(out long dl) ? dl : 0,
                    IconUrl = GetString(hit, "icon_url"),
                });
            }
        }
        return new ModrinthSearchPage
        {
            Hits = results,
            TotalHits = totalHits,
            Offset = offset,
            HasMore = offset + results.Count < totalHits && results.Count > 0,
        };
    }

    public async Task<ModrinthProjectDetails> GetProjectDetailsAsync(string projectId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(projectId))
            throw new InvalidOperationException("Modrinth project id is missing.");

        string url = ApiBase + "/project/" + Uri.EscapeDataString(projectId.Trim());
        using var cts = Net.WithTimeout(TimeSpan.FromSeconds(20), ct);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", AppInfo.UserAgent);
        using HttpResponseMessage response = await _http.SendAsync(request, cts.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        string json = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);

        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        string pType = GetString(root, "project_type");
        string slug = GetString(root, "slug");
        string cat = pType switch
        {
            "resourcepack" => "resourcepacks",
            "shader" => "shaders",
            _ => "mods",
        };
        string pathType = pType switch
        {
            "resourcepack" => "resourcepack",
            "shader" => "shader",
            _ => "mod",
        };

        var details = new ModrinthProjectDetails
        {
            ProjectId = GetString(root, "id"),
            Slug = slug,
            Title = GetString(root, "title"),
            Description = GetString(root, "description"),
            Body = GetString(root, "body"),
            ProjectType = pType,
            Category = cat,
            IconUrl = GetString(root, "icon_url"),
            Downloads = root.TryGetProperty("downloads", out JsonElement d) && d.TryGetInt64(out long dl) ? dl : 0,
            Followers = root.TryGetProperty("followers", out JsonElement fl) && fl.TryGetInt64(out long flv) ? flv : 0,
            Updated = GetString(root, "updated"),
            Published = GetString(root, "published"),
            SourceUrl = GetString(root, "source_url"),
            IssuesUrl = GetString(root, "issues_url"),
            WikiUrl = GetString(root, "wiki_url"),
            ProjectUrl = !string.IsNullOrWhiteSpace(slug)
                ? "https://modrinth.com/" + pathType + "/" + slug
                : "https://modrinth.com/project/" + projectId,
        };

        if (root.TryGetProperty("license", out JsonElement lic) && lic.ValueKind == JsonValueKind.Object)
        {
            string licName = GetString(lic, "name");
            string licId = GetString(lic, "id");
            details.License = !string.IsNullOrWhiteSpace(licName) ? licName : licId;
        }
        if (root.TryGetProperty("categories", out JsonElement cats) && cats.ValueKind == JsonValueKind.Array)
            foreach (JsonElement c in cats.EnumerateArray())
                if (c.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(c.GetString()))
                    details.Categories.Add(c.GetString()!);
        if (root.TryGetProperty("loaders", out JsonElement loaders) && loaders.ValueKind == JsonValueKind.Array)
            foreach (JsonElement l in loaders.EnumerateArray())
                if (l.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(l.GetString()))
                    details.Loaders.Add(l.GetString()!);
        if (root.TryGetProperty("game_versions", out JsonElement gvs) && gvs.ValueKind == JsonValueKind.Array)
            foreach (JsonElement gv in gvs.EnumerateArray())
                if (gv.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(gv.GetString()))
                    details.GameVersions.Add(gv.GetString()!);
        if (root.TryGetProperty("gallery", out JsonElement gal) && gal.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement g in gal.EnumerateArray())
            {
                string gUrl = GetString(g, "url");
                if (string.IsNullOrWhiteSpace(gUrl)) continue;
                details.Gallery.Add(new ModrinthGalleryItem
                {
                    Url = gUrl,
                    Title = GetString(g, "title"),
                    Description = GetString(g, "description"),
                    Featured = g.TryGetProperty("featured", out JsonElement feat) && feat.ValueKind == JsonValueKind.True,
                });
            }
        }
        return details;
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _iconCache =
        new(StringComparer.OrdinalIgnoreCase);

    public string GetCachedIcon(string? projectId) =>
        !string.IsNullOrWhiteSpace(projectId) && _iconCache.TryGetValue(projectId, out string? url) ? url : "";

    /// <summary>
    /// Batch-fetches Modrinth icon_url values for installed project IDs in a single API call
    /// and caches them for the session so Installed mods show real logos just like Browse.
    /// </summary>
    public async Task FetchIconsBatchAsync(IEnumerable<string> projectIds, CancellationToken ct)
    {
        List<string> missing = projectIds
            .Where(id => !string.IsNullOrWhiteSpace(id) && !_iconCache.ContainsKey(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(60)
            .ToList();
        if (missing.Count == 0) return;
        try
        {
            string idsJson = JsonSerializer.Serialize(missing);
            string url = ApiBase + "/projects?ids=" + Uri.EscapeDataString(idsJson);
            using var cts = Net.WithTimeout(TimeSpan.FromSeconds(12), ct);
            using HttpResponseMessage response = await _http.GetAsync(url, cts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return;
            string json = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return;
            foreach (JsonElement item in doc.RootElement.EnumerateArray())
            {
                string id = GetString(item, "id");
                string icon = GetString(item, "icon_url");
                if (!string.IsNullOrWhiteSpace(id))
                    _iconCache[id] = icon;
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Modrinth batch icon lookup failed: " + ex.Message);
        }
    }

    /// <summary>Installs the newest compatible file for a Modrinth project into the game folder.</summary>
    public async Task<ExtraModRecord> InstallAsync(
        string projectId,
        string title,
        string category,
        IProgress<string>? status,
        CancellationToken ct,
        IProgress<double>? downloadProgress = null)
    {
        category = NormalizeCategory(category);
        string mcVersion = GetTargetGameVersion();
        status?.Report("Finding compatible Minecraft " + mcVersion + " " + (category == "resourcepacks" ? "resource pack" : category == "shaders" ? "Iris shader" : "Fabric mod") + " version...");

        JsonElement version = default;
        bool hasVersion = false;

        if (category == "mods")
        {
            string url = ApiBase + "/project/" + Uri.EscapeDataString(projectId) + "/version?loaders=" +
                         Uri.EscapeDataString("[\"" + Loader + "\"]") + "&game_versions=" +
                         Uri.EscapeDataString("[\"" + mcVersion + "\"]");
            List<JsonElement> list = await FetchVersionsAsync(url, ct).ConfigureAwait(false);
            JsonElement? chosen = PickBestCompatibleVersion(list, mcVersion, requiredLoader: Loader, requiredExt: ".jar");
            if (chosen.HasValue)
            {
                version = chosen.Value;
                hasVersion = true;
            }
        }
        else if (category == "resourcepacks")
        {
            // Strict exact Minecraft version match only (no fallback to older/incompatible MC versions).
            string url = ApiBase + "/project/" + Uri.EscapeDataString(projectId) + "/version?game_versions=" +
                         Uri.EscapeDataString("[\"" + mcVersion + "\"]");
            List<JsonElement> list = await FetchVersionsAsync(url, ct).ConfigureAwait(false);
            JsonElement? chosen = PickBestCompatibleVersion(list, mcVersion, requiredLoader: null, requiredExt: ".zip");
            if (chosen.HasValue)
            {
                version = chosen.Value;
                hasVersion = true;
            }
        }
        else
        {
            // Strict Iris + exact Minecraft version match only (no unversioned fallback).
            string irisUrl = ApiBase + "/project/" + Uri.EscapeDataString(projectId) + "/version?loaders=" +
                             Uri.EscapeDataString("[\"iris\"]") + "&game_versions=" +
                             Uri.EscapeDataString("[\"" + mcVersion + "\"]");
            List<JsonElement> list = await FetchVersionsAsync(irisUrl, ct).ConfigureAwait(false);
            JsonElement? chosen = PickBestCompatibleVersion(list, mcVersion, requiredLoader: "iris", requiredExt: ".zip");
            if (chosen.HasValue)
            {
                version = chosen.Value;
                hasVersion = true;
            }
        }

        if (!hasVersion)
        {
            string message = category == "mods"
                ? "No Minecraft " + mcVersion + " Fabric version was found on Modrinth for this project."
                : category == "resourcepacks"
                    ? "No Minecraft " + mcVersion + " resource pack version was found on Modrinth for this project."
                    : "No Minecraft " + mcVersion + " Iris shader version was found on Modrinth for this project.";
            throw new InvalidOperationException(message);
        }

        string fileUrl = "";
        string fileName = "";
        var hashes = new Dictionary<string, string>();
        if (version.TryGetProperty("files", out JsonElement files) && files.ValueKind == JsonValueKind.Array && files.GetArrayLength() > 0)
        {
            JsonElement chosen = files[0];
            foreach (JsonElement f in files.EnumerateArray())
            {
                if (f.TryGetProperty("primary", out JsonElement p) && p.ValueKind == JsonValueKind.True)
                {
                    chosen = f;
                    break;
                }
            }
            // Prefer a .zip file when the primary is not a supported type (resource packs / shaders).
            if (files.GetArrayLength() > 0)
            {
                string primaryName = GetString(chosen, "filename");
                if (!IsSupportedFileName(primaryName))
                {
                    foreach (JsonElement f in files.EnumerateArray())
                    {
                        if (IsSupportedFileName(GetString(f, "filename")))
                        {
                            chosen = f;
                            break;
                        }
                    }
                }
            }
            fileUrl = GetString(chosen, "url");
            fileName = GetString(chosen, "filename");
            if (chosen.TryGetProperty("hashes", out JsonElement h) && h.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty prop in h.EnumerateObject())
                    if (prop.Value.ValueKind == JsonValueKind.String)
                        hashes[prop.Name] = prop.Value.GetString() ?? "";
            }
        }
        if (string.IsNullOrWhiteSpace(fileUrl) || string.IsNullOrWhiteSpace(fileName))
            throw new InvalidOperationException("The Modrinth version has no downloadable file.");

        fileName = Path.GetFileName(fileName);
        if (!IsSupportedFileName(fileName))
            throw new InvalidOperationException("The Modrinth file type is not supported.");

        string subFolder = category == "resourcepacks" ? "resourcepacks" : category == "shaders" ? "shaderpacks" : "mods";
        string relative = subFolder + "/" + fileName;
        string target = Path.Combine(AppPaths.GameDir, subFolder, fileName);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);

        status?.Report("Downloading " + fileName + "...");
        try
        {
            await Downloader.DownloadAsync(_http, fileUrl, target, hashes, downloadProgress, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Cancelled by the user: remove the partial download and any half-written target file.
            DeleteFileQuietly(target);
            DeleteFileQuietly(target + ".part");
            throw;
        }

        // ZERO-CRASH GUARD: Inspect the real fabric.mod.json inside the downloaded .jar
        // so mis-tagged Modrinth mods (e.g. 1.20.4 jar tagged 1.21.11) never crash Fabric 0.20.1!
        if (category == "mods" && fileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
        {
            status?.Report("Verifying exact Fabric " + mcVersion + " / " + GetTargetFabricVersion() + " compatibility...");
            string? compatError = VerifyFabricJarCompatibility(target, mcVersion, GetTargetFabricVersion());
            if (compatError != null)
            {
                DeleteFileQuietly(target);
                Log.Warn("Blocked incompatible Modrinth jar " + fileName + ": " + compatError);
                throw new InvalidOperationException(compatError);
            }
        }

        if (string.IsNullOrWhiteSpace(title))
            title = Path.GetFileNameWithoutExtension(fileName);

        var record = new ExtraModRecord
        {
            ProjectId = projectId,
            Title = title,
            Category = category,
            Path = relative,
            Url = fileUrl,
            Hashes = hashes,
            InstalledAt = DateTimeOffset.UtcNow.ToString("o"),
        };

        List<ExtraModRecord> all = ExtraModsStore.Load();
        foreach (ExtraModRecord old in all.Where(r => r.ProjectId == projectId && r.Path != relative))
            DeleteFileQuietly(Path.Combine(AppPaths.GameDir, old.Path.Replace('/', Path.DirectorySeparatorChar)));
        all.RemoveAll(r => r.ProjectId == projectId);
        all.Add(record);
        ExtraModsStore.Save(all);
        Log.Info($"Modrinth install: {title} ({relative})");
        return record;
    }

    private async Task<List<JsonElement>> FetchVersionsAsync(string url, CancellationToken ct)
    {
        using var cts = Net.WithTimeout(TimeSpan.FromSeconds(25), ct);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", AppInfo.UserAgent);
        using HttpResponseMessage response = await _http.SendAsync(request, cts.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        string json = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
        var list = new List<JsonElement>();
        using JsonDocument doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return list;
        foreach (JsonElement item in doc.RootElement.EnumerateArray())
            list.Add(item.Clone());
        return list;
    }

    private static bool IsSupportedFileName(string? name) =>
        !string.IsNullOrWhiteSpace(name) &&
        (name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));

    private static bool HasFileWithExtension(JsonElement version, string ext)
    {
        if (!version.TryGetProperty("files", out JsonElement files) || files.ValueKind != JsonValueKind.Array)
            return false;
        foreach (JsonElement f in files.EnumerateArray())
            if (GetString(f, "filename").EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private static bool ContainsStringInArray(JsonElement obj, string propName, string expected)
    {
        if (!obj.TryGetProperty(propName, out JsonElement arr) || arr.ValueKind != JsonValueKind.Array)
            return false;
        foreach (JsonElement item in arr.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String &&
                string.Equals(item.GetString(), expected, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>Picks the newest strictly compatible version (exact game version + loader + file ext), preferring release over beta/alpha.</summary>
    private static JsonElement? PickBestCompatibleVersion(List<JsonElement> versions, string exactGameVersion, string? requiredLoader, string requiredExt)
    {
        JsonElement? bestRelease = null;
        JsonElement? bestBeta = null;
        JsonElement? bestAny = null;
        foreach (JsonElement v in versions)
        {
            if (!ContainsStringInArray(v, "game_versions", exactGameVersion))
                continue;
            if (!string.IsNullOrWhiteSpace(requiredLoader) && !ContainsStringInArray(v, "loaders", requiredLoader))
                continue;
            if (!HasFileWithExtension(v, requiredExt))
                continue;
            string vType = GetString(v, "version_type");
            if (string.Equals(vType, "release", StringComparison.OrdinalIgnoreCase))
            {
                bestRelease ??= v;
                break;
            }
            if (string.Equals(vType, "beta", StringComparison.OrdinalIgnoreCase))
                bestBeta ??= v;
            bestAny ??= v;
        }
        return bestRelease ?? bestBeta ?? bestAny;
    }

    public void Remove(string projectId)
    {
        List<ExtraModRecord> all = ExtraModsStore.Load();
        ExtraModRecord? record = all.FirstOrDefault(r => r.ProjectId == projectId);
        if (record == null)
            return;
        string path = Path.GetFullPath(Path.Combine(AppPaths.GameDir, record.Path.Replace('/', Path.DirectorySeparatorChar)));
        if (path.StartsWith(Path.GetFullPath(AppPaths.GameDir), StringComparison.OrdinalIgnoreCase) && File.Exists(path))
        {
            try { File.Delete(path); } catch (Exception ex) { Log.Warn("Could not remove extra mod file: " + ex.Message); }
        }
        all.Remove(record);
        ExtraModsStore.Save(all);
        Log.Info("Modrinth remove: " + record.Title);
    }

    private static void DeleteFileQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex)
        {
            Log.Warn("Could not delete partial Modrinth file: " + ex.Message);
        }
    }

    private static string GetTargetFabricVersion()
    {
        try
        {
            string fv = ManagedFilesStore.Load().FabricLoaderVersion;
            if (!string.IsNullOrWhiteSpace(fv)) return fv.Trim();
        }
        catch { }
        return "0.20.1";
    }

    /// <summary>
    /// Validates the real fabric.mod.json inside a downloaded .jar against our exact Minecraft
    /// and Fabric Loader versions so mis-tagged Modrinth uploads cannot crash Fabric on launch.
    /// Returns null if compatible, or a user-facing rejection reason if incompatible.
    /// </summary>
    public static string? VerifyFabricJarCompatibility(string jarPath, string mcVersion, string fabricVersion)
    {
        try
        {
            using ZipArchive zip = ZipFile.OpenRead(jarPath);
            ZipArchiveEntry? entry = zip.GetEntry("fabric.mod.json");
            if (entry == null) return "This file is not a valid Fabric mod (missing fabric.mod.json).";
            using Stream s = entry.Open();
            using JsonDocument doc = JsonDocument.Parse(s);
            JsonElement root = doc.RootElement;
            string modName = GetString(root, "name");
            if (string.IsNullOrWhiteSpace(modName)) modName = Path.GetFileNameWithoutExtension(jarPath);

            if (root.TryGetProperty("environment", out JsonElement envEl) && envEl.ValueKind == JsonValueKind.String)
            {
                string env = envEl.GetString() ?? "";
                if (env.Equals("server", StringComparison.OrdinalIgnoreCase))
                    return $"Blocked '{modName}': server-only mod cannot be installed in the client.";
            }

            if (root.TryGetProperty("depends", out JsonElement depends) && depends.ValueKind == JsonValueKind.Object)
            {
                if (depends.TryGetProperty("minecraft", out JsonElement mcDep) && !MatchesFabricRange(mcVersion, mcDep))
                    return $"Incompatible mod '{modName}' blocked: requires Minecraft {mcDep} (you have {mcVersion}). Removed to prevent crash.";
                if (depends.TryGetProperty("fabricloader", out JsonElement flDep) && !MatchesFabricRange(fabricVersion, flDep))
                    return $"Incompatible mod '{modName}' blocked: requires Fabric Loader {flDep} (you have {fabricVersion}). Removed to prevent crash.";
            }
            return null;
        }
        catch (Exception ex)
        {
            return "Could not verify Fabric mod compatibility: " + ex.Message;
        }
    }

    private static bool MatchesFabricRange(string actualVer, JsonElement depElement)
    {
        if (depElement.ValueKind == JsonValueKind.String)
            return MatchesRangeString(actualVer, depElement.GetString() ?? "*");
        if (depElement.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in depElement.EnumerateArray())
                if (item.ValueKind == JsonValueKind.String && MatchesRangeString(actualVer, item.GetString() ?? "*"))
                    return true;
            return false;
        }
        return true;
    }

    private static bool MatchesRangeString(string actualVer, string rangeExpr)
    {
        string expr = (rangeExpr ?? "").Trim();
        if (string.IsNullOrEmpty(expr) || expr == "*") return true;
        // OR clauses separated by ||
        foreach (string orPart in expr.Split("||", StringSplitOptions.RemoveEmptyEntries))
        {
            bool allAndMatch = true;
            foreach (string token in orPart.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!MatchesSinglePredicate(actualVer, token.Trim()))
                {
                    allAndMatch = false;
                    break;
                }
            }
            if (allAndMatch) return true;
        }
        return false;
    }

    private static bool MatchesSinglePredicate(string actualVer, string pred)
    {
        if (string.IsNullOrEmpty(pred) || pred == "*") return true;
        string op = "=";
        string target = pred;
        if (pred.StartsWith(">=") || pred.StartsWith("<=")) { op = pred[..2]; target = pred[2..]; }
        else if (pred.StartsWith(">") || pred.StartsWith("<") || pred.StartsWith("~") || pred.StartsWith("^") || pred.StartsWith("=")) { op = pred[..1]; target = pred[1..]; }
        target = target.Trim().TrimEnd('-'); // handles Fabric's '1.21-' exclusive syntax

        if (target.EndsWith(".x", StringComparison.OrdinalIgnoreCase) || target.EndsWith(".*"))
        {
            string prefix = target[..^1]; // e.g. "1.21."
            return actualVer.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || actualVer.Equals(prefix.TrimEnd('.'), StringComparison.OrdinalIgnoreCase);
        }

        int[] a = ParseVer(actualVer);
        int[] t = ParseVer(target);
        int cmp = CompareVer(a, t);
        return op switch
        {
            ">=" => cmp >= 0,
            "<=" => cmp <= 0,
            ">" => cmp > 0,
            "<" => cmp < 0,
            "~" => cmp >= 0 && a[0] == t[0] && a[1] == t[1],
            "^" => cmp >= 0 && a[0] == t[0],
            _ => cmp == 0,
        };
    }

    private static int[] ParseVer(string v)
    {
        var m = Regex.Matches(v ?? "", "\\d+");
        return new[]
        {
            m.Count > 0 ? int.Parse(m[0].Value) : 0,
            m.Count > 1 ? int.Parse(m[1].Value) : 0,
            m.Count > 2 ? int.Parse(m[2].Value) : 0,
        };
    }

    private static int CompareVer(int[] a, int[] b)
    {
        for (int i = 0; i < 3; i++)
            if (a[i] != b[i]) return a[i].CompareTo(b[i]);
        return 0;
    }

    private static string GetString(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}
