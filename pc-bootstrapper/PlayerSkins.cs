using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Imaging;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SprintEngine;

public sealed record PlayerSkin(string Name, bool Slim, byte[] Png);

/// <summary>
/// The skin a player wears, from Mojang: the only source that also says whether the arms are slim (3 pixels) or wide (4).
/// Answers are kept for a day, so the gallery opens at once and also works without internet.
/// </summary>
public static class PlayerSkins
{
    private static readonly TimeSpan KeepFor = TimeSpan.FromDays(1);
    private static readonly SemaphoreSlim Gate = new(6);
    private static readonly ConcurrentDictionary<string, Lazy<Task<PlayerSkin?>>> Loaded = new();

    private static string CacheDir => Path.Combine(AppPaths.TmpDir, "skins");

    /// <summary>
    /// By player name or 32-digit UUID. Null when there is no such player or the player has no own skin.
    /// Pictures of the gallery wait in a line of 6; a skin somebody asked for does not.
    /// </summary>
    public static async Task<PlayerSkin?> GetAsync(string player, bool forGallery = false)
    {
        string key = (player ?? "").Trim().Replace("-", "").ToLowerInvariant();
        if (!Regex.IsMatch(key, "^[a-z0-9_]{1,32}$")) return null;
        string request = forGallery ? key + " gallery" : key;
        Lazy<Task<PlayerSkin?>> entry = Loaded.GetOrAdd(request, _ => new Lazy<Task<PlayerSkin?>>(() => LoadAsync(key, forGallery)));
        try
        {
            return await entry.Value;
        }
        catch
        {
            Loaded.TryRemove(request, out _); // no answer: ask again next time
            throw;
        }
    }

    private static async Task<PlayerSkin?> LoadAsync(string key, bool forGallery)
    {
        // This player has no Minecraft account; the skin comes with the launcher.
        string own = Path.Combine(AppPaths.WebDir, "skins", key + ".png");
        if (File.Exists(own))
        {
            byte[] raw = await File.ReadAllBytesAsync(own);
            return new PlayerSkin("ProtonSir", SkinImage.LooksSlim(raw), SkinImage.Normalize(raw));
        }

        string file = Path.Combine(CacheDir, key + ".json");
        PlayerSkin? kept = null;
        try
        {
            if (File.Exists(file)) kept = JsonSerializer.Deserialize<PlayerSkin>(await File.ReadAllTextAsync(file));
            if (kept != null) kept = kept with { Png = SkinImage.Normalize(kept.Png) }; // it may be from an older launcher
            if (kept != null && DateTime.UtcNow - File.GetLastWriteTimeUtc(file) < KeepFor) return kept;
        }
        catch (Exception ex)
        {
            Log.Warn("Kept skin of " + key + " could not be read: " + ex.Message);
        }

        if (forGallery) await Gate.WaitAsync();
        try
        {
            PlayerSkin? skin = await FetchAsync(key);
            if (skin != null)
            {
                Directory.CreateDirectory(CacheDir);
                SafeFile.Write(file, JsonSerializer.Serialize(skin));
            }
            return skin;
        }
        catch (Exception ex) when (kept != null)
        {
            Log.Warn("Skin of " + key + " could not be refreshed: " + ex.Message);
            return kept;
        }
        finally
        {
            if (forGallery) Gate.Release();
        }
    }

    private static async Task<PlayerSkin?> FetchAsync(string key)
    {
        using var cts = Net.WithTimeout(TimeSpan.FromSeconds(15), CancellationToken.None);
        string id = key;
        if (!Regex.IsMatch(key, "^[0-9a-f]{32}$"))
        {
            string? found = await ReadAsync("https://api.minecraftservices.com/minecraft/profile/lookup/name/" + key, cts.Token);
            if (found == null) return null;
            using JsonDocument player = JsonDocument.Parse(found);
            id = player.RootElement.GetProperty("id").GetString() ?? "";
        }

        string? answer = await ReadAsync("https://sessionserver.mojang.com/session/minecraft/profile/" + id, cts.Token);
        if (answer == null) return null;
        using JsonDocument profile = JsonDocument.Parse(answer);
        string name = profile.RootElement.GetProperty("name").GetString() ?? key;
        foreach (JsonElement property in profile.RootElement.GetProperty("properties").EnumerateArray())
        {
            if (property.GetProperty("name").GetString() != "textures") continue;
            using JsonDocument textures = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(property.GetProperty("value").GetString() ?? "")));
            if (!textures.RootElement.GetProperty("textures").TryGetProperty("SKIN", out JsonElement skin)) return null;
            string url = (skin.GetProperty("url").GetString() ?? "").Replace("http://", "https://");
            if (!url.StartsWith("https://textures.minecraft.net/", StringComparison.Ordinal)) return null;
            bool slim = skin.TryGetProperty("metadata", out JsonElement meta) && meta.TryGetProperty("model", out JsonElement model) && model.GetString() == "slim";
            return new PlayerSkin(name, slim, SkinImage.Normalize(await Net.Client.GetByteArrayAsync(url, cts.Token)));
        }
        return null;
    }

    /// <summary>The answer, or null when Mojang says there is no such player.</summary>
    private static async Task<string?> ReadAsync(string url, CancellationToken ct)
    {
        using HttpResponseMessage response = await Net.Client.GetAsync(url, ct);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.NoContent or HttpStatusCode.BadRequest) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(ct);
    }
}

