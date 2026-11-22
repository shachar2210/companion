using System.Diagnostics;
using Companion.Core.Screen;
using Companion.Windows.Live;

namespace Companion.Host;

/// <summary>
/// Live video for <c>--dry-run</c> (M2.2): an animated test pattern of the same two pretend displays as
/// <see cref="DryRunScreenCapture"/>, never the real desktop, encoded by the real H.264 encoder, so the browser check
/// decodes genuine H.264 at the real frame rate. Without Media Foundation it reports Live unavailable.
/// </summary>
internal sealed class DryRunLiveVideo : ILiveVideo
{
    private static readonly DisplayArea[] Areas = [new(0, 0, 1920, 1080), new(-2560, -360, 2560, 1440)];
    private readonly Lazy<string?> _unavailable = new(() =>
    {
        try
        {
            using var _ = MediaFoundationScope.Enter();
            return null;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or DllNotFoundException)
        {
            return "Media Foundation isn't available on this PC.";
        }
    });

    public string? Unavailable => _unavailable.Value;

    public ILiveStream Open(int display, LiveQuality quality)
    {
        var index = display >= 0 && display < Areas.Length ? display : 0;
        var area = Areas[index];
        var (width, height) = LiveProtocol.SizeFor(area.Width, area.Height, quality);
        return new Stream(index, area, width, height, quality);
    }

    private sealed class Stream : ILiveStream
    {
        private readonly MediaFoundationScope _mf;
        private readonly H264Encoder _encoder;
        private readonly uint[] _pixels;
        private readonly byte[] _nv12;
        private int _frame;

        public Stream(int display, DisplayArea area, int width, int height, LiveQuality quality)
        {
            Display = display;
            Area = area;
            Width = width;
            Height = height;
            _mf = MediaFoundationScope.Enter();
            try
            {
                _encoder = H264Encoder.Create(width, height, LiveProtocol.Bitrate(quality));
            }
            catch
            {
                _mf.Dispose();
                throw;
            }

            _pixels = new uint[width * height];
            _nv12 = new byte[width * height * 3 / 2];
        }

        public int Display { get; }

        public int Width { get; }

        public int Height { get; }

        public DisplayArea Area { get; }

        public string Encoder => $"{_encoder.Name} · dry-run test pattern";

        public LiveNext Next(TimeSpan wait, bool key, bool repeat = false)
        {
            // Display 2 is a still desktop: after its first picture nothing changes (as Desktop Duplication reports a
            // still screen), so only key frames and the settle frame come; display 1 changes every frame.
            if (Display == 1 && _frame > 0 && !key && !repeat)
            {
                Thread.Sleep(wait);
                return LiveNext.Of(LiveFrameStatus.NoChange);
            }

            var started = Stopwatch.GetTimestamp();
            Draw(_frame++);
            FrameConverter.ToNv12(_pixels, Width, Height, _nv12);

            var captured = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            var encodeStart = Stopwatch.GetTimestamp();
            var units = _encoder.Encode(_nv12, key);
            var encode = Stopwatch.GetElapsedTime(encodeStart).TotalMilliseconds;
            if (units.Count == 0)
            {
                return LiveNext.Of(LiveFrameStatus.NoChange);
            }

            var data = units.Count == 1 ? units[0] : [.. units.SelectMany(u => u)];
            return new LiveNext(LiveFrameStatus.Frame, new LiveFrame(data, AnnexBKey(data), Display == 0 || _frame == 1, captured, encode));
        }

        /// <summary>A dark grid, a bright frame at the edges, and a square (sweeping across on display 1, still on display 2).</summary>
        private void Draw(int frame)
        {
            Array.Fill(_pixels, 0xFF111318u);
            var step = Math.Max(20, Width / 24);
            for (var y = 0; y < Height; y++)
            {
                var row = y * Width;
                for (var x = 0; x < Width; x += step)
                {
                    _pixels[row + x] = 0xFF2A2E37u;
                }

                if (y % step == 0)
                {
                    Array.Fill(_pixels, 0xFF2A2E37u, row, Width);
                }
            }

            for (var x = 0; x < Width; x++)
            {
                _pixels[x] = _pixels[((Height - 1) * Width) + x] = 0xFF2CB67Du;
            }

            var size = Height / 8;
            var left = Display == 0 ? (frame * 8) % Math.Max(1, Width - size) : (Width / 2) - (size / 2);
            var top = (Height / 2) - (size / 2);
            for (var y = top; y < top + size; y++)
            {
                Array.Fill(_pixels, Display == 0 ? 0xFF3CD07Fu : 0xFF5B8CFFu, (y * Width) + left, size);
            }
        }

        private static bool AnnexBKey(byte[] data)
        {
            for (var i = 0; i + 3 < data.Length; i++)
            {
                if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1 && (data[i + 3] & 0x1F) == 5)
                {
                    return true;
                }
            }

            return false;
        }

        public void Dispose()
        {
            _encoder.Dispose();
            _mf.Dispose();
        }
    }
}
