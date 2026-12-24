using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace SprintEngine;

/// <summary>One downloadable file of a release.</summary>
public sealed class UpdateFile
{
    [JsonPropertyName("url")]
    public string Url { get; set; } = "";

    [JsonPropertyName("sha256")]
    public string Sha256 { get; set; } = "";

    [JsonPropertyName("size")]
    public long Size { get; set; }
}

/// <summary>update.json, a file of every GitHub release (made by .github/workflows/build-pc.yml).</summary>
public sealed class UpdateInfo
{
    [JsonPropertyName("version")]
    public string Version { get; set; } = "";

    [JsonPropertyName("setup")]
    public UpdateFile Setup { get; set; } = new();

    [JsonPropertyName("exe")]
    public UpdateFile Exe { get; set; } = new();

    /// <summary>The file this copy of the launcher needs.</summary>
    public UpdateFile FileForThisCopy => LauncherUpdater.IsInstalled ? Setup : Exe;
}

/// <summary>
/// Updates the launcher itself. An installed launcher runs the new version's setup, which starts the launcher again.
/// A single SprintEngine.exe without an installer is replaced by the new exe.
/// </summary>
public static partial class LauncherUpdater
{
    /// <summary>Always the newest published release. The file names the downloads, so those can move to another host later.</summary>
    private const string FeedUrl = "https://github.com/ProtonSir/sprint-engine/releases/latest/download/update.json";
    private const string MutexName = "SprintEngineLauncher"; // installer/sprintengine.iss waits for it
    private const string OldSuffix = ".old";
    private static Mutex? _running;

    private static string UpdatesDir => Path.Combine(AppPaths.Root, "updates");
    private static string ExePath => Environment.ProcessPath ?? throw new InvalidOperationException("The launcher's own file was not found.");
    private static string ExeDir => Path.GetDirectoryName(ExePath)!;
    public static bool IsInstalled => File.Exists(Path.Combine(ExeDir, "unins000.exe"));

    /// <summary>For tests: an update.json on this PC. Any other address is ignored.</summary>
    private static Uri? TestFeed =>
        Uri.TryCreate(Environment.GetEnvironmentVariable("SPRINTENGINE_TEST_FEED"), UriKind.Absolute, out Uri? uri) && uri.IsLoopback ? uri : null;

    /// <summary>At the start of the program: tells the setup that the launcher is open, and removes files of earlier updates.</summary>
    public static void OnStart()
    {
        _running = new Mutex(false, MutexName);
        _ = Task.Run(async () =>
        {
            try
            {
                if (Directory.Exists(UpdatesDir))
                {
                    foreach (string file in Directory.GetFiles(UpdatesDir))
                    {
                        Match m = VersionInName().Match(Path.GetFileName(file));
                        if (!m.Success || !IsNewer(m.Value))
                            File.Delete(file);
                    }
                }
                string old = ExePath + OldSuffix;
                for (int i = 0; i < 20 && File.Exists(old); i++) // the replaced launcher may still be closing
                {
                    try { File.Delete(old); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { await Task.Delay(500); }
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Files of an earlier update were not removed: " + ex.Message);
            }
        });
    }

    /// <summary>The newer version, or null when this one is the newest.</summary>
    public static async Task<UpdateInfo?> CheckAsync(CancellationToken ct)
    {
        using var cts = Net.WithTimeout(TimeSpan.FromSeconds(20), ct);
        Uri feed = TestFeed ?? new Uri(FeedUrl);
        using HttpResponseMessage response = await Net.Client.GetAsync(feed, cts.Token);
        response.EnsureSuccessStatusCode();
        UpdateInfo info = JsonSerializer.Deserialize<UpdateInfo>(await response.Content.ReadAsStringAsync(cts.Token))
            ?? throw new InvalidDataException("update.json is empty.");
        if (!VersionInName().IsMatch(info.Version) || !Version.TryParse(info.Version, out _))
            throw new InvalidDataException("update.json has no version.");
        if (!IsNewer(info.Version))
        {
            Log.Info("Launcher " + AppInfo.Version + " is the newest version.");
            return null;
        }
        foreach (UpdateFile file in new[] { info.Setup, info.Exe })
        {
            bool allowed = Uri.TryCreate(file.Url, UriKind.Absolute, out Uri? uri)
                && (uri.Scheme == Uri.UriSchemeHttps || (TestFeed != null && uri.IsLoopback));
            if (!allowed || !Sha256Text().IsMatch(file.Sha256))
                throw new InvalidDataException("update.json has a wrong address or checksum.");
        }
        Log.Info($"Launcher update available: {AppInfo.Version} -> {info.Version}");
        return info;
    }

    /// <summary>
    /// The start of the launcher: an update that is already out is installed behind the splash. True: the new version is
    /// starting and this one must close. Any problem, or a slow connection, just opens the launcher; the download then
    /// goes on in the background.
    /// </summary>
    public static async Task<bool> UpdateAtStartAsync(SplashHandle splash)
    {
        bool applied = false;
        try
        {
            splash.Show("Checking for updates");
            UpdateInfo? info;
            using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(4)))
                info = await CheckAsync(limit.Token);
            string marker = info == null ? "" : Path.Combine(UpdatesDir, "started-" + info.Version);
            if (info == null || File.Exists(marker)) // tried at an earlier start and still not installed: do not try forever
                return false;

            splash.Show("Updating", 0);
            using var slow = new CancellationTokenSource();
            var clock = Stopwatch.StartNew();
            double first = -1;
            string file = await DownloadAsync(info, new InlineProgress<double>(p =>
            {
                splash.Show("Updating", p);
                if (first < 0)
                    first = p;
                double seconds = clock.Elapsed.TotalSeconds;
                if (seconds > 6 && seconds / Math.Max(0.001, p - first) * (1 - p) > 40)
                    slow.Cancel();
            }), slow.Token);
            await File.WriteAllTextAsync(marker, "");
            Apply(info, file);
            applied = true;
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("No launcher update at the start: " + ex.Message);
            return false;
        }
        finally
        {
            if (!applied)
                splash.Show("Starting the engine");
        }
    }

