using System.Diagnostics;
using System.Globalization;
using Companion.Core.Screen;
using Companion.Windows.Live;

namespace Companion.Host.Tests;

/// <summary>
/// M2.2: Live's picture quality must not decay over a session (owner's iPad, 2026-11-22: sharp at first, blocky after
/// a few seconds, at 720p and 1080p). The cause was the encoder's rate control: after a large change it raised the
/// quantizer to 51 and never lowered it on a mostly still screen, so everything repainted afterwards (and even a
/// requested key frame) came out coarse. These tests read every slice's quantizer (QP) from the real encoder's output
/// on synthetic, desktop-like content, paced in real time like Live: detail with a moving pointer, a large change, a
/// still screen, a requested key frame, then video-like motion. Nothing from a real screen is used.
/// </summary>
public sealed class LiveQualityTests
{
    [Theory]
    [InlineData(1280, 720, LiveQuality.Hd720)]
    [InlineData(1920, 1080, LiveQuality.Hd1080)]
    public void The_quantizer_stays_the_same_through_changes_still_screens_key_frames_and_motion(int width, int height, LiveQuality quality)
    {
        using var scope = LiveEncoderTests.TryMediaFoundation();
        Assert.SkipWhen(scope is null, "Media Foundation isn't available on this PC.");
        var qps = Run(width, height, quality, frames: 150, out var sizes);
        var all = qps.SelectMany(q => q.Qps).ToList();
        Assert.InRange(all.Min(), 20, 28);
        Assert.InRange(all.Max(), 20, 28);
        Assert.True(all.Max() - all.Min() <= 2, $"the quantizer wandered from {all.Min()} to {all.Max()}");

        // The requested key frame (frame 100) is as good as the first: a full-size picture, not a coarse one.
        var key = qps.Single(q => q.Frame == 100);
        Assert.True(key.Key, "frame 100 should be the key frame asked for");
        Assert.True(sizes[100] > sizes[0] / 2, $"a key frame asked for mid-session should be full quality: {sizes[100]} bytes against {sizes[0]} at the start");
    }

    /// <summary>
    /// Opt-in (COMPANION_SCREEN_BENCHMARK=1): two minutes at each quality of cycling content (detail and pointer, a large
    /// change every 5 s, stills, video-like motion), reporting the quantizer and bit rate over time; with
    /// COMPANION_SCREEN_BENCHMARK_OUT=&lt;folder&gt;, also to live-quality.txt there (numbers only).
    /// </summary>
    [Fact]
    public void A_long_session_keeps_its_quality()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("COMPANION_SCREEN_BENCHMARK") == "1", "Set COMPANION_SCREEN_BENCHMARK=1 for the two-minute sessions.");
        using var scope = LiveEncoderTests.TryMediaFoundation();
        Assert.SkipWhen(scope is null, "Media Foundation isn't available on this PC.");
        foreach (var (w, h, q) in new[] { (1280, 720, LiveQuality.Hd720), (1920, 1080, LiveQuality.Hd1080) })
        {
            var qps = Run(w, h, q, frames: 3600, out var sizes);
            for (var from = 0; from < 3600; from += 450)
            {
                var slice = qps.Where(x => x.Frame >= from && x.Frame < from + 450).SelectMany(x => x.Qps).ToList();
                var bits = sizes.Skip(from).Take(450).Sum(s => (long)s) * 8 / 15.0 / 1e6;
                Report(string.Create(CultureInfo.InvariantCulture, $"{w}×{h} {from / 30} to {(from + 450) / 30} s: QP {slice.Min()}-{slice.Max()}, {bits:F1} Mbit/s"));
                Assert.True(slice.Max() <= 28, $"the quantizer rose to {slice.Max()} at {from / 30} s");
            }
        }
    }

    private static List<(int Frame, bool Key, List<int> Qps)> Run(int width, int height, LiveQuality quality, int frames, out int[] sizes)
    {
        using var encoder = H264Encoder.Create(width, height, LiveProtocol.Bitrate(quality));
        var nv12 = new byte[encoder.FrameBytes];
        var results = new List<(int, bool, List<int>)>();
        sizes = new int[frames];
        var clock = Stopwatch.StartNew();
        var initQp = 26;
        for (var i = 0; i < frames; i++)
        {
            var due = TimeSpan.FromSeconds(i / 30.0);
            while (clock.Elapsed < due)
            {
                Thread.Sleep(1);
            }

            // 5 s cycles: detail and pointer, a large change at 50, still 70-100, a key frame asked for at 100, motion 110-149.
            var cycle = i % 150;
            Draw(nv12, width, height, i, (i / 150 % 2) + (cycle >= 50 ? 1 : 0), cycle < 70 || cycle >= 110, cycle >= 110);
            var units = encoder.Encode(nv12, key: i == 0 || cycle == 100);
            var qps = new List<int>();
            var key = false;
            foreach (var unit in units)
            {
                sizes[i] += unit.Length;
                foreach (var (type, qp) in H264Slices.Read(unit, ref initQp))
                {
                    qps.Add(qp);
                    key |= type == 5;
                }
            }

            if (qps.Count > 0)
            {
                results.Add((i, key, qps));
            }
        }

        return results;
    }

    /// <summary>Desktop-like detail (thin lines, text-like strokes, a gradient) in one of two layouts; a pointer; a "video".</summary>
    private static void Draw(byte[] nv12, int w, int h, int frame, int layout, bool pointer, bool video)
    {
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var v = (byte)(40 + ((x + (y * (layout & 1))) * 150 / w));
                if ((((x / 3) + (y / 7) + layout) % 5) == 0 && (y % 12) < 9)
                {
                    v = (byte)((layout & 1) == 0 ? 230 : 20);
                }

                if (x % 64 == 0 || y % 48 == 0)
                {
                    v = 200;
                }

                nv12[(y * w) + x] = v;
            }
        }

        if (pointer)
        {
            var px = (frame * 7) % (w - 24);
            var py = (h / 3) + ((frame * 3) % (h / 3));
            for (var y = py; y < py + 24; y++)
            {
                Array.Fill(nv12, (byte)235, (y * w) + px, 24);
            }
        }

        if (video)
        {
            for (var y = h / 3; y < (h / 3) + (h / 3); y++)
            {
                for (var x = w / 4; x < (w / 4) + (w / 2); x++)
                {
                    nv12[(y * w) + x] = (byte)(60 + (((x + (frame * 5)) * (y + frame)) % 120));
                }
            }
        }

        Array.Fill(nv12, (byte)128, w * h, w * h / 2);
    }

    private static void Report(string line)
    {
        TestContext.Current.TestOutputHelper?.WriteLine(line);
        if (Environment.GetEnvironmentVariable("COMPANION_SCREEN_BENCHMARK_OUT") is { Length: > 0 } folder)
        {
            Directory.CreateDirectory(folder);
            File.AppendAllText(Path.Combine(folder, "live-quality.txt"), line + Environment.NewLine);
        }
    }
}

