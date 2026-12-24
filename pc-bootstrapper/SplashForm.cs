using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Reflection;
using System.Runtime.InteropServices;

namespace SprintEngine;

/// <summary>
/// Small start-up window: the logo, the name coming together and an engine meter that revs while the launcher page loads.
/// It runs on its own thread, so the animation stays smooth while the main window is busy.
/// </summary>
public sealed class SplashForm : Form
{
    private const int DesignWidth = 446, DesignHeight = 330, LogoSize = 144, LogoTop = 34;
    private const double FadeInMs = 160, SwordMs = 420, NameFromMs = 140, NameMs = 460, FullMs = 110, FadeOutMs = 180;
    private const int Blocks = 22, BlockWidth = 8, BlockGap = 2, BlockHeight = 8;

    /// <summary>Flying pixels of the logo: x, y in the 512 px drawing and opacity (same list as branding/make_logo.py).</summary>
    private static readonly (float X, float Y, float Alpha)[] Trail =
    {
        (376, 256, .55f), (400, 280, .35f), (352, 304, .4f), (376, 328, .22f), (328, 352, .25f),
        (232, 88, .5f), (208, 112, .35f), (184, 88, .22f), (160, 136, .25f), (424, 328, .14f),
    };

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 15 };
    private readonly bool _animate = AnimationsEnabled();
    private readonly SolidBrush _trailBrush = new(Color.White), _nameBrush = new(Color.White);
    private readonly StringFormat _format = new(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap };
    private Font? _title;
    private float _firstWidth, _secondWidth;
    private Bitmap? _background;
    private Bitmap? _sword;
    private volatile bool _closeRequested;
    private volatile string _status = "Starting the engine";
    private double _progress = -1;
    private Font? _small;
    private double _closingSince = -1;

    private SplashForm()
    {
        Text = AppInfo.Name;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        BackColor = Color.FromArgb(11, 13, 17);
        Opacity = _animate ? 0 : 1;
        DoubleBuffered = true;
        ClientSize = new Size(Px(DesignWidth), Px(DesignHeight));
        _timer.Tick += (_, _) => Step();
    }

    /// <summary>Shows the splash on a new thread and returns at once. A splash that fails never stops the launcher.</summary>
    public static SplashHandle Start()
    {
        var handle = new SplashHandle();
        var thread = new Thread(() =>
        {
            try
            {
                using var form = new SplashForm();
                handle.Attach(form);
                Application.Run(form);
            }
            catch (Exception ex)
            {
                Log.Warn("Splash screen skipped: " + ex.Message);
            }
        }) { IsBackground = true, Name = "splash" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return handle;
    }

    /// <summary>The line under the meter. With a progress (0 to 1) the meter shows that. Safe to call from any thread.</summary>
    public void SetStatus(string status, double progress)
    {
        Volatile.Write(ref _progress, progress);
        _status = status;
    }

    /// <summary>Fades the splash out. Safe to call from any thread.</summary>
    public void RequestClose() => _closeRequested = true;

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            const int WS_EX_TOOLWINDOW = 0x00000080, WS_EX_NOACTIVATE = 0x08000000;
            CreateParams cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int round = 2, border = 0x005E4538; // rounded corners and the same steel rim as the main window (Windows 11)
        DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
        DwmSetWindowAttribute(Handle, 34, ref border, sizeof(int));
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        _title = new Font("Segoe UI", Px(33), FontStyle.Bold, GraphicsUnit.Pixel);
        _small = new Font("Segoe UI", Px(13), FontStyle.Regular, GraphicsUnit.Pixel);
        using (Graphics g = CreateGraphics())
        {
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            _firstWidth = g.MeasureString("Sprint ", _title, PointF.Empty, _format).Width;
            _secondWidth = g.MeasureString("Engine", _title, PointF.Empty, _format).Width;
        }
        _background = DrawBackground();
        _sword = LoadLayer("splash/sword.png");
        _clock.Restart();
        _timer.Start();
    }

    private void Step()
    {
        double now = _clock.Elapsed.TotalMilliseconds;
        if (_closeRequested && _closingSince < 0)
            _closingSince = now;
        double fadeOut = _closingSince < 0 ? 1 : 1 - (now - _closingSince - (_animate ? FullMs : 0)) / FadeOutMs;
        if (fadeOut <= 0 || (_closingSince >= 0 && !_animate))
        {
            _timer.Stop();
            Close();
            return;
        }
        Invalidate();
        if (!_animate)
            return;
        double opacity = Math.Min(Math.Min(1, now / FadeInMs), fadeOut);
        if (Math.Abs(Opacity - opacity) > 0.001) // the meter fills up first, then the window fades
            Opacity = opacity;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        if (_background == null || _sword == null)
            return;
        g.DrawImageUnscaled(_background, 0, 0);

        double now = _animate ? _clock.Elapsed.TotalMilliseconds : 10_000;
        int logo = Px(LogoSize), left = (ClientSize.Width - logo) / 2, top = Px(LogoTop);
        float unit = logo / 512f;

        // The sword thrusts in from the lower left, then the pixels around it glitter.
        double t = Math.Min(1, now / SwordMs);
        double eased = 1 - Math.Pow(1 - t, 4);
        int shift = (int)Math.Round((1 - eased) * logo * 0.3);
        using (var tile = RoundedRect(new RectangleF(left, top, logo, logo), logo * 0.22f))
        {
            GraphicsState state = g.Save();
            if (shift > 0)
                g.SetClip(tile);
            g.DrawImageUnscaled(_sword, left - shift, top + shift);
            g.Restore(state);
        }
        for (int i = 0; i < Trail.Length; i++)
        {
            (float x, float y, float alpha) = Trail[i];
            double glitter = _animate ? 0.65 + 0.5 * Math.Sin(now / 260 + i * 1.9) : 1;
            int a = (int)Math.Clamp(255 * alpha * glitter * t, 0, 255);
            _trailBrush.Color = Color.FromArgb(a, 255, 255, 255);
            g.FillRectangle(_trailBrush, left + (int)Math.Round(x * unit), top + (int)Math.Round(y * unit), (int)Math.Round(24 * unit), (int)Math.Round(24 * unit));
        }

        DrawName(g, now);
        DrawMeter(g);
        string status = _status;
        _nameBrush.Color = Color.FromArgb(143, 152, 170);
        g.DrawString(status, _small!, _nameBrush, (ClientSize.Width - g.MeasureString(status, _small!, PointF.Empty, _format).Width) / 2, Px(281), _format);
    }

    /// <summary>"Sprint" runs in from the left and "Engine" from the right, until they stand together.</summary>
    private void DrawName(Graphics g, double now)
    {
        double t = Math.Clamp((now - NameFromMs) / NameMs, 0, 1);
        if (t <= 0 || _title == null)
            return;
        double eased = 1 - Math.Pow(1 - t, 4);
        int alpha = (int)(255 * Math.Min(1, t * 2.2)), away = (int)Math.Round((1 - eased) * Px(74));
        float x = (ClientSize.Width - _firstWidth - _secondWidth) / 2;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        _nameBrush.Color = Color.FromArgb(alpha, 238, 241, 246);
        g.DrawString("Sprint ", _title, _nameBrush, x - away, Px(194), _format);
        _nameBrush.Color = Color.FromArgb(alpha, 224, 62, 82);
        g.DrawString("Engine", _title, _nameBrush, x + _firstWidth + away, Px(194), _format);
    }

    /// <summary>
    /// The load has no known length, so the meter shows a running engine and no made-up percentage. An update has one:
    /// there the meter shows the download. The meter also moves when Windows animations are off, or the
    /// launcher would look frozen.
    /// </summary>
    private void DrawMeter(Graphics g)
    {
        double now = _clock.Elapsed.TotalMilliseconds, progress = Volatile.Read(ref _progress), level = progress >= 0 ? progress : Rev(now);
        if (_closingSince >= 0) // the launcher is ready: full power
            level += (1 - level) * Math.Clamp((now - _closingSince) / FullMs, 0, 1);
        int width = Px(BlockWidth), gap = Math.Max(1, Px(BlockGap)), height = Px(BlockHeight);
        int left = (ClientSize.Width - Blocks * (width + gap) + gap) / 2, top = Px(260);
        double lit = level * Blocks;
        for (int i = 0; i < Blocks; i++)
        {
            var block = new Rectangle(left + i * (width + gap), top, width, height);
            g.FillRectangle(Brushes.Track, block);
            double part = Math.Clamp(lit - i, 0, 1);
            if (part <= 0)
                continue;
            Color c = i >= Blocks - 5 ? Color.FromArgb(255, 122, 134) : Color.FromArgb(224, 62, 82);
            _trailBrush.Color = Color.FromArgb((int)(255 * part), c);
            g.FillRectangle(_trailBrush, block);
        }
    }

    /// <summary>How far the meter is lit (0 to 1): two short revs at the start, then a running engine.</summary>
    private static double Rev(double now)
    {
        (double At, double Level)[] start = { (0, 0), (260, 0), (520, .55), (720, .24), (1080, .96), (1500, .5) };
        for (int i = 1; i < start.Length; i++)
        {
            if (now >= start[i].At)
                continue;
            double t = (now - start[i - 1].At) / (start[i].At - start[i - 1].At);
            return start[i - 1].Level + (start[i].Level - start[i - 1].Level) * t * t * (3 - 2 * t);
        }
        double run = now - start[^1].At, ease = Math.Min(1, run / 500);
        return .5 + ease * (.2 * Math.Sin(run / 330) + .05 * Math.Sin(run / 71));
    }

    /// <summary>Everything that does not move, drawn once.</summary>
    private Bitmap DrawBackground()
    {
        int w = ClientSize.Width, h = ClientSize.Height, logo = Px(LogoSize);
        var bitmap = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using Graphics g = Graphics.FromImage(bitmap);
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var glow = new GraphicsPath())
        {
            glow.AddEllipse(w * 0.5f - w * 0.6f, h * 0.32f - w * 0.6f, w * 1.2f, w * 1.2f);
            using var brush = new PathGradientBrush(glow) { CenterColor = Color.FromArgb(52, 19, 29), SurroundColors = new[] { BackColor } };
            g.FillPath(brush, glow);
        }
        using (Bitmap tile = LoadLayer("splash/tile.png"))
            g.DrawImageUnscaled(tile, (w - logo) / 2, Px(LogoTop));
        return bitmap;
    }

    private Bitmap LoadLayer(string name)
    {
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
            ?? throw new FileNotFoundException(name + " is missing in the launcher build.");
        using var source = new Bitmap(stream);
        int size = Px(LogoSize);
        var scaled = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using Graphics g = Graphics.FromImage(scaled);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(source, new Rectangle(0, 0, size, size));
        return scaled;
    }

    private int Px(double design) => (int)Math.Round(design * DeviceDpi / 96.0);

    private static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        float d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// <summary>Windows Settings > Accessibility > Visual effects > Animation effects.</summary>
    private static bool AnimationsEnabled()
    {
        if (Environment.GetEnvironmentVariable("SPRINTENGINE_ANIMATIONS") == "on") // for tests on a PC that has them off
            return true;
        const uint SPI_GETCLIENTAREAANIMATION = 0x1042;
        bool on = true;
        return !SystemParametersInfo(SPI_GETCLIENTAREAANIMATION, 0, ref on, 0) || on;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _trailBrush.Dispose();
            _nameBrush.Dispose();
            _title?.Dispose();
            _small?.Dispose();
            _format.Dispose();
            _background?.Dispose();
            _sword?.Dispose();
        }
        base.Dispose(disposing);
    }

    private static class Brushes
    {
        public static readonly SolidBrush Track = new(Color.FromArgb(38, 43, 56));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint param, [MarshalAs(UnmanagedType.Bool)] ref bool value, uint flags);
}

/// <summary>Closes the splash from the main thread, also when its window does not exist yet.</summary>
public sealed class SplashHandle
{
    private readonly object _lock = new();
    private SplashForm? _form;
    private bool _closed;
    private (string Text, double Progress)? _status;

    internal void Attach(SplashForm form)
    {
        lock (_lock)
        {
            _form = form;
            if (_status is { } status)
                form.SetStatus(status.Text, status.Progress);
            if (_closed)
                form.RequestClose();
        }
    }

    public void Show(string status, double progress = -1)
    {
        lock (_lock)
        {
            _status = (status, progress);
            _form?.SetStatus(status, progress);
        }
    }

    public void Close()
    {
        lock (_lock)
        {
            _closed = true;
            _form?.RequestClose();
        }
    }
}
