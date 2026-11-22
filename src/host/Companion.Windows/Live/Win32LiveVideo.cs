using System.Diagnostics;
using System.Runtime.InteropServices;
using Companion.Core.Screen;
using Companion.Windows.Screen;

namespace Companion.Windows.Live;

/// <summary>
/// Live video of this PC's desktop (M2.2): Desktop Duplication, the pointer drawn in, scaled and turned into NV12 on the
/// CPU, H.264 by a Media Foundation encoder (hardware when available). Nothing exists until a phone starts Live, and
/// everything is let go when it stops (<see cref="ILiveStream.Dispose"/>).
/// </summary>
public sealed class Win32LiveVideo : ILiveVideo
{
    private readonly Win32ScreenCapture _screen = new();
    private readonly Lazy<string?> _unavailable = new(Probe);

    public string? Unavailable => _unavailable.Value;

    public ILiveStream Open(int display, LiveQuality quality) => Win32LiveStream.Open(_screen, display, quality);

    /// <summary>Whether Media Foundation and an H.264 encoder exist (N editions of Windows have neither).</summary>
    private static string? Probe()
    {
        try
        {
            using var scope = MediaFoundationScope.Enter();
            var hr = Com.CoCreateInstance(MF.SoftwareH264Encoder, 0, Com.ClsctxInprocServer, MF.IidTransform, out var transform);
            Com.Release(ref transform);
            return hr >= 0 ? null : "This PC has no H.264 encoder (Windows N editions need the Media Feature Pack).";
        }
        catch (Exception ex) when (ex is COMException or DllNotFoundException or EntryPointNotFoundException)
        {
            return "Media Foundation isn't available on this PC.";
        }
    }
}

internal sealed unsafe class Win32LiveStream : ILiveStream
{
    private readonly PerMonitorDpi _dpi;
    private readonly MediaFoundationScope _mf;
    private readonly Win32ScreenCapture _screen;
    private DesktopDuplication? _duplication;
    private H264Encoder? _encoder;
    private readonly nint _desktop; // The scaled desktop, without the pointer (a DIB, so GDI can draw into it too).
    private readonly nint _desktopDc;
    private readonly nint _desktopDib;
    private readonly nint _desktopPrevious;
    private byte[]? _lastGdiFrame; // GDI fallback: the previous capture, to tell whether anything changed.
    private readonly nint _dc;
    private readonly nint _dib;
    private readonly nint _previousBitmap;
    private readonly byte* _composed; // The DIB's pixels: the frame with the pointer, what is encoded.
    private readonly byte[] _nv12;
    private readonly double _scale;
    private PointerState _drawnPointer;
    private bool _haveImage;

    private Win32LiveStream(int display, DisplayArea area, int width, int height, Win32ScreenCapture screen, PerMonitorDpi dpi, MediaFoundationScope mf)
    {
        Display = display;
        Area = area;
        Width = width;
        Height = height;
        _screen = screen;
        _dpi = dpi;
        _mf = mf;
        _scale = (double)width / area.Width;
        _nv12 = new byte[width * height * 3 / 2];
        _dc = CreateCompatibleDC(0);
        _desktopDc = CreateCompatibleDC(0);
        var info = new BitmapInfoHeader { Size = Marshal.SizeOf<BitmapInfoHeader>(), Width = width, Height = -height, Planes = 1, BitCount = 32 };
        _dib = CreateDIBSection(_dc, ref info, 0, out var bits, 0, 0);
        _desktopDib = CreateDIBSection(_desktopDc, ref info, 0, out var desktopBits, 0, 0);
        if (_dc == 0 || _dib == 0 || bits == 0 || _desktopDc == 0 || _desktopDib == 0 || desktopBits == 0)
        {
            throw new LiveVideoException(LiveProtocol.Reasons.Failed, "no drawing surface for the pointer");
        }

        _desktop = desktopBits;
        _desktopPrevious = SelectObject(_desktopDc, _desktopDib);

        _composed = (byte*)bits;
        _previousBitmap = SelectObject(_dc, _dib);
    }

    public int Display { get; }

    public int Width { get; }

    public int Height { get; }

    public DisplayArea Area { get; }

    public string Encoder => $"{_encoder?.Name ?? "no encoder"} · {(_duplication is null ? "GDI capture (fallback)" : "Desktop Duplication")}";

