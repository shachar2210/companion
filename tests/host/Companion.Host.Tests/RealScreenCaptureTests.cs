using System.Diagnostics;
using Companion.Core.Screen;
using Companion.Windows.Screen;
using Image = System.Drawing.Image;

namespace Companion.Host.Tests;

/// <summary>
/// M2.1: the real Windows capture (<see cref="Win32ScreenCapture"/>). Opt-in (set COMPANION_SCREEN_CAPTURE_TESTS=1, only
/// when the owner asks) because it copies this PC's real screen. The picture stays in this process's memory: only its
/// size, aspect ratio, JPEG header and timing are checked and reported, and it is dropped. Nothing is saved, shown, sent
/// or logged. A locked PC is a valid outcome (reported as such, never captured).
/// </summary>
public sealed class RealScreenCaptureTests
{
    [Fact]
    public void Every_display_is_captured_whole_in_physical_pixels_within_the_limits()
    {
        Assert.SkipUnless(
            Environment.GetEnvironmentVariable("COMPANION_SCREEN_CAPTURE_TESTS") == "1",
            "Set COMPANION_SCREEN_CAPTURE_TESTS=1 to capture this PC's real screen (in memory only, nothing saved).");

        var capture = new Win32ScreenCapture();
        var displays = capture.ListDisplays();
        Assert.NotEmpty(displays);
        Assert.True(displays[0].Primary, "the primary display comes first");
        Report($"{displays.Count} display(s): {string.Join(", ", displays.Select(d => $"{d.Width}×{d.Height}{(d.Primary ? " primary" : string.Empty)}"))}");

        for (var index = 0; index < displays.Count; index++)
        {
            var watch = Stopwatch.StartNew();
            var result = capture.Capture(index, ScreenCaptureLimits.Default);
            watch.Stop();
            if (result.Status == ScreenCaptureStatus.Locked)
            {
                Report("the PC is locked or shows a secure desktop: nothing was captured (correct)");
                return;
            }

            Assert.Equal(ScreenCaptureStatus.Captured, result.Status);
            Assert.Equal(index, result.Display);
            var jpeg = result.Image!;
            Assert.Equal([0xFF, 0xD8, 0xFF], jpeg[..3]);
            using (var image = Image.FromStream(new MemoryStream(jpeg)))
            {
                Assert.Equal((result.Width, result.Height), (image.Width, image.Height));
            }

            var display = displays[index];
            Assert.True(result.Width <= ScreenCaptureLimits.Default.MaxWidth && result.Height <= ScreenCaptureLimits.Default.MaxHeight);
            Assert.InRange((double)result.Width / result.Height, (double)display.Width / display.Height * 0.99, (double)display.Width / display.Height * 1.01);
            if (display.Width <= ScreenCaptureLimits.Default.MaxWidth && display.Height <= ScreenCaptureLimits.Default.MaxHeight)
            {
                Assert.Equal((display.Width, display.Height), (result.Width, result.Height)); // Never scaled up or down needlessly.
            }

            Report($"display {index + 1}: {result.Width}×{result.Height}, {jpeg.Length / 1024} KB JPEG, {watch.ElapsedMilliseconds} ms (capture and compression)");
        }

        // A small limit scales the whole display down, keeping its shape.
        var small = capture.Capture(0, ScreenCaptureLimits.Default with { MaxWidth = 640, MaxHeight = 640 });
        if (small.Status == ScreenCaptureStatus.Captured)
        {
            Assert.Equal(640, Math.Max(small.Width, small.Height));
            Report($"display 1 at 640 px: {small.Width}×{small.Height}, {small.Image!.Length / 1024} KB");
        }

        // A display that doesn't exist falls back to the primary one.
        Assert.Equal(0, capture.Capture(ScreenProtocol.MaxDisplays - 1, ScreenCaptureLimits.Default).Display);
    }

    private static void Report(string line) => TestContext.Current.TestOutputHelper?.WriteLine(line);
}
