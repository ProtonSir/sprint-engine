using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SprintEngine;

public sealed class Account
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    /// <summary>"local" or "microsoft".</summary>
    [JsonPropertyName("type")]
    public string Type { get; set; } = "local";

    [JsonPropertyName("uuid")]
    public string Uuid { get; set; } = "";

    [JsonPropertyName("google_linked")]
    public bool GoogleLinked { get; set; }

    [JsonPropertyName("google_email")]
    public string GoogleEmail { get; set; } = "";

    /// <summary>Website session token (pw1...) from the web-relayed Google link. Used for the Friends hub API.</summary>
    [JsonPropertyName("website_token")]
    public string WebsiteToken { get; set; } = "";

    /// <summary>Preset name (crimson, obsidian, ...) or "custom" when a .png is stored.</summary>
    [JsonPropertyName("skin")]
    public string Skin { get; set; } = "crimson";

    [JsonPropertyName("skin_path")]
    public string SkinPath { get; set; } = "";

    /// <summary>Arms 3 pixels wide instead of 4. Null: a skin from before the launcher knew.</summary>
    [JsonPropertyName("skin_slim")]
    public bool? SkinSlim { get; set; }

    /// <summary>What the skin is called: a player name or the name of the uploaded file.</summary>
    [JsonPropertyName("skin_name")]
    public string SkinName { get; set; } = "";

    [JsonPropertyName("cape")]
    public string Cape { get; set; } = "obsidian";

    [JsonPropertyName("cape_path")]
    public string CapePath { get; set; } = "";

    /// <summary>Relative path under userfiles (for example "backgrounds/acc-1.png").</summary>
    [JsonPropertyName("custom_bg")]
    public string CustomBg { get; set; } = "";

    public string TypeLabel => Type == "microsoft" ? "Microsoft Account" : "Local Account";
}

public sealed class AccountsFile
{
    [JsonPropertyName("active_id")]
    public string ActiveId { get; set; } = "";

    [JsonPropertyName("accounts")]
    public List<Account> Accounts { get; set; } = new();
}