public static class SkinImage
{
    /// <summary>
    /// What Minecraft does with a downloaded skin: an old 64x32 skin becomes 64x64 (left arm and leg are mirrored), and the
    /// body itself has no see-through pixels. Without this such a skin has holes in the game. LooksSlim must be asked before.
    /// </summary>
    public static byte[] Normalize(byte[] png)
    {
        using var input = new MemoryStream(png);
        using var source = new Bitmap(input);
        if (source.Width != 64 || source.Height is not (32 or 64)) return png;
        bool old = source.Height == 32;
        using var skin = new Bitmap(64, 64, PixelFormat.Format32bppArgb);
        for (int y = 0; y < source.Height; y++)
            for (int x = 0; x < 64; x++)
                skin.SetPixel(x, y, source.GetPixel(x, y));

        if (old)
        {
            foreach (var (x, y, dx, dy, w, h) in new[]
            {
                (4, 16, 20, 48, 4, 4), (8, 16, 24, 48, 4, 4), (0, 20, 24, 52, 4, 12), (4, 20, 20, 52, 4, 12), (8, 20, 16, 52, 4, 12), (12, 20, 28, 52, 4, 12),
                (44, 16, 36, 48, 4, 4), (48, 16, 40, 48, 4, 4), (40, 20, 40, 52, 4, 12), (44, 20, 36, 52, 4, 12), (48, 20, 32, 52, 4, 12), (52, 20, 44, 52, 4, 12),
            })
                for (int j = 0; j < h; j++)
                    for (int i = 0; i < w; i++)
                        skin.SetPixel(dx + w - 1 - i, dy + j, skin.GetPixel(x + i, y + j));
            // A hat layer without a single see-through pixel was never meant to be a hat.
            if (!Any(skin, 32, 0, 64, 32, c => c.A < 128)) Change(skin, 32, 0, 64, 16, c => Color.FromArgb(0, c));
        }
        Change(skin, 0, 0, 32, 16, c => Color.FromArgb(255, c));
        Change(skin, 0, 16, 64, 32, c => Color.FromArgb(255, c));
        Change(skin, 16, 48, 48, 64, c => Color.FromArgb(255, c));

        // With wide arms, the columns a slim skin does not use are the back of the arms: they get the color beside them.
        if (LooksSlim(png))
            foreach (var (x, y, h) in new[] { (54, 20, 12), (50, 16, 4), (46, 52, 12), (42, 48, 4), (54, 36, 12), (50, 32, 4), (62, 52, 12), (58, 48, 4) })
                for (int j = y; j < y + h; j++)
                    for (int i = x; i < x + 2; i++)
                        skin.SetPixel(i, j, skin.GetPixel(x - 1, j));

        using var output = new MemoryStream();
        skin.Save(output, ImageFormat.Png);
        return output.ToArray();
    }

    /// <summary>
    /// A skin file does not say how wide its arms are. A slim skin leaves two columns beside each arm unused: empty, one
    /// plain black or white, or with what is left of Steve's arm. Look at the file as it is, before Normalize.
    /// </summary>
    public static bool LooksSlim(byte[] png)
    {
        using var input = new MemoryStream(png);
        using var skin = new Bitmap(input);
        if (skin.Width != 64 || skin.Height != 64) return false;
        var steve = new HashSet<int> { Rgb(150, 111, 91), Rgb(0, 175, 175), Rgb(170, 125, 102) };
        return new Func<Color, bool>[]
        {
            c => c.A == 0,
            c => c.ToArgb() == Color.Black.ToArgb(),
            c => c.ToArgb() == Color.White.ToArgb(),
            c => steve.Contains(c.ToArgb()),
        }.Any(unused => !Any(skin, 54, 20, 56, 32, c => !unused(c)) && !Any(skin, 46, 52, 48, 64, c => !unused(c)))
            // an all black or all white skin says nothing
            && Any(skin, 44, 20, 47, 32, c => c.ToArgb() != skin.GetPixel(55, 25).ToArgb());
    }

    private static int Rgb(int r, int g, int b) => Color.FromArgb(255, r, g, b).ToArgb();

    private static bool Any(Bitmap image, int x1, int y1, int x2, int y2, Func<Color, bool> test)
    {
        for (int y = y1; y < y2; y++)
            for (int x = x1; x < x2; x++)
                if (test(image.GetPixel(x, y))) return true;
        return false;
    }

    private static void Change(Bitmap image, int x1, int y1, int x2, int y2, Func<Color, Color> change)
    {
        for (int y = y1; y < y2; y++)
            for (int x = x1; x < x2; x++)
                image.SetPixel(x, y, change(image.GetPixel(x, y)));
    }
}
