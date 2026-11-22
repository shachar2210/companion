using System.Drawing;
using System.Drawing.Imaging;

namespace Companion.Windows.Screen;

/// <summary>
/// Compresses a picture to JPEG in memory (M2.1, Screen Preview) with GDI+ (System.Drawing): no file, no cache, no extra
/// package. Every iPhone decodes it natively. (PNG was measured and not chosen: see docs/screen-preview.md §7.)
/// </summary>
public static class ScreenEncoder
{
    private static readonly ImageCodecInfo JpegCodec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);

    public static byte[] Jpeg(Bitmap bitmap, int quality)
    {
        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(Encoder.Quality, (long)Math.Clamp(quality, 1, 100));
        using var stream = new MemoryStream();
        bitmap.Save(stream, JpegCodec, parameters);
        return stream.ToArray();
    }
}
