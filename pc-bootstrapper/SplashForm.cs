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
    private const double FadeInMs = 160, RunMs = 460, NameFromMs = 140, NameMs = 460, FullMs = 110, FadeOutMs = 180;
    private const double StreakSplit = 0.27; // between the two streaks of the logo
    private const int Blocks = 22, BlockWidth = 8, BlockGap = 2, BlockHeight = 8;

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 15 };
    private readonly bool _animate = AnimationsEnabled();
    private readonly SolidBrush _meterBrush = new(Color.White), _nameBrush = new(Color.White);
    private readonly StringFormat _format = new(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap };
    private readonly System.Drawing.Imaging.ColorMatrix _fade = new();
    private readonly System.Drawing.Imaging.ImageAttributes _streakLook = new();
    private Font? _title;
    private float _firstWidth, _secondWidth;
    private Bitmap? _background;
    private Bitmap? _runner, _streaks;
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
        BackColor = Color.FromArgb(18, 7, 11);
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

    /// <summary>The line under the meter. With a progress (0 to 1) the meter and a percentage show that. Safe to call from any thread.</summary>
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
        _runner = LoadLayer("splash/runner.png");
        _streaks = LoadLayer("splash/streaks.png");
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
        if (_background == null || _runner == null || _streaks == null)
            return;
        g.DrawImageUnscaled(_background, 0, 0);

        double now = _animate ? _clock.Elapsed.TotalMilliseconds : 10_000;
        int logo = Px(LogoSize), left = (ClientSize.Width - logo) / 2, top = Px(LogoTop);

        // The runner sprints in from the left; the streaks follow and keep flying past while the launcher loads.
        double t = Math.Min(1, now / RunMs), eased = 1 - Math.Pow(1 - t, 4);
        int away = (int)Math.Round((1 - eased) * logo * 0.7);
        for (int i = 0; i < 2; i++)
        {
            // The picture has the long streak in its upper part and the short one below it.
            int from = i == 0 ? 0 : (int)Math.Round(logo * StreakSplit), to = i == 0 ? (int)Math.Round(logo * StreakSplit) : logo;
            double wave = _animate ? Math.Sin(now / 170 + i * 2.2) : 0;
            _fade.Matrix33 = (float)Math.Clamp(t * t * (0.8 + 0.2 * wave), 0, 1);
            _streakLook.SetColorMatrix(_fade);
            var place = new Rectangle(left - away * 2 + (int)Math.Round(wave * logo * 0.03), top + from, logo, to - from);
            g.DrawImage(_streaks, place, 0, from, logo, to - from, GraphicsUnit.Pixel, _streakLook);
        }
        g.DrawImageUnscaled(_runner, left - away, top);

        DrawName(g, now);
        DrawMeter(g);
        string status = _status;
        double progress = Volatile.Read(ref _progress);
        if (progress >= 0)
            status += " " + (int)(Math.Clamp(progress, 0, 1) * 100) + "%";
        _nameBrush.Color = Color.FromArgb(208, 177, 169);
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
        _nameBrush.Color = Color.FromArgb(alpha, 251, 238, 228);
        g.DrawString("Sprint ", _title, _nameBrush, x - away, Px(194), _format);
        _nameBrush.Color = Color.FromArgb(alpha, 255, 104, 80);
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
            Color c = i >= Blocks - 5 ? Color.FromArgb(255, 217, 184) : Color.FromArgb(255, 104, 80);
            _meterBrush.Color = Color.FromArgb((int)(255 * part), c);
            g.FillRectangle(_meterBrush, block);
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
        int w = ClientSize.Width, h = ClientSize.Height;
        var bitmap = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using Graphics g = Graphics.FromImage(bitmap);
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var glow = new GraphicsPath())
        {
            glow.AddEllipse(w * 0.5f - w * 0.6f, h * 0.32f - w * 0.6f, w * 1.2f, w * 1.2f);
            using var brush = new PathGradientBrush(glow) { CenterColor = Color.FromArgb(52, 16, 26), SurroundColors = new[] { BackColor } };
            g.FillPath(brush, glow);
        }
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
            _meterBrush.Dispose();
            _nameBrush.Dispose();
            _title?.Dispose();
            _small?.Dispose();
            _format.Dispose();
            _background?.Dispose();
            _runner?.Dispose();
            _streaks?.Dispose();
            _streakLook.Dispose();
        }
        base.Dispose(disposing);
    }

    private static class Brushes
    {
        public static readonly SolidBrush Track = new(Color.FromArgb(66, 30, 42));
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
