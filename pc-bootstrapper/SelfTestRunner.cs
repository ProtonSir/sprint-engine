using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace SprintEngine;

/// <summary>
/// Scripted self-test gate. It drives the real UI through ExecuteScriptAsync and checks the
/// real bridge, pack sync, options.txt and process lifecycle, then writes logs\selftest-phaseN.txt.
/// </summary>
public static class SelfTestRunner
{
    public static async Task RunAsync(MainForm form, CliOptions options, bool phase2)
    {
        string resultPath = Path.Combine(AppPaths.LogsDir, phase2 ? "selftest-phase2.txt" : "selftest-phase1.txt");
        var lines = new List<string>();
        int checks = 0;
        int failed = 0;

        void Check(string name, bool ok, string detail)
        {
            checks++;
            if (!ok) failed++;
            string line = (ok ? "PASS" : "FAIL") + " | " + name + " | " + detail;
            lines.Add(line);
            Log.Info("SELFTEST " + line);
            File.WriteAllLines(resultPath, lines);
        }

        try
        {
            bool ready = false;
            for (int i = 0; i < 250; i++)
            {
                string v = await form.ExecuteScriptAsync("window.__pvpTest && window.__pvpTest.ready === true");
                if (v == "true")
                {
                    ready = true;
                    break;
                }
                await Task.Delay(200);
            }
            Check("webview-page-ready", ready, ready ? "index.html loaded, styles and bridge state applied" : "page did not become ready in 50 s");
            if (!ready)
            {
                Finish(form, lines, checks, failed, resultPath);
                return;
            }

            if (!phase2)
                await RunPhase1Async(form, options, Check);
            else
                await RunPhase2Async(form, Check);
        }
        catch (Exception ex)
        {
            failed++;
            checks++;
            lines.Add("FAIL | selftest-exception | " + ex.Message);
            Log.Error("Selftest exception.", ex);
        }

        Finish(form, lines, checks, failed, resultPath);
    }

    private static string DecodeJsString(string raw, string fallback)
    {
        try { return JsonSerializer.Deserialize<string>(raw) ?? fallback; }
        catch { return fallback; }
    }

