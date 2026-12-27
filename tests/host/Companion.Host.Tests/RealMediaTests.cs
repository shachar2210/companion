using Companion.Core.Media;
using Companion.Windows.Media;
using Companion.Windows.Power;
using Xunit;

namespace Companion.Host.Tests;

/// <summary>
/// M2.5, opt-in (<c>COMPANION_MEDIA_TESTS=1</c>): Windows' own media sessions and audio endpoint, read only, on this PC. It
/// checks that the vtable calls work (no exception, sensible ranges) and prints only yes or no: never what plays, a title or
/// a length. It never plays, pauses, skips, seeks or changes the volume, and never touches the PC's power.
/// </summary>
public sealed class RealMediaTests
{
    /// <summary>The yes-or-no summary, to the test output and, with COMPANION_MEDIA_TESTS_OUT, a file of the owner's choosing.</summary>
    private static void Say(string line)
    {
        TestContext.Current.TestOutputHelper?.WriteLine(line);
        if (Environment.GetEnvironmentVariable("COMPANION_MEDIA_TESTS_OUT") is { Length: > 0 } file)
        {
            File.AppendAllText(file, line + Environment.NewLine);
        }
    }

    private static bool Enabled => Environment.GetEnvironmentVariable("COMPANION_MEDIA_TESTS") == "1";

    [Fact]
    public async Task Windows_media_sessions_and_the_volume_can_be_read()
    {
        Assert.SkipUnless(Enabled, "Set COMPANION_MEDIA_TESTS=1 to read this PC's media sessions and volume (read only).");

        using var media = new WindowsMedia();
        for (var i = 0; i < 3; i++)
        {
            var reading = await media.ReadAsync(TestContext.Current.CancellationToken);
            Assert.True(reading.Available, "Windows' media session manager should be there on Windows 10 1809 and later");
            if (reading.Volume is { } volume)
            {
                Assert.InRange(volume.Level, 0, 100);
            }

            if (reading.NowPlaying is { } playing)
            {
                Assert.False(string.IsNullOrEmpty(playing.Title));
                if (playing.DurationMs is { } duration)
                {
                    Assert.InRange(playing.PositionMs ?? 0, 0, duration);
                }

                if (playing.Art is { } art)
                {
                    Assert.True(art.Jpeg.Length > 0);
                }
            }

            Say(
                $"read {i + 1}: volume {(reading.Volume is null ? "none" : "yes")}, a session {(reading.NowPlaying is null ? "no" : "yes")}"
                + (reading.NowPlaying is { } p ? $", {p.Status}, timeline {(p.DurationMs is null ? "no" : "yes")}, artwork {(p.Art is null ? "no" : "yes")}" : string.Empty));
        }
    }

    [Fact]
    public void Windows_power_capabilities_can_be_read()
    {
        Assert.SkipUnless(Enabled, "Set COMPANION_MEDIA_TESTS=1 to read this PC's power capabilities (read only).");

        var (sleep, hibernate, modern) = Win32PowerControl.Capabilities();
        var offered = new Win32PowerControl().Available();
        Assert.Contains(Companion.Core.Power.PowerAction.Lock, offered);
        Assert.False(offered.Contains(Companion.Core.Power.PowerAction.Sleep) && offered.Contains(Companion.Core.Power.PowerAction.Hibernate));
        Say($"sleep on request: {sleep}, hibernate: {hibernate}, modern standby: {modern}; offered: {string.Join(", ", offered)}");
    }
}

/// <summary>M2.5: Windows' artwork path, on a picture of the test's own (no media session, nothing of the owner's).</summary>
public sealed class MediaArtworkTests
{
    [Fact]
    public void Artwork_is_read_through_Windows_streams_and_made_a_small_JPEG()
    {
        var file = Path.Combine(Path.GetTempPath(), $"companion-art-{Guid.NewGuid():N}.png");
        try
        {
            using (var picture = new System.Drawing.Bitmap(640, 480))
            {
                using (var g = System.Drawing.Graphics.FromImage(picture))
                {
                    g.Clear(System.Drawing.Color.MediumSlateBlue);
                    g.FillEllipse(System.Drawing.Brushes.Gold, 200, 120, 240, 240);
                }

                picture.Save(file, System.Drawing.Imaging.ImageFormat.Png);
            }

            var art = WindowsMedia.ArtworkFromFile(file);

            Assert.NotNull(art);
            Assert.Equal(16, art.Id.Length);
            Assert.Equal(0xFF, art.Jpeg[0]);
            Assert.Equal(0xD8, art.Jpeg[1]); // A JPEG.
            using var small = System.Drawing.Image.FromStream(new MemoryStream(art.Jpeg));
            Assert.Equal(MediaProtocol.ArtPixels, Math.Max(small.Width, small.Height)); // At most 300 on the longer side.
            Assert.Equal(225, small.Height);
            Assert.Equal(art.Id, WindowsMedia.ArtworkFromFile(file)!.Id); // The id follows the picture.
        }
        finally
        {
            File.Delete(file);
        }
    }
}
