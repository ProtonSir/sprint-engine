using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace PvPPractice;

/// <summary>
/// Web-relayed "Link with Google" for the launcher.
/// The launcher opens https://pvp-practice.pages.dev/#launcher-link?port=..&amp;state=..&amp;ign=..
/// in the browser. The website runs its normal Google sign-in, then redirects the browser to
/// http://127.0.0.1:&lt;port&gt;/callback?state=..&amp;token=..&amp;email=..&amp;ign=.. (or error=..).
/// The website's OAuth client only accepts pvp-practice.pages.dev, so the launcher never talks to
/// accounts.google.com directly.
/// </summary>
public sealed class GoogleLinkService : IDisposable
{
    public const string PagesBase = "https://pvp-practice.pages.dev";

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private string _state = "";
    private string _accountId = "";
    private string _ign = "";

    public string? AuthUrl { get; private set; }
    public string AccountId => _accountId;

    /// <summary>STRICT IGN ownership check: the website Google account's IGN must equal the launcher IGN (case-insensitive).</summary>
    public static bool IsIgnMatch(string? launcherIgn, string? websiteIgn) =>
        !string.IsNullOrWhiteSpace(launcherIgn) &&
        !string.IsNullOrWhiteSpace(websiteIgn) &&
        string.Equals(launcherIgn.Trim(), websiteIgn.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Raised after the callback: (accountId, ok, message, email, websiteToken, websiteIgn).</summary>
    public event Action<string, bool, string, string, string, string>? Completed;

    public string Begin(string accountId, string ign)
    {
        Cancel();
        _accountId = accountId;
        _ign = ign ?? "";

        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        int port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _state = Base64Url(RandomNumberGenerator.GetBytes(16));

        AuthUrl = PagesBase + "/#launcher-link" +
                  "?port=" + port +
                  "&state=" + Uri.EscapeDataString(_state) +
                  "&ign=" + Uri.EscapeDataString(_ign);

        _cts = new CancellationTokenSource();
        TcpListener listener = _listener;
        CancellationToken token = _cts.Token;
        _ = Task.Run(() => AcceptLoopAsync(listener, token));
        Log.Info($"Google link started. Loopback 127.0.0.1:{port}, relay page: {AuthUrl}");
        return AuthUrl;
    }

    public void Cancel()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        _cts?.Dispose();
        _cts = null;
        _listener = null;
        AuthUrl = null;
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client = await listener.AcceptTcpClientAsync(ct);
                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
        {
            // Listener stopped.
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 5000;
                using NetworkStream stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, false, 4096, leaveOpen: true);
                string? requestLine = await reader.ReadLineAsync(ct);
                while (true)
                {
                    string? line = await reader.ReadLineAsync(ct);
                    if (string.IsNullOrEmpty(line))
                        break;
                }
                if (string.IsNullOrEmpty(requestLine))
                    return;

                // "GET /callback?state=...&token=...&email=...&ign=... HTTP/1.1"
                string[] parts = requestLine.Split(' ');
                string target = parts.Length > 1 ? parts[1] : "/";
                var uri = new Uri("http://127.0.0.1" + target);
                Dictionary<string, string> query = ParseQuery(uri.Query);
                query.TryGetValue("state", out string? state);
                query.TryGetValue("token", out string? token);
                query.TryGetValue("email", out string? email);
                query.TryGetValue("ign", out string? ign);
                query.TryGetValue("error", out string? error);

                const string title = "PvP Practice - Google link";

                if (!string.IsNullOrEmpty(error))
                {
                    await WriteResponseAsync(stream, title, "Sign-in was cancelled or failed (" + WebUtility.HtmlEncode(error) + ").", ct);
                    Complete(false, "Google sign-in failed: " + error, "", "", "");
                }
                else if (state != _state || string.IsNullOrWhiteSpace(token))
                {
                    await WriteResponseAsync(stream, title, "This sign-in link is not valid. Start the link again from the launcher.", ct);
                    if (state == _state)
                        Complete(false, "The website did not send a session. Try again.", "", "", "");
                }
                else
                {
                    string cleanEmail = string.IsNullOrWhiteSpace(email) ? "" : email!.Trim();
                    string cleanIgn = string.IsNullOrWhiteSpace(ign) ? "" : ign!.Trim();
                    if (!IsIgnMatch(_ign, cleanIgn))
                    {
                        string mismatch = "This Google account is linked to " + (cleanIgn.Length > 0 ? cleanIgn : "no Minecraft IGN") + ", not " + _ign + ". Please switch to " + _ign + "'s Google account.";
                        await WriteResponseAsync(stream, title, "<span style=\"color:#ff6b7d\">" + WebUtility.HtmlEncode(mismatch) + "</span>", ct);
                        Log.Warn($"Google link callback rejected: website IGN '{cleanIgn}' does not match launcher IGN '{_ign}'.");
                        Complete(false, mismatch, "", "", "");
                    }
                    else
                    {
                        await WriteResponseAsync(stream, title, "Google account linked. You can close this window and return to the launcher.", ct);
                        Log.Info($"Google link callback OK. ign='{cleanIgn}', email='{cleanEmail}', tokenLength={token!.Length}");
                        Complete(true, string.IsNullOrEmpty(cleanEmail) ? (string.IsNullOrEmpty(cleanIgn) ? "Google account" : cleanIgn) : cleanEmail, cleanEmail, token, cleanIgn);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Google callback error: " + ex.Message);
            }
        }
    }

    private void Complete(bool ok, string message, string email, string token, string websiteIgn)
    {
        string accountId = _accountId;
        Cancel();
        Completed?.Invoke(accountId, ok, message, email, token, websiteIgn);
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        query = query.TrimStart('?');
        foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            string key = eq >= 0 ? pair[..eq] : pair;
            string value = eq >= 0 ? pair[(eq + 1)..] : "";
            result[Uri.UnescapeDataString(key)] = Uri.UnescapeDataString(value.Replace('+', ' '));
        }
        return result;
    }

    private static async Task WriteResponseAsync(NetworkStream stream, string title, string body, CancellationToken ct)
    {
        string html = "<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>" + title + "</title></head>" +
                      "<body style=\"background:#070a12;color:#eef2f8;font-family:Segoe UI,sans-serif;display:flex;align-items:center;justify-content:center;height:100vh;margin:0\">" +
                      "<div style=\"text-align:center;max-width:420px\"><h2 style=\"color:#e5394f\">PVP PRACTICE</h2><p>" + body + "</p></div></body></html>";
        byte[] bodyBytes = Encoding.UTF8.GetBytes(html);
        string headers = "HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: " + bodyBytes.Length + "\r\nConnection: close\r\n\r\n";
        byte[] headerBytes = Encoding.ASCII.GetBytes(headers);
        await stream.WriteAsync(headerBytes, ct);
        await stream.WriteAsync(bodyBytes, ct);
        await stream.FlushAsync(ct);
    }

    private static string Base64Url(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public void Dispose() => Cancel();
}