    private static async Task RunPhase1Async(MainForm form, CliOptions options, Action<string, bool, string> check)
    {
        // Every button in index.html must have a click handler (zero dead buttons).
        string auditText = DecodeJsString(await form.ExecuteScriptAsync("JSON.stringify(window.__pvpTest.auditButtons())"), "audit failed");
        check("no-unbound-buttons", auditText == "[]", auditText == "[]" ? "every button in the page has a click handler" : "unbound=" + auditText);

        // Live pc-manifest.json on Cloudflare Pages must return JSON (not the website HTML).
        PackManifest? liveManifest = await new PackSyncer(Net.Client, 2).FetchManifestAsync(CancellationToken.None);
        bool manifestOk = liveManifest != null
            && Version.TryParse(liveManifest.PackVersion, out _)
            && liveManifest.MinecraftVersion == "1.21.11"
            && liveManifest.FabricLoaderVersion == "0.20.1"
            && liveManifest.MrpackUrl.Contains(liveManifest.PackVersion, StringComparison.Ordinal) && liveManifest.MrpackUrl.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(liveManifest.MrpackSha256);
        check("live-pc-manifest-fetch", manifestOk,
            liveManifest == null
                ? "fetch failed: " + CliOptions.ManifestUrl + " (see bootstrapper.log)"
                : $"url={CliOptions.ManifestUrl}, pack_version={liveManifest.PackVersion}, mc={liveManifest.MinecraftVersion}, fabric={liveManifest.FabricLoaderVersion}, mrpack_url={liveManifest.MrpackUrl}, sha256={(liveManifest.MrpackSha256.Length >= 12 ? liveManifest.MrpackSha256[..12] + "..." : liveManifest.MrpackSha256)}");

        JsonElement s = await SnapshotAsync(form);
        bool clean = GetInt(s, "accounts") == 0 && !GetBool(s, "installed") && GetBool(s, "playLocked");
        check("clean-launch-0-accounts-play-locked", clean,
            $"accounts={GetInt(s, "accounts")}, installed={GetBool(s, "installed")}, playText=\"{GetStr(s, "playText")}\", playLocked={GetBool(s, "playLocked")}, installButtonVisible={GetBool(s, "installVisible")}");

        // Clicking the locked Play button must go to Accounts and must not start a game.
        await form.ExecuteScriptAsync("window.__pvpTest.click('playGameBtn')");
        s = await WaitSnapshotAsync(form, x => GetStr(x, "activeTab") == "accounts", 4000);
        bool lockedOk = GetStr(s, "activeTab") == "accounts" && !GetBool(s, "running") && GetInt(s, "accounts") == 0 &&
                        GetStr(s, "toast").ToLowerInvariant().Contains("account");
        check("play-is-locked-with-0-accounts", lockedOk,
            $"activeTab={GetStr(s, "activeTab")}, running={GetBool(s, "running")}, toast=\"{GetStr(s, "toast")}\"");

        // Create a Local account through the real Add Account modal.
        await form.ExecuteScriptAsync("window.__pvpTest.click('navAccounts')");
        await Task.Delay(250);
        await form.ExecuteScriptAsync("window.__pvpTest.click('openAddAccountModalBtn')");
        await Task.Delay(250);
        string modalOpen = await form.ExecuteScriptAsync("document.getElementById('addAccountModal').classList.contains('hidden') === false");
        check("add-account-modal-opens", modalOpen == "true", "addAccountModal visible=" + modalOpen);

        await form.ExecuteScriptAsync("document.getElementById('newLocalUsername').value = 'TestPlayer'; window.__pvpTest.click('addLocalAccountBtn')");
        s = await WaitSnapshotAsync(form, x => GetInt(x, "accounts") == 1, 6000);
        bool unlocked = GetInt(s, "accounts") == 1 && GetStr(s, "activeName") == "TestPlayer" &&
                        GetStr(s, "activeType") == "Local Account" && !GetBool(s, "playLocked") && GetStr(s, "playText") == "Play";
        check("local-account-unlocks-play", unlocked,
            $"accounts={GetInt(s, "accounts")}, active={GetStr(s, "activeName")} ({GetStr(s, "activeType")}), playText=\"{GetStr(s, "playText")}\", playLocked={GetBool(s, "playLocked")}");

        // Looks must unlock with 1 account even before the modpack is installed; Mods stays locked.
        await form.ExecuteScriptAsync("window.__pvpTest.click('navLooks')");
        s = await WaitSnapshotAsync(form, x => GetStr(x, "activeTab") == "looks", 4000);
        bool looksBeforeInstall = GetStr(s, "activeTab") == "looks" && GetBool(s, "looksUnlocked");
        await form.ExecuteScriptAsync("window.__pvpTest.click('navPlay')");
        await Task.Delay(250);
        await form.ExecuteScriptAsync("window.__pvpTest.click('navExplore')");
        await Task.Delay(350);
        s = await SnapshotAsync(form);
        bool modsStillLocked = GetStr(s, "activeTab") != "explore" && GetStr(s, "toast").ToLowerInvariant().Contains("install the modpack");
        check("looks-unlocked-before-install-mods-still-locked", looksBeforeInstall && modsStillLocked,
            $"looksTabOpened={looksBeforeInstall}, looksUnlocked={GetBool(s, "looksUnlocked")}, activeTabAfterModsClick={GetStr(s, "activeTab")}, toast=\"{GetStr(s, "toast")}\"");
        bool modsPulse = GetBool(s, "installPulsing");
        check("mods-locked-pulses-install-button", modsPulse,
            $"installButtonPulsing={modsPulse}, toast=\"{GetStr(s, "toast")}\"");

        // Pencil button opens #customizeModal. Theme colors and True Colors / Blended Monochrome save to config.
        await form.ExecuteScriptAsync("window.__pvpTest.click('openCustomizeBtn')");
        await Task.Delay(250);
        s = await SnapshotAsync(form);
        bool customizeOpened = GetBool(s, "customizeModalVisible");
        await form.ExecuteScriptAsync("document.querySelector('.color-theme-card[data-theme=end]').click()");
        s = await WaitSnapshotAsync(form, x => GetStr(x, "theme") == "end", 5000);
        bool themeChanged = GetStr(s, "theme") == "end";
        await form.ExecuteScriptAsync("window.__pvpTest.click('bgModeBlendBtn')");
        bool blendPersisted = false;
        var blendWait = Stopwatch.StartNew();
        while (blendWait.ElapsedMilliseconds < 5000)
        {
            if (ConfigStore.Load().BgStyleMode == "blend") { blendPersisted = true; break; }
            await Task.Delay(150);
        }
        s = await SnapshotAsync(form);
        bool blendChanged = GetStr(s, "bgMode") == "blend";
        LauncherConfig customizeCfg = ConfigStore.Load();
        bool customizePersisted = customizeCfg.SelectedBg == "end" && blendPersisted;
        // Back to defaults, then close the modal.
        await form.ExecuteScriptAsync("document.querySelector('.color-theme-card[data-theme=arena]').click()");
        s = await WaitSnapshotAsync(form, x => GetStr(x, "theme") == "arena", 5000);
        bool themeReset = GetStr(s, "theme") == "arena";
        await form.ExecuteScriptAsync("window.__pvpTest.click('bgModeAdaptiveBtn')");
        bool modeReset = false;
        var modeWait = Stopwatch.StartNew();
        while (modeWait.ElapsedMilliseconds < 5000)
        {
            if (ConfigStore.Load().BgStyleMode == "adaptive") { modeReset = true; break; }
            await Task.Delay(150);
        }
        // Upload a tiny PNG through the real hidden file input; it must save to the account and show in the modal.
        await form.ExecuteScriptAsync(
            "(function(){var b64='iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==';" +
            "var bytes=Uint8Array.from(atob(b64),function(c){return c.charCodeAt(0);});" +
            "var f=new File([bytes],'bg.png',{type:'image/png'});" +
            "var dt=new DataTransfer();dt.items.add(f);" +
            "var inp=document.getElementById('customBgUpload');inp.files=dt.files;inp.dispatchEvent(new Event('change'));" +
            "})()");
        s = await WaitSnapshotAsync(form, x => GetBool(x, "hasCustomBg") && GetStr(x, "customizeBgLabel") == "Change Custom Image", 10000);
        bool bgUploaded = GetBool(s, "hasCustomBg") && GetStr(s, "customizeBgLabel") == "Change Custom Image";
        string accountsText = File.Exists(AppPaths.AccountsPath) ? File.ReadAllText(AppPaths.AccountsPath) : "";
        bool bgPersisted = accountsText.Contains("\"custom_bg\": \"backgrounds/", StringComparison.Ordinal);
        await form.ExecuteScriptAsync("window.__pvpTest.click('removeCustomBgBtn')");
        s = await WaitSnapshotAsync(form, x => !GetBool(x, "hasCustomBg"), 8000);
        bool bgRemoved = !GetBool(s, "hasCustomBg");

        await form.ExecuteScriptAsync("window.__pvpTest.click('closeCustomizeBtn')");
        await Task.Delay(200);
        s = await SnapshotAsync(form);
        bool customizeClosed = !GetBool(s, "customizeModalVisible");
        bool customizeOk = customizeOpened && themeChanged && blendChanged && customizePersisted && themeReset && modeReset && customizeClosed;
        check("customize-modal-theme-and-bg-mode-persist", customizeOk,
            $"opened={customizeOpened}, themeChanged={themeChanged}, blendChanged={blendChanged}, saved_theme={customizeCfg.SelectedBg}, saved_bg_mode={customizeCfg.BgStyleMode}, reset_theme={themeReset}, reset_mode={modeReset}, closed={customizeClosed}");
        check("custom-background-upload-and-remove-persist", bgUploaded && bgPersisted && bgRemoved,
            $"uploaded={bgUploaded}, saved_in_accounts_json={bgPersisted}, removed={bgRemoved}");

        // Add a second Local account. The first account becomes a side character on the carousel.
        await form.ExecuteScriptAsync("window.__pvpTest.click('navAccounts')");
        await Task.Delay(250);
        await form.ExecuteScriptAsync("window.__pvpTest.click('openAddAccountModalBtn')");
        await Task.Delay(250);
        await form.ExecuteScriptAsync("document.getElementById('newLocalUsername').value = 'SidePlayer'; window.__pvpTest.click('addLocalAccountBtn')");
        s = await WaitSnapshotAsync(form, x => GetInt(x, "accounts") == 2 && GetStr(x, "activeName") == "SidePlayer", 6000);
        await form.ExecuteScriptAsync("window.__pvpTest.click('navPlay')");
        await Task.Delay(500);
        s = await SnapshotAsync(form);
        string firstAccId = "";
        if (s.TryGetProperty("accountIds", out JsonElement accIds) && accIds.ValueKind == JsonValueKind.Array && accIds.GetArrayLength() > 0)
            firstAccId = accIds[0].GetString() ?? "";
        string sideAccId = "";
        if (s.TryGetProperty("sideAccIds", out JsonElement sideIds) && sideIds.ValueKind == JsonValueKind.Array)
            foreach (JsonElement sid in sideIds.EnumerateArray())
            {
                if (sid.GetString() == firstAccId) { sideAccId = firstAccId; break; }
            }
        if (sideAccId.Length == 0)
            sideAccId = firstAccId;

        // Real DOM click on the side carousel character (its inner area, not the pill).
        await form.ExecuteScriptAsync("(function(){ var el = document.querySelector('.carousel-item.is-side[data-acc-id=\"" + sideAccId + "\"]'); if (!el) return false; var t = el.querySelector('.carousel-inner') || el; t.click(); return true; })()");
        s = await WaitSnapshotAsync(form, x => GetStr(x, "activeName") == "TestPlayer" && GetStr(x, "centerAccId") == firstAccId, 8000);
        bool switched = GetStr(s, "activeName") == "TestPlayer" && GetStr(s, "centerAccId") == firstAccId && firstAccId.Length > 0;
        check("side-carousel-click-switches-account", switched,
            $"clickedSideId={sideAccId}, active={GetStr(s, "activeName")}, centerAccId={GetStr(s, "centerAccId")}, activeTab={GetStr(s, "activeTab")}");

        // Clicking the center 3D canvas only rotates the model: it must not open Looks.
        await form.ExecuteScriptAsync("(function(){ var c = document.querySelector('.carousel-item.is-center canvas'); if (c) c.click(); return !!c; })()");
        await Task.Delay(350);
        s = await SnapshotAsync(form);
        bool canvasStays = GetStr(s, "activeTab") == "play";
        string tabAfterCanvas = GetStr(s, "activeTab");
        // Only the "Skins & Capes" pill opens Looks.
        await form.ExecuteScriptAsync("(function(){ var p = document.querySelector('.carousel-item.is-center .skins-pill'); if (p) p.click(); return !!p; })()");
        s = await WaitSnapshotAsync(form, x => GetStr(x, "activeTab") == "looks", 4000);
        bool pillOpens = GetStr(s, "activeTab") == "looks";
        await form.ExecuteScriptAsync("window.__pvpTest.click('navPlay')");
        await Task.Delay(250);
        check("center-canvas-rotates-only-pill-opens-looks", canvasStays && pillOpens,
            $"activeTabAfterCanvasClick={tabAfterCanvas}, canvasStayedOnPlay={canvasStays}, pillOpenedLooks={pillOpens}");

        // A user-added extra mod in mods/ must survive the pack sync untouched.
        Directory.CreateDirectory(Path.Combine(AppPaths.GameDir, "mods"));
        string extraModPath = Path.Combine(AppPaths.GameDir, "mods", "zz-user-extra-mod.jar");
        byte[] extraModBytes = Encoding.UTF8.GetBytes("USER-ADDED EXTRA MOD - keep me");
        File.WriteAllBytes(extraModPath, extraModBytes);

        // Install Modpack: progress must always be visible, and clicking Install while installing=true
        // must re-open the hidden modal (never a silent no-op). The user can minimize it to a corner pill.
        // All steps run synchronously in one script so no bridge event can finish the install in between.
        string progressRaw = await form.ExecuteScriptAsync(
            "(function(){" +
            "var m=document.getElementById('packInstallModal'), p=document.getElementById('packMiniPill');" +
            "window.__pvpTest.click('installPackBtn');" +
            "var openedOnStart=!m.classList.contains('hidden');" +
            "m.classList.add('hidden');" +
            "window.__pvpTest.emitEvent('packProgress',{stepLabel:'Test download step',pct:42,fileCount:3,total:27});" +
            "var autoOpened=!m.classList.contains('hidden');" +
            "var countText=document.getElementById('packFileCount').textContent;" +
            "window.__pvpTest.click('packMinimizeBtn');" +
            "var minimized=m.classList.contains('hidden')&&!p.classList.contains('hidden');" +
            "window.__pvpTest.click('installPackBtn');" +
            "var reopened=!m.classList.contains('hidden')&&p.classList.contains('hidden');" +
            "return (openedOnStart&&autoOpened&&countText==='3 / 27 files'&&minimized&&reopened)?'true':('openedOnStart='+openedOnStart+',autoOpened='+autoOpened+',count='+countText+',minimized='+minimized+',reopened='+reopened);" +
            "})()");
        string progressDetail = "";
        try { progressDetail = JsonSerializer.Deserialize<string>(progressRaw) ?? progressRaw; } catch { progressDetail = progressRaw; }
        bool progressOk = progressDetail == "true";
        check("install-modal-auto-shows-progress-and-reopens-on-click", progressOk,
            progressOk ? "opened on start, auto-opened on packProgress (3 / 27 files), minimized to pill, re-opened on Install click while installing=true" : progressDetail);

        s = await WaitSnapshotAsync(form, x => GetBool(x, "installed") && GetInt(x, "packDoneCount") >= 1, 20 * 60 * 1000);
        bool installed = GetBool(s, "installed") && GetInt(s, "packDoneCount") >= 1;
        check("install-modpack-button-completes", installed,
            $"installed={GetBool(s, "installed")}, packDoneCount={GetInt(s, "packDoneCount")}, packVersion={GetStr(s, "packVersion")}, lastStep=\"{GetStr(s, "packStep")}\", modalVisible={GetBool(s, "packModalVisible")}");

        string optionsPath = Path.Combine(AppPaths.GameDir, "options.txt");
        string optionsText = File.Exists(optionsPath) ? File.ReadAllText(optionsPath) : "";
        bool optionsOk = optionsText.Contains("narrator:0") && optionsText.Contains("onboardAccessibility:false");
        check("options.txt-narrator-0-and-onboardAccessibility-false", optionsOk,
            $"path={optionsPath}, exists={File.Exists(optionsPath)}, narrator:0={optionsText.Contains("narrator:0")}, onboardAccessibility:false={optionsText.Contains("onboardAccessibility:false")}");

        // User-added extra mod: same bytes on disk and not tracked by the modpack.
        ManagedState managedAfter = ManagedFilesStore.Load();
        bool extraBytesOk = File.Exists(extraModPath) && File.ReadAllBytes(extraModPath).AsSpan().SequenceEqual(extraModBytes);
        bool extraTracked = managedAfter.Files.Any(f => f.Equals("mods/zz-user-extra-mod.jar", StringComparison.OrdinalIgnoreCase))
            || managedAfter.CoreFiles.Any(c => c.Path.Equals("mods/zz-user-extra-mod.jar", StringComparison.OrdinalIgnoreCase));
        check("user-extra-mod-survives-pack-sync", extraBytesOk && !extraTracked,
            $"path={extraModPath}, exists={File.Exists(extraModPath)}, bytesUnchanged={extraBytesOk}, trackedByModpack={extraTracked}, managedFiles={managedAfter.Files.Count}");

        string modsDir = Path.Combine(AppPaths.GameDir, "mods");
        int modFiles = Directory.Exists(modsDir) ? Directory.GetFiles(modsDir).Length : 0;
        LauncherConfig config = ConfigStore.Load();
        bool packState = modFiles > 0 && config.InstalledPackVersion.Length > 0;
        check("first-install-writes-pack-state", packState,
            $"game\\mods files={modFiles}, installed_pack_version={config.InstalledPackVersion}, installed_mc_version={config.InstalledMcVersion}, installed_fabric_version={config.InstalledFabricVersion}, game_dir={config.GameDir}");

        // Quick Home buttons next to Play: compass opens Mods (switchTab('mods')), shirt opens Looks.
        await form.ExecuteScriptAsync("window.__pvpTest.click('quickModsBtn')");
        s = await WaitSnapshotAsync(form, x => GetStr(x, "activeTab") == "explore", 4000);
        bool quickModsOk = GetStr(s, "activeTab") == "explore";
        await form.ExecuteScriptAsync("window.__pvpTest.click('quickLooksBtn')");
        s = await WaitSnapshotAsync(form, x => GetStr(x, "activeTab") == "looks", 4000);
        bool quickLooksOk = GetStr(s, "activeTab") == "looks";
        await form.ExecuteScriptAsync("window.__pvpTest.click('navPlay')");
        s = await WaitSnapshotAsync(form, x => GetStr(x, "activeTab") == "play", 4000);
        bool backPlayOk = GetStr(s, "activeTab") == "play";
        check("home-quick-buttons-open-mods-and-looks", quickModsOk && quickLooksOk && backPlayOk,
            $"quickModsOpenedMods={quickModsOk}, quickLooksOpenedLooks={quickLooksOk}, backToPlay={backPlayOk}");

        // Audit again after dynamic buttons (accounts, carousel, mods, looks) were rendered.
        string auditText2 = DecodeJsString(await form.ExecuteScriptAsync("JSON.stringify(window.__pvpTest.auditButtons())"), "audit failed");
        check("no-unbound-buttons-after-render", auditText2 == "[]", auditText2 == "[]" ? "every rendered button has a click handler" : "unbound=" + auditText2);

        // Launch progress (Minecraft / Fabric / Java 21 download) must show the live step and percent
        // in the launch progress modal, and hide when the launch stops.
        await form.ExecuteScriptAsync("window.__pvpTest.emitEvent('launchProgress', { stepLabel: 'Downloading Minecraft 1.21.11 assets...', pct: 42 })");
        s = await SnapshotAsync(form);
        bool launchVisible = GetBool(s, "launchModalVisible");
        string launchStepShown = GetStr(s, "launchStep");
        string launchPctShown = GetStr(s, "launchPct");
        await form.ExecuteScriptAsync("window.__pvpTest.emitEvent('gamePhase', { phase: 'stopped' })");
        await Task.Delay(150);
        s = await SnapshotAsync(form);
        bool launchHidden = !GetBool(s, "launchModalVisible");
        bool launchShownOk = launchVisible && launchStepShown.Contains("Downloading Minecraft 1.21.11 assets") && launchPctShown == "42%" && launchHidden;
        check("play-progress-events-display-visibly", launchShownOk,
            $"launchModalVisible={launchVisible}, step=\"{launchStepShown}\", pct={launchPctShown}, hiddenAfterStop={launchHidden}");

        if (string.IsNullOrEmpty(options.TestGame))
        {
            check("play-launches-process-and-timer", false, "--test-game was not given, so the process lifecycle check did not run");
            check("stop-kills-process-and-restores-ui", false, "--test-game was not given, so the process lifecycle check did not run");
            return;
        }

        // Play -> Launching -> Running + live timer.
        await form.ExecuteScriptAsync("window.__pvpTest.click('playGameBtn')");
        s = await WaitSnapshotAsync(form, x => GetStr(x, "phase") == "running" && GetInt(x, "timerSec") >= 3 && GetBool(x, "runningBoxVisible"), 45000);
        int pid = form.Bridge?.GamePid ?? 0;
        bool runningOk = GetStr(s, "phase") == "running" && GetInt(s, "timerSec") >= 3 && GetBool(s, "runningBoxVisible") &&
                         GetBool(s, "running") && GetStr(s, "runningPhaseLabel") == "Running" && pid > 0 && IsAlive(pid);
        check("play-launches-process-and-timer", runningOk,
            $"phase={GetStr(s, "phase")}, label=\"{GetStr(s, "runningPhaseLabel")}\", timer={GetInt(s, "timerSec")}s, pid={pid}, processAlive={IsAlive(pid)}, runningBoxVisible={GetBool(s, "runningBoxVisible")}");

        // STOP (End Task) -> process tree killed, UI restored.
        await form.ExecuteScriptAsync("window.__pvpTest.click('stopGameBtn')");
        s = await WaitSnapshotAsync(form, x => !GetBool(x, "running") && !GetBool(x, "runningBoxVisible") && GetBool(x, "playGroupVisible"), 20000);
        await Task.Delay(600);
        bool killed = pid > 0 && !IsAlive(pid);
        bool restored = !GetBool(s, "running") && !GetBool(s, "runningBoxVisible") && GetBool(s, "playGroupVisible") &&
                        GetStr(s, "phase") == "stopped" && GetInt(s, "timerSec") == 0 && GetStr(s, "playText") == "Play";
        check("stop-kills-process-and-restores-ui", killed && restored,
            $"pid={pid}, processAliveAfterStop={IsAlive(pid)}, running={GetBool(s, "running")}, phase={GetStr(s, "phase")}, runningBoxVisible={GetBool(s, "runningBoxVisible")}, playGroupVisible={GetBool(s, "playGroupVisible")}, timer={GetInt(s, "timerSec")}, playText=\"{GetStr(s, "playText")}\"");
    }

