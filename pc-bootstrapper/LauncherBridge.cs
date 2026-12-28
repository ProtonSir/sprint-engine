using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace SprintEngine;

/// <summary>Handles every window.chrome.webview.postMessage action from wwwroot/index.html.</summary>
public sealed class LauncherBridge : IDisposable
{
    private readonly CliOptions _options;
    private readonly MainForm _form;
    private readonly AccountManager _accounts;
    private readonly WebsiteSyncService _site = new();
    private readonly ModrinthService _modrinth;
    private readonly GoogleLinkService _google = new();
    private readonly Dictionary<string, (DateTime At, ModrinthSearchPage Page)> _modCache = new();
    private readonly Dictionary<string, (DateTime At, ModrinthProjectDetails Details)> _modDetailCache = new();
    private LauncherConfig _config;
    private CancellationTokenSource? _installCts;
    private CancellationTokenSource? _launchCts;
    private CancellationTokenSource? _activeModInstallCts;
    private Process? _gameProcess;
    private string _phase = "idle";
    private bool _installing;
    /// <summary>The game closed before its window opened: check every game file at the next start.</summary>
    private bool _recheckGame;
    /// <summary>The check at the start: nothing to see until it really has something to download.</summary>
    private bool _installQuiet;
    private Task _startupCheck = Task.CompletedTask;
    private bool _stoppedByUser;
    private bool _lastInstallSkipped;
    private string _lastInstallResult = "";
    private DateTimeOffset _lastPackSyncUtc = DateTimeOffset.MinValue;
    private CancellationTokenSource? _watchdogCts;
    private readonly CancellationTokenSource _closing = new();
    private CancellationTokenSource? _updateDownload;
    private (UpdateInfo Info, string File)? _readyUpdate;
    private bool _updateLoop;
    private readonly SemaphoreSlim _thumbs = new(3);
    private string _crashFile = "";

    public AccountManager Accounts => _accounts;
    public LauncherConfig Config => _config;
    public string Phase => _phase;
    public bool Installing => _installing;
    public int GamePid => _gameProcess != null && !_gameProcess.HasExited ? _gameProcess.Id : 0;
    public bool LastInstallSkipped => _lastInstallSkipped;
    public string LastInstallResult => _lastInstallResult;

    private bool IsSelfTest => _options.SelfTest || _options.SelfTestPhase2 || _options.SelfTestTasks;

    public LauncherBridge(CliOptions options, MainForm form)
    {
        _options = options;
        _form = form;
        _config = ConfigStore.Load();
        AppPaths.ConfigureGameDir(_config.GameDir);
        if (!string.Equals(_config.GameDir, AppPaths.GameDir, StringComparison.OrdinalIgnoreCase))
        {
            _config.GameDir = AppPaths.GameDir;
            ConfigStore.Save(_config);
        }
        AppPaths.EnsureGameFolders();
        Directory.CreateDirectory(AppPaths.UserFilesDir);
        _accounts = new AccountManager();
        _modrinth = new ModrinthService(Net.Client);
        _google.Completed += OnGoogleCompleted;
        Log.Info("Game data folder: " + AppPaths.GameDir);
        Log.Info("Accounts: " + _accounts.List().Count + ", active: " + (_accounts.Active?.Name ?? "none"));

        CountPlayTime(LastGameLogUtc());

        if (_config.LastPackSyncUtc > 0)
            _lastPackSyncUtc = DateTimeOffset.FromUnixTimeSeconds(_config.LastPackSyncUtc);

        // Background warmup: probe hardware + Java 21 + read-only OS disk cache warm-up so PLAY is instant.
        if (!IsSelfTest)
        {
            _ = Task.Run(() =>
            {
                try { HardwareAutoTuner.Detect(); } catch { }
                try { GameRunner.FindExternalJava21(); } catch { }
                try { HardwareAutoTuner.WarmDiskCache(AppPaths.GameDir); } catch { }
            });
        }
    }

    // ------------------------------------------------------------------ messaging

    // Always post to the page asynchronously so the WebView2 UI thread and the mouse cursor never block.
    private void Send(object payload)
    {
        string json = JsonSerializer.Serialize(payload);
        try
        {
            if (_form.IsDisposed || !_form.IsHandleCreated)
                return;
            _form.BeginInvoke(new Action(() => _form.PostJson(json)));
        }
        catch (Exception ex)
        {
            Log.Warn("Send to page failed: " + ex.Message);
        }
    }

    private void SendEvent(string name, object? data = null) => Send(new { type = "event", name, data });

    private void SendReply(string reqId, bool ok, object? data, string error) =>
        Send(new { type = "reply", reqId, ok, data, error });

