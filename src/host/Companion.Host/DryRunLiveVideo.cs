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
            // Display 1 switches its whole layout every 5 s (as switching windows does): background and grid move.
            var layout = Display == 0 ? frame / 150 % 2 : 0;
            Array.Fill(_pixels, layout == 0 ? 0xFF111318u : 0xFF1A1512u);
            var step = Math.Max(20, Width / 24);
            var offset = layout * (step / 2);
            for (var y = 0; y < Height; y++)
            {
                var row = y * Width;
                for (var x = offset; x < Width; x += step)
                {
                    _pixels[row + x] = 0xFFB0B4BCu;
                }

                if ((y + offset) % step == 0)
                {
                    Array.Fill(_pixels, 0xFFB0B4BCu, row, Width);
                }
            }

            // A "document" (fine text-like strokes) between the grid's top and the square's path: on display 1 it is redrawn
            // in another place at each layout switch, a large, detailed change like a new window (expensive to encode).
            for (var y = Height * 2 / 9; y < Height * 5 / 12; y++)
            {
                var row = y * Width;
                for (var x = 0; x < Width; x++)
                {
                    if ((((x / 3) + (y / 7) + (layout * 2)) % 5) == 0 && (y % 12) < 9)
                    {
                        _pixels[row + x] = 0xFFE6E6E6u;
                    }
                }
            }

            // Fixed, non-repeating "text" in two bands: the top one (left alone) and the moving square's path (repainted as the
            // square uncovers it). Unlike the grid, an encoder can't copy it from elsewhere: uncovered text must be coded
            // again, at whatever quality the encoder is at by then (the browser check compares the two bands).
            var size = Height / 8;
            Texture(Height / 8, (Height / 8) + (Height / 12));
            Texture((Height / 2) - (size / 2), (Height / 2) + (size / 2));

            for (var x = 0; x < Width; x++)
            {
                _pixels[x] = _pixels[((Height - 1) * Width) + x] = 0xFF2CB67Du;
            }

            var left = Display == 0 ? (frame * 8) % Math.Max(1, Width - size) : (Width / 2) - (size / 2);
            var top = (Height / 2) - (size / 2);
            for (var y = top; y < top + size; y++)
            {
                Array.Fill(_pixels, Display == 0 ? 0xFF3CD07Fu : 0xFF5B8CFFu, (y * Width) + left, size);
            }
        }

        private void Texture(int fromRow, int toRow)
        {
            for (var y = fromRow; y < toRow; y++)
            {
                for (var x = 0; x < Width; x++)
                {
                    var hash = (uint)((x * 73856093) ^ (y * 19349663) ^ ((x / 4) * 83492791));
                    if (((hash >> 7) & 0xFF) < 46)
                    {
                        _pixels[(y * Width) + x] = 0xFFE6E6E6u;
                    }
                }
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