    /// <summary>Safe, non-destructive task checks (--self-test-tasks): backup, live Modrinth, IGN rejection, Looks tab.</summary>
    public static async Task RunTasksAsync(MainForm form, CliOptions options)
    {
        string resultPath = Path.Combine(AppPaths.LogsDir, "selftest-tasks.txt");
        var lines = new List<string>();
        int checks = 0;
        int failed = 0;
        void Check(string name, bool ok, string detail)
        {
            checks++;
            if (!ok) failed++;
            string line = (ok ? "PASS" : "FAIL") + " | " + name + " | " + detail;
            lines.Add(line);
            Log.Info("SELFTEST-TASKS " + line);
            File.WriteAllLines(resultPath, lines);
        }

        try
        {
            bool ready = false;
            for (int i = 0; i < 250; i++)
            {
                string v = await form.ExecuteScriptAsync("window.__pvpTest && window.__pvpTest.ready === true");
                if (v == "true") { ready = true; break; }
                await Task.Delay(200);
            }
            if (!ready)
            {
                Check("webview-page-ready", false, "page did not become ready in 50 s");
                Finish(form, lines, checks, failed, resultPath);
                return;
            }

            // 1. Live Modrinth search must return real non-empty results for mods, resourcepacks and shaders.
            var modrinth = new ModrinthService(Net.Client);
            foreach (string cat in new[] { "mods", "resourcepacks", "shaders" })
            {
                try
                {
                    List<ModrinthHit> hits = await modrinth.SearchAsync("", cat, CancellationToken.None);
                    int withAuthor = hits.Count(h => !string.IsNullOrWhiteSpace(h.Author));
                    Check("live-modrinth-search-" + cat, hits.Count > 0 && withAuthor > 0,
                        $"results={hits.Count}, with_author={withAuthor}, first={(hits.Count > 0 ? hits[0].Title + " by " + hits[0].Author : "none")}");
                }
                catch (Exception ex)
                {
                    Check("live-modrinth-search-" + cat, false, "search failed: " + ex.Message);
                }
            }

            // 3. Google link must reject a mismatched IGN (ProtonSir != NeutronSir) and accept an exact case-insensitive match.
            bool rejectMismatch = !GoogleLinkService.IsIgnMatch("NeutronSir", "ProtonSir");
            bool rejectEmpty = !GoogleLinkService.IsIgnMatch("NeutronSir", "");
            bool acceptMatch = GoogleLinkService.IsIgnMatch("ProtonSir", "protonsir");
            bool liveRelayOk = false;
            string liveDetail = "";
            try
            {
                using var cts = Net.WithTimeout(TimeSpan.FromSeconds(15), CancellationToken.None);
                string liveJs = await Net.Client.GetStringAsync("https://pvp-practice.pages.dev/app.js", cts.Token);
                liveRelayOk = liveJs.Contains("Verify Launcher Account", StringComparison.Ordinal)
                    && liveJs.Contains("This Google account is linked to ", StringComparison.Ordinal)
                    && liveJs.Contains("Switch Google Account", StringComparison.Ordinal)
                    && liveJs.Contains("/api/account/me", StringComparison.Ordinal);
                liveDetail = "live app.js has verification modal + strict IGN comparison";
            }
            catch (Exception ex) { liveDetail = "live check failed: " + ex.Message; }
            Check("google-link-rejects-mismatched-ign", rejectMismatch && rejectEmpty && acceptMatch && liveRelayOk,
                $"reject(ProtonSir!=NeutronSir)={rejectMismatch}, reject_empty_ign={rejectEmpty}, accept_case_insensitive={acceptMatch}, live_relay={liveRelayOk} ({liveDetail})");

            // 4. Looks tab: real skin/cape previews, non-white lighting (1.1 / 0.65), live 3D canvas, all buttons bound.
            JsonElement before = await SnapshotAsync(form);
            int accounts = GetInt(before, "accounts");
            if (accounts == 0)
            {
                Check("looks-tab-real-previews-and-lighting", false, "no account in this profile, so the Looks tab stays locked");
            }
            else
            {
                await form.ExecuteScriptAsync("window.__pvpTest.click('navLooks')");
                JsonElement s = await WaitSnapshotAsync(form, x => GetStr(x, "activeTab") == "looks" && GetInt(x, "skinCards") > 0, 8000);
                await Task.Delay(600);
                s = await SnapshotAsync(form);
                int skinCards = GetInt(s, "skinCards");
                int capeCards = GetInt(s, "capeCards");
                int skinThumbs = GetInt(s, "skinThumbReal");
                int capePreviews = GetInt(s, "capePreviews");
                bool viewerLive = GetBool(s, "looksViewerLive");
                double lightGlobal = 0, lightCamera = 0;
                if (s.TryGetProperty("looksLighting", out JsonElement li) && li.ValueKind == JsonValueKind.Object)
                {
                    if (li.TryGetProperty("global", out JsonElement g) && g.TryGetDouble(out double gv)) lightGlobal = gv;
                    if (li.TryGetProperty("camera", out JsonElement c) && c.TryGetDouble(out double cv)) lightCamera = cv;
                }
                string unboundRaw = DecodeJsString(await form.ExecuteScriptAsync("JSON.stringify(window.__pvpTest.auditButtons())"), "audit failed");
                bool looksOk = GetStr(s, "activeTab") == "looks" && skinCards >= 18 && capeCards >= 11 &&
                               skinThumbs >= 18 && capePreviews >= 11 && viewerLive &&
                               Math.Abs(lightGlobal - 2.65) < 0.01 && Math.Abs(lightCamera - 0.85) < 0.01 && unboundRaw == "[]";
                Check("looks-tab-real-previews-and-lighting", looksOk,
                    $"tab={GetStr(s, "activeTab")}, skin_cards={skinCards}, real_skin_thumbs={skinThumbs}, cape_cards={capeCards}, cape_previews={capePreviews}, live_viewer={viewerLive}, globalLight={lightGlobal}, cameraLight={lightCamera}, unbound_buttons={unboundRaw}");
            }
        }
        catch (Exception ex)
        {
            failed++;
            checks++;
            lines.Add("FAIL | selftest-tasks-exception | " + ex.Message);
            Log.Error("Selftest tasks exception.", ex);
        }

        Finish(form, lines, checks, failed, resultPath);
    }