    public static Win32LiveStream Open(Win32ScreenCapture screen, int display, LiveQuality quality)
    {
        // The whole stream runs on this thread: per-monitor DPI aware (physical pixels), COM and Media Foundation started.
        var dpi = PerMonitorDpi.Enter();
        MediaFoundationScope mf;
        try
        {
            mf = MediaFoundationScope.Enter();
        }
        catch (COMException ex)
        {
            dpi.Dispose();
            throw new LiveVideoException(LiveProtocol.Reasons.Unavailable, ex.Message, ex);
        }

        Win32LiveStream? stream = null;
        try
        {
            var areas = screen.CurrentAreas() ?? throw new LiveVideoException(LiveProtocol.Reasons.Locked, "the PC is locked");
            if (areas.Count == 0)
            {
                throw new LiveVideoException(LiveProtocol.Reasons.Failed, "no display");
            }

            var index = display >= 0 && display < areas.Count ? display : 0;
            var area = areas[index];
            var (width, height) = LiveProtocol.SizeFor(area.Width, area.Height, quality);
            stream = new Win32LiveStream(index, area, width, height, screen, dpi, mf);
            try
            {
                stream._duplication = DesktopDuplication.Open(area);
            }
            catch (LiveVideoException ex) when (ex.Reason is LiveProtocol.Reasons.Locked or LiveProtocol.Reasons.Unavailable or LiveProtocol.Reasons.Failed
                && screen.DesktopIsDefault())
            {
                // Not locked, yet no duplication: the display is off (a closed lid), a remote session, or a driver that
                // won't duplicate. GDI still sees the desktop: slower (about 12 frames a second here), but Live works.
                stream._duplication = null;
            }

            try
            {
                stream._encoder = H264Encoder.Create(width, height, LiveProtocol.Bitrate(quality), H264Encoder.HardwareAllowed);
            }
            catch (COMException ex)
            {
                throw new LiveVideoException(LiveProtocol.Reasons.Unavailable, ex.Message, ex);
            }

            return stream;
        }
        catch
        {
            if (stream is not null)
            {
                stream.Dispose();
            }
            else
            {
                mf.Dispose();
                dpi.Dispose();
            }

            throw;
        }
    }

    public LiveNext Next(TimeSpan wait, bool key, bool repeat = false)
    {
        if (_encoder is null)
        {
            throw new ObjectDisposedException(nameof(Win32LiveStream));
        }

        if (!_screen.DesktopIsDefault())
        {
            return LiveNext.Of(LiveFrameStatus.Locked);
        }

        var started = Stopwatch.GetTimestamp();
        if (_duplication is not { } duplication)
        {
            return CaptureWithGdi(started, key, repeat);
        }

        var result = duplication.Acquire((int)Math.Max(0, wait.TotalMilliseconds), (pixels, pitch) =>
            FrameConverter.Scale((byte*)pixels, pitch, duplication.TextureWidth, duplication.TextureHeight, duplication.Rotation, (byte*)_desktop, Width, Height));
        switch (result)
        {
            case DesktopDuplication.Result.Lost:
                return LiveNext.Of(_screen.DesktopIsDefault() ? LiveFrameStatus.Lost : LiveFrameStatus.Locked);
            case DesktopDuplication.Result.Locked:
                return LiveNext.Of(LiveFrameStatus.Locked);
            case DesktopDuplication.Result.Failed:
                return LiveNext.Of(LiveFrameStatus.Failed);
        }

        if (result != DesktopDuplication.Result.Image && !_haveImage)
        {
            // Duplication hasn't delivered a picture yet (only a pointer move, or nothing): start from one GDI copy, so Live
            // never waits for the screen to change before it shows anything.
            return CaptureWithGdi(started, key, repeat);
        }

        return Compose(started, result == DesktopDuplication.Result.Image, key, repeat);
    }

    /// <summary>The GDI fallback: the whole display, scaled while copied (HALFTONE), compared with the previous copy.</summary>
    private LiveNext CaptureWithGdi(long started, bool key, bool repeat)
    {
        var screen = GetDC(0);
        if (screen == 0)
        {
            return LiveNext.Of(LiveFrameStatus.Failed);
        }

        try
        {
            SetStretchBltMode(_desktopDc, 4 /* HALFTONE */);
            SetBrushOrgEx(_desktopDc, 0, 0, 0);
            if (!StretchBlt(_desktopDc, 0, 0, Width, Height, screen, Area.Left, Area.Top, Area.Width, Area.Height, 0x00CC0020 /* SRCCOPY */))
            {
                return LiveNext.Of(_screen.DesktopIsDefault() ? LiveFrameStatus.Failed : LiveFrameStatus.Locked);
            }
        }
        finally
        {
            _ = ReleaseDC(0, screen);
        }

        GdiFlush();
        var pixels = new ReadOnlySpan<byte>((void*)_desktop, Width * Height * 4);
        var changed = _lastGdiFrame is null || !pixels.SequenceEqual(_lastGdiFrame);
        if (changed)
        {
            _lastGdiFrame ??= new byte[Width * Height * 4];
            pixels.CopyTo(_lastGdiFrame);
        }

        return Compose(started, changed, key, repeat);
    }

