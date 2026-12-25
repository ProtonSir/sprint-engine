using System.Net;
using System.Net.Sockets;

namespace SprintEngine;

public static class Net
{
    public static HttpClient Client { get; } = Create();

    private static HttpClient Create()
    {
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(30),
            ConnectCallback = ConnectAsync,
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(1),
        };
        var client = new HttpClient(handler)
        {
            // No whole-request timeout. Each read has its own cancellation (see PackSyncer).
            Timeout = Timeout.InfiniteTimeSpan,
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(AppInfo.UserAgent);
        return client;
    }

    /// <summary>
    /// A site has several addresses and one of them can be down. .NET waits 21 s for each before it goes on, so here the
    /// next address starts after a short wait and the first one that answers is used, like a browser does.
    /// </summary>
    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        string host = context.DnsEndPoint.Host;
        IPAddress[] found = IPAddress.TryParse(host, out IPAddress? own) ? [own] : await Dns.GetHostAddressesAsync(host, ct);
        if (found.Length == 0)
            throw new SocketException((int)SocketError.HostNotFound);
        // IPv6 and IPv4 take turns, in the order Windows prefers
        IPAddress[] addresses = found.GroupBy(a => a.AddressFamily)
            .SelectMany(g => g.Select((a, i) => (Address: a, Turn: i)))
            .OrderBy(x => x.Turn).Select(x => x.Address).ToArray();

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var running = new List<Task<Socket>>();
        Exception? problem = null;
        try
        {
            for (int next = 0; next < addresses.Length || running.Count > 0;)
            {
                if (next < addresses.Length)
                    running.Add(OpenAsync(new IPEndPoint(addresses[next++], context.DnsEndPoint.Port), stop.Token));
                Task any = Task.WhenAny(running);
                if (next < addresses.Length)
                    await Task.WhenAny(any, Task.Delay(300, ct));
                else
                    await any;
                foreach (Task<Socket> done in running.Where(t => t.IsCompleted).ToList())
                {
                    running.Remove(done);
                    if (done.IsCompletedSuccessfully)
                        return new NetworkStream(done.Result, ownsSocket: true);
                    problem ??= done.Exception?.InnerException;
                }
                ct.ThrowIfCancellationRequested();
            }
            throw problem ?? new SocketException((int)SocketError.HostUnreachable);
        }
        finally
        {
            stop.Cancel();
            foreach (Task<Socket> late in running)
                _ = late.ContinueWith(t => { if (t.IsCompletedSuccessfully) t.Result.Dispose(); else _ = t.Exception; }, TaskScheduler.Default);
        }
    }

    private static async Task<Socket> OpenAsync(IPEndPoint address, CancellationToken ct)
    {
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(address, ct);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>Returns a token that cancels after <paramref name="timeout"/> or when <paramref name="ct"/> cancels.</summary>
    public static CancellationTokenSource WithTimeout(TimeSpan timeout, CancellationToken ct)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        return cts;
    }
}