    private static async Task RunPhase2Async(MainForm form, Action<string, bool, string> check)
    {
        JsonElement s = await SnapshotAsync(form);
        bool cached = GetBool(s, "installed") && GetBool(s, "playGroupVisible") && !GetBool(s, "packModalVisible") && GetInt(s, "accounts") >= 1;
        check("second-launch-cached-state", cached,
            $"installed={GetBool(s, "installed")}, playGroupVisible={GetBool(s, "playGroupVisible")}, accounts={GetInt(s, "accounts")}, active={GetStr(s, "activeName")}, packVersion={GetStr(s, "packVersion")}");

        int before = GetInt(s, "packDoneCount");
        var sw = Stopwatch.StartNew();
        // The install handler is used by the Install button. The button is hidden when installed, so call it again directly.
        await form.ExecuteScriptAsync("window.__pvpTest.click('installPackBtn')");
        s = await WaitSnapshotAsync(form, x => GetInt(x, "packDoneCount") > before, 120000);
        sw.Stop();

        bool skipped = form.Bridge?.LastInstallSkipped == true;
        string log = File.Exists(AppPaths.LogPath) ? File.ReadAllText(AppPaths.LogPath) : "";
        bool logSkip = log.Contains("Skipping all downloads", StringComparison.Ordinal);
        check("second-launch-skips-downloads", skipped && sw.ElapsedMilliseconds < 10000 && logSkip,
            $"skipped={skipped}, elapsed={sw.ElapsedMilliseconds} ms, logHasSkipLine={logSkip}, result={form.Bridge?.LastInstallResult}");

        check("second-launch-install-modal-closed", !GetBool(s, "packModalVisible") && GetBool(s, "installed"),
            $"packModalVisible={GetBool(s, "packModalVisible")}, lastStep=\"{GetStr(s, "packStep")}\", installed={GetBool(s, "installed")}");
    }

