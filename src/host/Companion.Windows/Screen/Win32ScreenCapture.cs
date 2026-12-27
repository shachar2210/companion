using System.Drawing;
using System.Runtime.InteropServices;
using Companion.Core.Screen;

namespace Companion.Windows.Screen;

/// <summary>
/// Screen Preview's pictures of this PC (M2.1), with GDI: the signed-in user's own desktop as Windows composes it, the
/// way the Print Screen key sees it. Chosen over Windows.Graphics.Capture and DXGI Desktop Duplication, which are made
/// for video (Direct3D, WinRT, a capture border) while Screen Preview needs about one still picture a second.
/// <list type="bullet">
/// <item><b>Pixels:</b> each capture runs per-monitor DPI aware, so displays are measured and copied in physical pixels
/// whatever their scaling. A display larger than the limits is scaled down while it is copied (HALFTONE), so a full-size
/// copy of a 4K display never exists in memory.</item>
/// <item><b>Pointer:</b> the mouse pointer is drawn into the picture, so the phone shows where it is.</item>
/// <item><b>Boundaries:</b> a locked PC or a secure desktop (sign-in, a UAC prompt) is reported as
/// <see cref="ScreenCaptureStatus.Locked"/>, not captured. Nothing here tries to see past Windows' security, and
/// content an app protects from capture (DRM video) stays black, as Windows draws it for every capture.</item>
/// <item><b>Privacy:</b> the JPEG exists only in memory, for the caller to send and drop.</item>
/// </list>
/// Thread-safe in the sense that every call does its own GDI work; the host still captures one picture at a time.
/// </summary>
public sealed class Win32ScreenCapture : IScreenCapture
{
    public IReadOnlyList<DisplayInfo> ListDisplays()
    {
        using var _ = PerMonitorDpi.Enter();
        return [.. Monitors().Select(m => new DisplayInfo(m.Bounds.Width, m.Bounds.Height, m.Primary))];
    }

    public ScreenCaptureResult Capture(int display, ScreenCaptureLimits limits)
    {
        using var _ = PerMonitorDpi.Enter();
        if (!InputDesktopIsDefault())
        {
            return ScreenCaptureResult.Of(ScreenCaptureStatus.Locked);
        }

        var monitors = Monitors();
        var displays = monitors.Select(m => new DisplayInfo(m.Bounds.Width, m.Bounds.Height, m.Primary)).ToList();
        if (monitors.Count == 0)
        {
            return ScreenCaptureResult.Of(ScreenCaptureStatus.NoDisplay);
        }

        // A display that went away since the phone listed them: show the primary one rather than nothing.
        var index = display >= 0 && display < monitors.Count ? display : 0;
        var source = monitors[index].Bounds;
        var scale = Math.Min(1.0, Math.Min((double)limits.MaxWidth / source.Width, (double)limits.MaxHeight / source.Height));
        var width = Math.Max(1, (int)Math.Round(source.Width * scale));
        var height = Math.Max(1, (int)Math.Round(source.Height * scale));

        var area = new DisplayArea(source.Left, source.Top, source.Width, source.Height);
        var encoded = Copy(source, width, height, scale, picture => ScreenEncoder.Jpeg(picture, limits.Quality));
        if (encoded is null)
        {
            // The desktop may have locked between the check and the copy.
            return ScreenCaptureResult.Of(InputDesktopIsDefault() ? ScreenCaptureStatus.Failed : ScreenCaptureStatus.Locked, displays);
        }

        return encoded.Length > limits.MaxBytes
            ? ScreenCaptureResult.Of(ScreenCaptureStatus.TooLarge, displays)
            : new ScreenCaptureResult(ScreenCaptureStatus.Captured, encoded, width, height, index, displays) { Area = area, Windows = CurrentWindows() };
    }

    /// <summary>Whether the desktop receiving input is the user's own (not locked, no secure desktop).</summary>
    internal bool DesktopIsDefault() => InputDesktopIsDefault();

    public IReadOnlyList<DesktopWindow> CurrentWindows()
    {
        using var _ = PerMonitorDpi.Enter();
        var windows = new List<DesktopWindow>();
        EnumWindows((handle, _) =>
        {
            if (!IsWindowVisible(handle) || IsIconic(handle))
            {
                return true;
            }

            // Click-through windows (overlays) can't be clicked; cloaked ones (other virtual desktops, suspended apps) aren't shown.
            if ((GetWindowLongPtr(handle, GwlExStyle) & WsExTransparent) != 0
                || (DwmGetWindowAttribute(handle, DwmwaCloaked, out var cloaked, sizeof(int)) == 0 && cloaked != 0))
            {
                return true;
            }

            if (GetWindowRect(handle, out var rect) && rect.Right > rect.Left && rect.Bottom > rect.Top)
            {
                windows.Add(new DesktopWindow(handle, rect.Left, rect.Top, rect.Right, rect.Bottom));
            }

            return windows.Count < 1024;
        }, 0);
        return windows;
    }

