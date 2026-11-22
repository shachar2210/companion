using System.Drawing;
using System.Drawing.Imaging;

namespace Companion.Windows.Screen;

/// <summary>
/// Compresses a picture to JPEG in memory (M2.1, Screen Preview) with GDI+ (System.Drawing): no file, no cache, no
/// extra package. JPEG suits screens well enough at quality 60 to 80 and every iPhone decodes it natively.
/// </summary>
public static class JpegEncoder
{
    private static readonly ImageCodecInfo Codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);

    /// <summary>The JPEG of <paramref name="bitmap"/> at <paramref name="quality"/> (1 to 100).</summary>
    public static byte[] Encode(Bitmap bitmap, int quality)
    {
        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(Encoder.Quality, (long)Math.Clamp(quality, 1, 100));
        using var stream = new MemoryStream();
        bitmap.Save(stream, Codec, parameters);
        return stream.ToArray();
    }

    /// <summary>
    /// The JPEG of 32-bit pixels (BGRx, top-down) that someone else owns, e.g. a GDI DIB section: wrapped, not copied.
    /// </summary>
    public static byte[] Encode(nint pixels, int width, int height, int quality)
    {
        using var bitmap = new Bitmap(width, height, width * 4, PixelFormat.Format32bppRgb, pixels);
        return Encode(bitmap, quality);
    }
}
