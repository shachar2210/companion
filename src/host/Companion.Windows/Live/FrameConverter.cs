namespace Companion.Windows.Live;

/// <summary>
/// Live video's pixel work on the CPU (M2.2): the desktop image scaled to the stream's size (bilinear, fixed point, two
/// colour channels per 32-bit operation), and BGRA turned into NV12 (BT.709, limited range) for the H.264 encoder. Rows
/// are split over a few threads; nothing is allocated per frame.
/// </summary>
internal static unsafe class FrameConverter
{
    private const int Bands = 4;

    /// <summary>
    /// Scales a desktop image in the duplication's texture orientation (<paramref name="rotation"/>: DXGI_MODE_ROTATION, 1
    /// = none) into <paramref name="dst"/> (BGRA, <paramref name="dstW"/> × <paramref name="dstH"/>, stride dstW × 4), in the
    /// desktop's own orientation.
    /// </summary>
    public static void Scale(byte* src, int srcPitch, int texW, int texH, int rotation, byte* dst, int dstW, int dstH)
    {
        var rotated = rotation is 2 or 4; // ROTATE90, ROTATE270: the desktop is the texture turned a quarter.
        var width = rotated ? texH : texW;
        var height = rotated ? texW : texH;
        var source = (nint)src;
        var target = (nint)dst;
        if (rotation is 0 or 1)
        {
            ParallelRows(dstH, (from, to) => ScaleRows((byte*)source, srcPitch, width, height, (byte*)target, dstW, dstH, from, to));
        }
        else
        {
            ParallelRows(dstH, (from, to) => RotateRows((byte*)source, srcPitch, texW, texH, rotation, width, height, (byte*)target, dstW, dstH, from, to));
        }
    }

    /// <summary>BGRA (stride w × 4) to NV12: the Y plane, then interleaved U and V at half resolution. w and h are even.</summary>
    public static void ToNv12(byte* bgra, int w, int h, byte* nv12)
    {
        var source = (nint)bgra;
        var target = (nint)nv12;
        ParallelRows(h / 2, (from, to) => Nv12Rows((byte*)source, w, h, (byte*)target, from, to));
    }

    /// <summary>The same, for managed buffers (the dry run's pattern).</summary>
    public static void ToNv12(ReadOnlySpan<uint> bgra, int w, int h, Span<byte> nv12)
    {
        fixed (uint* source = bgra)
        fixed (byte* target = nv12)
        {
            ToNv12((byte*)source, w, h, target);
        }
    }

    private static void ParallelRows(int rows, Action<int, int> work)
    {
        var band = (rows + Bands - 1) / Bands;
        Parallel.For(0, Bands, i =>
        {
            var from = i * band;
            var to = Math.Min(rows, from + band);
            if (from < to)
            {
                work(from, to);
            }
        });
    }

    private static void ScaleRows(byte* src, int pitch, int width, int height, byte* dst, int dstW, int dstH, int fromRow, int toRow)
    {
        if (width == dstW && height == dstH)
        {
            for (var y = fromRow; y < toRow; y++)
            {
                Buffer.MemoryCopy(src + (y * pitch), dst + (y * dstW * 4), dstW * 4, dstW * 4);
            }

            return;
        }

        var xScale = (double)width / dstW;
        var yScale = (double)height / dstH;
        Span<int> x0 = dstW <= 4096 ? stackalloc int[dstW] : new int[dstW];
        Span<int> xw = dstW <= 4096 ? stackalloc int[dstW] : new int[dstW];
        for (var x = 0; x < dstW; x++)
        {
            var fx = Math.Clamp(((x + 0.5) * xScale) - 0.5, 0, width - 1);
            var ix = Math.Min((int)fx, width - 2 < 0 ? 0 : width - 2);
            x0[x] = ix * 4;
            xw[x] = (int)((fx - ix) * 256);
        }

        var nextColumn = width > 1 ? 4 : 0;
        for (var y = fromRow; y < toRow; y++)
        {
            var fy = Math.Clamp(((y + 0.5) * yScale) - 0.5, 0, height - 1);
            var iy = Math.Min((int)fy, height - 2 < 0 ? 0 : height - 2);
            var wy = (uint)((fy - iy) * 256);
            var row0 = src + (iy * pitch);
            var row1 = height > 1 ? row0 + pitch : row0;
            var outRow = (uint*)(dst + (y * dstW * 4));
            for (var x = 0; x < dstW; x++)
            {
                var o = x0[x];
                var wx = (uint)xw[x];
                var top = Blend(*(uint*)(row0 + o), *(uint*)(row0 + o + nextColumn), wx);
                var bottom = Blend(*(uint*)(row1 + o), *(uint*)(row1 + o + nextColumn), wx);
                outRow[x] = Blend(top, bottom, wy) | 0xFF000000;
            }
        }
    }