    public IReadOnlyList<DisplayArea>? CurrentAreas()
    {
        using var _ = PerMonitorDpi.Enter();
        return InputDesktopIsDefault() ? [.. Monitors().Select(m => new DisplayArea(m.Bounds.Left, m.Bounds.Top, m.Bounds.Width, m.Bounds.Height))] : null;
    }

    /// <summary>
    /// The opt-in quality benchmark only (M2.1): an uncompressed copy of the primary display, scaled to fit the limits,
    /// to compare encodings against. Stays in the caller's memory; null when locked or refused.
    /// </summary>
    internal static Bitmap? CopyPrimaryForMeasurement(int maxWidth, int maxHeight)
    {
        using var _ = PerMonitorDpi.Enter();
        if (!InputDesktopIsDefault() || Monitors() is not [var primary, ..])
        {
            return null;
        }

        var source = primary.Bounds;
        var scale = Math.Min(1.0, Math.Min((double)maxWidth / source.Width, (double)maxHeight / source.Height));
        var width = Math.Max(1, (int)Math.Round(source.Width * scale));
        var height = Math.Max(1, (int)Math.Round(source.Height * scale));
        return Copy(source, width, height, scale, picture =>
        {
            // A real copy: Clone with the same format may share the GDI pixels, which are freed right after this call.
            var copy = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            using var g = Graphics.FromImage(copy);
            g.DrawImageUnscaled(picture, 0, 0);
            return copy;
        });
    }

    /// <summary>
    /// Copies <paramref name="source"/> (virtual-screen pixels) into a <paramref name="width"/> × <paramref name="height"/>
    /// picture with the pointer, and hands it to <paramref name="use"/> (it wraps the GDI pixels, valid only during the
    /// call); null when Windows refuses.
    /// </summary>
    private static T? Copy<T>(Rect source, int width, int height, double scale, Func<Bitmap, T> use)
        where T : class
    {
        var screen = GetDC(0);
        if (screen == 0)
        {
            return null;
        }

        nint memory = 0, bitmap = 0, previous = 0;
        try
        {
            memory = CreateCompatibleDC(screen);
            var info = new BitmapInfoHeader
            {
                Size = Marshal.SizeOf<BitmapInfoHeader>(),
                Width = width,
                Height = -height, // Top-down rows, as System.Drawing expects.
                Planes = 1,
                BitCount = 32,
            };
            bitmap = CreateDIBSection(screen, ref info, 0 /* DIB_RGB_COLORS */, out var pixels, 0, 0);
            if (memory == 0 || bitmap == 0 || pixels == 0)
            {
                return null;
            }

            previous = SelectObject(memory, bitmap);
            bool copied;
            if (width == source.Width && height == source.Height)
            {
                copied = BitBlt(memory, 0, 0, width, height, screen, source.Left, source.Top, SrcCopy);
            }
            else
            {
                SetStretchBltMode(memory, Halftone);
                SetBrushOrgEx(memory, 0, 0, 0);
                copied = StretchBlt(memory, 0, 0, width, height, screen, source.Left, source.Top, source.Width, source.Height, SrcCopy);
            }

            if (!copied)
            {
                return null;
            }

            DrawPointer(memory, source, scale);
            using var picture = new Bitmap(width, height, width * 4, System.Drawing.Imaging.PixelFormat.Format32bppRgb, pixels);
            return use(picture);
        }
        finally
        {
            if (previous != 0)
            {
                SelectObject(memory, previous);
            }

            if (bitmap != 0)
            {
                DeleteObject(bitmap);
            }

            if (memory != 0)
            {
                DeleteDC(memory);
            }

            _ = ReleaseDC(0, screen);
        }
    }