    public async Task HandleMessageAsync(string json)
    {
        string action = "";
        string reqId = "";
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            action = GetString(root, "action");
            reqId = GetString(root, "reqId");
            JsonElement data = root.TryGetProperty("data", out JsonElement d) && d.ValueKind == JsonValueKind.Object ? d : default;
            if (action != "playerSkin") Log.Info("Bridge action: " + action);

            object? result;
            bool ok = true;
            string error = "";
            try
            {
                result = await DispatchAsync(action, data);
            }
            catch (Exception ex)
            {
                ok = false;
                error = Explain(ex);
                result = null;
                Log.Error("Bridge action failed: " + action, ex);
            }

            SendReply(reqId, ok, result, error);
            if (action != "getState")
                SendEvent("state", BuildState());
        }
        catch (Exception ex)
        {
            Log.Error("Bridge message error (" + action + ").", ex);
            if (reqId.Length > 0)
                SendReply(reqId, false, null, "Unexpected launcher error.");
        }
    }

    private static string Explain(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests } => "Too many requests. Try again in a minute.",
        HttpRequestException { StatusCode: null } => "No connection. Check your internet.",
        HttpRequestException => "The server has a problem. Try again later.",
        OperationCanceledException => "This took too long. Try again.",
        _ => string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message,
    };

    private async Task<object?> DispatchAsync(string action, JsonElement d)
    {
        switch (action)
        {
            case "hello":
                // Every normal launch checks launcher-manifest.json for a pack update in the background.
                if (!IsSelfTest)
                {
                    _startupCheck = Task.Run(AutoUpdateOnStartupAsync);
                    _ = Task.Run(LauncherUpdateLoopAsync);
                }
                return new { ok = true };

            case "getState":
                return BuildState();

            case "installPack":
                return await InstallFlowAsync();

            case "play":
                return await StartGameAsync();

            case "checkLauncherUpdate":
                return new { available = await CheckLauncherUpdateAsync() };

            case "restartToUpdate":
                return RestartToUpdate();

            case "stopGame":
                return await StopGameAsync();

            case "cancelLaunch":
                return CancelLaunch();

            case "addLocalAccount":
                return DoAddLocal(GetString(d, "name"));

            case "addMicrosoftAccount":
            {
                Account account = await _accounts.AddMicrosoftAsync(CancellationToken.None);
                return new { added = account.Name, state = BuildState() };
            }

            case "switchAccount":
                _accounts.SetActive(GetString(d, "id"));
                return BuildState();

            case "removeAccount":
                _accounts.Remove(GetString(d, "id"));
                return BuildState();

            case "unlinkGoogle":
                _accounts.UnlinkGoogle(GetString(d, "id"));
                return BuildState();

            case "googleBegin":
                return await GoogleBeginAsync(GetString(d, "id"));

            case "googleOpenBrowser":
                if (string.IsNullOrWhiteSpace(_google.AuthUrl))
                    throw new InvalidOperationException("Start the Google link first.");
                BrowserLauncher.Open(_google.AuthUrl!, _config.PreferredBrowser);
                return new { opened = true, browser = BrowserLauncher.DisplayName(_config.PreferredBrowser) };

            case "googleCancel":
                _google.Cancel();
                return new { cancelled = true };

            case "openUrl":
                BrowserLauncher.Open(GetString(d, "url"), _config.PreferredBrowser);
                return new { opened = true };

            case "getLeaderboard":
                return await BuildLeaderboardAsync(GetString(d, "filter"));

            case "getFriends":
                // Uses the website session token saved by the web-relayed Google link (cached 5 min).
                return await BuildFriendsAsync();

            case "modsList":
                return await ModsListAsync(GetString(d, "query"), GetString(d, "category"), GetInt(d, "offset", 0), GetInt(d, "limit", 24));

            case "modrinthDetails":
                return await ModrinthDetailsAsync(GetString(d, "projectId"));

            case "modrinthInstall":
                return await ModrinthInstallAsync(GetString(d, "projectId"), GetString(d, "title"), GetString(d, "category"), GetString(d, "query"));

            case "modrinthCancel":
                return CancelModrinthInstall();

            case "modrinthRemove":
                _modrinth.Remove(GetString(d, "projectId"));
                return await ModsListAsync(GetString(d, "query"), GetString(d, "category"));

            case "modToggle":
                NoGameRunning();
                GameFiles.SetEnabled(GetString(d, "id"), GetBool(d, "on", true));
                return new { extra = AddedModEntries() };

            case "modRemoveOwn":
                NoGameRunning();
                GameFiles.RemoveOwnFile(GetString(d, "id"));
                return new { extra = AddedModEntries() };

            case "screenshots":
                return GameFiles.Screenshots();

            case "screenshotThumb":
                await _thumbs.WaitAsync();
                try { return new { dataUrl = await Task.Run(() => GameFiles.Thumbnail(GetString(d, "name"))) }; }
                finally { _thumbs.Release(); }

            case "screenshotCopy":
            {
                string name = GetString(d, "name");
                _form.Invoke(() => GameFiles.CopyScreenshot(name));
                return new { ok = true };
            }

            case "screenshotShow":
                GameFiles.ShowScreenshot(GetString(d, "name"));
                return new { ok = true };

            case "screenshotDelete":
                GameFiles.DeleteScreenshot(GetString(d, "name"));
                return GameFiles.Screenshots();

            case "openFolder":
                GameFiles.OpenFolder(GetString(d, "folder"));
                return new { ok = true };

            case "openCrashReport":
                if (!File.Exists(_crashFile))
                    throw new InvalidOperationException("The report is not there anymore.");
                Process.Start("notepad.exe", "\"" + _crashFile + "\"").Dispose();
                return new { ok = true };

            case "setSetting":
                return ApplySetting(GetString(d, "key"), d);

            case "uploadBg":
                return UploadBackground(GetString(d, "dataUrl"));

            case "clearBg":
            {
                Account? acc = _accounts.Active ?? throw new InvalidOperationException("Add a Minecraft account first.");
                _accounts.ClearCustomBackground(acc.Id);
                return BuildState();
            }

            case "uploadSkin":
                return UploadSkin(GetString(d, "accountId"), GetString(d, "dataUrl"),
                    d.TryGetProperty("slim", out JsonElement slim) && slim.ValueKind is JsonValueKind.True or JsonValueKind.False ? slim.GetBoolean() : null, GetString(d, "name"));

            case "playerSkin":
            {
                PlayerSkin? skin = await PlayerSkins.GetAsync(GetString(d, "player"), GetBool(d, "forGallery", false));
                return skin == null
                    ? new { found = false }
                    : new { found = true, name = skin.Name, slim = skin.Slim, dataUrl = "data:image/png;base64," + Convert.ToBase64String(skin.Png) };
            }

            case "readSkin":
            {
                (byte[] png, string kind) = DecodeDataUrl(GetString(d, "dataUrl"));
                if (kind != ".png") throw new InvalidOperationException("Skin must be a PNG image.");
                return new { slim = SkinImage.LooksSlim(png), dataUrl = "data:image/png;base64," + Convert.ToBase64String(SkinImage.Normalize(png)) };
            }

            case "setSkinSlim":
                _accounts.SetSkinSlim(GetString(d, "accountId"), GetBool(d, "slim", false));
                return BuildState();

            case "setSkinPreset":
                _accounts.SetSkinPreset(GetString(d, "accountId"), GetString(d, "skin"));
                return BuildState();

            case "setCape":
                _accounts.SetCape(GetString(d, "accountId"), GetString(d, "cape"));
                return BuildState();

            case "uploadCape":
                return UploadCape(GetString(d, "accountId"), GetString(d, "dataUrl"));

            case "checkRepair":
                return await RepairAsync();

            case "undoRepair":
                return new { restored = PackSyncer.UndoLastRepair() };

            case "testJava":
                return await Task.Run(() =>
                {
                    var (exitCode, output) = GameRunner.TestJava();
                    return (object)new { exitCode, output };
                });

            case "sendDiag":
                return await Task.Run(() => new { path = DiagnosticsService.CreateReport(_config, _accounts) });

            case "clearData":
                return ClearData(d);

            case "uninstall":
                return Uninstall(GetBool(d, "keepSaves", true));

            case "window":
                return HandleWindowAction(GetString(d, "op"));

            default:
                throw new InvalidOperationException("Unknown launcher action: " + action);
        }
    }

    private const string PremiumFirst = "Sign in with the Microsoft account that owns Minecraft first.";

    /// <summary>--test-game never starts Minecraft, so the scripted UI test needs no Microsoft account.</summary>
    private bool MayPlay => _accounts.HasPremium || _options.TestGame != null;

    /// <summary>
    /// Only players who own Minecraft get past this. A Microsoft account starts with its own sign-in (the answer), a local
    /// one (null) needs a Microsoft account beside it that is still good.
    /// </summary>
    private async Task<CmlLib.Core.Auth.MSession?> PlayerSessionAsync(Account active, CancellationToken ct)
    {
        if (active.Type == "microsoft")
        {
            CmlLib.Core.Auth.MSession session = await PremiumCheck.SessionAsync(active, ct);
            _accounts.SetPlayer(active.Id, session.Username ?? active.Name, session.UUID ?? active.Uuid);
            return session;
        }
        string why = PremiumFirst;
        foreach (Account owner in _accounts.List().Where(a => a.Type == "microsoft").ToList())
        {
            try
            {
                await PremiumCheck.SessionAsync(owner, ct);
                return null;
            }
            catch (InvalidOperationException ex)
            {
                why = ex.Message;
            }
        }
        throw new InvalidOperationException(why);
    }

    private object DoAddLocal(string name)
    {
        if (!MayPlay)
            throw new InvalidOperationException(PremiumFirst);
        Account account = _accounts.AddLocal(name.Trim());
        return new { added = account.Name, state = BuildState() };
    }

    // ------------------------------------------------------------------ state

    public object BuildState()
    {
        Account? active = _accounts.Active;
        ManagedState managed = ManagedFilesStore.Load();
        bool installed = IsPackInstalled(managed);
        bool running = _gameProcess != null && !_gameProcess.HasExited;

        var accounts = _accounts.List().Select(a => new
        {
            id = a.Id,
            name = a.Name,
            type = a.TypeLabel,
            googleLinked = a.GoogleLinked,
            googleEmail = a.GoogleEmail,
            active = active != null && a.Id == active.Id,
            skin = a.Skin,
            skinUrl = SkinUrl(a),
            skinSlim = a.SkinSlim,
            skinName = a.SkinName,
            cape = a.Cape,
            capeUrl = CapeUrl(a),
            customBgUrl = BackgroundUrl(a),
        }).ToList();

        int ramMb = _config.RamMb > 0 ? _config.RamMb : HardwareAutoTuner.Detect().RecommendedRamMb;
        var settings = new
        {
            ramGb = Math.Clamp((int)Math.Round(ramMb / 1024.0), 2, 8),
            ramAuto = _config.RamMb <= 0,
            fullscreen = _config.Fullscreen,
            resWidth = _config.ResWidth,
            resHeight = _config.ResHeight,
            launchBehavior = _config.LaunchBehavior,
            simDownloads = _config.SimDownloads,
            customCursor = _config.CustomCursor,
            hideCharacter = _config.HideCharacter,
            preferredBrowser = _config.PreferredBrowser,
            selectedBg = _config.SelectedBg,
            bgStyleMode = _config.BgStyleMode,
            hasCustomBg = active != null && !string.IsNullOrEmpty(active.CustomBg),
            tutorialDone = _config.TutorialDone,
        };

        var mods = new List<object>();
        mods.AddRange(CoreModEntries(managed));
        foreach (ExtraModRecord extra in ExtraModsStore.Load())
        {
            mods.Add(new
            {
                id = extra.ProjectId,
                name = extra.Title,
                author = "Modrinth",
                cat = extra.Category,
                downloads = "",
                installed = true,
                core = false,
                desc = "Installed from Modrinth (verified).",
                icon = _modrinth.GetCachedIcon(extra.ProjectId),
            });
        }

        return new
        {
            packName = PackName(managed),
            playSeconds = _config.PlaySeconds,
            packVersion = _config.InstalledPackVersion ?? "",
            mcVersion = string.IsNullOrWhiteSpace(_config.InstalledMcVersion) ? "1.21.11" : _config.InstalledMcVersion,
            fabricVersion = string.IsNullOrWhiteSpace(_config.InstalledFabricVersion) ? "0.20.1" : _config.InstalledFabricVersion,
            launcherVersion = AppInfo.Version,
            launcherUpdate = _readyUpdate != null ? "ready" : _updateDownload != null ? "downloading" : "",
            installed,
            mayPlay = MayPlay,
            running,
            phase = _phase,
            installing = _installing && !_installQuiet,
            gameDir = AppPaths.GameDir,
            accounts,
            settings,
            mods,
            coreFiles = managed.CoreFiles.Count,
        };
    }

    private static string PackName(ManagedState managed) =>
        string.IsNullOrWhiteSpace(managed.PackName) ? "PvP Practice" : managed.PackName;

    private static SyncResult PackOf(ManagedState managed) => new()
    {
        PackVersion = managed.PackVersion,
        MinecraftVersion = managed.MinecraftVersion,
        FabricLoaderVersion = managed.FabricLoaderVersion,
        CoreFileCount = managed.CoreFiles.Count,
    };

    private bool IsPackInstalled(ManagedState managed) =>
        !string.IsNullOrWhiteSpace(_config.InstalledPackVersion)
        && string.Equals(managed.PackVersion, _config.InstalledPackVersion, StringComparison.OrdinalIgnoreCase)
        && Directory.Exists(AppPaths.GameDir)
        && managed.Files.Count > 0;

    private static string? SkinUrl(Account a)
    {
        if (a.Skin == "custom" && !string.IsNullOrWhiteSpace(a.SkinPath) &&
            File.Exists(Path.Combine(AppPaths.UserFilesDir, a.SkinPath.Replace('/', Path.DirectorySeparatorChar))))
            return "https://userfiles.sprintengine.example/" + a.SkinPath + "?v=" + File.GetLastWriteTimeUtc(Path.Combine(AppPaths.UserFilesDir, a.SkinPath.Replace('/', Path.DirectorySeparatorChar))).Ticks;
        return null;
    }

    private static string? CapeUrl(Account a)
    {
        if (a.Cape == "custom" && !string.IsNullOrWhiteSpace(a.CapePath))
        {
            string full = Path.Combine(AppPaths.UserFilesDir, a.CapePath.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(full))
                return "https://userfiles.sprintengine.example/" + a.CapePath + "?v=" + File.GetLastWriteTimeUtc(full).Ticks;
        }
        return null;
    }

    private static string? BackgroundUrl(Account a)
    {
        if (string.IsNullOrWhiteSpace(a.CustomBg))
            return null;
        return "https://userfiles.sprintengine.example/" + a.CustomBg;
    }

    private static string ExtractModrinthProjectId(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return "";
        int idx = url.IndexOf("cdn.modrinth.com/data/", StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
            return "";
        int start = idx + "cdn.modrinth.com/data/".Length;
        int end = url.IndexOf('/', start);
        return end > start ? url[start..end] : url[start..];
    }

    private static HashSet<string> CoreModrinthProjectIds(ManagedState managed)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (PackFileRecord record in managed.CoreFiles)
        {
            string pid = ExtractModrinthProjectId(record.Url);
            if (!string.IsNullOrWhiteSpace(pid))
                ids.Add(pid);
        }
        return ids;
    }

    private IEnumerable<object> CoreModEntries(ManagedState managed)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (PackFileRecord record in managed.CoreFiles)
        {
            seen.Add(record.Path);
            string pid = ExtractModrinthProjectId(record.Url);
            yield return new
            {
                id = "core:" + record.Path,
                projectId = pid,
                name = Path.GetFileNameWithoutExtension(record.Path),
                author = PackName(managed) + " Pack",
                cat = CategoryFromPath(record.Path),
                downloads = "",
                installed = true,
                core = true,
                desc = "Core modpack file (" + record.Path + "). Protected.",
                icon = _modrinth.GetCachedIcon(pid),
            };
        }
        // Override .jar files under mods/ (for example Sprint-Engine-7.6.2.jar) are core mods too.
        foreach (string file in managed.Files)
        {
            if (!file.StartsWith("mods/", StringComparison.OrdinalIgnoreCase) || !file.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                continue;
            if (seen.Contains(file))
                continue;
            seen.Add(file);
            yield return new
            {
                id = "core:" + file,
                projectId = "",
                name = Path.GetFileNameWithoutExtension(file),
                author = PackName(managed) + " Pack",
                cat = "mods",
                downloads = "",
                installed = true,
                core = true,
                desc = "Core modpack file (" + file + "). Protected.",
                icon = "",
            };
        }
    }

    private static string CategoryFromPath(string path)
    {
        if (path.StartsWith("resourcepacks/", StringComparison.OrdinalIgnoreCase)) return "resourcepacks";
        if (path.StartsWith("shaderpacks/", StringComparison.OrdinalIgnoreCase)) return "shaders";
        return "mods";
    }

    // ------------------------------------------------------------------ install

    private async Task<object> InstallFlowAsync(bool quiet = false)
    {
        if (_installing)
            throw new InvalidOperationException("An install is already running.");
        _installing = true;
        _installQuiet = quiet;
        _installCts = new CancellationTokenSource();
        CancellationToken ct = _installCts.Token;
        _lastInstallSkipped = false;
        _lastInstallResult = "";
        // Publish installing=true first so the UI shows the progress modal for manual installs and startup auto-sync.
        SendEvent("state", BuildState());
        try
        {
            SendPackProgress("Looking for modpack updates...", 0, 0, 0);
            long lastPackTick = 0;
            IProgress<PackProgress> progress = new GameRunner.DirectProgress<PackProgress>(p =>
            {
                long now = Environment.TickCount64;
                bool isEdge = p.Pct <= 0 || p.Pct >= 100 || (p.TotalFiles > 0 && p.FileCount >= p.TotalFiles);
                if (!isEdge && now - Interlocked.Read(ref lastPackTick) < 100) return;
                Interlocked.Exchange(ref lastPackTick, now);
                SendPackProgress(p.StepLabel, p.Pct, p.FileCount, p.TotalFiles);
            });

            ManagedState previous = ManagedFilesStore.Load();
            var syncer = new PackSyncer(Net.Client, _config.SimDownloads);
            // Run heavy network + disk hashing off the WinForms UI thread so the window and cursor stay 100% smooth.
            SyncResult sync = await Task.Run(
                () => syncer.SyncAsync(_options.TestMrpack, null, _config, previous, _options.ForceSync, progress, ct),
                ct);

            _config.InstalledPackVersion = sync.PackVersion;
            ConfigStore.Save(_config);

            if (_options.TestGame == null)
            {
                long lastGameTick = 0;
                IProgress<ProgressUpdate> gameProgress = new GameRunner.DirectProgress<ProgressUpdate>(u =>
                {
                    long now = Environment.TickCount64;
                    bool isEdge = (u.Fraction ?? 0) >= 0.999;
                    if (!isEdge && now - Interlocked.Read(ref lastGameTick) < 100) return;
                    Interlocked.Exchange(ref lastGameTick, now);
                    SendPackProgress(u.Status, 95 + (u.Fraction ?? 0) * 5, sync.CoreFileCount, Math.Max(sync.CoreFileCount, 1));
                });
                var game = new GameRunner();
                SendPackProgress("Checking Minecraft, Fabric and Java 21...", 95, sync.CoreFileCount, sync.CoreFileCount);
                InstallOutcome outcome = await Task.Run(
                    () => game.InstallAsync(sync, _config, _options.Repair, gameProgress, ct),
                    ct);
                Log.Info("Game install result: " + outcome.VersionName + ", installedNow=" + outcome.InstalledNow);
            }
            else
            {
                Log.Info("Test game mode: skipping the Minecraft/Fabric/Java download.");
            }

            _config.InstalledMcVersion = sync.MinecraftVersion;
            _config.InstalledFabricVersion = sync.FabricLoaderVersion;
            ConfigStore.Save(_config);
            GameOptions.EnsureNarratorOff(AppPaths.GameDir);
            if (!sync.OfflineFallback)
            {
                _lastPackSyncUtc = DateTimeOffset.UtcNow;
                _config.LastPackSyncUtc = _lastPackSyncUtc.ToUnixTimeSeconds();
                ConfigStore.Save(_config);
            }

            _lastInstallSkipped = sync.Skipped;
            _lastInstallResult = sync.Skipped ? "skipped" : sync.OfflineFallback ? "offline" : "installed";
            Log.Info($"Install flow done: pack {sync.PackVersion}, skipped={sync.Skipped}, offline={sync.OfflineFallback}, coreFiles={sync.CoreFileCount}");
            SendEvent("packDone", new { packName = PackName(ManagedFilesStore.Load()), packVersion = sync.PackVersion, skipped = sync.Skipped, offline = sync.OfflineFallback });
            return new { packVersion = sync.PackVersion, skipped = sync.Skipped, offlineFallback = sync.OfflineFallback, coreFiles = sync.CoreFileCount };
        }
        catch (OperationCanceledException)
        {
            Log.Info("Install cancelled by the user.");
            SendEvent("packFailed", new { message = "Install cancelled." });
            throw;
        }
        catch (Exception ex)
        {
            if (!_installQuiet) SendEvent("packFailed", new { message = ex.Message });
            throw;
        }
        finally
        {
            _installing = false;
            _installQuiet = false;
            _installCts?.Dispose();
            _installCts = null;
            SendEvent("state", BuildState());
        }
    }

    // ------------------------------------------------------------------ game process

    private void SendPackProgress(string step, double pct, int files, int total)
    {
        if (_installQuiet)
        {
            if (!step.StartsWith("Downloading", StringComparison.Ordinal) && !step.StartsWith("Installing", StringComparison.Ordinal)) return;
            _installQuiet = false;
            SendEvent("state", BuildState());
        }
        SendEvent("packProgress", new { stepLabel = step, pct, fileCount = files, total });
    }

    private async Task<object> StartGameAsync()
    {
        if (_gameProcess != null && !_gameProcess.HasExited)
            throw new InvalidOperationException("Minecraft is already running.");
        Account active = _accounts.Active ?? throw new InvalidOperationException("Add a Minecraft account first to unlock Play.");
        ManagedState managed = ManagedFilesStore.Load();
        if (!IsPackInstalled(managed))
            throw new InvalidOperationException("Install the modpack first.");

        _stoppedByUser = false;
        _updateDownload?.Cancel(); // the game gets the whole connection; the download goes on after it

        if (_options.TestGame != null)
        {
            string exe = _options.TestGame;
            string args = Path.GetFileName(exe).Equals("ping.exe", StringComparison.OrdinalIgnoreCase) ? "-t 127.0.0.1" : "";
            var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true };
            Process testProcess = Process.Start(psi) ?? throw new InvalidOperationException("Could not start the test game process.");
            _gameProcess = testProcess;
            _phase = "launching";
            Log.Info("Test game process started. PID=" + testProcess.Id);
            SendEvent("gamePhase", new { phase = "launching", pid = testProcess.Id });
            _ = WatchGameAsync(testProcess, 2500);
            return new { started = true, pid = testProcess.Id };
        }

        _launchCts = new CancellationTokenSource();
        CancellationToken launchToken = _launchCts.Token;
        try
        {
            await _startupCheck.WaitAsync(launchToken);
            CmlLib.Core.Auth.MSession? session = await PlayerSessionAsync(active, launchToken);
            // Skip the manifest network check if already verified within 6 hours
            // (persisted across launcher restarts so first PLAY click is instant; Repair always forces a full check).
            bool fastPathSkip = !_options.Repair
                && IsPackInstalled(managed)
                && Directory.Exists(Path.Combine(AppPaths.GameDir, "mods"))
                && (DateTimeOffset.UtcNow - _lastPackSyncUtc) < TimeSpan.FromHours(6);
            if (!fastPathSkip)
            {
                try
                {
                    Log.Info("Play: checking launcher-manifest.json for pack updates.");
                    await InstallFlowAsync();
                    managed = ManagedFilesStore.Load();
                    if (!IsPackInstalled(managed))
                        throw new InvalidOperationException("Install the modpack first.");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log.Warn("Play auto-update check did not finish: " + ex.Message);
                }
            }
            else
            {
                Log.Info("Fast-path launch: pack recently verified, skipping redundant update check.");
            }
            launchToken.ThrowIfCancellationRequested();

            // Mods that would crash the game, and the security scan
            if (!IsSelfTest)
            {
                string modsDir = Path.Combine(AppPaths.GameDir, "mods");
                if (Directory.Exists(modsDir))
                {
                    var coreNames = new HashSet<string>(managed.CoreFiles.Select(f => Path.GetFileName(f.Path) ?? ""), StringComparer.OrdinalIgnoreCase);
                    foreach (string jar in Directory.EnumerateFiles(modsDir, "*.jar", SearchOption.TopDirectoryOnly))
                    {
                        string fn = Path.GetFileName(jar);
                        if (coreNames.Contains(fn)) continue;
                        string? compatErr = ModrinthService.VerifyFabricJarCompatibility(jar, managed.MinecraftVersion, managed.FabricLoaderVersion);
                        if (compatErr != null)
                            throw new InvalidOperationException($"Incompatible mod in mods/: {fn}. {compatErr}");
                    }
                }
            }

            ModSecurityReport securityReport = ModSecurityInspector.InspectMods(AppPaths.GameDir, managed);
            if (securityReport.LaunchBlocked && !IsSelfTest)
            {
                SendEvent("toast", new { message = securityReport.Summary, error = true });
                throw new InvalidOperationException(securityReport.Summary);
            }
            if (securityReport.OverallBucket == "yellow" && !IsSelfTest)
            {
                SendEvent("toast", new { message = securityReport.Summary });
            }

            // JVM flags, RAM, VSync and FPS cap for this PC
            HardwareProfile hw = HardwareAutoTuner.Detect();
            HardwareAutoTuner.ApplyFirstRunGameDefaults(AppPaths.GameDir, _config, hw);
            GameOptions.SetFullscreen(AppPaths.GameDir, _config.Fullscreen);

            // Skin, account and the signed handshake for the game
            if (!IsSelfTest)
                await FollowLinkedPlayerAsync(active, launchToken);
            await GameBridgeSync.SyncBeforeLaunchAsync(AppPaths.GameDir, active, _config, managed, securityReport);

            SyncResult sync = PackOf(managed);

            var game = new GameRunner();
            long lastLaunchTick = 0;
            IProgress<ProgressUpdate> installProgress = new GameRunner.DirectProgress<ProgressUpdate>(u =>
            {
                long now = Environment.TickCount64;
                bool isEdge = (u.Fraction ?? 0) >= 0.999;
                if (!isEdge && now - Interlocked.Read(ref lastLaunchTick) < 100) return;
                Interlocked.Exchange(ref lastLaunchTick, now);
                SendEvent("launchProgress", new { stepLabel = u.Status, pct = (u.Fraction ?? 0) * 100 });
            });
            SendEvent("gamePhase", new { phase = "launching", pid = 0 });
            SendEvent("launchProgress", new { stepLabel = "Checking game files...", pct = 0 });
            _phase = "launching";
            InstallOutcome outcome = await Task.Run(
                () => game.InstallAsync(sync, _config, _options.Repair || _recheckGame, installProgress, launchToken),
                launchToken);
            _recheckGame = false;
            _config.InstalledMcVersion = sync.MinecraftVersion;
            _config.InstalledFabricVersion = sync.FabricLoaderVersion;
            ConfigStore.Save(_config);

            launchToken.ThrowIfCancellationRequested();
            SendEvent("launchProgress", new { stepLabel = $"Launching Minecraft {sync.MinecraftVersion}...", pct = 100 });
            int ramMb = _config.RamMb > 0 ? _config.RamMb : hw.RecommendedRamMb;
            Process process = await game.BuildAndStartAsync(new LaunchSpec
            {
                Username = active.Name,
                Uuid = active.Uuid,
                Session = session,
                VersionName = outcome.VersionName,
                RamMb = ramMb,
                Fullscreen = _config.Fullscreen,
                ResWidth = _config.ResWidth,
                ResHeight = _config.ResHeight,
                ExtraJvmArgs = _config.AutoTunePerformance ? hw.JvmArgs : Array.Empty<string>(),
            }, launchToken);

            _gameProcess = process;
            _phase = "launching";
            Log.Info($"Minecraft process started. PID={process.Id} (hw={hw.Tier}/{hw.GcMode}, bucket={securityReport.OverallBucket})");
            SendEvent("gamePhase", new { phase = "launching", pid = process.Id });
            _ = WatchGameAsync(process, 3000);
            return new { started = true, pid = process.Id, securityBucket = securityReport.OverallBucket, rankedEligible = securityReport.RankedEligible };
        }
        catch (OperationCanceledException)
        {
            _phase = "stopped";
            Log.Info("Launch cancelled by the user.");
            SendEvent("gamePhase", new { phase = "stopped", pid = 0 });
            SendEvent("toast", new { message = "Launch cancelled." });
            return new { started = false, cancelled = true };
        }
        catch when (_gameProcess == null)
        {
            _phase = "idle";
            throw;
        }
        finally
        {
            if (_launchCts != null)
            {
                _launchCts.Dispose();
                _launchCts = null;
            }
        }
    }

    /// <summary>A linked Google account starts the game as the player it is linked to, so the website takes its matches.</summary>
    private async Task FollowLinkedPlayerAsync(Account account, CancellationToken ct)
    {
        // A Microsoft account always plays as itself: its sign-in is only good for its own player.
        if (account.Type == "microsoft" || !account.GoogleLinked || string.IsNullOrWhiteSpace(account.WebsiteToken))
            return;
        string? uuid = await _site.GetLinkedPlayerUuidAsync(account.WebsiteToken, account.Name, ct);
        if (uuid != null)
            _accounts.SetUuid(account.Id, uuid);
    }

    private object CancelLaunch()
    {
        bool cancelled = false;
        try
        {
            if (_launchCts != null && !_launchCts.IsCancellationRequested)
            {
                _launchCts.Cancel();
                cancelled = true;
            }
            if (_installing && _installCts != null && !_installCts.IsCancellationRequested)
            {
                _installCts.Cancel();
                cancelled = true;
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Cancel launch: " + ex.Message);
        }
        Log.Info("Cancel launch requested. cancelled=" + cancelled);
        return new { cancelled };
    }

    private void NoGameRunning()
    {
        if (GameIsRunning)
            throw new InvalidOperationException("Close Minecraft first.");
    }

    private static DateTime LastGameLogUtc() => File.GetLastWriteTimeUtc(Path.Combine(AppPaths.GameDir, "logs", "latest.log"));

    /// <summary>Adds the game that just ended. If the launcher closed before it, the game's log says when that was.</summary>
    private void CountPlayTime(DateTime endedUtc)
    {
        if (_config.GameStartedUtc <= 0)
            return;
        long seconds = new DateTimeOffset(endedUtc).ToUnixTimeSeconds() - _config.GameStartedUtc;
        if (seconds is > 0 and < 48 * 3600)
            _config.PlaySeconds += seconds;
        _config.GameStartedUtc = 0;
        ConfigStore.Save(_config);
    }

    private CrashInfo? ReadCrash(DateTime startedUtc)
    {
        try
        {
            CrashInfo? crash = CrashReader.Read(AppPaths.GameDir, startedUtc,
                GameFiles.AddedMods(ManagedFilesStore.Load(), ExtraModsStore.Load()).Where(m => m.Enabled).ToList());
            _crashFile = crash?.File ?? "";
            if (crash != null) Log.Info($"Crash: {crash.Reason} mod={crash.ModId} file={Path.GetFileName(crash.File)}");
            return crash;
        }
        catch (Exception ex)
        {
            Log.Warn("The crash could not be read: " + ex.Message);
            return null;
        }
    }

    private async Task WatchGameAsync(Process process, int launchingDelayMs)
    {
        bool windowReady = false;
        DateTime startedUtc = DateTime.UtcNow;
        try
        {
            if (IsSelfTest)
            {
                if (launchingDelayMs > 0)
                    await Task.Delay(launchingDelayMs);
            }
            else
            {
                // Wait until Minecraft's actual window/overlay appears (up to 120s) before hiding/closing launcher.
                var waitStart = DateTime.UtcNow;
                while (!process.HasExited && (DateTime.UtcNow - waitStart).TotalSeconds < 120)
                {
                    try
                    {
                        process.Refresh();
                        if (process.MainWindowHandle != IntPtr.Zero)
                        {
                            windowReady = true;
                            break;
                        }
                    }
                    catch { }
                    await Task.Delay(400);
                }
                if (windowReady && !process.HasExited)
                    await Task.Delay(1200);
            }

            if (!process.HasExited)
            {
                _phase = "running";
                _config.GameStartedUtc = new DateTimeOffset(startedUtc).ToUnixTimeSeconds();
                ConfigStore.Save(_config);
                Log.Info("Game phase: Running (window visible). PID=" + process.Id);
                SendEvent("gamePhase", new { phase = "running", pid = process.Id });
                if (!IsSelfTest)
                {
                    ApplyLaunchBehavior(_config.LaunchBehavior, started: true);
                    // Looks at the mods again every 10 seconds
                    try { _watchdogCts?.Cancel(); _watchdogCts?.Dispose(); } catch { }
                    _watchdogCts = new CancellationTokenSource();
                    var watchdog = new RuntimeWatchdog();
                    _ = watchdog.RunAsync(process, AppPaths.GameDir, reason =>
                    {
                        SendEvent("toast", new { message = "Ranked disabled for this session: " + reason, error = true });
                    }, _watchdogCts.Token);
                }
            }

            await process.WaitForExitAsync();
            try { _watchdogCts?.Cancel(); _watchdogCts?.Dispose(); _watchdogCts = null; } catch { }
            HardwareAutoTuner.ApplyRuntimePriorities(process, enable: false);
            int code = process.ExitCode;
            bool wasStopped = _stoppedByUser;
            if (ReferenceEquals(_gameProcess, process))
            {
                _gameProcess = null;
                _phase = "idle";
            }
            Log.Info($"Game process exited. PID={process.Id} exitCode={code} stoppedByUser={wasStopped}");
            CountPlayTime(DateTime.UtcNow);
            CrashInfo? crash = code != 0 && !wasStopped && !IsSelfTest ? ReadCrash(startedUtc) : null;
            _recheckGame = code != 0 && !wasStopped && !windowReady && crash == null && !IsSelfTest;
            SendEvent("gameExited", new
            {
                pid = process.Id,
                exitCode = code,
                stopped = wasStopped,
                noWindow = _recheckGame,
                playSeconds = _config.PlaySeconds,
                crash = crash == null ? null : new { reason = crash.Reason, detail = crash.Detail, modId = crash.ModId, modName = crash.ModName },
            });
            _ = Task.Run(async () =>
            {
                try { await CheckLauncherUpdateAsync(); }
                catch (Exception ex) { Log.Warn("Launcher update check failed: " + ex.Message); }
            });
            if (!IsSelfTest)
                ApplyLaunchBehavior(_config.LaunchBehavior, started: false);
        }
        catch (Exception ex)
        {
            Log.Warn("Game watcher error: " + ex.Message);
        }
    }

    private void ApplyLaunchBehavior(string behavior, bool started)
    {
        if (behavior == "stay")
            return;
        if (behavior == "close")
        {
            if (started)
            {
                Log.Info("Launch behavior 'close': closing the launcher while Minecraft runs.");
                _form.BeginInvoke(new Action(() => _form.Close()));
            }
            return;
        }
        // minimize: hide while the game runs and restore on exit.
        if (started)
            _form.BeginInvoke(new Action(() => _form.HideForGame()));
        else
            _form.BeginInvoke(new Action(() => _form.RestoreAfterGame()));
    }

    private async Task<object> StopGameAsync()
    {
        Process? process = _gameProcess;
        if (process == null || process.HasExited)
        {
            _gameProcess = null;
            _phase = "idle";
            return new { stopped = true, wasRunning = false };
        }

        _stoppedByUser = true;
        int pid = process.Id;
        try
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException)
        {
            Log.Warn("STOP: process tree kill note: " + ex.Message);
        }
        Log.Info("STOP (End Task): killed process tree. PID=" + pid);
        _gameProcess = null;
        _phase = "stopped";
        SendEvent("gamePhase", new { phase = "stopped", pid });
        return new { stopped = true, wasRunning = true, pid };
    }

    // ------------------------------------------------------------------ accounts / google

    private Task<object> GoogleBeginAsync(string accountId)
    {
        Account account = _accounts.Find(accountId) ?? throw new InvalidOperationException("Account not found.");
        // Web-relayed link: the website (pvp-practice.pages.dev/#launcher-link) does the Google
        // sign-in with its own OAuth client, then redirects to the launcher loopback callback.
        string url = _google.Begin(account.Id, account.Name);
        string browserKey = _config.PreferredBrowser;
        object result = new
        {
            url,
            browserKey,
            browser = BrowserLauncher.DisplayName(browserKey),
            accountId = account.Id,
            accountName = account.Name,
        };
        return Task.FromResult(result);
    }

    private void OnGoogleCompleted(string accountId, bool ok, string message, string email, string token, string websiteIgn)
    {
        try
        {
            if (ok)
            {
                Account? account = _accounts.Find(accountId);
                if (account == null)
                {
                    SendEvent("googleResult", new { ok = false, accountId, error = "Account not found." });
                }
                else if (!GoogleLinkService.IsIgnMatch(account.Name, websiteIgn))
                {
                    // STRICT IGN OWNERSHIP: the website Google account must own this launcher account's IGN.
                    string mismatch = "This Google account is linked to " + (string.IsNullOrWhiteSpace(websiteIgn) ? "no Minecraft IGN" : websiteIgn.Trim()) + ", not " + account.Name + ". Please switch to " + account.Name + "'s Google account.";
                    Log.Warn("Google link blocked: " + mismatch);
                    SendEvent("googleResult", new { ok = false, accountId, error = mismatch });
                }
                else
                {
                    string display = string.IsNullOrWhiteSpace(email) ? message : email;
                    _accounts.MarkGoogleLinked(accountId, display, token);
                    SendEvent("googleResult", new { ok = true, accountId, email = display });
                }
            }
            else
            {
                SendEvent("googleResult", new { ok = false, accountId, error = message });
            }
        }
        catch (Exception ex)
        {
            Log.Error("Google link completion failed.", ex);
            SendEvent("googleResult", new { ok = false, accountId, error = ex.Message });
        }
        SendEvent("state", BuildState());
    }

    // ------------------------------------------------------------------ update of the launcher itself

    /// <summary>
    /// While the launcher is open: looks for a new version every 4 hours and downloads it in the background. The page
    /// then shows "Restart now". (An update that is out before the start is installed behind the splash.)
    /// </summary>
    private async Task LauncherUpdateLoopAsync()
    {
        if (_updateLoop)
            return;
        _updateLoop = true;
        if (await _form.StartUpdate)
            return;
        while (!_closing.IsCancellationRequested)
        {
            try
            {
                if (!GameIsRunning)
                    await CheckLauncherUpdateAsync();
                await Task.Delay(TimeSpan.FromHours(4), _closing.Token);
            }
            catch (OperationCanceledException) when (_closing.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                Log.Warn("Launcher update check failed: " + ex.Message); // no internet: the launcher works without it
                await Task.Delay(TimeSpan.FromMinutes(10));
            }
        }
    }

    private bool GameIsRunning => _gameProcess is { HasExited: false } || _launchCts != null;

    /// <summary>True when there is a newer version. Its download starts, or is already done.</summary>
    private async Task<bool> CheckLauncherUpdateAsync()
    {
        UpdateInfo? update = await LauncherUpdater.CheckAsync(_closing.Token);
        if (update == null)
            return false;
        if (_readyUpdate?.Info.Version != update.Version)
            _ = Task.Run(() => DownloadLauncherUpdateAsync(update));
        return true;
    }

    private async Task DownloadLauncherUpdateAsync(UpdateInfo update)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        if (Interlocked.CompareExchange(ref _updateDownload, cts, null) != null)
            return;
        try
        {
            int shown = -1;
            string file = await LauncherUpdater.DownloadAsync(update, new InlineProgress<double>(p =>
            {
                int pct = (int)(p * 100);
                if (pct == shown) return;
                shown = pct;
                SendEvent("launcherUpdate", new { status = "downloading", pct });
            }), cts.Token);
            _readyUpdate = (update, file);
        }
        catch (Exception ex)
        {
            Log.Warn("Launcher update download stopped: " + ex.Message); // goes on from here at the next check
        }
        finally
        {
            _updateDownload = null;
            SendEvent("launcherUpdate", new { status = _readyUpdate != null ? "ready" : "", pct = 0 });
        }
    }

    private object RestartToUpdate()
    {
        (UpdateInfo info, string file) = _readyUpdate ?? throw new InvalidOperationException("There is no update to install.");
        if (GameIsRunning)
            throw new InvalidOperationException("Close Minecraft first.");
        if (_installing || _activeModInstallCts != null)
            throw new InvalidOperationException("Mods are still being installed.");
        LauncherUpdater.Apply(info, file);
        _form.BeginInvoke(new Action(() => _form.Close()));
        return new { ok = true };
    }

    private async Task AutoUpdateOnStartupAsync()
    {
        try
        {
            if (await _form.StartUpdate || _installing || (_gameProcess != null && !_gameProcess.HasExited))
                return;
            Log.Info("Startup auto-update check.");
            await InstallFlowAsync(quiet: IsPackInstalled(ManagedFilesStore.Load()));
        }
        catch (Exception ex)
        {
            Log.Warn("Startup auto-update did not finish: " + ex.Message);
        }
    }

    private async Task<object> BuildFriendsAsync()
    {
        Account? acc = _accounts.Active;
        if (acc == null || !acc.GoogleLinked || string.IsNullOrWhiteSpace(acc.WebsiteToken))
        {
            return new
            {
                status = "not_linked",
                message = acc != null && acc.GoogleLinked
                    ? "Unlink Google and link it again to see your friends here."
                    : "Link with Google to sync Friends & Rivals from pvp-practice.pages.dev.",
                linked = acc?.GoogleLinked ?? false,
                friends = Array.Empty<object>(),
                requests = Array.Empty<object>(),
            };
        }

        FriendsData data = await _site.GetFriendsAsync(acc.WebsiteToken, CancellationToken.None);
        return new
        {
            status = data.Status,
            message = data.Message,
            linked = true,
            friends = data.Friends.Select(f => new { name = f.Name, uuid = f.Uuid, skin = f.Skin, points = f.Points, tier = f.Tier, streak = f.Streak }).ToList(),
            requests = data.Requests.Select(r => new { name = r.Name, points = r.Points, tier = r.Tier }).ToList(),
        };
    }

    // ------------------------------------------------------------------ leaderboard

    private async Task<object> BuildLeaderboardAsync(string filter)
    {
        filter = filter is "today" or "weekly" ? filter : "overall";
        LeaderboardData data = await _site.GetLeaderboardAsync(filter, CancellationToken.None);
        Account? active = _accounts.Active;
        bool shouldFetchPlayer = active != null && (active.GoogleLinked || string.Equals(active.Type, "microsoft", StringComparison.OrdinalIgnoreCase));
        PlayerStanding? my = shouldFetchPlayer ? await _site.GetPlayerAsync(active!.Name, CancellationToken.None) : null;
        LeaderboardEntry? topMatch = active != null
            ? data.Entries.FirstOrDefault(e => e.Name.Equals(active.Name, StringComparison.OrdinalIgnoreCase))
            : null;
        bool inTop = my != null && topMatch != null && topMatch.Rank == my.Rank;
        string resolvedUuid = !string.IsNullOrWhiteSpace(my?.Uuid) ? my!.Uuid : (topMatch?.Uuid ?? "");
        string resolvedSkin = !string.IsNullOrWhiteSpace(my?.Skin) ? my!.Skin : (topMatch?.Skin ?? "");

        return new
        {
            filter = data.Filter,
            season = data.SeasonName,
            status = data.Status,
            fromCache = data.FromCache,
            fetchedAtMs = data.FetchedAtMs,
            entries = data.Entries.Take(10).Select(e => new
            {
                rank = e.Rank,
                name = e.Name,
                uuid = e.Uuid,
                skin = e.Skin,
                points = e.Points,
                tier = e.Tier,
                streak = e.Streak,
            }).ToList(),
            my = my == null || active == null ? null : new
            {
                rank = my.Rank,
                name = active.Name,
                uuid = resolvedUuid,
                skin = resolvedSkin,
                points = my.Points,
                tier = my.Tier,
                rankTitle = my.Tier,
                streak = my.Streak,
                pointsToNext = my.PointsToNext,
                inTop10 = inTop,
                modes = my.Modes.Select(m => new
                {
                    mode = m.Mode,
                    tier = m.Tier,
                    tierName = m.TierName,
                    points = m.Points,
                    wins = m.Wins,
                    losses = m.Losses,
                    rank = m.Rank,
                    played = m.Played,
                }).ToList(),
            },
        };
    }

    // ------------------------------------------------------------------ mods

    private async Task<object> ModsListAsync(string query, string category, int offset = 0, int limit = 24)
    {
        category = category is "mods" or "resourcepacks" or "shaders" ? category : "mods";
        query = (query ?? "").Trim();
        offset = Math.Max(0, offset);
        limit = Math.Clamp(limit, 1, 50);
        ManagedState managed = ManagedFilesStore.Load();
        List<ExtraModRecord> extra = ExtraModsStore.Load();
        var extraIds = new HashSet<string>(extra.Select(e => e.ProjectId), StringComparer.OrdinalIgnoreCase);
        var coreIds = CoreModrinthProjectIds(managed);

        ModrinthSearchPage? page = null;
        string searchError = "";
        string cacheKey = (query + "|" + category + "|" + offset + "|" + limit).ToLowerInvariant();
        if (_modCache.TryGetValue(cacheKey, out var hit) && DateTime.UtcNow - hit.At < TimeSpan.FromMinutes(5))
        {
            page = hit.Page;
        }
        else
        {
            try
            {
                page = await _modrinth.SearchPageAsync(query, category, offset, limit, CancellationToken.None).ConfigureAwait(false);
                _modCache[cacheKey] = (DateTime.UtcNow, page);
            }
            catch (Exception ex)
            {
                searchError = "Modrinth search is offline: " + ex.Message;
                Log.Warn(searchError);
            }
        }

        var results = (page?.Hits ?? new List<ModrinthHit>()).Select(h =>
        {
            bool isCore = coreIds.Contains(h.ProjectId);
            bool isInstalled = isCore || extraIds.Contains(h.ProjectId);
            return (object)new
            {
                id = h.ProjectId,
                projectId = h.ProjectId,
                slug = h.Slug,
                name = h.Title,
                author = h.Author,
                cat = h.Category,
                downloads = FormatDownloads(h.Downloads),
                installed = isInstalled,
                core = isCore,
                desc = h.Description,
                icon = h.IconUrl,
            };
        }).ToList();

        // Batch-fetch Modrinth icons for all installed core + extra mods in one cached API call.
        if (offset == 0)
            await _modrinth.FetchIconsBatchAsync(coreIds.Concat(extraIds), CancellationToken.None).ConfigureAwait(false);

        return new
        {
            core = CoreModEntries(managed).ToList(),
            extra = AddedModEntries(),
            results,
            totalHits = page?.TotalHits ?? results.Count,
            offset,
            hasMore = page?.HasMore ?? false,
            searchError,
        };
    }

    /// <summary>Everything that is not part of the pack: from Modrinth, or a mod file the player put into the folder.</summary>
    private List<object> AddedModEntries()
    {
        List<ExtraModRecord> extras = ExtraModsStore.Load();
        List<LocalMod> files = GameFiles.AddedMods(ManagedFilesStore.Load(), extras);
        return files.Select(m => (object)new
        {
            id = m.Id,
            projectId = m.FromModrinth ? m.Id : "",
            name = m.Name,
            author = m.FromModrinth ? "Modrinth" : "Your file",
            cat = "mods",
            downloads = "",
            installed = true,
            core = false,
            own = !m.FromModrinth,
            enabled = m.Enabled,
            desc = m.Description.Length > 0 ? m.Description : m.FileName,
            icon = m.FromModrinth && _modrinth.GetCachedIcon(m.Id) is { Length: > 0 } icon ? icon : m.Icon,
        }).Concat(extras.Where(e => !files.Any(f => f.Id == e.ProjectId)).Select(e => (object)new
        {
            id = e.ProjectId,
            projectId = e.ProjectId,
            name = e.Title,
            author = "Modrinth",
            cat = e.Category,
            downloads = "",
            installed = true,
            core = false,
            desc = Path.GetFileName(e.Path),
            icon = _modrinth.GetCachedIcon(e.ProjectId),
        })).ToList();
    }

    private async Task<object> ModrinthDetailsAsync(string projectId)
    {
        if (string.IsNullOrWhiteSpace(projectId))
            throw new InvalidOperationException("Modrinth project id is missing.");

        ModrinthProjectDetails details;
        if (_modDetailCache.TryGetValue(projectId, out var cached) && DateTime.UtcNow - cached.At < TimeSpan.FromMinutes(10))
        {
            details = cached.Details;
        }
        else
        {
            details = await _modrinth.GetProjectDetailsAsync(projectId, CancellationToken.None).ConfigureAwait(false);
            _modDetailCache[projectId] = (DateTime.UtcNow, details);
        }

        ManagedState managed = ManagedFilesStore.Load();
        var coreIds = CoreModrinthProjectIds(managed);
        var extraIds = new HashSet<string>(ExtraModsStore.Load().Select(e => e.ProjectId), StringComparer.OrdinalIgnoreCase);
        bool isCore = coreIds.Contains(details.ProjectId);
        bool isInstalled = isCore || extraIds.Contains(details.ProjectId);

        return new
        {
            id = details.ProjectId,
            slug = details.Slug,
            title = details.Title,
            description = details.Description,
            body = details.Body,
            projectType = details.ProjectType,
            cat = details.Category,
            icon = details.IconUrl,
            downloads = FormatDownloads(details.Downloads),
            followers = FormatDownloads(details.Followers),
            categories = details.Categories,
            loaders = details.Loaders,
            gameVersions = details.GameVersions,
            license = details.License,
            updated = details.Updated,
            published = details.Published,
            sourceUrl = details.SourceUrl,
            issuesUrl = details.IssuesUrl,
            wikiUrl = details.WikiUrl,
            projectUrl = details.ProjectUrl,
            gallery = details.Gallery.Select(g => new { url = g.Url, title = g.Title, description = g.Description, featured = g.Featured }).ToList(),
            installed = isInstalled,
            core = isCore,
        };
    }

    private object CancelModrinthInstall()
    {
        CancellationTokenSource? cts = _activeModInstallCts;
        bool cancelled = false;
        try
        {
            if (cts != null && !cts.IsCancellationRequested)
            {
                cts.Cancel();
                cancelled = true;
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Cancel modrinth install: " + ex.Message);
        }
        Log.Info("Modrinth install cancel requested. cancelled=" + cancelled);
        return new { cancelled };
    }

    private async Task<object> ModrinthInstallAsync(string projectId, string title, string category, string query)
    {
        if (string.IsNullOrWhiteSpace(projectId))
            throw new InvalidOperationException("Modrinth project id is missing.");
        ManagedState managed = ManagedFilesStore.Load();
        if (!IsPackInstalled(managed))
            throw new InvalidOperationException("Install the modpack first.");
        if (CoreModrinthProjectIds(managed).Contains(projectId))
            return await ModsListAsync(query, category).ConfigureAwait(false);

        string safeTitle = string.IsNullOrWhiteSpace(title) ? projectId : title;

        using var cts = new CancellationTokenSource();
        CancellationTokenSource? previous = Interlocked.Exchange(ref _activeModInstallCts, cts);
        previous?.Dispose();
        CancellationToken ct = cts.Token;

        // Throttle modInstallProgress to at most once every 250 ms. Start and final events go out at once.
        object gate = new();
        long lastSentTick = 0;
        bool anySent = false;
        void Emit(string step, int pct, bool done = false, bool error = false, bool cancelled = false, bool force = false)
        {
            bool sendNow;
            lock (gate)
            {
                long now = Environment.TickCount64;
                if (force || done || !anySent || now - lastSentTick >= 250)
                {
                    sendNow = true;
                    anySent = true;
                    lastSentTick = now;
                }
                else
                {
                    sendNow = false;
                }
            }
            if (sendNow)
                SendEvent("modInstallProgress", new { projectId, title = safeTitle, step, pct, done, error, cancelled });
        }

        Emit("Checking Modrinth versions...", 12, force: true);
        var status = new InlineProgress<string>(s => Emit(s, 28));
        int lastPct = 28;
        var dlProgress = new InlineProgress<double>(ratio =>
        {
            int pct = Math.Clamp(30 + (int)Math.Round(ratio * 65.0), 30, 95);
            if (pct != lastPct)
            {
                lastPct = pct;
                Emit("Downloading " + safeTitle + " (" + pct + "%)", pct);
            }
        });
        try
        {
            // All HTTP and file I/O runs on a background thread so the window and mouse never stall.
            await Task.Run(() => _modrinth.InstallAsync(projectId, title, category, status, ct, dlProgress)).ConfigureAwait(false);
            Emit("Installed!", 100, done: true, force: true);
        }
        catch (OperationCanceledException)
        {
            Log.Info("Modrinth install cancelled by the user: " + safeTitle);
            Emit("Cancelled", 0, done: true, cancelled: true, force: true);
            return await ModsListAsync(query, category).ConfigureAwait(false);
        }
        catch
        {
            Emit("Failed", 0, done: true, error: true, force: true);
            throw;
        }
        finally
        {
            if (ReferenceEquals(_activeModInstallCts, cts))
                _activeModInstallCts = null;
        }
        return await ModsListAsync(query, category).ConfigureAwait(false);
    }

    private static string FormatDownloads(long downloads) => downloads switch
    {
        >= 1_000_000 => (downloads / 1_000_000.0).ToString("0.0", CultureInfo.InvariantCulture) + "M",
        >= 1_000 => (downloads / 1_000.0).ToString("0.0", CultureInfo.InvariantCulture) + "K",
        _ => downloads.ToString(CultureInfo.InvariantCulture),
    };

    // ------------------------------------------------------------------ settings / themes / looks

    private object ApplySetting(string key, JsonElement d)
    {
        switch (key)
        {
            case "ramGb":
                _config.RamMb = Math.Clamp(GetInt(d, "value", 4), 1, 32) * 1024;
                break;
            case "fullscreen":
                _config.Fullscreen = GetBool(d, "value", false);
                break;
            case "resWidth":
                _config.ResWidth = Math.Clamp(GetInt(d, "value", 1280), 320, 7680);
                break;
            case "resHeight":
                _config.ResHeight = Math.Clamp(GetInt(d, "value", 720), 240, 4320);
                break;
            case "launchBehavior":
                _config.LaunchBehavior = GetString(d, "value");
                break;
            case "simDownloads":
                _config.SimDownloads = Math.Clamp(GetInt(d, "value", 2), 1, 16);
                break;
            case "customCursor":
                _config.CustomCursor = GetBool(d, "value", true);
                break;
            case "hideCharacter":
                _config.HideCharacter = GetBool(d, "value", false);
                break;
            case "preferredBrowser":
                _config.PreferredBrowser = GetString(d, "value");
                break;
            case "selectedBg":
                _config.SelectedBg = GetString(d, "value");
                break;
            case "bgStyleMode":
                _config.BgStyleMode = GetString(d, "value");
                break;
            case "tutorialDone":
                _config.TutorialDone = GetBool(d, "value", false);
                break;
            default:
                throw new InvalidOperationException("Unknown setting: " + key);
        }
        ConfigStore.Save(_config);
        Log.Info($"Setting saved: {key} = {d.GetProperty("value")}");
        return BuildState();
    }

    private object UploadBackground(string dataUrl)
    {
        Account acc = _accounts.Active ?? throw new InvalidOperationException("Add a Minecraft account first.");
        var (bytes, ext) = DecodeDataUrl(dataUrl);
        _accounts.SetCustomBackground(acc.Id, bytes, ext);
        return BuildState();
    }

    private object UploadSkin(string accountId, string dataUrl, bool? slim, string name)
    {
        if (string.IsNullOrWhiteSpace(accountId))
            accountId = _accounts.Active?.Id ?? "";
        var (bytes, ext) = DecodeDataUrl(dataUrl);
        if (ext != ".png")
            throw new InvalidOperationException("Skin must be a PNG image.");
        _accounts.SetCustomSkin(accountId, bytes, slim, name);
        return BuildState();
    }

    private object UploadCape(string accountId, string dataUrl)
    {
        if (string.IsNullOrWhiteSpace(accountId))
            accountId = _accounts.Active?.Id ?? "";
        var (bytes, ext) = DecodeDataUrl(dataUrl);
        if (ext != ".png")
            throw new InvalidOperationException("Cape must be a PNG image.");
        _accounts.SetCustomCape(accountId, bytes);
        return BuildState();
    }

    private static (byte[] Bytes, string Ext) DecodeDataUrl(string dataUrl)
    {
        if (string.IsNullOrWhiteSpace(dataUrl))
            throw new InvalidOperationException("No file data was received.");
        int comma = dataUrl.IndexOf(',');
        if (comma < 0)
            throw new InvalidOperationException("The file data is not valid.");
        string header = dataUrl[..comma];
        string ext = ".png";
        if (header.Contains("image/jpeg", StringComparison.OrdinalIgnoreCase)) ext = ".jpg";
        else if (header.Contains("image/webp", StringComparison.OrdinalIgnoreCase)) ext = ".webp";
        byte[] bytes = Convert.FromBase64String(dataUrl[(comma + 1)..]);
        return (bytes, ext);
    }

    // ------------------------------------------------------------------ repair / diagnostics / danger zone

    private async Task<object> RepairAsync()
    {
        await _startupCheck;
        var syncer = new PackSyncer(Net.Client, _config.SimDownloads);
        var progress = new Progress<PackProgress>(p =>
            SendEvent("repairProgress", new { pct = Math.Round(p.Pct) }));
        RepairReport report = await syncer.RepairAsync(progress, CancellationToken.None);
        ManagedState managed = ManagedFilesStore.Load();
        if (IsPackInstalled(managed) && _options.TestGame == null)
        {
            var game = new GameRunner();
            IProgress<ProgressUpdate> gameProgress = new Progress<ProgressUpdate>(u =>
                SendEvent("repairProgress", new { pct = Math.Round((u.Fraction ?? 0) * 100) }));
            await Task.Run(() => game.InstallAsync(PackOf(managed), _config, true, gameProgress, CancellationToken.None));
        }
        return new { message = report.Message, failed = report.Failed };
    }

    private object ClearData(JsonElement args)
    {
        string mode = GetString(args, "mode");
        if (string.IsNullOrWhiteSpace(mode)) mode = "cache";
        bool isCacheOnly = string.Equals(mode, "cache", StringComparison.OrdinalIgnoreCase);

        bool doCache = isCacheOnly || GetBool(args, "cache", true);
        bool doSaves = !isCacheOnly && GetBool(args, "saves", false);
        bool doExtraMods = !isCacheOnly && GetBool(args, "extraMods", false);
        bool doResourcePacks = !isCacheOnly && GetBool(args, "resourcePacks", false);
        bool doShaderPacks = !isCacheOnly && GetBool(args, "shaderPacks", false);
        bool doScreenshotsLogs = !isCacheOnly && GetBool(args, "screenshotsAndLogs", false);
        bool doUserLooks = !isCacheOnly && GetBool(args, "userLooks", false);

        Log.Info($"Clear Data requested (mode={mode}, cache={doCache}, saves={doSaves}, extraMods={doExtraMods}, rp={doResourcePacks}, shaders={doShaderPacks}, logs={doScreenshotsLogs}, looks={doUserLooks}).");

        string gameRoot = Path.GetFullPath(AppPaths.GameDir);
        ManagedState managed = ManagedFilesStore.Load();
        HashSet<string> managedPaths = new(StringComparer.OrdinalIgnoreCase);
        foreach (string rel in managed.Files.Concat(managed.CoreFiles.Select(f => f.Path)))
        {
            try
            {
                managedPaths.Add(Path.GetFullPath(Path.Combine(gameRoot, rel.Replace('/', Path.DirectorySeparatorChar))));
            }
            catch { }
        }

        List<string> cleared = new();

        if (doCache)
        {
            TryClearDirectoryContents(AppPaths.TmpDir);
            TryClearDirectoryContents(AppPaths.DiagnosticsDir);
            _modCache.Clear();
            PackSyncer.TryCleanTemp();
            cleared.Add("Launcher cache & temp files");
        }

        List<ExtraModRecord> extras = ExtraModsStore.Load();
        bool extrasModified = false;

        if (doExtraMods)
        {
            List<ExtraModRecord> remaining = new();
            foreach (ExtraModRecord extra in extras)
            {
                bool isMod = string.IsNullOrWhiteSpace(extra.Category) ||
                             string.Equals(extra.Category, "mods", StringComparison.OrdinalIgnoreCase);
                if (isMod)
                {
                    TryDeleteGameFile(gameRoot, extra.Path, managedPaths);
                    extrasModified = true;
                }
                else
                {
                    remaining.Add(extra);
                }
            }
            extras = remaining;
            cleared.Add("Extra downloaded mods");
        }

        if (doResourcePacks)
        {
            TryClearNonManagedSubdir(gameRoot, "resourcepacks", managedPaths);
            int before = extras.Count;
            extras = extras.Where(x => !string.Equals(x.Category, "resourcepacks", StringComparison.OrdinalIgnoreCase)).ToList();
            if (extras.Count != before) extrasModified = true;
            cleared.Add("Extra resource packs");
        }

        if (doShaderPacks)
        {
            TryClearNonManagedSubdir(gameRoot, "shaderpacks", managedPaths);
            int before = extras.Count;
            extras = extras.Where(x => !string.Equals(x.Category, "shaders", StringComparison.OrdinalIgnoreCase)).ToList();
            if (extras.Count != before) extrasModified = true;
            cleared.Add("Extra shader packs");
        }

        if (extrasModified)
            ExtraModsStore.Save(extras);

        if (doSaves)
        {
            string savesDir = Path.GetFullPath(Path.Combine(gameRoot, "saves"));
            if (savesDir.StartsWith(gameRoot, StringComparison.OrdinalIgnoreCase))
                TryClearDirectoryContents(savesDir);
            cleared.Add("Minecraft worlds & saves");
        }

        if (doScreenshotsLogs)
        {
            foreach (string sub in new[] { "screenshots", "logs", "crash-reports" })
            {
                string dir = Path.GetFullPath(Path.Combine(gameRoot, sub));
                if (dir.StartsWith(gameRoot, StringComparison.OrdinalIgnoreCase))
                    TryClearDirectoryContents(dir);
            }
            if (Directory.Exists(AppPaths.LogsDir))
            {
                foreach (string f in Directory.EnumerateFiles(AppPaths.LogsDir))
                {
                    if (string.Equals(Path.GetFullPath(f), Path.GetFullPath(AppPaths.LogPath), StringComparison.OrdinalIgnoreCase))
                        continue;
                    try { File.Delete(f); } catch { }
                }
            }
            cleared.Add("Screenshots & game logs");
        }

        if (doUserLooks)
        {
            TryClearDirectoryContents(AppPaths.SkinsDir);
            TryClearDirectoryContents(AppPaths.CapesDir);
            TryClearDirectoryContents(AppPaths.BackgroundsDir);
            cleared.Add("Custom skins, capes & backgrounds");
        }

        // Accounts (accounts.json), launcher config.json, core modpack, and GameDir\config\* are NEVER touched.
        string msg = cleared.Count > 0
            ? "Cleared: " + string.Join(", ", cleared) + ". Accounts & config.json stayed safe."
            : "Nothing was selected to clear.";
        Log.Info("Clear Data complete: " + msg);
        return new { cleared = cleared.Count > 0, clearedItems = cleared, message = msg };
    }

    private static void TryClearDirectoryContents(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return;
            foreach (string file in Directory.EnumerateFiles(dir))
                try { File.Delete(file); } catch { }
            foreach (string sub in Directory.EnumerateDirectories(dir))
                try { Directory.Delete(sub, true); } catch { }
        }
        catch (Exception ex)
        {
            Log.Warn($"Clear dir ({dir}): {ex.Message}");
        }
    }

    private static void TryDeleteGameFile(string gameRoot, string relPath, HashSet<string> managedPaths)
    {
        try
        {
            string full = Path.GetFullPath(Path.Combine(gameRoot, relPath.Replace('/', Path.DirectorySeparatorChar)));
            if (!full.StartsWith(gameRoot, StringComparison.OrdinalIgnoreCase)) return;
            if (managedPaths.Contains(full)) return;
            if (File.Exists(full)) File.Delete(full);
        }
        catch (Exception ex)
        {
            Log.Warn($"Clear file ({relPath}): {ex.Message}");
        }
    }

    private static void TryClearNonManagedSubdir(string gameRoot, string subName, HashSet<string> managedPaths)
    {
        try
        {
            string dir = Path.GetFullPath(Path.Combine(gameRoot, subName));
            if (!dir.StartsWith(gameRoot, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(dir)) return;
            foreach (string file in Directory.EnumerateFiles(dir))
            {
                string full = Path.GetFullPath(file);
                if (managedPaths.Contains(full)) continue;
                try { File.Delete(full); } catch { }
            }
            foreach (string sub in Directory.EnumerateDirectories(dir))
            {
                string fullSub = Path.GetFullPath(sub);
                bool hasManaged = managedPaths.Any(m => m.StartsWith(fullSub + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
                if (hasManaged) continue;
                try { Directory.Delete(fullSub, true); } catch { }
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Clear subdir ({subName}): {ex.Message}");
        }
    }

    private object Uninstall(bool keepSaves)
    {
        Log.Info("Uninstall requested. keepSaves=" + keepSaves);
        var candidates = new List<string>
        {
            Path.Combine(AppPaths.InstallDir, "uninstall.exe"),
            Path.Combine(Path.GetDirectoryName(Environment.ProcessPath ?? "") ?? "", "uninstall.exe"),
            Path.Combine(AppPaths.InstallDir, "unins000.exe"),
            Path.Combine(Path.GetDirectoryName(Environment.ProcessPath ?? "") ?? "", "unins000.exe"),
        };
        try
        {
            foreach (string dir in new[] { AppPaths.InstallDir, Path.GetDirectoryName(Environment.ProcessPath ?? "") ?? "" })
            {
                if (dir.Length > 0 && Directory.Exists(dir))
                    candidates.AddRange(Directory.EnumerateFiles(dir, "unins*.exe"));
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Could not scan the install folder for an uninstaller: " + ex.Message);
        }
        string? uninstaller = candidates.Where(p => !string.IsNullOrEmpty(p)).Distinct(StringComparer.OrdinalIgnoreCase).FirstOrDefault(File.Exists);
        if (uninstaller == null)
            throw new InvalidOperationException("uninstall.exe was not found in the install folder. Run the Sprint Engine uninstaller from Windows Settings > Apps.");

        // Only once it is sure that the uninstall can start.
        if (!keepSaves)
        {
            try
            {
                string gameRoot = Path.GetFullPath(AppPaths.GameDir);
                string saves = Path.GetFullPath(Path.Combine(gameRoot, "saves"));
                if (saves.StartsWith(gameRoot, StringComparison.OrdinalIgnoreCase) && Directory.Exists(saves))
                    Directory.Delete(saves, true);
                foreach (string name in new[] { "tiers.txt", "screenshots" })
                {
                    string p = Path.GetFullPath(Path.Combine(gameRoot, name));
                    if (!p.StartsWith(gameRoot, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (File.Exists(p)) File.Delete(p);
                    else if (Directory.Exists(p)) Directory.Delete(p, true);
                }
                Log.Info("Uninstall: saves, screenshots and tiers.txt were removed (keep saves was off).");
            }
            catch (Exception ex)
            {
                Log.Warn("Uninstall cleanup: " + ex.Message);
            }
        }

        Process.Start(new ProcessStartInfo(uninstaller) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(uninstaller)! });
        Log.Info("uninstall.exe started: " + uninstaller);
        _form.BeginInvoke(new Action(() => _form.Close()));
        return new { started = true, uninstaller };
    }

    private object HandleWindowAction(string op)
    {
        _form.BeginInvoke(new Action(() =>
        {
            switch (op)
            {
                case "drag": _form.StartWindowDrag(); break;
                case "minimize": _form.WindowState = FormWindowState.Minimized; break;
                case "maximize": _form.WindowState = _form.WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized; break;
                case "close": _form.Close(); break;
            }
        }));
        return new { ok = true };
    }

    // ------------------------------------------------------------------ json helpers

    private static string GetString(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out JsonElement v)
            ? (v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.ToString())
            : "";

    private static bool GetBool(JsonElement e, string name, bool fallback)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out JsonElement v))
            return fallback;
        return v.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => bool.TryParse(v.GetString(), out bool b) && b,
            _ => fallback,
        };
    }

    private static int GetInt(JsonElement e, string name, int fallback)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out JsonElement v))
            return fallback;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int i))
            return i;
        if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out int s))
            return s;
        return fallback;
    }

    public void Dispose()
    {
        _closing.Cancel();
        try { _installCts?.Cancel(); } catch { }
        try { _launchCts?.Cancel(); } catch { }
        try { _activeModInstallCts?.Cancel(); } catch { }
        _google.Dispose();
        Log.Info("Bridge disposed.");
    }
}