    private LiveNext Compose(long started, bool contentChanged, bool key, bool repeat)
    {
        _haveImage |= contentChanged;
        var pointer = PointerState.Now();
        if (!_haveImage || (!contentChanged && !key && !repeat && pointer == _drawnPointer))
        {
            return LiveNext.Of(LiveFrameStatus.NoChange);
        }

        // The frame: the desktop, the pointer drawn on it (its own size, as in the pictures), NV12, encoded.
        Buffer.MemoryCopy((void*)_desktop, _composed, Width * Height * 4, Width * Height * 4);
        GdiFlush();
        DrawPointer(pointer);
        GdiFlush();
        _drawnPointer = pointer;
        fixed (byte* nv12 = _nv12)
        {
            FrameConverter.ToNv12(_composed, Width, Height, nv12);
        }

        var captured = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        var encodeStart = Stopwatch.GetTimestamp();
        var units = _encoder!.Encode(_nv12, key);
        var encode = Stopwatch.GetElapsedTime(encodeStart).TotalMilliseconds;
        if (units.Count == 0)
        {
            return LiveNext.Of(LiveFrameStatus.NoChange);
        }

        // Rarely, an asynchronous encoder hands over two at once: they are one frame's worth of decoding, in order.
        var data = units.Count == 1 ? units[0] : [.. units.SelectMany(u => u)];
        return new LiveNext(LiveFrameStatus.Frame, new LiveFrame(data, AnnexB.HasIdr(data), contentChanged, captured, encode));
    }

    private void DrawPointer(PointerState pointer)
    {
        if (!pointer.Visible || pointer.Cursor == 0 || !Area.ContainsPoint(pointer.X, pointer.Y))
        {
            return;
        }

        var hotX = 0;
        var hotY = 0;
        if (GetIconInfo(pointer.Cursor, out var icon))
        {
            hotX = icon.HotspotX;
            hotY = icon.HotspotY;
            if (icon.Mask != 0)
            {
                DeleteObject(icon.Mask);
            }

            if (icon.Color != 0)
            {
                DeleteObject(icon.Color);
            }
        }

        var x = (int)Math.Round((pointer.X - Area.Left) * _scale) - hotX;
        var y = (int)Math.Round((pointer.Y - Area.Top) * _scale) - hotY;
        DrawIconEx(_dc, x, y, pointer.Cursor, 0, 0, 0, 0, 3 /* DI_NORMAL */);
    }

    public void Dispose()
    {
        _encoder?.Dispose();
        _encoder = null;
        _duplication?.Dispose();
        _duplication = null;
        if (_dc != 0)
        {
            SelectObject(_dc, _previousBitmap);
            DeleteDC(_dc);
        }

        if (_dib != 0)
        {
            DeleteObject(_dib);
        }

        if (_desktopDc != 0)
        {
            SelectObject(_desktopDc, _desktopPrevious);
            DeleteDC(_desktopDc);
        }

        if (_desktopDib != 0)
        {
            DeleteObject(_desktopDib);
        }
        _mf.Dispose();
        _dpi.Dispose();
    }

    private readonly record struct PointerState(bool Visible, nint Cursor, int X, int Y)
    {
        public static PointerState Now()
        {
            var info = new CursorInfo { Size = Marshal.SizeOf<CursorInfo>() };
            return GetCursorInfo(ref info) ? new PointerState((info.Flags & 1) != 0, info.Cursor, info.X, info.Y) : default;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public int Size;
        public int Width;
        public int Height;
        public short Planes;
        public short BitCount;
        public int Compression;
        public int SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public int ClrUsed;
        public int ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorInfo
    {
        public int Size;
        public int Flags;
        public nint Cursor;
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        [MarshalAs(UnmanagedType.Bool)]
        public bool IsIcon;
        public int HotspotX;
        public int HotspotY;
        public nint Mask;
        public nint Color;
    }

    [DllImport("gdi32.dll")]
    private static extern nint CreateCompatibleDC(nint dc);

    [DllImport("gdi32.dll")]
    private static extern nint CreateDIBSection(nint dc, ref BitmapInfoHeader info, uint usage, out nint bits, nint section, uint offset);

    [DllImport("gdi32.dll")]
    private static extern nint SelectObject(nint dc, nint item);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint item);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(nint dc);

    [DllImport("gdi32.dll")]
    private static extern bool GdiFlush();

    [DllImport("user32.dll")]
    private static extern nint GetDC(nint window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint window, nint dc);

    [DllImport("gdi32.dll")]
    private static extern int SetStretchBltMode(nint dc, int mode);

    [DllImport("gdi32.dll")]
    private static extern bool SetBrushOrgEx(nint dc, int x, int y, nint previous);

    [DllImport("gdi32.dll")]
    private static extern bool StretchBlt(nint target, int x, int y, int width, int height, nint source, int sourceX, int sourceY, int sourceWidth, int sourceHeight, int operation);

    [DllImport("user32.dll")]
    private static extern bool GetCursorInfo(ref CursorInfo info);

    [DllImport("user32.dll")]
    private static extern bool GetIconInfo(nint icon, out IconInfo info);

    [DllImport("user32.dll")]
    private static extern bool DrawIconEx(nint dc, int x, int y, nint icon, int width, int height, int step, nint brush, int flags);
}

/// <summary>H.264 Annex B helpers.</summary>
internal static class AnnexB
{
    /// <summary>True when the access unit holds an IDR slice (NAL type 5): a key frame the decoder can start from.</summary>
    public static bool HasIdr(ReadOnlySpan<byte> data)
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
}