    /// <summary>Draws the mouse pointer, when it shows on this display, at its place in the (scaled) picture.</summary>
    private static void DrawPointer(nint target, Rect source, double scale)
    {
        var cursor = new CursorInfo { Size = Marshal.SizeOf<CursorInfo>() };
        if (!GetCursorInfo(ref cursor) || (cursor.Flags & CursorShowing) == 0 || cursor.Cursor == 0)
        {
            return;
        }

        if (cursor.X < source.Left || cursor.X >= source.Right || cursor.Y < source.Top || cursor.Y >= source.Bottom)
        {
            return;
        }

        var hotX = 0;
        var hotY = 0;
        if (GetIconInfo(cursor.Cursor, out var icon))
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

        // The pointer keeps its own size: scaled with a large display it would shrink to a few pixels.
        var x = (int)Math.Round((cursor.X - source.Left) * scale) - hotX;
        var y = (int)Math.Round((cursor.Y - source.Top) * scale) - hotY;
        DrawIconEx(target, x, y, cursor.Cursor, 0, 0, 0, 0, DiNormal);
    }

    /// <summary>
    /// Whether the desktop that receives input is the user's own ("Default"). A locked PC, the sign-in screen and UAC's
    /// secure desktop are "Winlogon" (or can't even be opened): Screen Preview shows nothing then.
    /// </summary>
    internal static bool InputDesktopIsDefault()
    {
        var desktop = OpenInputDesktop(0, false, DesktopReadObjects);
        if (desktop == 0)
        {
            return false;
        }

        try
        {
            var name = new char[64];
            return GetUserObjectInformation(desktop, UoiName, name, name.Length * sizeof(char), out _)
                && new string(name).TrimEnd('\0').Equals("Default", StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            CloseDesktop(desktop);
        }
    }

    /// <summary>The displays in virtual-screen pixels: the primary one first, then left to right, top to bottom.</summary>
    private static List<Monitor> Monitors()
    {
        var found = new List<Monitor>();
        EnumDisplayMonitors(0, 0, (handle, _, _, _) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(handle, ref info) && info.Monitor.Width > 0 && info.Monitor.Height > 0)
            {
                found.Add(new Monitor(info.Monitor, (info.Flags & MonitorInfoPrimary) != 0));
            }

            return found.Count < ScreenProtocol.MaxDisplays;
        }, 0);
        return [.. found.OrderByDescending(m => m.Primary).ThenBy(m => m.Bounds.Left).ThenBy(m => m.Bounds.Top)];
    }

    private sealed record Monitor(Rect Bounds, bool Primary);

    // ---- Win32 (winuser.h, wingdi.h)

    private const int GwlExStyle = -20;
    private const long WsExTransparent = 0x20;
    private const int DwmwaCloaked = 14;

    private delegate bool WindowEnumProc(nint window, nint data);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(WindowEnumProc callback, nint data);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint window);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern long GetWindowLongPtr(nint window, int index);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out Rect rect);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);

    private const int SrcCopy = 0x00CC0020;
    private const int Halftone = 4;
    private const int CursorShowing = 0x1;
    private const int DiNormal = 0x3;
    private const int MonitorInfoPrimary = 0x1;
    private const uint DesktopReadObjects = 0x0001;
    private const int UoiName = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public readonly int Width => Right - Left;

        public readonly int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public int Flags;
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

    private delegate bool MonitorEnumProc(nint monitor, nint dc, nint rect, nint data);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorEnumProc callback, nint data);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern nint GetDC(nint window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint window, nint dc);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorInfo(ref CursorInfo info);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetIconInfo(nint icon, out IconInfo info);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DrawIconEx(nint dc, int x, int y, nint icon, int width, int height, int step, nint brush, int flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint OpenInputDesktop(uint flags, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint access);

    [DllImport("user32.dll", EntryPoint = "GetUserObjectInformationW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUserObjectInformation(nint handle, int index, [Out] char[] info, int length, out int needed);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseDesktop(nint desktop);

    [DllImport("gdi32.dll")]
    private static extern nint CreateCompatibleDC(nint dc);

    [DllImport("gdi32.dll")]
    private static extern nint CreateDIBSection(nint dc, ref BitmapInfoHeader info, uint usage, out nint bits, nint section, uint offset);

    [DllImport("gdi32.dll")]
    private static extern nint SelectObject(nint dc, nint item);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint item);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(nint dc);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(nint target, int x, int y, int width, int height, nint source, int sourceX, int sourceY, int operation);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool StretchBlt(nint target, int x, int y, int width, int height, nint source, int sourceX, int sourceY, int sourceWidth, int sourceHeight, int operation);

    [DllImport("gdi32.dll")]
    private static extern int SetStretchBltMode(nint dc, int mode);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetBrushOrgEx(nint dc, int x, int y, nint previous);
}
