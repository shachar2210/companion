using System.Diagnostics;
using System.Globalization;
using Companion.Core.Screen;
using Companion.Windows.Live;

namespace Companion.Host.Tests;

/// <summary>
/// M2.2: Live video's H.264 encoding with Windows' own Media Foundation encoders, on synthetic frames (no screen is
/// read). Skipped on a PC without Media Foundation. Checks the bitstream's shape (Annex B, a key frame with SPS and PPS
/// first, Constrained Baseline so no decoder reorders), one access unit per frame (no encoder delay), key frames on
/// request, and reports the encoder's speed.
/// </summary>
public sealed class LiveEncoderTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Frames_become_one_baseline_H264_access_unit_each_with_key_frames_on_request(bool hardware)
    {
        using var scope = TryMediaFoundation();
        Assert.SkipWhen(scope is null, "Media Foundation isn't available on this PC.");
        const int width = 1280, height = 720;
        using var encoder = H264Encoder.Create(width, height, LiveProtocol.Bitrate(LiveQuality.Hd720), preferHardware: hardware);
        Assert.SkipWhen(hardware && !encoder.IsHardware, $"no hardware H.264 encoder on this PC ({H264Encoder.LastHardwareProblem ?? "none listed"})");
        Report($"{encoder.Name}");

        var nv12 = new byte[encoder.FrameBytes];
        var times = new List<double>();
        var sizes = new List<int>();
        var outputs = 0;
        for (var frame = 0; frame < 60; frame++)
        {
            Draw(nv12, width, height, frame);
            var watch = Stopwatch.StartNew();
            IReadOnlyList<byte[]> units;
            try
            {
                units = encoder.Encode(nv12, key: frame is 0 or 45);
            }
            catch (System.Runtime.InteropServices.COMException ex)
            {
                throw new InvalidOperationException($"frame {frame} ({outputs} out so far): {ex.Message}", ex);
            }
            times.Add(watch.Elapsed.TotalMilliseconds);
            foreach (var unit in units)
            {
                outputs++;
                sizes.Add(unit.Length);
                Assert.True(unit.Length > 4 && unit[0] == 0 && unit[1] == 0 && (unit[2] == 1 || (unit[2] == 0 && unit[3] == 1)), "Annex B start code expected");
                var nals = NalTypes(unit);
                if (frame == 0 && outputs == 1)
                {
                    // The first access unit: SPS, PPS, IDR. Constrained Baseline (profile 66), no reordering possible.
                    Assert.Contains(7, nals);
                    Assert.Contains(8, nals);
                    Assert.Contains(5, nals);
                    var sps = Sps(unit);
                    Assert.Equal(66, sps[0]);
                }

                if (frame == 45)
                {
                    Assert.Contains(5, nals); // Asked for: a key frame.
                }
            }

            // At most one frame late (an asynchronous encoder may hand over the previous one with this one).
            Assert.True(outputs >= frame, $"the encoder held frames back: {outputs} out after {frame + 1} in");
        }

        Assert.InRange(outputs, 59, 60);
        var ordered = times.Skip(5).Order().ToList();
        Report(string.Create(CultureInfo.InvariantCulture,
            $"1280 × 720: encode median {ordered[ordered.Count / 2]:F1} ms, worst {ordered[^1]:F1} ms; key frame {sizes[0] / 1024.0:F0} KB, other frames median {sizes.Skip(1).Order().ElementAt(sizes.Count / 2) / 1024.0:F1} KB"));
    }

    [Fact]
    public void Converting_and_scaling_keep_the_picture_and_its_colours()
    {
        // 4 × 2 BGRA: white, black, red, blue / green, grey, white, black.
        uint[] pixels = [0xFFFFFFFF, 0xFF000000, 0xFFFF0000, 0xFF0000FF, 0xFF00FF00, 0xFF808080, 0xFFFFFFFF, 0xFF000000];
        var nv12 = new byte[4 * 2 * 3 / 2];
        unsafe
        {
            fixed (uint* src = pixels)
            fixed (byte* dst = nv12)
            {
                FrameConverter.ToNv12((byte*)src, 4, 2, dst);
            }
        }

        Assert.Equal(235, nv12[0]); // White: the top of the limited range.
        Assert.Equal(16, nv12[1]); // Black: the bottom.
        Assert.InRange(nv12[2], 60, 66); // Red, BT.709: 63.
        Assert.InRange(nv12[3], 30, 34); // Blue: 32.
        Assert.InRange(nv12[4], 170, 175); // Green: 173.

        // Scaling a 4 × 4 checkerboard of 2 × 2 blocks to 2 × 2 keeps the blocks; the same size copies exactly.
        var board = new uint[16];
        for (var y = 0; y < 4; y++)
        {
            for (var x = 0; x < 4; x++)
            {
                board[(y * 4) + x] = ((x / 2) + (y / 2)) % 2 == 0 ? 0xFFFFFFFF : 0xFF000000;
            }
        }

        var small = new uint[4];
        var same = new uint[16];
        unsafe
        {
            fixed (uint* src = board)
            fixed (uint* dst = small)
            fixed (uint* copy = same)
            {
                FrameConverter.Scale((byte*)src, 16, 4, 4, 1, (byte*)dst, 2, 2);
                FrameConverter.Scale((byte*)src, 16, 4, 4, 1, (byte*)copy, 4, 4);
            }
        }

        Assert.Equal([0xFFFFFFFF, 0xFF000000, 0xFF000000, 0xFFFFFFFF], small);
        Assert.Equal(board, same);
    }

    [Theory]
    [InlineData(1920, 1080, LiveQuality.Hd720, 1280, 720)]
    [InlineData(1920, 1080, LiveQuality.Hd1080, 1920, 1080)]
    [InlineData(2560, 1440, LiveQuality.Hd720, 1280, 720)]
    [InlineData(3840, 2160, LiveQuality.Hd1080, 1920, 1080)]
    [InlineData(1366, 768, LiveQuality.Hd720, 1280, 720)]
    [InlineData(1280, 1024, LiveQuality.Hd720, 900, 720)]
    [InlineData(1080, 1920, LiveQuality.Hd720, 404, 720)]
    [InlineData(1024, 768, LiveQuality.Hd1080, 1024, 768)]
    public void The_stream_size_keeps_the_display_shape_within_the_quality(int width, int height, LiveQuality quality, int expectedW, int expectedH)
    {
        Assert.Equal((expectedW, expectedH), LiveProtocol.SizeFor(width, height, quality));
    }

    /// <summary>
    /// Media Foundation with Windows' H.264 encoder, or null (the tests skip): Windows "N" editions and some server images
    /// (a CI runner) have Media Foundation without the encoder, which the app reports as Live unavailable.
    /// </summary>
    internal static MediaFoundationScope? TryMediaFoundation()
    {
        MediaFoundationScope scope;
        try
        {
            scope = MediaFoundationScope.Enter();
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or DllNotFoundException)
        {
            return null;
        }

        if (Com.CoCreateInstance(MF.SoftwareH264Encoder, 0, Com.ClsctxInprocServer, MF.IidTransform, out var encoder) < 0)
        {
            scope.Dispose();
            return null;
        }

        Com.Release(ref encoder);
        return scope;
    }

    /// <summary>A moving test pattern in NV12: a gradient, a moving bright square, text-like stripes.</summary>
    private static void Draw(byte[] nv12, int width, int height, int frame)
    {
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var square = x >= (frame * 12) % width && x < ((frame * 12) % width) + 80 && y >= 300 && y < 380;
                nv12[(y * width) + x] = (byte)(square ? 235 : ((y % 16) < 2 ? 40 : 16 + ((x + y) / 16 % 200)));
            }
        }

        Array.Fill(nv12, (byte)128, width * height, width * height / 2);
    }

    private static List<int> NalTypes(byte[] unit)
    {
        var types = new List<int>();
        for (var i = 0; i + 3 < unit.Length; i++)
        {
            if (unit[i] == 0 && unit[i + 1] == 0 && unit[i + 2] == 1)
            {
                types.Add(unit[i + 3] & 0x1F);
            }
        }

        return types;
    }

    /// <summary>The SPS's profile_idc, constraint flags and level_idc.</summary>
    private static byte[] Sps(byte[] unit)
    {
        for (var i = 0; i + 6 < unit.Length; i++)
        {
            if (unit[i] == 0 && unit[i + 1] == 0 && unit[i + 2] == 1 && (unit[i + 3] & 0x1F) == 7)
            {
                return [unit[i + 4], unit[i + 5], unit[i + 6]];
            }
        }

        return [0, 0, 0];
    }

    private static void Report(string line) => TestContext.Current.TestOutputHelper?.WriteLine(line);
}