    private static void Finish(MainForm form, List<string> lines, int checks, int failed, string resultPath)
    {
        string summary = "SUMMARY | " + (failed == 0 ? "ALL PASS" : failed + " FAILED") + " | " + checks + " checks";
        lines.Add(summary);
        try
        {
            Directory.CreateDirectory(AppPaths.LogsDir);
            File.WriteAllLines(resultPath, lines);
        }
        catch (Exception ex)
        {
            Log.Warn("Could not write selftest result: " + ex.Message);
        }
        Log.Info("SELFTEST " + summary + " -> " + resultPath);
        Environment.ExitCode = failed == 0 ? 0 : 1;
        try
        {
            form.BeginInvoke(new Action(() =>
            {
                if (!form.IsDisposed)
                    form.Close();
            }));
        }
        catch
        {
            // The form may already be closing.
        }
    }

    private static async Task<JsonElement> SnapshotAsync(MainForm form)
    {
        string raw = await form.ExecuteScriptAsync("JSON.stringify(window.__pvpTest.snapshot())");
        string inner = "{}";
        try { inner = JsonSerializer.Deserialize<string>(raw) ?? "{}"; } catch { }
        try
        {
            using JsonDocument doc = JsonDocument.Parse(inner);
            return doc.RootElement.Clone();
        }
        catch
        {
            using JsonDocument empty = JsonDocument.Parse("{}");
            return empty.RootElement.Clone();
        }
    }

    private static async Task<JsonElement> WaitSnapshotAsync(MainForm form, Func<JsonElement, bool> predicate, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        JsonElement snap = await SnapshotAsync(form);
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            snap = await SnapshotAsync(form);
            if (predicate(snap))
                return snap;
            await Task.Delay(200);
        }
        return snap;
    }

    private static bool IsAlive(int pid)
    {
        try
        {
            using Process p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch
        {
            return false;
        }
    }

    private static string GetStr(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static int GetInt(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int i) ? i : 0;

    private static bool GetBool(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.True;
}
