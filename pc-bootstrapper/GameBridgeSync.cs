using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SprintEngine;

/// <summary>
/// Parts 5 & 6: Unified Launcher <-> Minecraft Instance Bridge.
/// 1. Syncs active account's Skin from Launcher Looks Editor into <gameDir>/practicebots/skins/
///    (active_skin.png + <username>.png + skin_config.json matching SkinManager.java).
/// 2. Syncs Website/Google linked session into <gameDir>/practicebots/accounts/<key>/online_config.json
///    matching OnlineConfig.java + AccountStore.java so players never have to link twice.
/// 3. Writes signed Phase B handshake (<gameDir>/practicebots/launcher_session.json) with HMAC-SHA256
///    proving launch came from the launcher with verified Green mod scan status.
/// </summary>
public static class GameBridgeSync
{
    private static readonly JsonSerializerOptions PrettyJson = new() { WriteIndented = true };
    // Set at build time (HandshakeKey in SprintEngine.csproj), so it is not part of the public source.
    private static readonly byte[] HandshakeKey = Encoding.UTF8.GetBytes(
        typeof(GameBridgeSync).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .Cast<System.Reflection.AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "HandshakeKey")?.Value ?? "dev");

    public static void SyncBeforeLaunch(string gameDir, Account account, ManagedState managed, ModSecurityReport security)
    {
        try { SyncSkinToGame(gameDir, account); }
        catch (Exception ex) { Log.Warn("GameBridgeSync skin sync skipped: " + ex.Message); }

        try { SyncAccountToGame(gameDir, account); }
        catch (Exception ex) { Log.Warn("GameBridgeSync account sync skipped: " + ex.Message); }

        try { WriteSignedSessionHandshake(gameDir, account, managed, security); }
        catch (Exception ex) { Log.Warn("GameBridgeSync handshake write skipped: " + ex.Message); }
    }

    public static void SyncSkinToGame(string gameDir, Account account)
    {
        string? sourcePng = ResolveAccountSkinPng(account);
        if (string.IsNullOrWhiteSpace(sourcePng) || !File.Exists(sourcePng))
            return;

        string skinsDir = Path.Combine(gameDir, "practicebots", "skins");
        Directory.CreateDirectory(skinsDir);

        string safeUser = Regex.Replace(account.Name ?? "player", "[^a-zA-Z0-9_]", "_");
        string activeDst = Path.Combine(skinsDir, "active_skin.png");
        string presetDst = Path.Combine(skinsDir, safeUser + ".png");

        File.Copy(sourcePng, activeDst, overwrite: true);
        File.Copy(sourcePng, presetDst, overwrite: true);

        string cfgPath = Path.Combine(skinsDir, "skin_config.json");
        JsonObject cfg;
        try
        {
            cfg = File.Exists(cfgPath)
                ? (JsonNode.Parse(File.ReadAllText(cfgPath)) as JsonObject ?? new JsonObject())
                : new JsonObject();
        }
        catch { cfg = new JsonObject(); }

        cfg["customSkinEnabled"] = true;
        cfg["activePresetName"] = safeUser + ".png";
        cfg["activeSkinPath"] = "";
        if (!cfg.ContainsKey("showArmor")) cfg["showArmor"] = true;
        if (!cfg.ContainsKey("slimArms")) cfg["slimArms"] = false;

        WriteAtomic(cfgPath, cfg.ToJsonString(PrettyJson));
        Log.Info($"GameBridgeSync: synced launcher skin for '{account.Name}' -> {activeDst}");
    }

    public static void SyncAccountToGame(string gameDir, Account account)
    {
        string key = AccountStoreKey(account.Uuid, account.Name);
        string accountDir = Path.Combine(gameDir, "practicebots", "accounts", key);
        string onlineCfgPath = Path.Combine(accountDir, "online_config.json");
        if (!account.GoogleLinked || string.IsNullOrWhiteSpace(account.WebsiteToken))
        {
            // Unlinked in the launcher: the game must not stay signed in either (its cached stats are kept).
            if (File.Exists(onlineCfgPath) && JsonNode.Parse(File.ReadAllText(onlineCfgPath)) is JsonObject old
                && old["launcherLinked"]?.GetValue<bool>() == true)
            {
                old["launcherLinked"] = false;
                foreach (string field in new[] { "launcherEmail", "launcherWebsiteToken", "playerToken", "linkedPlayerUuid", "linkedPlayerName" })
                    old[field] = "";
                WriteAtomic(onlineCfgPath, old.ToJsonString(PrettyJson));
            }
            return;
        }
        Directory.CreateDirectory(accountDir);

        JsonObject obj;
        try
        {
            obj = File.Exists(onlineCfgPath)
                ? (JsonNode.Parse(File.ReadAllText(onlineCfgPath)) as JsonObject ?? new JsonObject())
                : new JsonObject();
        }
        catch { obj = new JsonObject(); }

        // Only populate launcher-linked fields without clobbering existing cached stats/streaks.
        obj["linkedPlayerUuid"] = account.Uuid;
        obj["linkedPlayerName"] = account.Name;
        obj["launcherLinked"] = true;
        obj["launcherEmail"] = account.GoogleEmail ?? "";
        obj["launcherWebsiteToken"] = account.WebsiteToken;

        WriteAtomic(onlineCfgPath, obj.ToJsonString(PrettyJson));
        Log.Info($"GameBridgeSync: synced Google-linked session for '{account.Name}' -> accounts/{key}/online_config.json");
    }

    public static void WriteSignedSessionHandshake(string gameDir, Account account, ManagedState managed, ModSecurityReport security)
    {
        string pbDir = Path.Combine(gameDir, "practicebots");
        Directory.CreateDirectory(pbDir);

        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        long expiresMs = nowMs + (12L * 60L * 60L * 1000L);
        string bucket = security.OverallBucket;
        bool ranked = security.RankedEligible && !security.LaunchBlocked;
        int pid = Environment.ProcessId;

        string payload = $"{account.Name}|{account.Uuid}|{managed.PackVersion}|{bucket}|{(ranked ? "1" : "0")}|{nowMs}|{expiresMs}|{pid}";
        string sig = ComputeHmac(payload);

        var doc = new
        {
            version = 1,
            launcher = "PvPPractice", // file format value, not the display name
            username = account.Name,
            uuid = account.Uuid,
            pack_version = managed.PackVersion,
            scan_bucket = bucket,
            ranked_eligible = ranked,
            yellow_mods = security.YellowMods.Select(m => m.FileName).ToArray(),
            issued_at_ms = nowMs,
            expires_at_ms = expiresMs,
            watchdog_pid = pid,
            revoke_reason = "",
            hmac_sha256 = sig,
        };

        string path = Path.Combine(pbDir, "launcher_session.json");
        WriteAtomic(path, JsonSerializer.Serialize(doc, PrettyJson));
        Log.Info($"GameBridgeSync: wrote signed launcher_session.json (bucket={bucket}, ranked={ranked}).");
    }

    public static void RevokeRankedSession(string gameDir, string reason)
    {
        try
        {
            string path = Path.Combine(gameDir, "practicebots", "launcher_session.json");
            if (!File.Exists(path)) return;
            var obj = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
            if (obj == null) return;
            obj["ranked_eligible"] = false;
            obj["scan_bucket"] = "red";
            obj["revoke_reason"] = reason;
            obj["hmac_sha256"] = "REVOKED";
            WriteAtomic(path, obj.ToJsonString(PrettyJson));
        }
        catch { }
    }

    private static string? ResolveAccountSkinPng(Account account)
    {
        if (!string.IsNullOrWhiteSpace(account.SkinPath))
        {
            string clean = account.SkinPath.Split('?')[0].Replace('/', Path.DirectorySeparatorChar);
            string full = Path.IsPathRooted(clean)
                ? clean
                : Path.Combine(AppPaths.UserFilesDir, clean);
            if (File.Exists(full)) return full;
        }
        // Fallback for bundled crimson/protonsir preset skin
        if (string.Equals(account.Skin, "crimson", StringComparison.OrdinalIgnoreCase))
        {
            string bundled = Path.Combine(AppPaths.WebDir, "skins", "protonsir.png");
            if (File.Exists(bundled)) return bundled;
        }
        return null;
    }

    private static string AccountStoreKey(string? uuid, string? name)
    {
        string cleanUuid = (uuid ?? "").Replace("-", "").ToLowerInvariant();
        if (Regex.IsMatch(cleanUuid, "^[0-9a-f]{32}$"))
            return cleanUuid;
        string safeName = string.IsNullOrWhiteSpace(name) ? "server" : name.ToLowerInvariant();
        return "name-" + Regex.Replace(safeName, "[^a-z0-9_]", "_");
    }

    private static string ComputeHmac(string data)
    {
        using var hmac = new HMACSHA256(HandshakeKey);
        byte[] hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(data));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static void WriteAtomic(string path, string content)
    {
        string temp = path + ".tmp";
        File.WriteAllText(temp, content, Encoding.UTF8);
        File.Move(temp, path, true);
    }
}
