using System.Net;

namespace PvPPractice;

public static class Net
{
    public static HttpClient Client { get; } = Create();

    private static HttpClient Create()
    {
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(30),
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(1),
        };
        var client = new HttpClient(handler)
        {
            // No whole-request timeout. Each read has its own cancellation (see PackSyncer).
            Timeout = Timeout.InfiniteTimeSpan,
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PvPPracticeLauncher/2.0");
        return client;
    }

    /// <summary>Returns a token that cancels after <paramref name="timeout"/> or when <paramref name="ct"/> cancels.</summary>
    public static CancellationTokenSource WithTimeout(TimeSpan timeout, CancellationToken ct)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        return cts;
    }
}
