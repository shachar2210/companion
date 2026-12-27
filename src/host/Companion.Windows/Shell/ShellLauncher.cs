using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Companion.Core.Buttons;

namespace Companion.Windows.Shell;

/// <summary>
/// Opens what one of the owner's buttons points to (M2.5) with Windows' shell, on an STA thread of its own (shell
/// extensions expect one): a file or an app with its program, a folder in File Explorer, a web address in the default
/// browser. Only paths and addresses the owner chose on the PC ever get here; the phone sends a button's id, nothing else.
/// </summary>
public sealed class Win32ShellLauncher : IShellLauncher
{
    public Task<LaunchOutcome> OpenAsync(ButtonKind kind, string target, CancellationToken token)
    {
        var done = new TaskCompletionSource<LaunchOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() => done.TrySetResult(Open(kind, target))) { IsBackground = true, Name = "Companion button" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task.WaitAsync(token);
    }

    internal static LaunchOutcome Open(ButtonKind kind, string target)
    {
        switch (kind)
        {
            case ButtonKind.Website:
                if (!ButtonRules.IsWebAddress(target))
                {
                    return LaunchOutcome.Failed; // Checked when saved too: never hand the shell anything but http or https.
                }

                break;
            case ButtonKind.Folder:
                if (!ButtonRules.IsPath(target) || !Directory.Exists(target))
                {
                    return LaunchOutcome.Missing;
                }

                break;
            case ButtonKind.App:
                if (!ButtonRules.IsPath(target) || !(File.Exists(target) || Directory.Exists(target)))
                {
                    return LaunchOutcome.Missing;
                }

                break;
            default:
                return LaunchOutcome.Failed;
        }

        try
        {
            var start = new ProcessStartInfo(target) { UseShellExecute = true };
            if (kind == ButtonKind.App && Path.GetDirectoryName(target) is { Length: > 0 } folder)
            {
                start.WorkingDirectory = folder; // Many programs look for their own files next to them.
            }

            using var process = Process.Start(start); // Null when the shell handed it to a program already running.
            return LaunchOutcome.Opened;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            return LaunchOutcome.Failed; // No program for the file, the owner declined a prompt, or it vanished just now.
        }
    }
}

/// <summary>
/// The shell's own icon for a file, an app or a folder (M2.5), as a PNG for the phone: what File Explorer shows, drawn at
/// <see cref="ButtonsProtocol.ImagePixels"/> (64 when that is too large). Kept per path and modification time; asked for on
/// a worker, never on a receive loop.
/// </summary>
public sealed unsafe class ShellIcons : IButtonIcons
{
    private static readonly Guid ImageFactoryId = new("bcc18b79-ba16-442f-80c4-8a59c30c463b");
    private readonly ConcurrentDictionary<(string Path, DateTime Changed), string?> _cache = new();

    public string? PngBase64(ButtonKind kind, string path)
    {
        if (!ButtonRules.IsPath(path))
        {
            return null;
        }

        DateTime changed;
        try
        {
            changed = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : Directory.Exists(path) ? Directory.GetLastWriteTimeUtc(path) : default;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        if (changed == default)
        {
            return null; // Gone: the button shows its kind's icon, and pressing it says so.
        }

        return _cache.GetOrAdd((path, changed), key => OnSta(() => Render(key.Path)));
    }

    private static string? OnSta(Func<string?> work)
    {
        string? result = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = work();
            }
            catch (Exception ex) when (ex is COMException or ExternalException or ArgumentException or InvalidOperationException)
            {
                result = null;
            }
        })
        { IsBackground = true, Name = "Companion icon" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return thread.Join(TimeSpan.FromSeconds(5)) ? result : null;
    }

    private static string? Render(string path)
    {
        foreach (var size in new[] { ButtonsProtocol.ImagePixels, 64 })
        {
            if (Png(path, size) is { } png)
            {
                var text = Convert.ToBase64String(png);
                if (text.Length <= ButtonsProtocol.MaxImageChars)
                {
                    return text;
                }
            }
        }

        return null;
    }

    private static byte[]? Png(string path, int size)
    {
        nint factory = 0;
        nint bitmap = 0;
        try
        {
            var id = ImageFactoryId;
            if (SHCreateItemFromParsingName(path, 0, &id, &factory) < 0 || factory == 0)
            {
                return null;
            }

            // IShellItemImageFactory::GetImage (slot 3): the icon only (never a picture of a file's contents).
            var get = (delegate* unmanaged[Stdcall]<nint, NativeSize, int, nint*, int>)(*(void***)factory)[3];
            if (get(factory, new NativeSize(size, size), 0x4 /* SIIGBF_ICONONLY */, &bitmap) < 0 || bitmap == 0)
            {
                return null;
            }

            return ToPng(bitmap, size);
        }
        finally
        {
            if (bitmap != 0)
            {
                DeleteObject(bitmap);
            }

            if (factory != 0)
            {
                ((delegate* unmanaged[Stdcall]<nint, uint>)(*(void***)factory)[2])(factory);
            }
        }
    }

    /// <summary>The shell's 32-bit bitmap (premultiplied alpha), read top-down into a PNG.</summary>
    private static byte[]? ToPng(nint hbitmap, int size)
    {
        var info = default(BitmapInfo); // The header, and room for a color table GetDIBits never needs at 32 bits.
        info.Header = new BitmapInfoHeader
        {
            Size = (uint)sizeof(BitmapInfoHeader),
            Width = size,
            Height = -size, // Top-down rows.
            Planes = 1,
            BitCount = 32,
        };
        var pixels = new byte[size * size * 4];
        var screen = GetDC(0);
        try
        {
            fixed (byte* bits = pixels)
            {
                if (GetDIBits(screen, hbitmap, 0, (uint)size, bits, &info, 0) == 0)
                {
                    return null;
                }
            }
        }
        finally
        {
            _ = ReleaseDC(0, screen);
        }

        using var image = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
        var data = image.LockBits(new Rectangle(0, 0, size, size), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        try
        {
            for (var row = 0; row < size; row++)
            {
                Marshal.Copy(pixels, row * size * 4, data.Scan0 + (row * data.Stride), size * 4);
            }
        }
        finally
        {
            image.UnlockBits(data);
        }

        using var stream = new MemoryStream();
        image.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct NativeSize(int width, int height)
    {
        public readonly int Width = width;
        public readonly int Height = height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width;
        public int Height;
        public ushort Planes;
        public ushort BitCount;
        public uint Compression;
        public uint SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public uint ClrUsed;
        public uint ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public BitmapInfoHeader Header;
        public fixed uint Colors[256];
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, nint bindContext, Guid* riid, nint* item);

    [DllImport("gdi32.dll")]
    private static extern int GetDIBits(nint dc, nint bitmap, uint start, uint lines, void* bits, BitmapInfo* info, uint usage);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint handle);

    [DllImport("user32.dll")]
    private static extern nint GetDC(nint window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint window, nint dc);
}