public sealed class AccountManager
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private static readonly string[] AllowedImageExtensions = { ".png", ".jpg", ".jpeg", ".webp" };
    private readonly object _lock = new();

    public AccountsFile Data { get; private set; } = new();

    public AccountManager()
    {
        Load();
    }

    public void Load()
    {
        try
        {
            if (File.Exists(AppPaths.AccountsPath))
            {
                AccountsFile? file = JsonSerializer.Deserialize<AccountsFile>(File.ReadAllText(AppPaths.AccountsPath), Options);
                if (file != null)
                {
                    file.Accounts ??= new List<Account>();
                    file.ActiveId ??= "";
                    foreach (Account a in file.Accounts)
                    {
                        a.Id ??= "";
                        a.Name ??= "";
                        a.Type = a.Type == "microsoft" ? "microsoft" : "local";
                        a.Uuid ??= "";
                        a.GoogleEmail ??= "";
                        a.WebsiteToken ??= "";
                        a.Skin ??= "crimson";
                        a.SkinPath ??= "";
                        a.Cape ??= "obsidian";
                        a.CapePath ??= "";
                        a.CustomBg ??= "";
                        // Test builds before the first release saved the offline UUID with its first bytes swapped.
                        if (a.Type == "local" && a.Uuid.Equals(SwappedOfflineUuid(a.Name), StringComparison.OrdinalIgnoreCase))
                            a.Uuid = OfflineUuid(a.Name);
                        UpgradeSkin(a);
                    }
                    Data = file;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Could not read accounts.json: " + ex.Message);
        }
    }

    /// <summary>A skin saved by an older launcher: find out how wide its arms are, and store it the way the game shows it.</summary>
    private static void UpgradeSkin(Account a)
    {
        if (a.Skin != "custom" || a.SkinSlim == true || string.IsNullOrWhiteSpace(a.SkinPath)) return;
        string file = Path.Combine(AppPaths.UserFilesDir, a.SkinPath.Split('?')[0].Replace('/', Path.DirectorySeparatorChar));
        try
        {
            if (!File.Exists(file)) return;
            byte[] png = File.ReadAllBytes(file);
            bool slim = SkinImage.LooksSlim(png);
            if (a.SkinSlim == null || slim) File.WriteAllBytes(file, SkinImage.Normalize(png));
            a.SkinSlim ??= slim;
        }
        catch (Exception ex)
        {
            Log.Warn("Skin of " + a.Name + " could not be read: " + ex.Message);
        }
    }

    public void Save()
    {
        lock (_lock)
        {
            Directory.CreateDirectory(AppPaths.Root);
            SafeFile.Write(AppPaths.AccountsPath, JsonSerializer.Serialize(Data, Options));
        }
    }

    public List<Account> List() => Data.Accounts;

    public Account? Active =>
        Data.Accounts.FirstOrDefault(a => a.Id == Data.ActiveId) ?? Data.Accounts.FirstOrDefault();

    /// <summary>Somebody who bought Minecraft is signed in. Local accounts only work beside such an account.</summary>
    public bool HasPremium => Data.Accounts.Any(a => a.Type == "microsoft");

    public Account? Find(string id) => Data.Accounts.FirstOrDefault(a => a.Id == id);

    public Account AddLocal(string name)
    {
        if (!UserName.IsValid(name))
            throw new InvalidOperationException("Username must be 3-16 letters, numbers or _.");
        if (Data.Accounts.Any(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("An account with this name already exists.");

        var account = new Account
        {
            Id = "acc-" + Guid.NewGuid().ToString("N")[..10],
            Name = name,
            Type = "local",
            Uuid = OfflineUuid(name),
        };
        Data.Accounts.Add(account);
        Data.ActiveId = account.Id;
        Save();
        Log.Info("Local account created: " + name);
        return account;
    }

    public async Task<Account> AddMicrosoftAsync(CancellationToken ct)
    {
        Log.Info("Microsoft sign-in started.");
        CmlLib.Core.Auth.MSession session;
        try
        {
            session = await PremiumCheck.Handler().AuthenticateInteractively().WaitAsync(ct);
        }
        catch (Exception ex) when (PremiumCheck.IsNotOwned(ex))
        {
            throw new InvalidOperationException(PremiumCheck.NotOwned, ex);
        }
        if (session == null || string.IsNullOrWhiteSpace(session.Username) || string.IsNullOrWhiteSpace(session.UUID))
            throw new InvalidOperationException("Microsoft sign-in did not return an account.");

        Account? existing = Data.Accounts.FirstOrDefault(a =>
            a.Type == "microsoft" && a.Uuid.Equals(session.UUID, StringComparison.OrdinalIgnoreCase));
        if (existing == null)
        {
            existing = new Account
            {
                Id = "acc-" + Guid.NewGuid().ToString("N")[..10],
                Name = session.Username,
                Type = "microsoft",
                Uuid = session.UUID,
                Skin = "custom",
            };
            Data.Accounts.Add(existing);
        }
        else
        {
            existing.Name = session.Username;
        }
        Data.ActiveId = existing.Id;
        Save();
        Log.Info("Microsoft account added: " + existing.Name);
        try
        {
            await DownloadMojangSkinAsync(existing);
        }
        catch (Exception ex)
        {
            Log.Warn("Could not download the Microsoft account skin: " + ex.Message);
        }
        return existing;
    }

    /// <summary>Takes over the skin a Microsoft account wears.</summary>
    private async Task DownloadMojangSkinAsync(Account account)
    {
        if (string.IsNullOrWhiteSpace(account.Uuid))
            return;
        PlayerSkin? skin = await PlayerSkins.GetAsync(account.Uuid);
        if (skin != null)
            SetCustomSkin(account.Id, skin.Png, skin.Slim, skin.Name);
    }

    public void SetActive(string id)
    {
        if (Find(id) == null)
            throw new InvalidOperationException("Account not found.");
        Data.ActiveId = id;
        Save();
    }

    public void Remove(string id)
    {
        Account? account = Find(id);
        if (account == null)
            return;
        Data.Accounts.Remove(account);
        if (Data.ActiveId == id)
            Data.ActiveId = Data.Accounts.FirstOrDefault()?.Id ?? "";
        Save();
        if (account.Type == "microsoft")
            _ = PremiumCheck.SignOutAsync(account);
        Log.Info("Account removed: " + account.Name);
    }

    public void MarkGoogleLinked(string id, string email, string websiteToken)
    {
        Account? account = Find(id) ?? throw new InvalidOperationException("Account not found.");
        account.GoogleLinked = true;
        account.GoogleEmail = email ?? "";
        account.WebsiteToken = websiteToken ?? "";
        Save();
        Log.Info("Account linked with Google: " + account.Name);
    }

    /// <summary>The player this Google account is linked to on the website: the game must start as exactly that player.</summary>
    public void SetUuid(string id, string uuid)
    {
        Account? account = Find(id);
        if (account == null || !Guid.TryParse(uuid, out Guid parsed) || account.Uuid.Equals(parsed.ToString(), StringComparison.OrdinalIgnoreCase))
            return;
        account.Uuid = parsed.ToString();
        Save();
        Log.Info("Player ID of " + account.Name + " now follows the linked website account.");
    }

    /// <summary>Name and ID as Mojang has them now: a player can change the name.</summary>
    public void SetPlayer(string id, string name, string uuid)
    {
        Account? account = Find(id);
        if (account == null || (account.Name == name && account.Uuid == uuid))
            return;
        account.Name = name;
        account.Uuid = uuid;
        Save();
    }

    public void UnlinkGoogle(string id)
    {
        Account? account = Find(id) ?? throw new InvalidOperationException("Account not found.");
        account.GoogleLinked = false;
        account.GoogleEmail = "";
        account.WebsiteToken = "";
        Save();
    }

    public void SetSkinPreset(string id, string skinId)
    {
        Account? account = Find(id) ?? throw new InvalidOperationException("Account not found.");
        account.Skin = skinId;
        account.SkinPath = "";
        account.SkinSlim = null;
        account.SkinName = "";
        Save();
    }

    public void SetCape(string id, string capeId)
    {
        Account? account = Find(id) ?? throw new InvalidOperationException("Account not found.");
        account.Cape = capeId;
        Save();
    }

    /// <summary>Validates and stores a custom 64x32 PNG cape for one account.</summary>
    public void SetCustomCape(string id, byte[] pngBytes)
    {
        Account? account = Find(id) ?? throw new InvalidOperationException("Account not found.");
        if (pngBytes.Length < 64 || pngBytes.Length > 2 * 1024 * 1024)
            throw new InvalidOperationException("Cape file size is not valid.");
        if (pngBytes[0] != 0x89 || pngBytes[1] != 0x50 || pngBytes[2] != 0x4E || pngBytes[3] != 0x47)
            throw new InvalidOperationException("Cape must be a PNG image.");
        using var ms = new MemoryStream(pngBytes);
        using var bmp = new System.Drawing.Bitmap(ms);
        bool sizeOk = (bmp.Width == 64 && bmp.Height == 32) || (bmp.Width == 128 && bmp.Height == 64);
        if (!sizeOk)
            throw new InvalidOperationException("Cape PNG must be 64x32 pixels.");

        Directory.CreateDirectory(AppPaths.CapesDir);
        string target = Path.Combine(AppPaths.CapesDir, account.Id + ".png");
        SafeFile.Write(target, pngBytes);
        account.Cape = "custom";
        account.CapePath = "capes/" + account.Id + ".png";
        Save();
        Log.Info("Custom cape saved for " + account.Name);
    }

    /// <summary>Validates and stores a custom 64x64 (or 64x32) PNG skin for one account.</summary>
    public void SetCustomSkin(string id, byte[] pngBytes, bool? slim = null, string name = "")
    {
        Account? account = Find(id) ?? throw new InvalidOperationException("Account not found.");
        if (pngBytes.Length < 64 || pngBytes.Length > 2 * 1024 * 1024)
            throw new InvalidOperationException("Skin file size is not valid.");
        if (pngBytes[0] != 0x89 || pngBytes[1] != 0x50 || pngBytes[2] != 0x4E || pngBytes[3] != 0x47)
            throw new InvalidOperationException("Skin must be a PNG image.");
        using var ms = new MemoryStream(pngBytes);
        using var bmp = new System.Drawing.Bitmap(ms);
        bool sizeOk = (bmp.Width == 64 && bmp.Height == 64) || (bmp.Width == 64 && bmp.Height == 32) || (bmp.Width == 128 && bmp.Height == 128);
        if (!sizeOk)
            throw new InvalidOperationException("Skin PNG must be 64x64 (or 64x32) pixels.");

        Directory.CreateDirectory(AppPaths.SkinsDir);
        string target = Path.Combine(AppPaths.SkinsDir, account.Id + ".png");
        SafeFile.Write(target, SkinImage.Normalize(pngBytes));
        account.Skin = "custom";
        account.SkinPath = "skins/" + account.Id + ".png";
        account.SkinSlim = slim ?? SkinImage.LooksSlim(pngBytes);
        account.SkinName = name;
        Save();
        Log.Info("Custom skin saved for " + account.Name);
    }

    public void SetSkinSlim(string id, bool slim)
    {
        Account? account = Find(id) ?? throw new InvalidOperationException("Account not found.");
        account.SkinSlim = slim;
        UpgradeSkin(account);
        Save();
    }

    public void SetCustomBackground(string id, byte[] bytes, string extension)
    {
        Account? account = Find(id) ?? throw new InvalidOperationException("Account not found.");
        extension = extension.ToLowerInvariant();
        if (!AllowedImageExtensions.Contains(extension))
            extension = ".png";
        if (bytes.Length < 16 || bytes.Length > 15 * 1024 * 1024)
            throw new InvalidOperationException("Background image size is not valid.");
        Directory.CreateDirectory(AppPaths.BackgroundsDir);
        string fileName = account.Id + extension;
        string target = Path.Combine(AppPaths.BackgroundsDir, fileName);
        SafeFile.Write(target, bytes);
        account.CustomBg = "backgrounds/" + fileName + "?v=" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Save();
        Log.Info("Custom background saved for " + account.Name);
    }

    public void ClearCustomBackground(string id)
    {
        Account? account = Find(id) ?? throw new InvalidOperationException("Account not found.");
        account.CustomBg = "";
        Save();
    }

    /// <summary>Java-style offline UUID (same as UUID.nameUUIDFromBytes("OfflinePlayer:" + name)).</summary>
    public static string OfflineUuid(string name) => new Guid(OfflineUuidBytes(name), bigEndian: true).ToString();

    private static string SwappedOfflineUuid(string name) => new Guid(OfflineUuidBytes(name)).ToString();

    private static byte[] OfflineUuidBytes(string name)
    {
        byte[] input = Encoding.UTF8.GetBytes("OfflinePlayer:" + name);
        byte[] hash = MD5.HashData(input);
        hash[6] = (byte)((hash[6] & 0x0F) | 0x30);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return hash;
    }
}