    /// <summary>Downloads the update and checks it. A download that was cut off goes on where it stopped.</summary>
    public static async Task<string> DownloadAsync(UpdateInfo info, IProgress<double>? progress, CancellationToken ct)
    {
        UpdateFile file = info.FileForThisCopy;
        string target = Path.Combine(UpdatesDir, (IsInstalled ? "SprintEngine-Setup-" : "SprintEngine-") + info.Version + ".exe");
        var hashes = new Dictionary<string, string> { ["sha256"] = file.Sha256 };
        if (!File.Exists(target) || !Downloader.HashesMatch(target, hashes))
            await Downloader.DownloadAsync(Net.Client, file.Url, target, hashes, progress, ct);
        progress?.Report(1);
        Log.Info("Launcher update downloaded, SHA-256 OK: " + Path.GetFileName(target));
        return target;
    }

    /// <summary>Starts the update. The launcher must close right after this.</summary>
    public static void Apply(UpdateInfo info, string file)
    {
        if (!Downloader.HashesMatch(file, new Dictionary<string, string> { ["sha256"] = info.FileForThisCopy.Sha256 }))
            throw new InvalidDataException("The downloaded update is damaged. Please try again.");
        if (IsInstalled)
        {
            var setup = new ProcessStartInfo(file) { UseShellExecute = false };
            // /UPDATE=1: wait for this launcher to close, and start the new one after.
            foreach (string arg in new[] { "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/UPDATE=1", "/DIR=" + ExeDir.TrimEnd('\\'), "/LOG=" + Path.Combine(AppPaths.LogsDir, "update-setup.log") })
                setup.ArgumentList.Add(arg);
            Process.Start(setup);
            Log.Info("Setup of " + info.Version + " started. Closing the launcher.");
            return;
        }

        // Windows lets a running program be renamed, but not overwritten.
        string exe = ExePath, old = exe + OldSuffix, fresh = exe + ".new";
        try
        {
            File.Copy(file, fresh, true); // first beside the launcher, so the swap itself takes no time
            File.Delete(old);
            File.Move(exe, old);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException("Windows did not allow the launcher to replace its file in " + ExeDir + ". Move SprintEngine.exe to another folder, or use the installer.", ex);
        }
        try
        {
            File.Move(fresh, exe);
            var next = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = ExeDir };
            next.ArgumentList.Add("--updated");
            Process.Start(next);
        }
        catch
        {
            File.Delete(exe); // put the working launcher back
            File.Move(old, exe);
            throw;
        }
        Log.Info("Launcher replaced by " + info.Version + ". Closing the old one.");
    }

    /// <summary>--update-now: updates without a window. The release workflow tests every new version with it.</summary>
    public static async Task<int> RunWithoutWindowAsync()
    {
        try
        {
            UpdateInfo? info = await CheckAsync(CancellationToken.None);
            if (info != null)
                Apply(info, await DownloadAsync(info, null, CancellationToken.None));
            return 0;
        }
        catch (Exception ex)
        {
            Log.Error("Launcher update failed.", ex);
            return 1;
        }
    }

    private static bool IsNewer(string version) =>
        Version.TryParse(version, out Version? other) && Version.TryParse(AppInfo.Version, out Version? own) && other > own;

    [GeneratedRegex(@"\d+\.\d+\.\d+")]
    private static partial Regex VersionInName();

    [GeneratedRegex("^[0-9a-fA-F]{64}$")]
    private static partial Regex Sha256Text();
}
