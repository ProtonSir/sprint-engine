using System.Text.Json;
using System.Text.Json.Serialization;

namespace SprintEngine;

public sealed class LeaderboardEntry
{
    public int Rank { get; set; }
    public string Name { get; set; } = "";
    public string Uuid { get; set; } = "";
    public string Skin { get; set; } = "";
    public int Points { get; set; }
    public string Tier { get; set; } = "";
    public int Streak { get; set; }
    public int Wins { get; set; }
    public int Losses { get; set; }
}

public sealed class LeaderboardData
{
    public string Filter { get; set; } = "overall";
    public string SeasonName { get; set; } = "";
    public string Status { get; set; } = "offline";
    public List<LeaderboardEntry> Entries { get; set; } = new();
    public long FetchedAtMs { get; set; }
    public bool FromCache { get; set; }
}

public sealed class ModeRank
{
    public string Mode { get; set; } = "";
    public int Tier { get; set; }
    public string TierName { get; set; } = "";
    public int Points { get; set; }
    public int Wins { get; set; }
    public int Losses { get; set; }
    public int Rank { get; set; }
    public bool Played { get; set; }
}

public sealed class PlayerStanding
{
    public string Name { get; set; } = "";
    public string Uuid { get; set; } = "";
    public string Skin { get; set; } = "";
    public int Rank { get; set; }
    public int Points { get; set; }
    public string Tier { get; set; } = "";
    public int Streak { get; set; }
    public int PointsToNext { get; set; }
    public List<ModeRank> Modes { get; set; } = new();
}

public sealed class FriendEntry
{
    public string Name { get; set; } = "";
    public string Uuid { get; set; } = "";
    public string Skin { get; set; } = "";
    public int Points { get; set; }
    public string Tier { get; set; } = "";
    public int Streak { get; set; }
}

public sealed class FriendRequestEntry
{
    public string Name { get; set; } = "";
    public int Points { get; set; }
    public string Tier { get; set; } = "";
}

public sealed class FriendsData
{
    public string Status { get; set; } = "offline";
    public string Message { get; set; } = "";
    public List<FriendEntry> Friends { get; set; } = new();
    public List<FriendRequestEntry> Requests { get; set; } = new();
}

/// <summary>
/// Reads the Cloudflare-cached leaderboard JSON. Data is cached in memory for 5 minutes;
/// switching between Leaderboard, My Profile and Friends uses the cache with no new requests.
/// </summary>
public sealed class WebsiteSyncService
{
    public const string ApiBase = "https://pvp-practice-api.protonsir.workers.dev";
    public const string PagesBase = "https://pvp-practice.pages.dev";
    private static readonly TimeSpan CacheTime = TimeSpan.FromMinutes(5);
    private static readonly string DiskCachePath = Path.Combine(AppPaths.Root, "tmp", "website-sync-cache.json");

    private sealed class DiskCacheEntry<T>
    {
        public long CachedAtUtcMs { get; set; }
        public T? Data { get; set; }
    }

    private sealed class DiskCacheFile
    {
        public Dictionary<string, DiskCacheEntry<LeaderboardData>> Boards { get; set; } = new();
        public Dictionary<string, DiskCacheEntry<PlayerStanding>> Players { get; set; } = new();
    }

    private readonly object _lock = new();
    private readonly Dictionary<string, (DateTime At, LeaderboardData Data)> _boards = new();
    private readonly Dictionary<string, (DateTime At, PlayerStanding? Data)> _players = new();
    private readonly Dictionary<string, (DateTime At, FriendsData Data)> _friends = new();