    /// <summary>(1 − w/256)·a + (w/256)·b per channel, two channels at a time.</summary>
    private static uint Blend(uint a, uint b, uint w)
    {
        var iw = 256 - w;
        var rb = ((((a & 0x00FF00FF) * iw) + ((b & 0x00FF00FF) * w)) >> 8) & 0x00FF00FF;
        var g = ((((a & 0x0000FF00) * iw) + ((b & 0x0000FF00) * w)) >> 8) & 0x0000FF00;
        return rb | g;
    }

    /// <summary>A rotated display (rare): nearest pixel, mapped from the desktop's orientation to the texture's.</summary>
    private static void RotateRows(byte* src, int pitch, int texW, int texH, int rotation, int width, int height, byte* dst, int dstW, int dstH, int fromRow, int toRow)
    {
        for (var y = fromRow; y < toRow; y++)
        {
            var ly = Math.Min(height - 1, (int)((y + 0.5) * height / dstH));
            var outRow = (uint*)(dst + (y * dstW * 4));
            for (var x = 0; x < dstW; x++)
            {
                var lx = Math.Min(width - 1, (int)((x + 0.5) * width / dstW));
                var (tx, ty) = rotation switch
                {
                    2 => (ly, texH - 1 - lx), // ROTATE90
                    3 => (texW - 1 - lx, texH - 1 - ly), // ROTATE180
                    _ => (texW - 1 - ly, lx), // ROTATE270
                };
                outRow[x] = *(uint*)(src + (ty * pitch) + (tx * 4)) | 0xFF000000;
            }
        }
    }

    private static void Nv12Rows(byte* bgra, int w, int h, byte* nv12, int fromPair, int toPair)
    {
        var uv = nv12 + (w * h);
        for (var pair = fromPair; pair < toPair; pair++)
        {
            var y0 = pair * 2;
            var row0 = bgra + (y0 * w * 4);
            var row1 = row0 + (w * 4);
            var luma0 = nv12 + (y0 * w);
            var luma1 = luma0 + w;
            var chroma = uv + (pair * w);
            for (var x = 0; x < w; x += 2)
            {
                var p00 = *(uint*)(row0 + (x * 4));
                var p01 = *(uint*)(row0 + (x * 4) + 4);
                var p10 = *(uint*)(row1 + (x * 4));
                var p11 = *(uint*)(row1 + (x * 4) + 4);
                luma0[x] = Luma(p00);
                luma0[x + 1] = Luma(p01);
                luma1[x] = Luma(p10);
                luma1[x + 1] = Luma(p11);
                var b = (int)((p00 & 0xFF) + (p01 & 0xFF) + (p10 & 0xFF) + (p11 & 0xFF) + 2) >> 2;
                var g = (int)(((p00 >> 8) & 0xFF) + ((p01 >> 8) & 0xFF) + ((p10 >> 8) & 0xFF) + ((p11 >> 8) & 0xFF) + 2) >> 2;
                var r = (int)(((p00 >> 16) & 0xFF) + ((p01 >> 16) & 0xFF) + ((p10 >> 16) & 0xFF) + ((p11 >> 16) & 0xFF) + 2) >> 2;
                chroma[x] = (byte)((((-26 * r) - (86 * g) + (112 * b) + 128) >> 8) + 128);
                chroma[x + 1] = (byte)((((112 * r) - (102 * g) - (10 * b) + 128) >> 8) + 128);
            }
        }
    }

    /// <summary>BT.709 limited range: 16 (black) to 235 (white).</summary>
    private static byte Luma(uint p)
    {
        var b = (int)(p & 0xFF);
        var g = (int)((p >> 8) & 0xFF);
        var r = (int)((p >> 16) & 0xFF);
        return (byte)((((47 * r) + (157 * g) + (16 * b) + 128) >> 8) + 16);
    }
}
