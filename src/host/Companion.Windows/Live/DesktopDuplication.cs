using System.Runtime.InteropServices;
using Companion.Core.Screen;

namespace Companion.Windows.Live;

/// <summary>
/// One display through DXGI Desktop Duplication (M2.2, Live video): what Windows composes for that monitor, delivered
/// only when it changes. Chosen over GDI (about 80 ms a copy here, so at most about 12 a second, §12) and over
/// Windows.Graphics.Capture (a WinRT projection of about 25 MB in the package, and a capture border on Windows 10).
/// <list type="bullet">
/// <item>The device is made on the adapter that drives the display (hybrid laptops have two).</item>
/// <item>The frame is copied into a CPU-readable texture and read while mapped; nothing is kept.</item>
/// <item>The pointer isn't in the duplicated image: the caller draws it.</item>
/// <item>A locked PC or a secure desktop (UAC) isn't duplicated: Windows reports access lost or denied.</item>
/// </list>
/// Use from one thread, which must be per-monitor DPI aware (<see cref="PerMonitorDpi"/>), so coordinates are physical.
/// </summary>
internal sealed unsafe class DesktopDuplication : IDisposable
{
    private const int WaitTimeout = unchecked((int)0x887A0027); // DXGI_ERROR_WAIT_TIMEOUT
    private const int AccessLost = unchecked((int)0x887A0026); // DXGI_ERROR_ACCESS_LOST
    private const int NotFound = unchecked((int)0x887A0002); // DXGI_ERROR_NOT_FOUND
    private const int NotCurrentlyAvailable = unchecked((int)0x887A0022); // too many duplications
    private const int AccessDenied = unchecked((int)0x80070005); // a secure desktop
    private const int Unsupported = unchecked((int)0x887A0004);

    private static readonly Guid IidFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    private static readonly Guid IidOutput1 = new("00cddea8-939b-4b83-a340-a685226666cc");
    private static readonly Guid IidTexture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    private nint _device;
    private nint _context;
    private nint _duplication;
    private nint _staging;
    private bool _holdingFrame;

    private DesktopDuplication(nint device, nint context, nint duplication, nint staging, int width, int height, int rotation)
    {
        _device = device;
        _context = context;
        _duplication = duplication;
        _staging = staging;
        TextureWidth = width;
        TextureHeight = height;
        Rotation = rotation;
    }

    /// <summary>The duplicated image's size, in the panel's own orientation.</summary>
    public int TextureWidth { get; }

    public int TextureHeight { get; }

    /// <summary>DXGI_MODE_ROTATION: 1 none, 2 a quarter turn, 3 half, 4 three quarters.</summary>
    public int Rotation { get; }

    public enum Result
    {
        Image,
        PointerOnly,
        NoChange,
        Lost,
        Locked,
        Failed,
    }

