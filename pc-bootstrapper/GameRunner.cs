using System.Diagnostics;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using CmlLib.Core;
using CmlLib.Core.Auth;
using CmlLib.Core.FileExtractors;
using CmlLib.Core.Installers;
using CmlLib.Core.ModLoaders.FabricMC;
using CmlLib.Core.ProcessBuilder;

namespace SprintEngine;

public sealed record InstallOutcome(string VersionName, bool InstalledNow);

public sealed class LaunchSpec
{
    public string Username { get; init; } = "";
    public string Uuid { get; init; } = "";
    /// <summary>The sign-in of a Microsoft account; null for a local account.</summary>
    public MSession? Session { get; init; }
    public string VersionName { get; init; } = "";
    public int RamMb { get; init; } = 2048;
    public bool Fullscreen { get; init; }
    public int ResWidth { get; init; } = 1280;
    public int ResHeight { get; init; } = 720;
    public string[] ExtraJvmArgs { get; init; } = Array.Empty<string>();
}

/// <summary>Installs Minecraft + Fabric + Java 21 with CmlLib.Core and starts the game.</summary>
public sealed class GameRunner
{
    private const int InstallAttempts = 4;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(3);

    private readonly MinecraftPath _path;
    private readonly MinecraftLauncher _launcher;

    private static readonly Lazy<string?> ExternalJava = new(FindExternalJava21Core);

    public GameRunner()
    {
        _path = new MinecraftPath(AppPaths.GameDir);
        var parameters = MinecraftLauncherParameters.CreateDefault(_path, Net.Client);
        // Fast first launch: reuse an installed Java 21+ runtime (read-only) instead of
        // letting CmlLib download Mojang's ~180 MB Java runtime.
        string? external = FindExternalJava21();
        if (external != null && parameters.FileExtractors != null)
        {
            var kept = parameters.FileExtractors.Where(e => e is not JavaFileExtractor).ToList();
            var collection = new FileExtractorCollection();
            collection.AddRange(kept);
            parameters.FileExtractors = collection;
            Log.Info("Reusing installed Java 21 runtime (read-only): " + external);
        }
        _launcher = new MinecraftLauncher(parameters);
    }

    /// <summary>Returns an installed Java 21+ javaw.exe on this PC (read-only), or null when none is found.</summary>
    public static string? FindExternalJava21() => ExternalJava.Value;

    private static string? FindExternalJava21Core()
    {
        var candidates = new List<string>();
        void AddDir(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            try
            {
                if (!Directory.Exists(dir)) return;
                if (File.Exists(Path.Combine(dir, "bin", "javaw.exe")))
                    candidates.Add(Path.Combine(dir, "bin", "javaw.exe"));
                foreach (string sub in Directory.EnumerateDirectories(dir))
                {
                    string exe = Path.Combine(sub, "bin", "javaw.exe");
                    if (File.Exists(exe)) candidates.Add(exe);
                }
            }
            catch { }
        }
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        // 1. JAVA_HOME (explicit user choice).
        AddDir(Environment.GetEnvironmentVariable("JAVA_HOME"));
        // 2. Official Minecraft Launcher bundled runtimes (newest profile first).
        AddRuntimeRoot(Path.Combine(appData, ".minecraft", "runtime"), candidates);
        AddRuntimeRoot(Path.Combine(local, "Packages", "Microsoft.4297127D64EC6_8wekyb3d8bbwe", "LocalCache", "Local", "runtime"), candidates);
        // 3. Prism Launcher / Modrinth App / MultiMC Java folders.
        AddDir(Path.Combine(appData, "PrismLauncher", "java"));
        AddDir(Path.Combine(local, "Programs", "PrismLauncher", "java"));
        AddDir(Path.Combine(appData, "MultiMC", "java"));
        AddDir(Path.Combine(local, "ModrinthApp", "java"));
        AddDir(Path.Combine(appData, "com.modrinth.theseus", "java"));
        // 4. System JDKs.
        AddDir(Path.Combine(pf, "Java"));
        AddDir(Path.Combine(pf, "Eclipse Adoptium"));
        AddDir(Path.Combine(pf, "Microsoft"));
        AddDir(Path.Combine(pf, "Zulu"));
        AddDir(Path.Combine(pf, "BellSoft"));
        AddDir(Path.Combine(pf, "Amazon Corretto"));
        AddDir(Path.Combine(pf86, "Java"));
        AddDir(Path.Combine(pf86, "Eclipse Adoptium"));
        AddDir(Path.Combine(local, "Programs", "Eclipse Adoptium"));

        int tested = 0;
        foreach (string exe in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (tested++ >= 24) break;
            if (IsJava21OrNewer(exe))
            {
                Log.Info("Found external Java 21+ runtime: " + exe);
                return exe;
            }
        }
        return null;
    }