    /// <summary>The UUID this website account is linked to, or null: not linked yet, linked to another name, or no answer in 4 seconds.</summary>
    public async Task<string?> GetLinkedPlayerUuidAsync(string websiteToken, string playerName, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, ApiBase + "/api/account/me");
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", websiteToken);
            using HttpResponseMessage response = await Net.Client.SendAsync(request, limit.Token);
            if (!response.IsSuccessStatusCode)
            {
                Log.Warn("Linked player check: HTTP " + (int)response.StatusCode);
                return null;
            }
            using JsonDocument doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(limit.Token));
            JsonElement account = doc.RootElement.GetProperty("account");
            bool linked = account.TryGetProperty("linked", out JsonElement l) && l.ValueKind == JsonValueKind.True;
            string? ign = account.TryGetProperty("ign", out JsonElement i) ? i.GetString() : null;
            string? uuid = account.TryGetProperty("playerUuid", out JsonElement u) ? u.GetString() : null;
            return linked && playerName.Equals(ign, StringComparison.OrdinalIgnoreCase) ? uuid : null;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Log.Warn("Linked player check skipped: " + ex.Message);
            return null;
        }
    }

    public WebsiteSyncService()
    {
        LoadDiskCache();
    }

    private void LoadDiskCache()
    {
        try
        {
            if (!File.Exists(DiskCachePath)) return;
            var file = JsonSerializer.Deserialize<DiskCacheFile>(File.ReadAllText(DiskCachePath));
            if (file == null) return;
            DateTime now = DateTime.UtcNow;
            lock (_lock)
            {
                foreach (var kv in file.Boards)
                {
                    if (kv.Value?.Data == null) continue;
                    DateTime at = DateTimeOffset.FromUnixTimeMilliseconds(kv.Value.CachedAtUtcMs).UtcDateTime;
                    if (now - at < CacheTime)
                    {
                        kv.Value.Data.FromCache = true;
                        _boards[kv.Key] = (at, kv.Value.Data);
                    }
                }
                foreach (var kv in file.Players)
                {
                    if (kv.Value == null) continue;
                    DateTime at = DateTimeOffset.FromUnixTimeMilliseconds(kv.Value.CachedAtUtcMs).UtcDateTime;
                    if (now - at < CacheTime)
                        _players[kv.Key] = (at, kv.Value.Data);
                }
            }
        }
        catch { }
    }

    private void SaveDiskCacheLocked()
    {
        try
        {
            DateTime now = DateTime.UtcNow;
            var file = new DiskCacheFile();
            foreach (var kv in _boards)
            {
                if (now - kv.Value.At < CacheTime)
                    file.Boards[kv.Key] = new DiskCacheEntry<LeaderboardData>
                    {
                        CachedAtUtcMs = new DateTimeOffset(kv.Value.At, TimeSpan.Zero).ToUnixTimeMilliseconds(),
                        Data = kv.Value.Data,
                    };
            }
            foreach (var kv in _players)
            {
                if (now - kv.Value.At < CacheTime)
                    file.Players[kv.Key] = new DiskCacheEntry<PlayerStanding>
                    {
                        CachedAtUtcMs = new DateTimeOffset(kv.Value.At, TimeSpan.Zero).ToUnixTimeMilliseconds(),
                        Data = kv.Value.Data,
                    };
            }
            Directory.CreateDirectory(Path.GetDirectoryName(DiskCachePath)!);
            string tmp = DiskCachePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(file));
            File.Move(tmp, DiskCachePath, true);
        }
        catch { }
    }

    public async Task<LeaderboardData> GetLeaderboardAsync(string filter, CancellationToken ct)
    {
        filter = filter is "today" or "weekly" ? filter : "overall";
        lock (_lock)
        {
            if (_boards.TryGetValue(filter, out var hit) && DateTime.UtcNow - hit.At < CacheTime)
            {
                hit.Data.FromCache = true;
                return hit.Data;
            }
        }

        LeaderboardData? fresh = await FetchBoardAsync(filter, ct);
        lock (_lock)
        {
            if (fresh != null)
            {
                _boards[filter] = (DateTime.UtcNow, fresh);
                SaveDiskCacheLocked();
                return fresh;
            }
            if (_boards.TryGetValue(filter, out var stale))
            {
                stale.Data.FromCache = true;
                return stale.Data;
            }
        }

        return new LeaderboardData
        {
            Filter = filter,
            Status = "offline",
            FetchedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        };
    }

    private async Task<LeaderboardData?> FetchBoardAsync(string filter, CancellationToken ct)
    {
        string query = "board=" + Uri.EscapeDataString(filter) + "&mode=overall";
        string[] urls =
        {
            ApiBase + "/api/leaderboard?" + query,
            PagesBase + "/api/leaderboard?" + query,
        };

        foreach (string url in urls)
        {
            try
            {
                using var cts = Net.WithTimeout(TimeSpan.FromSeconds(15), ct);
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.TryAddWithoutValidation("Origin", PagesBase);
                request.Headers.TryAddWithoutValidation("Referer", PagesBase + "/");
                using HttpResponseMessage response = await Net.Client.SendAsync(request, cts.Token);
                string contentType = response.Content.Headers.ContentType?.MediaType ?? "";
                if (!response.IsSuccessStatusCode || !contentType.Contains("json", StringComparison.OrdinalIgnoreCase))
                {
                    Log.Warn($"Leaderboard endpoint returned HTTP {(int)response.StatusCode} ({contentType}): {url}");
                    continue;
                }
                string json = await response.Content.ReadAsStringAsync(cts.Token);
                using JsonDocument doc = JsonDocument.Parse(json);
                JsonElement root = doc.RootElement;
                var data = new LeaderboardData
                {
                    Filter = filter,
                    Status = "ok",
                    FetchedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                };
                if (root.TryGetProperty("season", out JsonElement season) && season.TryGetProperty("name", out JsonElement seasonName))
                    data.SeasonName = seasonName.GetString() ?? "";
                if (root.TryGetProperty("entries", out JsonElement entries) && entries.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement e in entries.EnumerateArray())
                    {
                        data.Entries.Add(new LeaderboardEntry
                        {
                            Rank = GetInt(e, "rank"),
                            Name = GetString(e, "playerName"),
                            Uuid = GetString(e, "playerUuid"),
                            Skin = GetString(e, "skin"),
                            Points = GetInt(e, "points"),
                            Tier = GetString(e, "tierName"),
                            Streak = GetInt(e, "currentStreak"),
                            Wins = GetInt(e, "wins"),
                            Losses = GetInt(e, "losses"),
                        });
                    }
                }
                Log.Info($"Leaderboard '{filter}' loaded: {data.Entries.Count} entries from {url}");
                return data;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                Log.Warn($"Leaderboard fetch failed ({url}): {ex.Message}");
            }
        }
        return null;
    }

    /// <summary>Looks up one player's global standing (cached 5 minutes). Returns null when the player is unknown.</summary>
    public async Task<PlayerStanding?> GetPlayerAsync(string ign, CancellationToken ct)
    {
        if (!UserName.IsValid(ign))
            return null;
        string key = ign.ToLowerInvariant();
        lock (_lock)
        {
            if (_players.TryGetValue(key, out var hit) && DateTime.UtcNow - hit.At < CacheTime)
                return hit.Data;
        }

        PlayerStanding? standing = null;
        try
        {
            using var cts = Net.WithTimeout(TimeSpan.FromSeconds(15), ct);
            string url = ApiBase + "/api/player/" + Uri.EscapeDataString(ign);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("Origin", PagesBase);
            using HttpResponseMessage response = await Net.Client.SendAsync(request, cts.Token);
            if (response.IsSuccessStatusCode)
            {
                string json = await response.Content.ReadAsStringAsync(cts.Token);
                using JsonDocument doc = JsonDocument.Parse(json);
                JsonElement e = doc.RootElement;
                standing = new PlayerStanding
                {
                    Name = GetString(e, "playerName"),
                    Uuid = GetString(e, "playerUuid"),
                    Skin = GetString(e, "skin"),
                    Rank = GetInt(e, "overallRank"),
                    Points = GetInt(e, "overallPoints"),
                    Tier = GetString(e, "overallRankName"),
                    Streak = GetInt(e, "currentStreak"),
                    PointsToNext = GetInt(e, "pointsToNextRank"),
                };
                // Per-mode MCTiers ranks come from the same cached player JSON (no extra requests).
                if (e.TryGetProperty("modes", out JsonElement modes) && modes.ValueKind == JsonValueKind.Object)
                {
                    foreach (JsonProperty prop in modes.EnumerateObject())
                    {
                        JsonElement m = prop.Value;
                        if (m.ValueKind != JsonValueKind.Object)
                            continue;
                        int pts = GetInt(m, "points");
                        int wins = GetInt(m, "wins");
                        int losses = GetInt(m, "losses");
                        string modeId = GetString(m, "mode");
                        standing.Modes.Add(new ModeRank
                        {
                            Mode = string.IsNullOrWhiteSpace(modeId) ? prop.Name : modeId,
                            Tier = GetInt(m, "tier"),
                            TierName = GetString(m, "tierName"),
                            Points = pts,
                            Wins = wins,
                            Losses = losses,
                            Rank = GetInt(m, "rank"),
                            Played = pts > 0 || wins + losses > 0,
                        });
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            Log.Warn("Player standing fetch failed: " + ex.Message);
        }

        lock (_lock)
        {
            _players[key] = (DateTime.UtcNow, standing);
            SaveDiskCacheLocked();
        }
        return standing;
    }

    /// <summary>
    /// Friends and incoming requests from the website social hub (GET /api/social/hub) with the
    /// website session token (Bearer). Cached in memory for 5 minutes per token.
    /// </summary>
    public async Task<FriendsData> GetFriendsAsync(string websiteToken, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(websiteToken))
            return new FriendsData { Status = "not_linked", Message = "Link with Google to sync Friends from pvp-practice.pages.dev." };
        lock (_lock)
        {
            if (_friends.TryGetValue(websiteToken, out var hit) && DateTime.UtcNow - hit.At < CacheTime)
                return hit.Data;
        }

        FriendsData? fresh = await FetchFriendsAsync(websiteToken, ct);
        if (fresh != null)
        {
            lock (_lock) { _friends[websiteToken] = (DateTime.UtcNow, fresh); }
            return fresh;
        }
        lock (_lock)
        {
            if (_friends.TryGetValue(websiteToken, out var stale))
                return stale.Data;
        }
        return new FriendsData { Status = "offline", Message = "The website could not be reached right now. Friends will load again when it is online." };
    }

    private async Task<FriendsData?> FetchFriendsAsync(string websiteToken, CancellationToken ct)
    {
        string url = ApiBase + "/api/social/hub";
        try
        {
            using var cts = Net.WithTimeout(TimeSpan.FromSeconds(15), ct);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + websiteToken);
            request.Headers.TryAddWithoutValidation("Origin", PagesBase);
            request.Headers.TryAddWithoutValidation("Referer", PagesBase + "/");
            using HttpResponseMessage response = await Net.Client.SendAsync(request, cts.Token);
            string body = await response.Content.ReadAsStringAsync(cts.Token);

            if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
            {
                Log.Warn("Friends hub: website session token was rejected (401).");
                return new FriendsData { Status = "unauthorized", Message = "The website session has expired. Click Unlink, then Link with Google again to reload Friends." };
            }
            if (response.StatusCode == System.Net.HttpStatusCode.Forbidden && body.Contains("link_required", StringComparison.OrdinalIgnoreCase))
            {
                Log.Info("Friends hub: the website account has no linked Minecraft IGN yet (403 link_required).");
                return new FriendsData
                {
                    Status = "link_required",
                    Message = "This Google account has no linked Minecraft IGN on the website yet. Open pvp-practice.pages.dev once, sign in and type the 6-letter code from the game. Then Friends loads here.",
                };
            }
            if (!response.IsSuccessStatusCode)
            {
                Log.Warn($"Friends hub returned HTTP {(int)response.StatusCode}: {url}");
                return new FriendsData { Status = "error", Message = "Friends could not be loaded (HTTP " + (int)response.StatusCode + ")." };
            }

            using JsonDocument doc = JsonDocument.Parse(body);
            JsonElement root = doc.RootElement;
            var data = new FriendsData { Status = "ok" };
            if (root.TryGetProperty("friends", out JsonElement friends) && friends.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement f in friends.EnumerateArray())
                {
                    data.Friends.Add(new FriendEntry
                    {
                        Name = GetString(f, "playerName"),
                        Uuid = GetString(f, "playerUuid"),
                        Skin = GetString(f, "skin"),
                        Points = GetInt(f, "overallPoints"),
                        Tier = GetString(f, "overallRankName"),
                        Streak = GetInt(f, "currentStreak"),
                    });
                }
            }
            if (root.TryGetProperty("incoming", out JsonElement incoming) && incoming.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement r in incoming.EnumerateArray())
                {
                    data.Requests.Add(new FriendRequestEntry
                    {
                        Name = GetString(r, "playerName"),
                        Points = GetInt(r, "overallPoints"),
                        Tier = GetString(r, "overallRankName"),
                    });
                }
            }
            Log.Info($"Friends hub loaded: {data.Friends.Count} friends, {data.Requests.Count} requests from {url}");
            return data;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            Log.Warn($"Friends hub fetch failed ({url}): {ex.Message}");
            return null;
        }
    }

    private static string GetString(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static int GetInt(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out JsonElement v))
            return 0;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int i))
            return i;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d))
            return (int)Math.Round(d);
        return 0;
    }
}