    /// <summary>Duplicates the display at <paramref name="area"/>. Throws <see cref="LiveVideoException"/> with a reason.</summary>
    public static DesktopDuplication Open(DisplayArea area)
    {
        nint factory = 0, adapter = 0, output = 0, output1 = 0, device = 0, context = 0, duplication = 0, staging = 0;
        try
        {
            fixed (Guid* iid = &IidFactory1)
            {
                Com.Check(CreateDXGIFactory1(iid, &factory), "CreateDXGIFactory1");
            }

            if (!FindOutput(factory, area, out adapter, out output))
            {
                throw new LiveVideoException(LiveProtocol.Reasons.Failed, "no DXGI output for this display");
            }

            var levels = stackalloc int[] { 0xb000, 0xa100, 0xa000 };
            int level;
            // D3D_DRIVER_TYPE_UNKNOWN with a given adapter; D3D11_CREATE_DEVICE_BGRA_SUPPORT.
            Com.Check(D3D11CreateDevice(adapter, 0, 0, 0x20, levels, 3, 7, &device, &level, &context), "D3D11CreateDevice");
            output1 = Com.Query(output, IidOutput1, "IDXGIOutput1");
            // IDXGIOutput1::DuplicateOutput (slot 22).
            var hr = ((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Com.Slot(output1, 22))(output1, device, &duplication);
            if (hr < 0)
            {
                throw new LiveVideoException(
                    hr switch
                    {
                        AccessDenied => LiveProtocol.Reasons.Locked,
                        NotCurrentlyAvailable => LiveProtocol.Reasons.Busy,
                        Unsupported => LiveProtocol.Reasons.Unavailable,
                        _ => LiveProtocol.Reasons.Failed,
                    },
                    $"DuplicateOutput failed (0x{hr:X8})");
            }

            OutduplDesc desc;
            ((delegate* unmanaged[Stdcall]<nint, OutduplDesc*, void>)Com.Slot(duplication, 7))(duplication, &desc); // GetDesc
            var width = (int)desc.Width;
            var height = (int)desc.Height;
            var texture = new Texture2DDesc
            {
                Width = desc.Width,
                Height = desc.Height,
                MipLevels = 1,
                ArraySize = 1,
                Format = 87, // DXGI_FORMAT_B8G8R8A8_UNORM, what duplication delivers
                SampleCount = 1,
                Usage = 3, // D3D11_USAGE_STAGING
                CpuAccessFlags = 0x20000, // D3D11_CPU_ACCESS_READ
            };
            // ID3D11Device::CreateTexture2D (slot 5).
            Com.Check(((delegate* unmanaged[Stdcall]<nint, Texture2DDesc*, nint, nint*, int>)Com.Slot(device, 5))(device, &texture, 0, &staging), "CreateTexture2D");

            var result = new DesktopDuplication(device, context, duplication, staging, width, height, (int)desc.Rotation);
            device = context = duplication = staging = 0; // Owned by the result now.
            return result;
        }
        catch (COMException ex)
        {
            throw new LiveVideoException(LiveProtocol.Reasons.Failed, ex.Message, ex);
        }
        finally
        {
            Com.Release(ref staging);
            Com.Release(ref duplication);
            Com.Release(ref context);
            Com.Release(ref device);
            Com.Release(ref output1);
            Com.Release(ref output);
            Com.Release(ref adapter);
            Com.Release(ref factory);
        }
    }

    /// <summary>
    /// Waits up to <paramref name="timeoutMs"/> for the display to change. On a new image, hands it to
    /// <paramref name="read"/> (BGRA pixels and the row pitch, valid only during the call).
    /// </summary>
    public Result Acquire(int timeoutMs, Action<nint, int> read)
    {
        if (_holdingFrame)
        {
            ((delegate* unmanaged[Stdcall]<nint, int>)Com.Slot(_duplication, 14))(_duplication); // ReleaseFrame
            _holdingFrame = false;
        }

        FrameInfo info;
        nint resource = 0;
        // IDXGIOutputDuplication::AcquireNextFrame (slot 8).
        var hr = ((delegate* unmanaged[Stdcall]<nint, uint, FrameInfo*, nint*, int>)Com.Slot(_duplication, 8))(_duplication, (uint)timeoutMs, &info, &resource);
        if (hr == WaitTimeout)
        {
            return Result.NoChange;
        }

        if (hr == AccessLost)
        {
            return Result.Lost;
        }

        if (hr == AccessDenied)
        {
            return Result.Locked;
        }

        if (hr < 0)
        {
            return Result.Failed;
        }

        _holdingFrame = true;
        try
        {
            if (info.AccumulatedFrames == 0 || info.LastPresentTime == 0)
            {
                return Result.PointerOnly; // Only the pointer moved: the image is as before.
            }

            nint texture = 0;
            try
            {
                texture = Com.Query(resource, IidTexture2D, "the duplicated frame");
                // ID3D11DeviceContext::CopyResource (slot 47), then Map (14), which waits for the copy.
                ((delegate* unmanaged[Stdcall]<nint, nint, nint, void>)Com.Slot(_context, 47))(_context, _staging, texture);
                MappedSubresource mapped;
                if (((delegate* unmanaged[Stdcall]<nint, nint, uint, int, uint, MappedSubresource*, int>)Com.Slot(_context, 14))(_context, _staging, 0, 1 /* D3D11_MAP_READ */, 0, &mapped) < 0)
                {
                    return Result.Failed;
                }

                try
                {
                    // Never read past what Windows mapped: a row is at least the width in BGRA.
                    if (mapped.Data == 0 || mapped.RowPitch < (uint)TextureWidth * 4)
                    {
                        return Result.Failed;
                    }

                    read(mapped.Data, (int)mapped.RowPitch);
                }
                finally
                {
                    ((delegate* unmanaged[Stdcall]<nint, nint, uint, void>)Com.Slot(_context, 15))(_context, _staging, 0); // Unmap
                }

                return Result.Image;
            }
            finally
            {
                Com.Release(ref texture);
            }
        }
        finally
        {
            Com.Release(ref resource);
        }
    }

    private static bool FindOutput(nint factory, DisplayArea area, out nint adapter, out nint output)
    {
        for (uint a = 0; ; a++)
        {
            nint candidate = 0;
            // IDXGIFactory1::EnumAdapters1 (slot 12).
            var hr = ((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Com.Slot(factory, 12))(factory, a, &candidate);
            if (hr == NotFound || hr < 0)
            {
                break;
            }

            for (uint o = 0; ; o++)
            {
                nint found = 0;
                // IDXGIAdapter::EnumOutputs (slot 7).
                if (((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Com.Slot(candidate, 7))(candidate, o, &found) < 0)
                {
                    break;
                }

                OutputDesc desc;
                ((delegate* unmanaged[Stdcall]<nint, OutputDesc*, int>)Com.Slot(found, 7))(found, &desc); // IDXGIOutput::GetDesc
                if (desc.AttachedToDesktop != 0 && desc.Left == area.Left && desc.Top == area.Top
                    && desc.Right - desc.Left == area.Width && desc.Bottom - desc.Top == area.Height)
                {
                    adapter = candidate;
                    output = found;
                    return true;
                }

                Com.Release(ref found);
            }

            Com.Release(ref candidate);
        }

        adapter = output = 0;
        return false;
    }

    public void Dispose()
    {
        if (_holdingFrame && _duplication != 0)
        {
            ((delegate* unmanaged[Stdcall]<nint, int>)Com.Slot(_duplication, 14))(_duplication);
            _holdingFrame = false;
        }

        Com.Release(ref _staging);
        Com.Release(ref _duplication);
        Com.Release(ref _context);
        Com.Release(ref _device);
    }

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(Guid* iid, nint* factory);

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(nint adapter, int driverType, nint software, uint flags, int* levels, uint levelCount, uint sdkVersion, nint* device, int* level, nint* context);

    [StructLayout(LayoutKind.Sequential)]
    private struct OutputDesc
    {
        public fixed char DeviceName[32];
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
        public int AttachedToDesktop;
        public int Rotation;
        public nint Monitor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OutduplDesc
    {
        public uint Width;
        public uint Height;
        public uint RefreshNumerator;
        public uint RefreshDenominator;
        public uint Format;
        public uint ScanlineOrdering;
        public uint Scaling;
        public uint Rotation;
        public int DesktopImageInSystemMemory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FrameInfo
    {
        public long LastPresentTime;
        public long LastMouseUpdateTime;
        public uint AccumulatedFrames;
        public int RectsCoalesced;
        public int ProtectedContentMaskedOut;
        public int PointerX;
        public int PointerY;
        public int PointerVisible;
        public uint TotalMetadataBufferSize;
        public uint PointerShapeBufferSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Texture2DDesc
    {
        public uint Width;
        public uint Height;
        public uint MipLevels;
        public uint ArraySize;
        public uint Format;
        public uint SampleCount;
        public uint SampleQuality;
        public uint Usage;
        public uint BindFlags;
        public uint CpuAccessFlags;
        public uint MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MappedSubresource
    {
        public nint Data;
        public uint RowPitch;
        public uint DepthPitch;
    }
}
