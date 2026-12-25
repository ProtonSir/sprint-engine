using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace SprintEngine;

/// <summary>Full-window launcher window: native dark titlebar + WebView2 host for wwwroot/index.html.</summary>
public sealed class MainForm : Form
{
    /// <summary>".example" on purpose: Windows searches the network for a ".local" name, which cost 2 seconds at every start.</summary>
    private const string AppHost = "sprintengine.example";
    private const string OldAppHost = "pvppractice.local"; // until 2.0.2
    private const string FilesHost = "userfiles.sprintengine.example";
    private const string ScreenshotsHost = "screenshots.sprintengine.example";

    private readonly CliOptions _options;
    private readonly WebView2 _web = new();
    private LauncherBridge? _bridge;
    private SplashHandle? _splash;

    public LauncherBridge? Bridge => _bridge;
    public bool PageReady { get; private set; }

    /// <summary>True when a new launcher version was installed at the start: this one closes without showing its window.</summary>
    public Task<bool> StartUpdate { get; }

    public MainForm(CliOptions options, SplashHandle? splash = null)
    {
        _options = options;
        _splash = splash;
        if (splash != null)
            Opacity = 0; // unseen until the page is drawn (a cloaked or hidden window would not draw it at all)
        StartUpdate = splash == null || options.UpdateResult != null
            ? Task.FromResult(false)
            : Task.Run(() => LauncherUpdater.UpdateAtStartAsync(splash));
        Text = AppInfo.Name;
        FormBorderStyle = FormBorderStyle.None;
        BackColor = Color.FromArgb(7, 10, 18);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        Size = new Size(1320, 800);
        MinimumSize = new Size(1080, 690);
        WindowState = FormWindowState.Maximized;
        DpiChanged += (_, _) => { ApplyDpiBounds(); UpdateWindowRegion(); };
        SizeChanged += (_, _) => UpdateWindowRegion();
        try
        {
            string? exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
                Icon = Icon.ExtractAssociatedIcon(exe);
        }
        catch
        {
            // Default window icon is fine.
        }

        _web.Dock = DockStyle.Fill;
        _web.DefaultBackgroundColor = Color.FromArgb(7, 10, 18);
        Controls.Add(_web);

        Load += async (_, _) => await InitWebViewAsync();
        Load += async (_, _) =>
        {
            if (await StartUpdate)
                Close();
        };
        FormClosed += (_, _) =>
        {
            _splash?.Close();
            _bridge?.Dispose();
        };
    }

    protected override CreateParams CreateParams
    {
        get
        {
            const int WS_THICKFRAME = 0x00040000;
            const int WS_MINIMIZEBOX = 0x00020000;
            const int WS_MAXIMIZEBOX = 0x00010000;
            var cp = base.CreateParams;
            // Borderless (no WS_CAPTION) eliminates the windowed-mode ghost top strip and phantom
            // native hover buttons, while keeping Windows 11 Snap, rounded corners, and 8-edge resize.
            cp.Style |= WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyDpiBounds();
        ApplyDarkTitlebar();
        UpdateWindowRegion();
    }

    /// <summary>Swaps the splash for the finished main window. Does nothing the second time.</summary>
    private void RevealAfterSplash()
    {
        if (_splash == null || IsDisposed)
            return;
        SplashHandle splash = _splash;
        _splash = null;
        Opacity = 1;
        splash.Close();
        Activate();
    }

    private async Task RevealAfterAsync(int milliseconds)
    {
        await Task.Delay(milliseconds);
        if (!await StartUpdate)
            RevealAfterSplash();
    }

    public void StartWindowDrag()
    {
        if (IsDisposed) return;
        try
        {
            ReleaseCapture();
            SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
        }
        catch { }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_GETMINMAXINFO)
        {
            WmGetMinMaxInfo(m.HWnd, m.LParam);
            m.Result = IntPtr.Zero;
            return;
        }
        if (m.Msg == WM_NCCALCSIZE && m.WParam != IntPtr.Zero)
        {
            // Keep the full client area edge-to-edge (no ghost top strip, no padding inset).
            m.Result = IntPtr.Zero;
            return;
        }
        if (m.Msg == WM_NCHITTEST && WindowState == FormWindowState.Normal)
        {
            base.WndProc(ref m);
            if ((int)m.Result == HTCLIENT)
            {
                Point pt = PointToClient(new Point((short)(m.LParam.ToInt64() & 0xFFFF), (short)((m.LParam.ToInt64() >> 16) & 0xFFFF)));
                const int grip = 7;
                bool left = pt.X <= grip;
                bool right = pt.X >= ClientSize.Width - grip;
                bool top = pt.Y <= grip;
                bool bottom = pt.Y >= ClientSize.Height - grip;
                if (top && left) { m.Result = (IntPtr)HTTOPLEFT; return; }
                if (top && right) { m.Result = (IntPtr)HTTOPRIGHT; return; }
                if (bottom && left) { m.Result = (IntPtr)HTBOTTOMLEFT; return; }
                if (bottom && right) { m.Result = (IntPtr)HTBOTTOMRIGHT; return; }
                if (left) { m.Result = (IntPtr)HTLEFT; return; }
                if (right) { m.Result = (IntPtr)HTRIGHT; return; }
                if (top) { m.Result = (IntPtr)HTTOP; return; }
                if (bottom) { m.Result = (IntPtr)HTBOTTOM; return; }
            }
            return;
        }
        base.WndProc(ref m);
    }

