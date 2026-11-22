using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using Companion.Core.Screen;
using Companion.Windows.Screen;

namespace Companion.Host;

/// <summary>
/// Screen Preview's pictures for <c>--dry-run</c> (M2.1): a test pattern of two pretend displays, never the real
/// desktop, so a dry run (and the browser check) behaves the same on every PC and shows nothing private. Each picture
/// is numbered and has a moving mark, so Auto Refresh visibly changes it. The JPEG goes through the same encoder as the
/// real capture.
/// </summary>
internal sealed class DryRunScreenCapture(TimeProvider time) : IScreenCapture
{
    // Display 2 is larger than Auto Refresh's limit, so a full picture (2560 × 1440) and a preview (1920 × 1080) differ.
    private static readonly DisplayInfo[] Displays = [new(1920, 1080, true), new(2560, 1440, false)];

    // Where they pretend to be: display 2 left of and a little above the primary, so pointing from its picture uses
    // negative desktop coordinates, as a real second monitor there would.
    private static readonly DisplayArea[] Areas = [new(0, 0, 1920, 1080), new(-2560, -360, 2560, 1440)];
    private int _count;

    public IReadOnlyList<DisplayInfo> ListDisplays() => Displays;

    public IReadOnlyList<DisplayArea>? CurrentAreas() => Areas;

    // Pretend windows (M2.2, clicks check the window under them): one on each display, never changing.
    private static readonly DesktopWindow[] Windows = [new(0x1001, 100, 100, 1500, 900), new(0x1002, -2400, -300, -200, 1000)];

    public IReadOnlyList<DesktopWindow> CurrentWindows() => Windows;

    public ScreenCaptureResult Capture(int display, ScreenCaptureLimits limits)
    {
        var index = display >= 0 && display < Displays.Length ? display : 0;
        var source = Displays[index];
        var scale = Math.Min(1.0, Math.Min((double)limits.MaxWidth / source.Width, (double)limits.MaxHeight / source.Height));
        var width = Math.Max(1, (int)Math.Round(source.Width * scale));
        var height = Math.Max(1, (int)Math.Round(source.Height * scale));
        var number = Interlocked.Increment(ref _count);

        using var bitmap = new Bitmap(width, height);
        using (var g = Graphics.FromImage(bitmap))
        {
            Draw(g, width, height, index, number, time.GetLocalNow());
        }

        var image = ScreenEncoder.Jpeg(bitmap, limits.Quality);
        return image.Length > limits.MaxBytes
            ? ScreenCaptureResult.Of(ScreenCaptureStatus.TooLarge, Displays)
            : new ScreenCaptureResult(ScreenCaptureStatus.Captured, image, width, height, index, Displays) { Area = Areas[index], Windows = Windows };
    }

    private static void Draw(Graphics g, int width, int height, int display, int number, DateTimeOffset now)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.FromArgb(0x11, 0x13, 0x18));
        using var grid = new Pen(Color.FromArgb(0x2A, 0x2E, 0x37), 1);
        var step = Math.Max(20, width / 24);
        for (var x = 0; x < width; x += step)
        {
            g.DrawLine(grid, x, 0, x, height);
        }

        for (var y = 0; y < height; y += step)
        {
            g.DrawLine(grid, 0, y, width, y);
        }

        // A frame at the edges shows the whole display arrived, and the moving mark that it is a new picture.
        using var accent = new Pen(Color.FromArgb(0x7B, 0x9B, 0xFF), Math.Max(2, width / 400f));
        g.DrawRectangle(accent, 1, 1, width - 3, height - 3);
        var mark = height / 8f;
        var travel = width - (2 * mark);
        var position = number % 20 / 19f * travel;
        using var markBrush = new SolidBrush(Color.FromArgb(0x3C, 0xCF, 0x7D));
        g.FillEllipse(markBrush, mark / 2 + position, height - (mark * 1.5f), mark, mark);

        using var title = new Font("Segoe UI", Math.Max(10, height / 14f), FontStyle.Bold, GraphicsUnit.Pixel);
        using var body = new Font("Segoe UI", Math.Max(8, height / 28f), GraphicsUnit.Pixel);
        using var small = new Font("Segoe UI", Math.Max(6, height / 60f), GraphicsUnit.Pixel);
        using var text = new SolidBrush(Color.FromArgb(0xEC, 0xEE, 0xF3));
        using var muted = new SolidBrush(Color.FromArgb(0x9A, 0xA1, 0xB0));
        var left = width / 16f;
        g.DrawString("Companion · dry run", title, text, left, height / 6f);
        g.DrawString(
            string.Create(CultureInfo.InvariantCulture, $"Display {display + 1} of {Displays.Length} · {Displays[display].Width} × {Displays[display].Height} · picture {number} · {now:HH:mm:ss}"),
            body, muted, left, height / 6f + (height / 10f));
        g.DrawString(
            "A test pattern: a dry run never shows this PC's real screen. Zoom in: this line is small on purpose.",
            small, muted, left, height / 6f + (height / 5.5f));
    }
}
