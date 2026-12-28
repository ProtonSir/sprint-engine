using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CmlLib.Core.Auth;
using CmlLib.Core.Auth.Microsoft;
using CmlLib.Core.Auth.Microsoft.Sessions;

namespace SprintEngine;

/// <summary>
/// The launcher is for people who own Minecraft: Java Edition. Before every start Mojang is asked whether the signed-in
/// Microsoft account has the game. Without internet the last answer counts for a few days.
/// </summary>
public static class PremiumCheck
{
    public const string SignInAgain = "Sign in with Microsoft again to play.";
    public const string NotOwned = "This Microsoft account does not own Minecraft: Java Edition.";
    private const string ProfileUrl = "https://api.minecraftservices.com/minecraft/profile";
    private static readonly TimeSpan OfflineTime = TimeSpan.FromDays(7);
    private static string StampPath => Path.Combine(AppPaths.Root, "premium.dat");

    public static JELoginHandler Handler() => new JELoginHandlerBuilder().Build();

    /// <summary>The game session of a signed-in Microsoft account, checked with Mojang. Throws when it may not play.</summary>
    public static async Task<MSession> SessionAsync(Account account, CancellationToken ct)
    {
        JELoginHandler handler = Handler();
        JEGameAccount saved = Saved(handler, account) ?? throw new InvalidOperationException(SignInAgain);
        try
        {
            using var limit = Net.WithTimeout(TimeSpan.FromSeconds(30), ct);
            MSession session = await handler.AuthenticateSilently(saved, limit.Token);
            (string id, string name) = await ProfileAsync(session.AccessToken ?? "", limit.Token);
            session.UUID = id;
            session.Username = name;
            WriteStamp(id);
            return session;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && NoAnswer(ex))
        {
            string id = saved.Profile?.UUID ?? "";
            if (id.Length == 0 || !StampIsFresh(id))
                throw new InvalidOperationException("No connection to Minecraft's servers. Connect to the internet once to play.", ex);
            Log.Warn("Minecraft's servers did not answer. Starting with the last sign-in: " + ex.Message);
            return saved.ToLauncherSession();
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or InvalidOperationException))
        {
            Log.Warn("Microsoft sign-in is not valid any more: " + ex.Message);
            throw new InvalidOperationException(IsNotOwned(ex) ? NotOwned : SignInAgain, ex);
        }
    }

    /// <summary>Forgets the sign-in of an account that is removed from the launcher.</summary>
    public static async Task SignOutAsync(Account account)
    {
        try
        {
            JELoginHandler handler = Handler();
            if (Saved(handler, account) is { } saved)
                await handler.Signout(saved, CancellationToken.None);
        }
        catch (Exception ex)
        {
            Log.Warn("The Microsoft sign-in was not removed: " + ex.Message);
        }
    }

    public static bool IsNotOwned(Exception ex) => ex is JEAuthException { StatusCode: 404 };

    private static JEGameAccount? Saved(JELoginHandler handler, Account account)
    {
        var all = handler.AccountManager.GetAccounts().OfType<JEGameAccount>().ToList();
        return all.FirstOrDefault(a => Plain(a.Profile?.UUID) is { Length: 32 } id && id == Plain(account.Uuid))
            ?? all.FirstOrDefault(a => account.Name.Equals(a.Profile?.Username, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A profile only exists for accounts that have the game. The saved files are not enough: anyone can edit them.</summary>
    private static async Task<(string Id, string Name)> ProfileAsync(string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ProfileUrl);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using HttpResponseMessage response = await Net.Client.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new InvalidOperationException(NotOwned);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new InvalidOperationException(SignInAgain);
        response.EnsureSuccessStatusCode();
        using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        string id = json.RootElement.GetProperty("id").GetString() ?? "", name = json.RootElement.GetProperty("name").GetString() ?? "";
        if (id.Length == 0 || name.Length == 0)
            throw new InvalidOperationException(NotOwned);
        return (id, name);
    }

    /// <summary>No internet, or a server that has a problem. An answer like "wrong sign-in" is something else.</summary>
    private static bool NoAnswer(Exception? ex)
    {
        for (; ex != null; ex = ex.InnerException)
        {
            if (ex is SocketException or OperationCanceledException or TimeoutException) return true;
            if (ex is HttpRequestException http && (http.StatusCode == null || (int)http.StatusCode >= 500 || http.StatusCode == HttpStatusCode.TooManyRequests)) return true;
        }
        return false;
    }

    private static string Plain(string? uuid) => (uuid ?? "").Replace("-", "").ToLowerInvariant();

    private static void WriteStamp(string id)
    {
        try
        {
            byte[] text = Encoding.UTF8.GetBytes(Plain(id) + "|" + DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            SafeFile.Write(StampPath, ProtectedData.Protect(text, null, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex)
        {
            Log.Warn("The premium check was not saved: " + ex.Message);
        }
    }

    private static bool StampIsFresh(string id)
    {
        try
        {
            string[] part = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(StampPath), null, DataProtectionScope.CurrentUser)).Split('|');
            TimeSpan age = DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeSeconds(long.Parse(part[1]));
            return part[0] == Plain(id) && age > TimeSpan.FromMinutes(-10) && age < OfflineTime;
        }
        catch (Exception ex) when (ex is IOException or CryptographicException or FormatException or IndexOutOfRangeException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
