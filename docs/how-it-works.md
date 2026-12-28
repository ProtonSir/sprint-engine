# How the launcher works

Technical notes for people who read or change the code.

## First run and paths

- **Launcher files:** the folder chosen in the installer.
- **State, logs and user files:** `%AppData%\PvPPractice\`, the launcher's
  first name, kept so that updates find the accounts and settings
  (`config.json`, `accounts.json`, `managed_files.json`, `logs\bootstrapper.log`,
  `userfiles\skins`, `userfiles\backgrounds`).
- **Minecraft game data:** `PvPPracticeData` on the fixed local drive with the
  most free disk space (for example `D:\PvPPracticeData`). This path is saved in
  `config.json` as `game_dir`.
- **options.txt:** on the first modpack install (and every pack apply) the
  launcher writes `narrator:0` and `onboardAccessibility:false`, so Minecraft
  never shows the Narrator accessibility screen. Other option lines are kept.

## What the launcher does

1. **UI bridge:** the page posts `{action, reqId, data}` to C# with
   `window.chrome.webview.postMessage`. `LauncherBridge.cs` answers with
   `{type:"reply"}` and pushes `{type:"event"}` updates (state, install
   progress, game phase, Google result). The window starts maximized with a
   dark native titlebar.
2. **Modpack sync (`PackSyncer.cs`):** fetches
   `launcher-manifest.json` from the GitHub release `launcher-pack`, which also
   holds the pack. When GitHub is offline or returns an error and a pack is installed, it uses the installed
   pack. When `installed_pack_version`, `installed_mc_version`,
   `installed_fabric_version` and every core mod SHA hash match, it skips all
   downloads. Downloads stream to a `.part` file with HTTP Range resume, 3
   exponential retries, and `Simultaneous Downloads` from Settings (1-16,
   default 2). `saves/`, `screenshots/`, `options.txt` and `tiers.txt` are never
   written or removed by the pack sync.
   **Auto-update:** every launch and every Play check `launcher-manifest.json`. When
   `pack_version` changes, only files tracked in `managed_files.json` are
   updated (delta: overrides are rewritten only when their bytes changed, and a
   settings file the player changed stays unless the pack changed it too) and
   stale old pack files are removed. Extra mods added by the user in `mods/`
   are never modified or deleted.
3. **Game launch (`GameRunner.cs`):** needs a Microsoft account that owns
   Minecraft (Google linking is optional). Starts Minecraft with the RAM setting,
   Fullscreen and Resolution from `config.json`. The **STOP (End Task)** button
   kills the whole `java.exe` process tree (`Kill(entireProcessTree: true)`).
   The `When Minecraft Starts` setting supports Hide & Restore (default), Close
   Launcher (Low-End PC) and Keep Launcher Open.
4. **Accounts (`AccountManager.cs`):** Microsoft account sign-in through
   `CmlLib.Core.Auth.Microsoft` and Local accounts (offline UUID). Local
   accounts only work while a Microsoft account that owns Minecraft is signed
   in. `PremiumCheck.cs` asks Mojang for the player profile before every start;
   without internet the last answer counts for 7 days. A Microsoft account
   starts the game with its own session.
   Each account stores `google_linked`, `skin`, `skin_path`, `cape` and
   `custom_bg` in `accounts.json`.
5. **Link with Google (`GoogleLinkService.cs`):** a web-relayed link. The
   launcher opens
   `https://pvp-practice.pages.dev/#launcher-link?port=<port>&state=<state>&ign=<IGN>`
   in the Preferred Login Browser (Chrome by default, fallback System Default).
   The website runs its normal Google sign-in (or reuses the active site
   session) and redirects the browser to the launcher loopback listener
   `http://127.0.0.1:<port>/callback?state=..&token=..&email=..&ign=..`. The
   website session token is saved per account (`website_token` in
   `accounts.json`) and used for the Friends tab. **Copy Link** copies the relay
   link to the clipboard.
6. **Leaderboard and Friends (`WebsiteSyncService.cs`):** reads the
   Cloudflare-cached JSON from
   `https://pvp-practice-api.protonsir.workers.dev/api/leaderboard` (the same
   data the website uses; `pvp-practice.pages.dev` returns the HTML page for
   every path). Top 10 are shown; when the player's rank from
   `/api/player/<IGN>` is outside Top 10, the pinned **Your Global Standing**
   bar is shown. Friends and friend requests come from
   `GET /api/social/hub` with the saved website session token (Bearer). A
   website account must have its Minecraft IGN linked on the site once (6-letter
   game code) before the hub returns friends. Responses are cached in memory
   for 5 minutes and tab switches use the cache with no network calls.
   `pvp-practice.pages.dev` links open in the preferred browser.
7. **Mods (`ModrinthService.cs`):** real Modrinth v2 API filtered to
   Minecraft 1.21.11 + Fabric (`mods`, `resourcepacks`, `shaders`). CurseForge
   and local `.jar` uploads are blocked. All core modpack files are marked
   `CORE` and `Protected`.
8. **Looks:** the center carousel character uses a live WebGL `skinview3d`
   viewer (25 degree 3/4 default view: `playerObject.rotation.y = -0.42`,
   raised front-right camera, `IdleAnimation`, mouse-drag rotation). Side
   characters and the Looks preview use cached skinview3d snapshots. Preset
   skins are shaded 64x64 textures that paint only the base UV faces (the
   overlay layer stays transparent). Accounts on the default skin first try
   their real Minecraft skin from `https://minotar.net/skin/<IGN>` and fall back
   to the shaded preset when offline. Custom `.png` skins (64x64 or 64x32) and
   3D capes are stored per account. The **Looks** tab unlocks with 1 account;
   **Mods** stays locked until the modpack is installed. Clicking a side
   carousel character switches the active account; the center character only
   rotates (drag), and the `Skins & Capes` pill opens Looks.
   `skinview3d`, Tailwind and Lucide are bundled locally under
   `pc-bootstrapper/wwwroot/vendor` so the UI works offline.
9. **Settings:** RAM slider, Fullscreen, Resolution, Launch Behavior,
   Simultaneous Downloads, Sword Cursor, Hide Character Preview, Preferred
   Login Browser, Send Diagnostic Report (redacted zip under
   `diagnostics\`), Check and repair (mods and Minecraft files) + Undo (backs up
   damaged files to `repair-backup\`), Test Java Launch, Clear All Data (keeps
   saves), and Uninstall Launcher (starts the Inno Setup uninstaller).

## CLI flags (testing)

| Flag | Purpose |
| --- | --- |
| `--test-mrpack <path>` | Use a local `.mrpack` instead of the remote manifest |
| `--force-sync` | Apply the pack even when it is already installed |
| `--repair` | Re-run the Minecraft/Fabric/Java install |
| `--self-test` | Scripted UI test (with `--test-game`, which never starts Minecraft): 0 accounts, Play lock, Local account, install, options.txt, Play/STOP lifecycle |
| `--self-test-phase2` | Second-launch test: installed pack version skips downloads |
| `--test-game <exe>` | Test helper: use this program as the "game" process (for example `ping.exe`) |