    private void WmGetMinMaxInfo(IntPtr hwnd, IntPtr lParam)
    {
        var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
        IntPtr monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        if (monitor != IntPtr.Zero)
        {
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(monitor, ref mi))
            {
                RECT rcWork = mi.rcWork;
                RECT rcMon = mi.rcMonitor;
                // Stop strictly above the Windows taskbar instead of overlapping it like F11 fullscreen.
                mmi.ptMaxPosition.X = Math.Abs(rcWork.Left - rcMon.Left);
                mmi.ptMaxPosition.Y = Math.Abs(rcWork.Top - rcMon.Top);
                mmi.ptMaxSize.X = Math.Abs(rcWork.Right - rcWork.Left);
                mmi.ptMaxSize.Y = Math.Abs(rcWork.Bottom - rcWork.Top);
            }
        }
        Marshal.StructureToPtr(mmi, lParam, true);
    }

    private void UpdateWindowRegion()
    {
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            Region? oldRegion = Region;
            // Let Windows 11 DWM handle smooth anti-aliased rounded corners and native 3D drop shadow
            // instead of a hard-cut CreateRoundRectRgn (which looks flat and aliased in windowed mode).
            if (oldRegion != null)
            {
                Region = null;
                oldRegion.Dispose();
            }
        }
        catch { }
    }

    private void ApplyDpiBounds()
    {
        try
        {
            double scale = Math.Max(1.0, DeviceDpi / 96.0);
            Rectangle area = Screen.FromHandle(Handle).WorkingArea;
            // Guarantee at least ~1060x660 CSS pixels so Play, Hero, and Leaderboard never clip at any Windows GUI scale.
            int minW = Math.Min((int)Math.Round(1080 * scale), Math.Max(900, area.Width - 24));
            int minH = Math.Min((int)Math.Round(690 * scale), Math.Max(600, area.Height - 24));
            MinimumSize = new Size(minW, minH);
            if (WindowState == FormWindowState.Normal)
            {
                int w = Math.Max(minW, Math.Min((int)Math.Round(1240 * scale), area.Width - 40));
                int h = Math.Max(minH, Math.Min((int)Math.Round(760 * scale), area.Height - 40));
                Size = new Size(w, h);
            }
        }
        catch
        {
            // Fall back to constructor MinimumSize.
        }
    }

    private void ApplyDarkTitlebar()
    {
        try
        {
            int enabled = 1;
            // DWMWA_USE_IMMERSIVE_DARK_MODE (20 on Windows 10 2004+ / Windows 11, 19 on older builds)
            if (DwmSetWindowAttribute(Handle, 20, ref enabled, sizeof(int)) != 0)
                DwmSetWindowAttribute(Handle, 19, ref enabled, sizeof(int));
            // DWMWA_WINDOW_CORNER_PREFERENCE (33): 2 = DWMWCP_ROUND (smooth anti-aliased corners + native 3D drop shadow)
            int cornerPref = 2;
            DwmSetWindowAttribute(Handle, 33, ref cornerPref, sizeof(int));
            // DWMWA_BORDER_COLOR (34): subtle metallic steel rim (#38455e in 0x00BBGGRR) for 3D depth in windowed mode
            int borderColor = 0x005E4538;
            DwmSetWindowAttribute(Handle, 34, ref borderColor, sizeof(int));
            // DWMWA_CAPTION_COLOR (35): matches #090c15 launcher header seamlessly
            int captionColor = 0x00150C09; // 0x00BBGGRR -> #090c15
            int textColor = 0x00F8F2EE;    // #eef2f8
            DwmSetWindowAttribute(Handle, 35, ref captionColor, sizeof(int));
            DwmSetWindowAttribute(Handle, 36, ref textColor, sizeof(int));
        }
        catch (Exception ex)
        {
            Log.Warn("Dark titlebar not available: " + ex.Message);
        }
    }

    private async Task InitWebViewAsync()
    {
        try
        {
            _ = RevealAfterAsync(20_000); // never stay hidden when the page does not answer
            WebAssets.Extract();
            Directory.CreateDirectory(AppPaths.UserFilesDir);

            string movedMark = Path.Combine(AppPaths.WebViewDataDir, "saved-looks-moved");
            bool moveSavedLooks = Directory.Exists(AppPaths.WebViewDataDir) && !File.Exists(movedMark);
            CoreWebView2Environment environment = await CoreWebView2Environment.CreateAsync(null, AppPaths.WebViewDataDir);
            await _web.EnsureCoreWebView2Async(environment);
            CoreWebView2 core = _web.CoreWebView2;

            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsPinchZoomEnabled = false;
            bool debug = _options.SelfTest || _options.SelfTestPhase2 || _options.SelfTestTasks;
            core.Settings.AreDevToolsEnabled = debug;
            core.Settings.AreBrowserAcceleratorKeysEnabled = debug;

            core.SetVirtualHostNameToFolderMapping(AppHost, AppPaths.WebDir, CoreWebView2HostResourceAccessKind.Allow);
            core.SetVirtualHostNameToFolderMapping(FilesHost, AppPaths.UserFilesDir, CoreWebView2HostResourceAccessKind.Allow);

            if (moveSavedLooks)
                await MoveSavedLooksAsync(core);
            File.WriteAllText(movedMark, "");

            _bridge = new LauncherBridge(_options, this);
            core.SetVirtualHostNameToFolderMapping(ScreenshotsHost, GameFiles.ScreenshotsDir, CoreWebView2HostResourceAccessKind.DenyCors);

            core.WebMessageReceived += (_, e) =>
            {
                string json = e.WebMessageAsJson;
                _ = Task.Run(() => _bridge?.HandleMessageAsync(json));
            };
            core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                try
                {
                    BrowserLauncher.Open(e.Uri, _bridge?.Config.PreferredBrowser ?? "chrome");
                }
                catch (Exception ex)
                {
                    Log.Warn("New window link blocked: " + ex.Message);
                }
            };
            core.NavigationStarting += (_, e) =>
            {
                if (!e.Uri.StartsWith("https://" + AppHost + "/", StringComparison.OrdinalIgnoreCase))
                {
                    e.Cancel = true;
                    if (e.Uri.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                        BrowserLauncher.Open(e.Uri, _bridge?.Config.PreferredBrowser ?? "chrome");
                }
            };

            // The page posts {action:"hello"} when its script is running.
            core.WebMessageReceived += (_, e) =>
            {
                if (e.WebMessageAsJson.Contains("\"hello\"", StringComparison.Ordinal))
                {
                    PageReady = true;
                    Log.Info("WebView page is ready.");
                    _ = RevealAfterAsync(300); // the first full picture of the page
                }
            };

            Log.Info("Navigating to https://" + AppHost + "/index.html");
            core.Navigate("https://" + AppHost + "/index.html");

            if (_options.SelfTestTasks)
                _ = SelfTestRunner.RunTasksAsync(this, _options);
            else if (_options.SelfTest || _options.SelfTestPhase2)
                _ = SelfTestRunner.RunAsync(this, _options, _options.SelfTestPhase2);
        }
        catch (Exception ex)
        {
            Log.Error("WebView2 could not start.", ex);
            RevealAfterSplash();
            MessageBox.Show(
                "The launcher window could not start.\n\n" + ex.Message + "\n\nThe WebView2 Runtime is required (it is included with Windows 11 and Microsoft Edge).\n\nLog file:\n" + AppPaths.LogPath,
                AppInfo.Name,
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            Close();
        }
    }

    /// <summary>The page keeps saved skins and capes under its address, so they are carried over from the old address once.</summary>
    private static async Task MoveSavedLooksAsync(CoreWebView2 core)
    {
        try
        {
            core.SetVirtualHostNameToFolderMapping(OldAppHost, AppPaths.WebDir, CoreWebView2HostResourceAccessKind.Allow);
            var loaded = new TaskCompletionSource();
            void OnLoaded(object? sender, CoreWebView2NavigationCompletedEventArgs e) => loaded.TrySetResult();
            core.NavigationCompleted += OnLoaded;
            core.Navigate("https://" + OldAppHost + "/logo.png");
            await loaded.Task.WaitAsync(TimeSpan.FromSeconds(6));
            core.NavigationCompleted -= OnLoaded;
            string saved = await core.ExecuteScriptAsync("Object.fromEntries(['pvp_saved_skins_v1','pvp_saved_capes_v1'].map(k => [k, localStorage.getItem(k)]).filter(e => e[1]))");
            core.ClearVirtualHostNameToFolderMapping(OldAppHost);
            if (saved is "{}" or "null")
                return;
            await core.AddScriptToExecuteOnDocumentCreatedAsync(
                "for (const [k, v] of Object.entries(" + saved + ")) if (location.host === '" + AppHost + "' && !localStorage.getItem(k)) localStorage.setItem(k, v);");
            Log.Info("Saved skins and capes moved to the new page address.");
        }
        catch (Exception ex)
        {
            Log.Warn("Saved skins and capes were not moved: " + ex.Message);
        }
    }

    /// <summary>Posts a JSON message to the page. Safe to call from any thread.</summary>
    public void PostJson(string json)
    {
        if (IsDisposed)
            return;
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(() => PostJson(json))); } catch { }
            return;
        }
        try
        {
            WakePage();
            _web.CoreWebView2?.PostWebMessageAsJson(json);
        }
        catch (Exception ex)
        {
            Log.Warn("PostWebMessageAsJson failed: " + ex.Message);
        }
    }

    private void WakePage()
    {
        if (_web.CoreWebView2 is not { IsSuspended: true } core)
            return;
        core.Resume();
        core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Normal;
    }

    public async Task<string> ExecuteScriptAsync(string script)
    {
        if (InvokeRequired)
            return await (Task<string>)Invoke(new Func<Task<string>>(() => ExecuteScriptAsync(script)));
        try
        {
            return await _web.ExecuteScriptAsync(script);
        }
        catch (Exception ex)
        {
            Log.Warn("ExecuteScriptAsync failed: " + ex.Message);
            return "null";
        }
    }

    /// <summary>The hidden page sleeps and gives its memory back, so the game has it.</summary>
    public async void HideForGame()
    {
        Log.Info("Launch behavior 'minimize': hiding the launcher while Minecraft runs.");
        _web.Visible = false; // before Hide(): the page can only sleep when its own control was told to hide
        Hide();
        try
        {
            CoreWebView2 core = _web.CoreWebView2;
            core.MemoryUsageTargetLevel = CoreWebView2MemoryUsageTargetLevel.Low;
            bool asleep = await core.TrySuspendAsync();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
            Log.Info(asleep ? "The hidden page sleeps." : "The hidden page stays awake.");
        }
        catch (Exception ex)
        {
            Log.Warn("The hidden page stays awake: " + ex.Message);
        }
    }

    public void RestoreAfterGame()
    {
        Log.Info("Minecraft exited: restoring the launcher window.");
        if (IsDisposed)
            return;
        WakePage();
        Show();
        _web.Visible = true;
        if (WindowState == FormWindowState.Minimized)
            WindowState = FormWindowState.Maximized;
        else if (WindowState == FormWindowState.Maximized)
        {
            // Force a clean WM_NCCALCSIZE recalculation so the restored window never sits shifted down.
            WindowState = FormWindowState.Normal;
            WindowState = FormWindowState.Maximized;
        }
        Activate();
    }

    private const int WM_GETMINMAXINFO = 0x0024;
    private const int WM_NCCALCSIZE = 0x0083;
    private const int WM_NCHITTEST = 0x0084;
    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int MONITOR_DEFAULTTONEAREST = 0x00000002;
    private const int HTCLIENT = 1;
    private const int HTCAPTION = 2;
    private const int HTLEFT = 10;
    private const int HTRIGHT = 11;
    private const int HTTOP = 12;
    private const int HTTOPLEFT = 13;
    private const int HTTOPRIGHT = 14;
    private const int HTBOTTOM = 15;
    private const int HTBOTTOMLEFT = 16;
    private const int HTBOTTOMRIGHT = 17;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO { public POINT ptReserved, ptMaxSize, ptMaxPosition, ptMinTrackSize, ptMaxTrackSize; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int cx, int cy);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);
}