/// <summary>
/// Just enough H.264 to read each slice's quantizer (Constrained Baseline as Live's encoder writes it: CAVLC, picture
/// order type 2, 8-bit frame numbers): slice_qp_delta from the slice header, pic_init_qp from the PPS.
/// </summary>
internal static class H264Slices
{
    /// <summary>Each slice's NAL type and QP; a PPS in the access unit updates <paramref name="initQp"/>.</summary>
    public static List<(int Type, int Qp)> Read(byte[] unit, ref int initQp)
    {
        var slices = new List<(int, int)>();
        foreach (var nal in Nals(unit))
        {
            var type = nal[0] & 0x1F;
            var bits = new Bits(Unescape(nal.AsSpan(1)));
            if (type == 8)
            {
                bits.Ue(); // pps_id
                bits.Ue(); // sps_id
                bits.U(1); // entropy_coding_mode
                bits.U(1); // bottom_field_pic_order
                bits.Ue(); // num_slice_groups_minus1 (0)
                bits.Ue(); // num_ref_idx_l0_default
                bits.Ue(); // num_ref_idx_l1_default
                bits.U(1); // weighted_pred
                bits.U(2); // weighted_bipred
                initQp = 26 + bits.Se();
            }
            else if (type is 1 or 5)
            {
                var refIdc = (nal[0] >> 5) & 3;
                bits.Ue(); // first_mb_in_slice
                var sliceType = bits.Ue() % 5;
                bits.Ue(); // pps_id
                bits.U(8); // frame_num
                if (type == 5)
                {
                    bits.Ue(); // idr_pic_id
                }

                if (sliceType == 0)
                {
                    if (bits.U(1) == 1)
                    {
                        bits.Ue(); // num_ref_idx_active_override
                    }

                    if (bits.U(1) == 1)
                    {
                        while (bits.Ue() != 3)
                        {
                            bits.Ue();
                        }
                    }
                }

                if (refIdc != 0)
                {
                    if (type == 5)
                    {
                        bits.U(1);
                        bits.U(1);
                    }
                    else if (bits.U(1) == 1)
                    {
                        for (var op = bits.Ue(); op != 0; op = bits.Ue())
                        {
                            if (op is 1 or 2 or 3 or 6)
                            {
                                bits.Ue();
                            }

                            if (op is 3 or 4)
                            {
                                bits.Ue();
                            }
                        }
                    }
                }

                slices.Add((type, initQp + bits.Se()));
            }
        }

        return slices;
    }

    private static List<byte[]> Nals(byte[] data)
    {
        var list = new List<byte[]>();
        var start = -1;
        for (var i = 0; i + 2 < data.Length; i++)
        {
            if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1)
            {
                if (start >= 0)
                {
                    list.Add(data[start..(data[i - 1] == 0 ? i - 1 : i)]);
                }

                start = i + 3;
                i += 2;
            }
        }

        if (start >= 0 && start < data.Length)
        {
            list.Add(data[start..]);
        }

        return list;
    }

    private static byte[] Unescape(ReadOnlySpan<byte> data)
    {
        var output = new List<byte>(data.Length);
        var zeros = 0;
        foreach (var b in data)
        {
            if (zeros >= 2 && b == 3)
            {
                zeros = 0;
                continue;
            }

            output.Add(b);
            zeros = b == 0 ? zeros + 1 : 0;
        }

        return [.. output];
    }

    private sealed class Bits(byte[] data)
    {
        private int _position;

        public int U(int count)
        {
            var value = 0;
            for (var i = 0; i < count; i++, _position++)
            {
                value = (value << 1) | ((data[_position >> 3] >> (7 - (_position & 7))) & 1);
            }

            return value;
        }

        public int Ue()
        {
            var zeros = 0;
            while (U(1) == 0)
            {
                zeros++;
            }

            return (1 << zeros) - 1 + U(zeros);
        }

        public int Se()
        {
            var value = Ue();
            return (value & 1) == 1 ? (value + 1) / 2 : -(value / 2);
        }
    }
}
