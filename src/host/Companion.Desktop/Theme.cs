using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Companion.Desktop;

/// <summary>How much something needs the owner: drives colors and dots everywhere (window, tray, overview).</summary>
internal enum Tone
{
    Neutral,
    Good,
    Warning,
    Bad,
}

/// <summary>
/// Companion's desktop look (M1.7): the phone app's dark palette (src/web/src/styles.css) on Windows. Under Windows
/// high-contrast themes everything falls back to the system colors, so the window stays readable. Text sizes
/// follow Windows' text scaling (they derive from the default font) and DPI (per-monitor v2).
/// </summary>
internal static class Theme
{
    /// <summary>High contrast: use the system's own colors and plain controls.</summary>
    public static bool HighContrast => SystemInformation.HighContrast;

    // The phone app's dark tokens (styles.css, prefers-color-scheme: dark).
    public static Color Rail => Pick(Color.FromArgb(0x0B, 0x0C, 0x10), SystemColors.Control);

    public static Color Background => Pick(Color.FromArgb(0x11, 0x13, 0x18), SystemColors.Window);

    public static Color Surface => Pick(Color.FromArgb(0x17, 0x19, 0x1F), SystemColors.Window);

    public static Color SurfaceRaised => Pick(Color.FromArgb(0x1F, 0x22, 0x2A), SystemColors.Control);

    public static Color SurfacePressed => Pick(Color.FromArgb(0x26, 0x2A, 0x33), SystemColors.ControlDark);

    public static Color Border => Pick(Color.FromArgb(0x2A, 0x2E, 0x37), SystemColors.WindowFrame);

    public static Color Text => Pick(Color.FromArgb(0xEC, 0xEE, 0xF3), SystemColors.WindowText);

    public static Color Muted => Pick(Color.FromArgb(0x9A, 0xA1, 0xB0), SystemColors.GrayText);

    public static Color Accent => Pick(Color.FromArgb(0x7B, 0x9B, 0xFF), SystemColors.Highlight);

    public static Color AccentHover => Pick(Color.FromArgb(0x95, 0xAF, 0xFF), SystemColors.Highlight);

    public static Color AccentText => Pick(Color.FromArgb(0x0B, 0x0C, 0x10), SystemColors.HighlightText);

    public static Color Good => Pick(Color.FromArgb(0x3C, 0xCF, 0x7D), SystemColors.WindowText);

    public static Color Warning => Pick(Color.FromArgb(0xF0, 0xB4, 0x29), SystemColors.WindowText);

    public static Color Bad => Pick(Color.FromArgb(0xFF, 0x6B, 0x6B), SystemColors.WindowText);

    public static Color ToneColor(Tone tone) => tone switch
    {
        Tone.Good => Good,
        Tone.Warning => Warning,
        Tone.Bad => Bad,
        _ => Muted,
    };

    // ---- Type: all derived from the default font, so Windows' "Text size" setting applies.

    private static readonly string Family = FontFamily.Families.Any(f => f.Name == "Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI";

    private static float Base => Control.DefaultFont.SizeInPoints < 9f ? 9.75f : Control.DefaultFont.SizeInPoints * 1.08f;

    public static Font Body { get; } = new(Family, Base);

    public static Font Small { get; } = new(Family, Base * 0.9f);

    public static Font Strong { get; } = new(Family, Base, FontStyle.Bold);

    public static Font Title { get; } = new(Family, Base * 1.55f, FontStyle.Bold);

    public static Font Heading { get; } = new(Family, Base * 1.15f, FontStyle.Bold);

    public static Font Code { get; } = new("Segoe UI", Base * 2.6f, FontStyle.Bold);

    public static Font Mono { get; } = new("Consolas", Base);

    private static Color Pick(Color dark, Color highContrast) => HighContrast ? highContrast : dark;

    // ---- Windows

    /// <summary>Dark title bar and caption to match (Windows 11; harmless elsewhere). Not under high contrast.</summary>
    public static void ApplyTitleBar(Form form)
    {
        if (HighContrast || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
        {
            return;
        }

        var on = 1;
        _ = DwmSetWindowAttribute(form.Handle, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref on, sizeof(int));
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            var caption = ColorTranslator.ToWin32(Rail);
            _ = DwmSetWindowAttribute(form.Handle, 35 /* DWMWA_CAPTION_COLOR */, ref caption, sizeof(int));
        }
    }

    /// <summary>
    /// Dark scrollbars for a control that scrolls (a page, the Activity list): Windows' own dark style, so they don't show
    /// light in the dark window. Not under high contrast, which keeps the system's colors.
    /// </summary>
    public static void DarkScrollbars(Control control)
    {
        if (HighContrast || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
        {
            return;
        }

        void Apply() => _ = SetWindowTheme(control.Handle, "DarkMode_Explorer", null);
        if (control.IsHandleCreated)
        {
            Apply();
        }

        control.HandleCreated += (_, _) => Apply();
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hwnd, string? appName, string? idList);

    // ---- Painting

    /// <summary>The color actually behind a control: the first ancestor with an opaque background.</summary>
    public static Color BackOf(Control? control)
    {
        for (var c = control; c is not null; c = c.Parent)
        {
            if (c.BackColor.A == 255)
            {
                return c.BackColor;
            }
        }

        return Background;
    }

    public static GraphicsPath RoundedRectangle(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        var d = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
        if (d <= 1)
        {
            path.AddRectangle(bounds);
            return path;
        }

        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// <summary>A small filled circle, e.g. a status dot, vertically centered at <paramref name="center"/>.</summary>
    public static void Dot(Graphics g, PointF center, float diameter, Color color)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var brush = new SolidBrush(color);
        g.FillEllipse(brush, center.X - (diameter / 2), center.Y - (diameter / 2), diameter, diameter);
    }

    /// <summary>
    /// "Working on it": a ring with a gap, where a status dot would be. <paramref name="frame"/> (0 to 11) turns the gap
    /// by 30 degrees a frame, so successive frames read as turning (see <see cref="BusyAnimation"/>).
    /// </summary>
    public static void Spinner(Graphics g, PointF center, float diameter, Color color, int frame)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var width = Math.Max(diameter / 4.5f, 1.5f);
        var d = diameter - width;
        using var pen = new Pen(color, width) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawArc(pen, center.X - (d / 2), center.Y - (d / 2), d, d, (frame % 12 * 30) - 90, 270);
    }

    /// <summary>Whether Windows shows animations (Settings › Accessibility › Visual effects): when off, spinners stand still.</summary>
    public static bool Animations => !SystemParametersInfo(0x1042 /* SPI_GETCLIENTAREAANIMATION */, 0, out var on, 0) || on;

    [DllImport("user32.dll", SetLastError = false)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint param, [MarshalAs(UnmanagedType.Bool)] out bool value, uint winIni);

    /// <summary>The dark tray menu (ToolStrip) colors.</summary>
    public static ToolStripRenderer MenuRenderer() =>
        HighContrast ? new ToolStripSystemRenderer() : new ToolStripProfessionalRenderer(new MenuColors());

    private sealed class MenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Surface;

        public override Color ImageMarginGradientBegin => Surface;

        public override Color ImageMarginGradientMiddle => Surface;

        public override Color ImageMarginGradientEnd => Surface;

        public override Color MenuBorder => Border;

        public override Color MenuItemBorder => SurfacePressed;

        public override Color MenuItemSelected => SurfacePressed;

        public override Color MenuItemSelectedGradientBegin => SurfacePressed;

        public override Color MenuItemSelectedGradientEnd => SurfacePressed;

        public override Color SeparatorDark => Border;

        public override Color SeparatorLight => Border;
    }
}
