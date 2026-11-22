using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using Companion.Core.Screen;
using Companion.Windows.Screen;

namespace Companion.Host.Tests;

/// <summary>
/// M2.1: how Screen Preview's picture formats compare (JPEG 70/75/85/90, PNG): size, encoding time, managed memory,
/// fidelity (PSNR against the uncompressed pixels, overall and on small text) and the time to send it over Wi-Fi.
/// Opt-in (COMPANION_SCREEN_BENCHMARK=1), a measurement rather than a test. The content is a synthetic desktop drawn
/// here (windows, 9 pt ClearType text, code, icons, a photo-like area); with COMPANION_SCREEN_CAPTURE_TESTS=1 as well,
/// the real screen too, reported as numbers only (never saved or shown). With COMPANION_SCREEN_BENCHMARK_OUT=&lt;folder&gt;,
/// magnified crops of the synthetic desktop's small text are saved there to compare by eye.
/// </summary>
public sealed class ScreenQualityBenchmark
{
    private static readonly (string Name, int Quality)[] Variants =
    [
        ("JPEG 70", 70),
        ("JPEG 75", 75),
        ("JPEG 80", 80),
        ("JPEG 85", 85),
        ("JPEG 90", 90),
        ("PNG", 0),
    ];

    [Fact]
    public void Compare_picture_formats()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("COMPANION_SCREEN_BENCHMARK") == "1", "Set COMPANION_SCREEN_BENCHMARK=1 to compare Screen Preview's picture formats.");
        var output = Environment.GetEnvironmentVariable("COMPANION_SCREEN_BENCHMARK_OUT");

        foreach (var (width, height) in new[] { (1920, 1080), (2560, 1440), (3840, 2160) })
        {
            using var desktop = SyntheticDesktop(width, height, out var text);
            Measure($"synthetic desktop {width}×{height}", desktop, text, output is null ? null : Path.Combine(output, $"{width}x{height}"));
        }

        if (Environment.GetEnvironmentVariable("COMPANION_SCREEN_CAPTURE_TESTS") == "1")
        {
            foreach (var limit in new[] { 1920, 3840 })
            {
                using var real = Win32ScreenCapture.CopyPrimaryForMeasurement(limit, limit);
                if (real is null)
                {
                    Report("real screen: locked or unavailable, not measured");
                    break;
                }

                Measure($"real screen, primary display at {real.Width}×{real.Height} (numbers only)", real, null, null);
            }
        }
    }

    private static void Measure(string title, Bitmap source, Rectangle? text, string? cropFolder)
    {
        Report($"\n{title}");
        Report("format   | size      | encode (median of 5) | managed alloc | PSNR all | PSNR text | text, brightness only | send at 20 / 50 Mbit/s");
        var reference = Pixels(source);
        if (cropFolder is not null && text is { } t)
        {
            Directory.CreateDirectory(cropFolder);
            SaveCrop(source, t, Path.Combine(cropFolder, "0-original.png"));
        }

        foreach (var (name, quality) in Variants)
        {
            Encode(source, quality); // Warm up the codec.
            var times = new List<double>();
            byte[] encoded = [];
            long allocated = 0;
            for (var i = 0; i < 5; i++)
            {
                var before = GC.GetAllocatedBytesForCurrentThread();
                var watch = Stopwatch.StartNew();
                encoded = Encode(source, quality);
                watch.Stop();
                allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                times.Add(watch.Elapsed.TotalMilliseconds);
            }

            using var decoded = new Bitmap(new MemoryStream(encoded));
            var pixels = Pixels(decoded);
            var all = Psnr(reference, pixels, source.Width, new Rectangle(0, 0, source.Width, source.Height));
            var small = text is { } r ? Psnr(reference, pixels, source.Width, r).ToString("F1", CultureInfo.InvariantCulture) + " dB" : "-";
            var luma = text is { } t2 ? Psnr(reference, pixels, source.Width, t2, lumaOnly: true).ToString("F1", CultureInfo.InvariantCulture) + " dB" : "-";
            var kb = encoded.Length / 1024.0;
            Report(string.Create(CultureInfo.InvariantCulture,
                $"{name,-8} | {kb,6:F0} KB | {times.Order().ElementAt(2),8:F1} ms          | {allocated / 1024.0 / 1024.0,6:F1} MB     | {all,5:F1} dB | {small,9} | {luma,21} | {encoded.Length * 8 / 20e3,5:F0} / {encoded.Length * 8 / 50e3,4:F0} ms"));
            if (cropFolder is not null && text is { } crop)
            {
                SaveCrop(decoded, crop, Path.Combine(cropFolder, $"{name.Replace(' ', '-').ToLowerInvariant()}.png"));
            }
        }
    }

    /// <summary>A desktop-like picture: wallpaper with a photo-like area, a light document window, a dark code window, a taskbar.</summary>
    private static Bitmap SyntheticDesktop(int width, int height, out Rectangle text)
    {
        var scale = height / 1080f;
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppRgb);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        using (var wallpaper = new LinearGradientBrush(new Rectangle(0, 0, width, height), Color.FromArgb(32, 64, 120), Color.FromArgb(150, 90, 140), 35f))
        {
            g.FillRectangle(wallpaper, 0, 0, width, height);
        }

        // Photo-like: many soft overlapping shapes (fine gradients and edges JPEG handles well and PNG doesn't).
        var random = new Random(42);
        for (var i = 0; i < 600; i++)
        {
            using var brush = new SolidBrush(Color.FromArgb(40, random.Next(256), random.Next(256), random.Next(256)));
            var size = random.Next(10, 120) * scale;
            g.FillEllipse(brush, (float)(random.NextDouble() * width * 0.35), (float)(random.NextDouble() * height * 0.9), size, size);
        }

        // A light document window with small UI text.
        var doc = new RectangleF(width * 0.30f, height * 0.08f, width * 0.40f, height * 0.78f);
        g.FillRectangle(Brushes.White, doc);
        using (var title = new SolidBrush(Color.FromArgb(243, 243, 243)))
        {
            g.FillRectangle(title, doc.X, doc.Y, doc.Width, 32 * scale);
        }

        using var ui = new Font("Segoe UI", 9f * scale);
        using var uiBold = new Font("Segoe UI", 9f * scale, FontStyle.Bold);
        g.DrawString("Quarterly notes.docx - Editor", ui, Brushes.Black, doc.X + 10 * scale, doc.Y + 8 * scale);
        var menu = new[] { "File", "Edit", "View", "Insert", "Format", "Tools", "Help" };
        for (var i = 0; i < menu.Length; i++)
        {
            g.DrawString(menu[i], ui, Brushes.DimGray, doc.X + (10 + i * 52) * scale, doc.Y + 40 * scale);
        }

        var lines = new[]
        {
            "The meeting moved to Thursday at 14:30; bring the revised figures for items 3.1 to 3.7.",
            "Totals: 1,284.50 + 37.95 + 412.00 = 1,734.45 (VAT excluded). Ref. INV-2026-0417-B",
            "Small print matters: l1I| O0 rn m cl d ,. ;: \"quotes\" 'apostrophes' (brackets) [12]",
            "Lorem ipsum dolor sit amet, consectetur adipiscing elit, sed do eiusmod tempor incididunt.",
        };
        var textTop = doc.Y + 80 * scale;
        for (var i = 0; i < 24; i++)
        {
            g.DrawString(lines[i % lines.Length], i % 6 == 0 ? uiBold : ui, Brushes.Black, doc.X + 24 * scale, textTop + i * 20 * scale);
        }

        text = Rectangle.Round(new RectangleF(doc.X + 20 * scale, textTop, Math.Min(doc.Width - 40 * scale, 520 * scale), 200 * scale));

        // A dark code window.
        var code = new RectangleF(width * 0.62f, height * 0.40f, width * 0.35f, height * 0.50f);
        using (var dark = new SolidBrush(Color.FromArgb(30, 30, 30)))
        {
            g.FillRectangle(dark, code);
        }

        using var mono = new Font("Consolas", 10f * scale);
        var colors = new[] { Color.FromArgb(86, 156, 214), Color.FromArgb(206, 145, 120), Color.FromArgb(220, 220, 170), Color.FromArgb(106, 153, 85), Color.Gainsboro };
        for (var i = 0; i < 22; i++)
        {
            using var brush = new SolidBrush(colors[i % colors.Length]);
            g.DrawString($"{i + 1,3}  const value{i} = compute(items[{i}], {{ limit: {i * 7} }}); // note {i}", mono, brush, code.X + 8 * scale, code.Y + (8 + i * 17) * scale);
        }

        // A taskbar with icons.
        using (var bar = new SolidBrush(Color.FromArgb(32, 32, 32)))
        {
            g.FillRectangle(bar, 0, height - 48 * scale, width, 48 * scale);
        }

        for (var i = 0; i < 12; i++)
        {
            using var icon = new SolidBrush(colors[i % colors.Length]);
            g.FillRectangle(icon, width / 2f - 300 * scale + i * 50 * scale, height - 38 * scale, 28 * scale, 28 * scale);
        }

        g.DrawString("14:30\n22/11/2026", ui, Brushes.White, width - 90 * scale, height - 44 * scale);
        return bitmap;
    }

    /// <summary>JPEG as Screen Preview makes it, or PNG (quality 0) for comparison.</summary>
    private static byte[] Encode(Bitmap source, int quality)
    {
        if (quality > 0)
        {
            return ScreenEncoder.Jpeg(source, quality);
        }

        using var stream = new MemoryStream();
        source.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    private static int[] Pixels(Bitmap bitmap)
    {
        var rect = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
        var data = bitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            var pixels = new int[bitmap.Width * bitmap.Height];
            for (var y = 0; y < bitmap.Height; y++)
            {
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + (y * data.Stride), pixels, y * bitmap.Width, bitmap.Width);
            }

            return pixels;
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    private static double Psnr(int[] a, int[] b, int width, Rectangle area, bool lumaOnly = false)
    {
        double sum = 0;
        long count = 0;
        for (var y = area.Top; y < area.Bottom; y++)
        {
            for (var x = area.Left; x < area.Right; x++)
            {
                int p = a[(y * width) + x], q = b[(y * width) + x];
                if (lumaOnly)
                {
                    var d = Luma(p) - Luma(q);
                    sum += d * d;
                    count++;
                    continue;
                }

                for (var shift = 0; shift < 24; shift += 8)
                {
                    var d = ((p >> shift) & 0xFF) - ((q >> shift) & 0xFF);
                    sum += d * d;
                    count++;
                }
            }
        }

        var mse = sum / count;
        return mse == 0 ? 99 : 10 * Math.Log10(255.0 * 255.0 / mse);
    }

    private static double Luma(int pixel) => (0.299 * ((pixel >> 16) & 0xFF)) + (0.587 * ((pixel >> 8) & 0xFF)) + (0.114 * (pixel & 0xFF));

    private static void SaveCrop(Bitmap image, Rectangle area, string path)
    {
        using var crop = new Bitmap(area.Width * 3, area.Height * 3);
        using (var g = Graphics.FromImage(crop))
        {
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(image, new Rectangle(0, 0, crop.Width, crop.Height), area, GraphicsUnit.Pixel);
        }

        crop.Save(path, ImageFormat.Png);
    }

    private static void Report(string line) => TestContext.Current.TestOutputHelper?.WriteLine(line);
}