    private static void AddRuntimeRoot(string runtimeRoot, List<string> candidates)
    {
        try
        {
            if (!Directory.Exists(runtimeRoot)) return;
            foreach (string versionDir in Directory.EnumerateDirectories(runtimeRoot))
            {
                foreach (string osDir in Directory.EnumerateDirectories(versionDir))
                {
                    foreach (string archDir in Directory.EnumerateDirectories(osDir))
                    {
                        string exe = Path.Combine(archDir, "bin", "javaw.exe");
                        if (File.Exists(exe)) candidates.Add(exe);
                    }
                }
            }
        }
        catch { }
    }

    private static readonly Regex JavaVersionPattern = new(@"(?:version|Runtime\.Environment)\s+""?([0-9]+)(?:\.([0-9]+))?", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Runs the sibling java.exe -version and checks that the major version is 21 or newer.</summary>
    private static bool IsJava21OrNewer(string javawPath)
    {
        try
        {
            string javaExe = Path.Combine(Path.GetDirectoryName(javawPath) ?? "", "java.exe");
            if (!File.Exists(javaExe)) return false;
            var psi = new ProcessStartInfo(javaExe, "-version")
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using Process process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start java.exe.");
            string output = process.StandardError.ReadToEnd() + "\n" + process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(5000))
            {
                try { process.Kill(true); } catch { }
                return false;
            }
            Match m = JavaVersionPattern.Match(output);
            if (!m.Success) return false;
            int major = int.Parse(m.Groups[1].Value);
            if (major == 1 && m.Groups[2].Success) major = int.Parse(m.Groups[2].Value);
            return major >= 21;
        }
        catch
        {
            return false;
        }
    }

    public static string ExpectedVersionName(SyncResult pack) =>
        $"fabric-loader-{pack.FabricLoaderVersion}-{pack.MinecraftVersion}";

    private static bool GameFilesExist(SyncResult pack)
    {
        string versionName = ExpectedVersionName(pack);
        return FilesOfVersionExist(versionName, versionName)
            && FilesOfVersionExist(pack.MinecraftVersion, versionName)
            && (FindJavaExecutable(false) != null || FindExternalJava21() != null);
    }

