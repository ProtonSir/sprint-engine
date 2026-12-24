using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Reflection;
using System.Runtime.InteropServices;

namespace PvPPractice;

/// <summary>
/// Small start-up window: logo, name and a moving line while the launcher page loads.
/// It runs on its own thread, so the animation stays smooth while the main window is busy.
/// </summary>
public sealed class SplashForm : Form
{
    private const int DesignWidth = 446, DesignHeight = 330, LogoSize = 144, LogoTop = 34;
    private const double FadeInMs = 160, SwordMs = 420, FadeOutMs = 180;

    /// <summary>Flying pixels of the logo: x, y in the 512 px drawing and opacity (same list as branding/make_logo.py).</summary>
    private static readonly (float X, float Y, float Alpha)[] Trail =
    {
        (376, 256, .55f), (400, 280, .35f), (352, 304, .4f), (376, 328, .22f), (328, 352, .25f),
        (232, 88, .5f), (208, 112, .35f), (184, 88, .22f), (160, 136, .25f), (424, 328, .14f),
    };

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 15 };
    private readonly bool _animate = AnimationsEnabled();
    private readonly SolidBrush _trailBrush = new(Color.White);
    private Bitmap? _background;
    private Bitmap? _sword;
    private volatile bool _closeRequested;
    private double _closingSince = -1;

    private SplashForm()
    {
        Text = "PvP Practice";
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
        double fadeOut = _closingSince < 0 ? 1 : 1 - (now - _closingSince) / FadeOutMs;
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
        if (Math.Abs(Opacity - opacity) > 0.001)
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

        // Moving line: the load has no known length, so it shows activity and no made-up percentage.
        // It also moves when Windows animations are off, or the launcher would look frozen.
        int barWidth = Px(220), barHeight = Px(4), barLeft = (ClientSize.Width - barWidth) / 2, barTop = Px(262);
        using var track = RoundedRect(new RectangleF(barLeft, barTop, barWidth, barHeight), barHeight / 2f);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.FillPath(Brushes.TrackColor, track);
        double p = _clock.Elapsed.TotalMilliseconds % 1300 / 1300;
        float part = barWidth * 0.38f, from = (float)(barLeft - part + (barWidth + part) * (0.5 - 0.5 * Math.Cos(Math.PI * p)));
        float x0 = Math.Max(from, barLeft), x1 = Math.Min(from + part, barLeft + barWidth);
        if (x1 - x0 > barHeight)
        {
            using var piece = RoundedRect(new RectangleF(x0, barTop, x1 - x0, barHeight), barHeight / 2f);
            g.FillPath(Brushes.Crimson, piece);
        }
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

        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        using var title = new Font("Segoe UI", Px(33), FontStyle.Bold, GraphicsUnit.Pixel);
        using var small = new Font("Segoe UI", Px(13), FontStyle.Regular, GraphicsUnit.Pixel);
        using var format = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap };
        using var white = new SolidBrush(Color.FromArgb(238, 241, 246));
        using var muted = new SolidBrush(Color.FromArgb(143, 152, 170));
        const string first = "PvP ", second = "Practice", loading = "Loading launcher...";
        float a = g.MeasureString(first, title, PointF.Empty, format).Width, b = g.MeasureString(second, title, PointF.Empty, format).Width;
        float x = (w - a - b) / 2;
        g.DrawString(first, title, white, x, Px(194), format);
        g.DrawString(second, title, Brushes.Crimson, x + a, Px(194), format);
        g.DrawString(loading, small, muted, (w - g.MeasureString(loading, small, PointF.Empty, format).Width) / 2, Px(279), format);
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
            _background?.Dispose();
            _sword?.Dispose();
        }
        base.Dispose(disposing);
    }

    private static class Brushes
    {
        public static readonly SolidBrush Crimson = new(Color.FromArgb(224, 62, 82));
        public static readonly SolidBrush TrackColor = new(Color.FromArgb(38, 43, 56));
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

    internal void Attach(SplashForm form)
    {
        lock (_lock)
        {
            _form = form;
            if (_closed)
                form.RequestClose();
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
