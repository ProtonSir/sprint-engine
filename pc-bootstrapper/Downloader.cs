using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace SprintEngine;

/// <summary>Reports at once on the calling thread (Progress&lt;T&gt; would post to the window).</summary>
public sealed class InlineProgress<T> : IProgress<T>
{
    private readonly Action<T> _handler;
    public InlineProgress(Action<T> handler) => _handler = handler;
    public void Report(T value) => _handler(value);
}

/// <summary>
/// Streaming file downloader with HTTP Range resume, a .part file, hash checking and
/// exponential retry (3 tries). Used for the pack, core mods and Modrinth mods.
/// </summary>
public static class Downloader
{
    public const int MaxAttempts = 3;
    private static readonly TimeSpan ReadIdleTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan HeaderTimeout = TimeSpan.FromSeconds(90);

    public static async Task DownloadAsync(
        HttpClient http,
        string url,
        string destinationPath,
        Dictionary<string, string>? expectedHashes,
        IProgress<double>? progress,
        CancellationToken ct,
        int maxAttempts = MaxAttempts)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        string partPath = destinationPath + ".part";
        Exception? lastError = null;

        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await DownloadToPartAsync(http, url, partPath, progress, ct);

                if (expectedHashes != null && expectedHashes.Count > 0 && !HashesMatch(partPath, expectedHashes))
                {
                    TryDelete(partPath);
                    throw new InvalidDataException("Downloaded file failed its hash check: " + Path.GetFileName(destinationPath));
                }

                File.Move(partPath, destinationPath, true);
                return;
            }
            catch (Exception ex) when (IsTransient(ex) && !ct.IsCancellationRequested && attempt < maxAttempts)
            {
                lastError = ex;
                Log.Warn($"Download attempt {attempt}/{maxAttempts} failed for {url}: {ex.Message}");
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(30, 2 * (1 << (attempt - 1)))), ct);
            }
        }

        throw new IOException("Download failed after " + maxAttempts + " attempts: " + url, lastError);
    }

    private static async Task DownloadToPartAsync(HttpClient http, string url, string partPath, IProgress<double>? progress, CancellationToken ct)
    {
        long existing = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (existing > 0)
            request.Headers.Range = new RangeHeaderValue(existing, null);

        HttpResponseMessage response;
        using (var headerCts = Net.WithTimeout(HeaderTimeout, ct))
        {
            try
            {
                response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headerCts.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException("The server did not answer in time.");
            }
        }

        using (response)
        {
            if (existing > 0 && response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                TryDelete(partPath);
                throw new HttpRequestException("The server rejected the resume range. Starting the download again.");
            }
            response.EnsureSuccessStatusCode();

            bool append = existing > 0 && response.StatusCode == HttpStatusCode.PartialContent;
            if (!append)
                existing = 0;

            long contentLength = response.Content.Headers.ContentLength ?? -1;
            long totalBytes = contentLength >= 0 ? existing + contentLength : -1;

            await using Stream source = await response.Content.ReadAsStreamAsync(ct);
            await using var destination = new FileStream(
                partPath,
                append ? FileMode.Append : FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                81920,
                useAsync: true);

            byte[] buffer = new byte[81920];
            long received = existing;
            long receivedThisResponse = 0;
            while (true)
            {
                int read;
                using (var readCts = Net.WithTimeout(ReadIdleTimeout, ct))
                {
                    try
                    {
                        read = await source.ReadAsync(buffer, readCts.Token);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        throw new TimeoutException("The connection stopped sending data.");
                    }
                }
                if (read <= 0)
                    break;
                await destination.WriteAsync(buffer.AsMemory(0, read), ct);
                received += read;
                receivedThisResponse += read;
                if (progress != null && totalBytes > 0)
                    progress.Report(Math.Clamp((double)received / totalBytes, 0, 1));
            }

            if (contentLength >= 0 && receivedThisResponse != contentLength)
                throw new IOException($"The connection closed before the file finished ({receivedThisResponse} of {contentLength} bytes).");
        }
    }

    public static bool IsTransient(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or HttpRequestException or SocketException or TimeoutException or TaskCanceledException;

    public static bool HashesMatch(string filePath, Dictionary<string, string> hashes)
    {
        try
        {
            string? sha512 = GetHash(hashes, "sha512");
            string? sha256 = GetHash(hashes, "sha256");
            string? sha1 = GetHash(hashes, "sha1");
            if (sha512 == null && sha1 == null && sha256 == null)
                return false;

            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (sha512 != null)
            {
                string actual = Convert.ToHexString(SHA512.HashData(stream));
                if (!actual.Equals(sha512, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            if (sha256 != null)
            {
                stream.Position = 0;
                string actual = Convert.ToHexString(SHA256.HashData(stream));
                if (!actual.Equals(sha256, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            if (sha1 != null)
            {
                stream.Position = 0;
                string actual = Convert.ToHexString(SHA1.HashData(stream));
                if (!actual.Equals(sha1, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string? GetHash(Dictionary<string, string> hashes, string name)
    {
        foreach (var pair in hashes)
        {
            if (pair.Key.Equals(name, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(pair.Value))
                return pair.Value.Trim();
        }
        return null;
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