    /// <summary>Without its libraries, client jar or asset list the game closes at once. Only looks whether they are there.</summary>
    private static bool FilesOfVersionExist(string name, string startedName)
    {
        try
        {
            string versions = Path.Combine(AppPaths.GameDir, "versions");
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(versions, name, name + ".json")));
            foreach (JsonElement library in doc.RootElement.GetProperty("libraries").EnumerateArray())
            {
                if (library.TryGetProperty("rules", out JsonElement rules) && !rules.EnumerateArray().Any(IsForWindows))
                    continue;
                string? file = library.TryGetProperty("downloads", out JsonElement d) && d.TryGetProperty("artifact", out JsonElement a)
                    ? a.GetProperty("path").GetString()
                    : MavenPath(library.GetProperty("name").GetString());
                if (file != null && !File.Exists(Path.Combine(AppPaths.GameDir, "libraries", file)))
                {
                    Log.Warn("Game file is missing: libraries/" + file);
                    return false;
                }
            }
            if (!doc.RootElement.TryGetProperty("assetIndex", out JsonElement assets))
                return true;
            string index = Path.Combine(AppPaths.GameDir, "assets", "indexes", assets.GetProperty("id").GetString() + ".json");
            bool jar = File.Exists(Path.Combine(versions, startedName, startedName + ".jar"));
            if (!jar || !File.Exists(index)) Log.Warn("Game file is missing: " + (jar ? "asset list" : "client jar"));
            return jar && File.Exists(index);
        }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            Log.Warn("Game version " + name + " cannot be read: " + ex.Message);
            return false;
        }
    }

    private static bool IsForWindows(JsonElement rule) =>
        rule.GetProperty("action").GetString() == "allow"
        && (!rule.TryGetProperty("os", out JsonElement os) || !os.TryGetProperty("name", out JsonElement n) || n.GetString() == "windows");

    private static string? MavenPath(string? name)
    {
        string[] p = (name ?? "").Split(':');
        return p.Length < 3 ? null : $"{p[0].Replace('.', '/')}/{p[1]}/{p[2]}/{p[1]}-{p[2]}{(p.Length > 3 ? "-" + p[3] : "")}.jar";
    }

    /// <summary>Finds java.exe / javaw.exe under the game runtime folder.</summary>
    public static string? FindJavaExecutable(bool windowless)
    {
        string runtimeDir = Path.Combine(AppPaths.GameDir, "runtime");
        if (!Directory.Exists(runtimeDir))
            return null;
        try
        {
            string wanted = windowless ? "javaw.exe" : "java.exe";
            string? found = Directory.EnumerateFiles(runtimeDir, wanted, SearchOption.AllDirectories)
                .OrderByDescending(p => p.Contains("java-runtime-delta", StringComparison.OrdinalIgnoreCase))
                .FirstOrDefault();
            if (found != null)
                return found;
            string other = windowless ? "java.exe" : "javaw.exe";
            return Directory.EnumerateFiles(runtimeDir, other, SearchOption.AllDirectories).FirstOrDefault();
        }
        catch (Exception ex)
        {
            Log.Warn("Could not check Java runtime: " + ex.Message);
            return null;
        }
    }

    public async Task<InstallOutcome> InstallAsync(
        SyncResult pack,
        LauncherConfig config,
        bool repair,
        IProgress<ProgressUpdate> progress,
        CancellationToken ct)
    {
        Directory.CreateDirectory(AppPaths.GameDir);

        if (!repair
            && string.Equals(config.InstalledMcVersion, pack.MinecraftVersion, StringComparison.OrdinalIgnoreCase)
            && string.Equals(config.InstalledFabricVersion, pack.FabricLoaderVersion, StringComparison.OrdinalIgnoreCase)
            && GameFilesExist(pack))
        {
            string existingName = ExpectedVersionName(pack);
            Log.Info($"Game install skipped: Minecraft {pack.MinecraftVersion}, Fabric {pack.FabricLoaderVersion}, profile and Java runtime already installed.");
            progress.Report(new ProgressUpdate("Game files are ready.", 1));
            return new InstallOutcome(existingName, false);
        }

        long lastFileTick = 0;
        IProgress<InstallerProgressChangedEventArgs> fileProgress = new DirectProgress<InstallerProgressChangedEventArgs>(e =>
        {
            long now = Environment.TickCount64;
            bool isEdge = e.ProgressedTasks <= 1 || (e.TotalTasks > 0 && e.ProgressedTasks >= e.TotalTasks);
            if (!isEdge && now - Interlocked.Read(ref lastFileTick) < 100) return;
            Interlocked.Exchange(ref lastFileTick, now);
            double? fraction = e.TotalTasks > 0 ? (double)e.ProgressedTasks / e.TotalTasks : null;
            progress.Report(new ProgressUpdate($"Checking Minecraft {pack.MinecraftVersion} files and Java 21 ({e.ProgressedTasks}/{e.TotalTasks})...", fraction));
        });

        long lastByteTick = 0;
        IProgress<ByteProgress> byteProgress = new DirectProgress<ByteProgress>(e =>
        {
            long now = Environment.TickCount64;
            bool isEdge = e.TotalBytes > 0 && e.ProgressedBytes >= e.TotalBytes;
            if (!isEdge && now - Interlocked.Read(ref lastByteTick) < 100) return;
            Interlocked.Exchange(ref lastByteTick, now);
            string done = FormatMb(e.ProgressedBytes);
            string total = FormatMb(e.TotalBytes);
            double? fraction = e.TotalBytes > 0 ? (double)e.ProgressedBytes / e.TotalBytes : null;
            progress.Report(new ProgressUpdate($"Downloading Minecraft {pack.MinecraftVersion} assets... {done} / {total} MB", fraction));
        });

        Exception? lastError = null;
        for (int attempt = 1; attempt <= InstallAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (attempt > 1)
                {
                    progress.Report(new ProgressUpdate($"Connection lost. Retrying game files ({attempt}/{InstallAttempts})...", null));
                    Log.Info($"Retrying game install, attempt {attempt}/{InstallAttempts}.");
                    await Task.Delay(RetryDelay, ct);
                }

                var fabricInstaller = new FabricInstaller(Net.Client);
                progress.Report(new ProgressUpdate($"Installing Fabric {pack.FabricLoaderVersion}...", null));
                string versionName = await fabricInstaller.Install(pack.MinecraftVersion, pack.FabricLoaderVersion, _path);
                Log.Info("Fabric version profile: " + versionName);

                progress.Report(new ProgressUpdate($"Checking Minecraft {pack.MinecraftVersion} files and Java 21 runtime...", 0));
                await _launcher.InstallAsync(versionName, fileProgress, byteProgress, ct);
                Log.Info("Minecraft and Java runtime files are ready.");
                return new InstallOutcome(versionName, true);
            }
            catch (Exception ex) when (IsTransient(ex) && !ct.IsCancellationRequested && attempt < InstallAttempts)
            {
                lastError = ex;
                Log.Warn($"Game install attempt {attempt}/{InstallAttempts} failed: {ex.Message}");
            }
        }

        if (repair && GameFilesExist(pack))
            return new InstallOutcome(ExpectedVersionName(pack), false);
        throw new IOException("Could not install game files after " + InstallAttempts + " attempts. " + lastError?.Message, lastError);
    }

    private static bool IsTransient(Exception ex) =>
        ex is IOException or HttpRequestException or SocketException or TaskCanceledException or TimeoutException;

    public async Task<Process> BuildAndStartAsync(LaunchSpec spec, CancellationToken ct)
    {
        var version = await _launcher.GetVersionAsync(spec.VersionName, ct);
        string? javaPath = _launcher.GetJavaPath(version);
        if (string.IsNullOrEmpty(javaPath) || !File.Exists(javaPath))
            javaPath = _launcher.GetDefaultJavaPath();
        if (string.IsNullOrEmpty(javaPath) || !File.Exists(javaPath))
            javaPath = FindJavaExecutable(true) ?? FindJavaExecutable(false);
        if (string.IsNullOrEmpty(javaPath) || !File.Exists(javaPath))
            javaPath = FindExternalJava21();
        if (string.IsNullOrEmpty(javaPath) || !File.Exists(javaPath))
            throw new InvalidOperationException("Java was not found. Press Check and repair in Settings, then try again.");

        Log.Info("Java path: " + javaPath);
        Log.Info($"Launching {spec.VersionName} as '{spec.Username}' with max RAM {spec.RamMb} MB, fullscreen={spec.Fullscreen}, {spec.ResWidth}x{spec.ResHeight}.");

        // A local account has no sign-in. CreateOfflineSession makes up a new random UUID every time: the game would see a new player on every start
        // (ranks start over, and the website refuses the matches). Always start as the account's own UUID.
        MSession? session = spec.Session;
        if (session == null)
        {
            session = MSession.CreateOfflineSession(spec.Username);
            session.UUID = (Guid.TryParse(spec.Uuid, out Guid playerId) ? playerId : Guid.Parse(AccountManager.OfflineUuid(spec.Username))).ToString("N");
        }

        var options = new MLaunchOption
        {
            Session = session,
            JavaPath = javaPath,
            MaximumRamMb = spec.RamMb,
            MinimumRamMb = Math.Min(1024, spec.RamMb),
            FullScreen = spec.Fullscreen,
            ScreenWidth = spec.ResWidth,
            ScreenHeight = spec.ResHeight,
            GameLauncherName = AppInfo.Name,
            GameLauncherVersion = AppInfo.Version,
            ExtraJvmArguments = spec.ExtraJvmArgs.Select(a => new MArgument(a)).ToArray(),
        };

        Process process = await _launcher.BuildProcessAsync(spec.VersionName, options, ct);
        if (!process.Start())
            throw new InvalidOperationException("Minecraft could not be started.");
        HardwareAutoTuner.ApplyRuntimePriorities(process, enable: true);
        return process;
    }

    /// <summary>Runs "java.exe -version" and returns the exit code and the version text.</summary>
    public static (int ExitCode, string Output) TestJava()
    {
        string? java = FindJavaExecutable(false) ?? FindJavaExecutable(true) ?? FindExternalJava21();
        if (java == null)
            return (-1, "Java runtime not found under " + Path.Combine(AppPaths.GameDir, "runtime"));
        var psi = new ProcessStartInfo(java, "-version")
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using Process process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start java.exe.");
        string stderr = process.StandardError.ReadToEnd();
        string stdout = process.StandardOutput.ReadToEnd();
        if (!process.WaitForExit(15000))
        {
            try { process.Kill(true); } catch { }
            return (-2, "Java did not answer in 15 seconds.");
        }
        string output = (stderr + "\n" + stdout).Trim();
        string firstLine = output.Split('\n').FirstOrDefault()?.Trim() ?? "";
        return (process.ExitCode, firstLine + (firstLine.Length < output.Length ? "\n" + output : ""));
    }

    private static string FormatMb(long bytes) => (bytes / (1024.0 * 1024.0)).ToString("0.0");

    /// <summary>
    /// Lightweight IProgress that invokes on the caller thread without capturing
    /// the WinForms UI SynchronizationContext (prevents message-pump flooding).
    /// </summary>
    internal sealed class DirectProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}
