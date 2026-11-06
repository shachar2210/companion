using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Companion.Desktop;

/// <summary>
/// The tray icons: the app's mark (Companion.ico) at the notification area's size, with a small dot for
/// the state: green connected, amber waiting, red error, none when ready or starting. Drawn once per look.
/// </summary>
internal sealed class TrayIcons : IDisposable
{
    private readonly Dictionary<TrayLook, Icon> _icons = [];

    public TrayIcons()
    {
        var size = SystemInformation.SmallIconSize;
        using var mark = LoadMark(size);
        foreach (var look in Enum.GetValues<TrayLook>())
        {
            _icons[look] = Draw(mark, size, look);
        }
    }

    public Icon this[TrayLook look] => _icons[look];

    /// <summary>The app's mark at a given size (also the window's icon).</summary>
    public static Icon LoadMark(Size size)
    {
        using var stream = typeof(TrayIcons).Assembly.GetManifestResourceStream("Companion.ico")
            ?? throw new InvalidOperationException("The Companion.ico resource is missing.");
        return new Icon(stream, size);
    }

    private static Icon Draw(Icon mark, Size size, TrayLook look)
    {
        using var bitmap = new Bitmap(size.Width, size.Height);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawIcon(mark, new Rectangle(Point.Empty, size));
            if (Dot(look) is { } color)
            {
                var d = Math.Max(6, size.Width * 7 / 16);
                var rect = new Rectangle(size.Width - d, size.Height - d, d - 1, d - 1);
                using var fill = new SolidBrush(color);
                using var ring = new Pen(Color.White, Math.Max(1f, size.Width / 16f));
                g.FillEllipse(fill, rect);
                g.DrawEllipse(ring, rect);
            }
        }

        var handle = bitmap.GetHicon();
        try
        {
            return (Icon)Icon.FromHandle(handle).Clone(); // The clone owns its own copy of the handle.
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    private static Color? Dot(TrayLook look) => look switch
    {
        TrayLook.Connected => Color.FromArgb(0x1F, 0x9D, 0x55),
        TrayLook.Waiting => Color.FromArgb(0xE0, 0x9B, 0x00),
        TrayLook.Error => Color.FromArgb(0xD6, 0x45, 0x45),
        _ => null,
    };

    public void Dispose()
    {
        foreach (var icon in _icons.Values)
        {
            icon.Dispose();
        }

        _icons.Clear();
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint handle);
}
