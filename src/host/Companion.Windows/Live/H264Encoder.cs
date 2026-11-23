using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Companion.Windows.Live;

/// <summary>
/// H.264 encoding with Windows' own Media Foundation encoders (M2.2, Live video): a hardware encoder when the PC has one
/// that accepts system-memory NV12 (Intel Quick Sync, NVIDIA, AMD), else Windows' software encoder. No extra package or
/// license: both ship with Windows (not in "N" editions without the Media Feature Pack, where Live is unavailable).
/// <list type="bullet">
/// <item><b>Low latency:</b> Constrained Baseline profile (no B-frames, so no reordering delay in any decoder),
/// <c>CODECAPI_AVLowLatencyMode</c>, one access unit out per frame in, key frames only at the start and when asked for.</item>
/// <item><b>Output:</b> Annex B access units (start codes; a key frame carries its SPS and PPS).</item>
/// <item><b>Threads:</b> used by one thread. A hardware (asynchronous) encoder's events are read on a small thread of its
/// own that only blocks in <c>GetEvent</c>, and ends with the encoder.</item>
/// </list>
/// </summary>
internal sealed unsafe class H264Encoder : IDisposable
{
    private const long FrameDuration = 10_000_000 / 30;

    /// <summary>CODECAPI_AVEncCommonQuality for the software encoder: 68 is about QP 25 (70: 24, 60: 27, measured).</summary>
    internal const uint Quality = 68;
    private static readonly TimeSpan EventWait = TimeSpan.FromMilliseconds(250);

    private readonly int _width;
    private readonly int _height;
    private readonly bool _async;
    private nint _transform;
    private nint _codecApi;
    private nint _generator;
    private nint _shutdown;
    private nint _d3dDevice;
    private nint _d3dContext;
    private nint _deviceManager;
    private nint _inputTexture; // Hardware: frames go in as an NV12 texture on the encoder's own device.
    private nint _inputSample;
    private nint _inputBuffer;
    private nint _outputSample;
    private nint _outputBuffer;
    private bool _providesSamples;
    private uint _outputSize;
    private int _needInput;
    private IReadOnlyList<(Guid Key, uint Value)>? _tuning;

    /// <summary>The last tuning values' results (HRESULTs), for diagnostics and tests.</summary>
    internal List<int> TuningResults { get; } = [];
    private long _lastStamp;
    private bool _started;
    private Thread? _pump;
    private readonly BlockingCollection<uint> _events = new();

    private H264Encoder(nint transform, int width, int height, bool isAsync, string name)
    {
        _transform = transform;
        _width = width;
        _height = height;
        _async = isAsync;
        Name = name;
    }

    /// <summary>Why the last hardware encoder tried wasn't used (diagnostics only: names and error codes, nothing else).</summary>
    public static string? LastHardwareProblem { get; private set; }

    /// <summary>"Intel® Quick Sync Video H.264 Encoder MFT (hardware)" or "Windows H.264 encoder (software)".</summary>
    public string Name { get; }

    public bool IsHardware => _async;

    /// <summary>NV12 bytes per frame (Y plane, then interleaved UV), with the stride equal to the width.</summary>
    public int FrameBytes => _width * _height * 3 / 2;

    /// <summary>
    /// Hardware encoders are tried only when COMPANION_LIVE_HARDWARE_ENCODER=1 (experimental): on the development PC, Intel
    /// Quick Sync's asynchronous encoder accepted the setup and a frame but failed every ProcessOutput (E_UNEXPECTED,
    /// whatever the settings, timestamps or input kind), so Windows' software encoder is what Live uses (docs §14).
    /// </summary>
    public static bool HardwareAllowed => Environment.GetEnvironmentVariable("COMPANION_LIVE_HARDWARE_ENCODER") == "1";

    /// <summary>
    /// An encoder for <paramref name="width"/> × <paramref name="height"/> at 30 frames a second: hardware first when
    /// <paramref name="preferHardware"/> (each one tried with a test frame), then software. Media Foundation must be
    /// started on this thread (<see cref="MediaFoundationScope"/>).
    /// </summary>
    public static H264Encoder Create(int width, int height, int bitrate, bool preferHardware = false, IReadOnlyList<(Guid Key, uint Value)>? tuning = null)
    {
        if (preferHardware)
        {
            foreach (var (transform, name) in HardwareEncoders())
            {
                H264Encoder? encoder = null;
                try
                {
                    encoder = new H264Encoder(transform, width, height, isAsync: true, $"{name} (hardware)");
                    encoder._tuning = tuning;
                    encoder.Configure(bitrate);
                    // A hardware encoder that can't encode is no use: one test frame, whose output is dropped here.
                    encoder.Encode(new byte[encoder.FrameBytes], key: true);
                    return encoder;
                }
                catch (Exception ex) when (ex is COMException or TimeoutException or InvalidOperationException)
                {
                    // Every encoder's problem, not just the last one's (a PC can have several: Intel's and NVIDIA's).
                    LastHardwareProblem = (LastHardwareProblem is null ? "" : LastHardwareProblem + "; ") + $"{name}: {ex.Message}";
                    encoder?.Dispose();
                }
            }
        }

        Com.Check(Com.CoCreateInstance(MF.SoftwareH264Encoder, 0, Com.ClsctxInprocServer, MF.IidTransform, out var software), "creating the H.264 encoder");
        var fallback = new H264Encoder(software, width, height, isAsync: false, "Windows H.264 encoder (software)");
        try
        {
            fallback._tuning = tuning;
            fallback.Configure(bitrate);
            return fallback;
        }
        catch
        {
            fallback.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Encodes one NV12 frame; returns the access units that came out (usually exactly this frame's; an asynchronous
    /// encoder can hand one over a frame late). <paramref name="key"/> asks for an IDR frame.
    /// </summary>
    public IReadOnlyList<byte[]> Encode(ReadOnlySpan<byte> nv12, bool key)
    {
        if (nv12.Length != FrameBytes)
        {
            throw new ArgumentException("one NV12 frame of the encoder's size expected", nameof(nv12));
        }

        var outputs = new List<byte[]>(1);
        if (_async)
        {
            WaitForInput(outputs);
        }

        if (_inputTexture != 0)
        {
            fixed (byte* source = nv12)
            {
                // ID3D11DeviceContext::UpdateSubresource (slot 48): both NV12 planes, Y then UV, at the same pitch.
                ((delegate* unmanaged[Stdcall]<nint, nint, uint, nint, byte*, uint, uint, void>)Com.Slot(_d3dContext, 48))(_d3dContext, _inputTexture, 0, 0, source, (uint)_width, 0);
            }
        }
        else
        {
            var data = MF.Lock(_inputBuffer, out _, out _);
            nv12.CopyTo(new Span<byte>(data, FrameBytes));
            MF.Unlock(_inputBuffer);
            MF.SetCurrentLength(_inputBuffer, FrameBytes);
        }
        if (key && _codecApi != 0)
        {
            MF.SetCodecValue(_codecApi, MF.ForceKeyFrame, MF.Variant.OfUInt(1));
        }

        // Real time (rate control sees the real frame rate), never going backwards (encoders refuse that).
        var stamp = Math.Max(Stopwatch.GetTimestamp() * 10_000_000 / Stopwatch.Frequency, _lastStamp + 1);
        _lastStamp = stamp;
        MF.SetSampleTime(_inputSample, stamp);
        MF.SetSampleDuration(_inputSample, FrameDuration);
        Com.Check(MF.ProcessInput(_transform, _inputSample), "encoding a frame");

        if (_async)
        {
            _needInput--;
            WaitForOutput(outputs);
        }
        else
        {
            DrainSync(outputs);
        }

        return outputs;
    }

    private void Configure(int bitrate)
    {
        if (_async)
        {
            var attributes = MF.GetAttributes(_transform);
            if (attributes == 0)
            {
                throw new InvalidOperationException("no attributes on a hardware encoder");
            }

            try
            {
                MF.SetUInt32(attributes, MF.TransformAsyncUnlock, 1);
            }
            finally
            {
                Com.Release(ref attributes);
            }

            _generator = Com.Query(_transform, MF.IidEventGenerator, "the encoder's events");
            Com.TryQuery(_transform, MF.IidShutdown, out _shutdown);
            AttachDevice();
        }

        Com.TryQuery(_transform, MF.IidCodecApi, out _codecApi);
        SetCodecValues(bitrate); // Some encoders take the rate control only before the media types.

        var output = MediaType(MF.H264);
        try
        {
            MF.SetUInt32(output, MF.AvgBitrate, (uint)bitrate);
            MF.SetUInt32(output, MF.Mpeg2Profile, 66); // eAVEncH264VProfile_Base: no B-frames, no reordering.
            Com.Check(MF.SetOutputType(_transform, output), "the encoder's output type");
        }
        finally
        {
            Com.Release(ref output);
        }

        var input = MediaType(MF.Nv12);
        try
        {
            MF.SetUInt32(input, MF.DefaultStride, (uint)_width);
            MF.SetUInt32(input, MF.YuvMatrix, 1); // MFVideoTransferMatrix_BT709, as FrameConverter writes it.
            MF.SetUInt32(input, MF.NominalRange, 2); // MFNominalRange_16_235.
            Com.Check(MF.SetInputType(_transform, input), "the encoder's input type");
        }
        finally
        {
            Com.Release(ref input);
        }

        SetCodecValues(bitrate);
        var info = MF.GetOutputStreamInfo(_transform);
        _providesSamples = (info.Flags & MF.OutputStreamProvidesSamples) != 0;
        _outputSize = Math.Max(info.Size, (uint)(FrameBytes + 4096));

        Com.Check(MF.MFCreateSample(out _inputSample), "MFCreateSample");
        if (_d3dDevice != 0)
        {
            // An NV12 texture (D3D11_USAGE_DEFAULT, render target), filled from memory each frame.
            var desc = new Texture2DDesc { Width = (uint)_width, Height = (uint)_height, MipLevels = 1, ArraySize = 1, Format = 103 /* NV12 */, SampleCount = 1, BindFlags = 0x20 };
            nint texture;
            Com.Check(((delegate* unmanaged[Stdcall]<nint, Texture2DDesc*, nint, nint*, int>)Com.Slot(_d3dDevice, 5))(_d3dDevice, &desc, 0, &texture), "an NV12 texture");
            _inputTexture = texture;
            Com.Check(MFCreateDXGISurfaceBuffer(Texture2D, _inputTexture, 0, false, out _inputBuffer), "MFCreateDXGISurfaceBuffer");
            uint max;
            ((delegate* unmanaged[Stdcall]<nint, uint*, int>)Com.Slot(_inputBuffer, 7))(_inputBuffer, &max); // GetMaxLength
            MF.SetCurrentLength(_inputBuffer, (int)max);
        }
        else
        {
            Com.Check(MF.MFCreateMemoryBuffer((uint)FrameBytes, out _inputBuffer), "MFCreateMemoryBuffer");
        }

        MF.AddBuffer(_inputSample, _inputBuffer);
        if (!_providesSamples)
        {
            Com.Check(MF.MFCreateSample(out _outputSample), "MFCreateSample");
            Com.Check(MF.MFCreateMemoryBuffer(_outputSize, out _outputBuffer), "MFCreateMemoryBuffer");
            MF.AddBuffer(_outputSample, _outputBuffer);
        }

        Start();
    }

    /// <summary>
    /// Hardware encoders want a Direct3D device to work with, even for frames in system memory: one of their own, on the
    /// default adapter, shared through a DXGI device manager (thread protected, as Media Foundation requires).
    /// </summary>
    private void AttachDevice()
    {
        nint device = 0, context = 0, multithread = 0;
        var levels = stackalloc int[] { 0xb000, 0xa100, 0xa000 };
        int level;
        // D3D_DRIVER_TYPE_HARDWARE, D3D11_CREATE_DEVICE_VIDEO_SUPPORT | D3D11_CREATE_DEVICE_BGRA_SUPPORT.
        Com.Check(D3D11CreateDevice(0, 1, 0, 0x800 | 0x20, levels, 3, 7, &device, &level, &context), "D3D11CreateDevice (encoder)");
        _d3dContext = context;
        try
        {
            if (Com.TryQuery(device, Multithread, out multithread) >= 0)
            {
                ((delegate* unmanaged[Stdcall]<nint, int, int>)Com.Slot(multithread, 5))(multithread, 1); // SetMultithreadProtected
            }

            Com.Check(MFCreateDXGIDeviceManager(out var token, out _deviceManager), "MFCreateDXGIDeviceManager");
            // IMFDXGIDeviceManager::ResetDevice (slot 7).
            Com.Check(((delegate* unmanaged[Stdcall]<nint, nint, uint, int>)Com.Slot(_deviceManager, 7))(_deviceManager, device, token), "ResetDevice");
            Com.Check(MF.ProcessMessage(_transform, 2 /* MFT_MESSAGE_SET_D3D_MANAGER */, _deviceManager), "giving the encoder its device");
            _d3dDevice = device;
            device = 0;
        }
        finally
        {
            Com.Release(ref multithread);
            Com.Release(ref device);
        }
    }

    private static readonly Guid Multithread = new("9b7e4e00-342c-4106-a19f-4f2704f689f0"); // ID3D10Multithread
    private static readonly Guid Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c"); // ID3D11Texture2D

    [DllImport("mfplat.dll")]
    private static extern int MFCreateDXGISurfaceBuffer(in Guid iid, nint surface, uint subresource, [MarshalAs(UnmanagedType.Bool)] bool bottomUp, out nint buffer);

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

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(nint adapter, int driverType, nint software, uint flags, int* levels, uint levelCount, uint sdkVersion, nint* device, int* level, nint* context);

    [DllImport("mfplat.dll")]
    private static extern int MFCreateDXGIDeviceManager(out uint resetToken, out nint manager);

    private void SetCodecValues(int bitrate)
    {
        if (_codecApi == 0)
        {
            return;
        }

        // Each is a request: an encoder that doesn't support one keeps its default.
        MF.SetCodecValue(_codecApi, MF.LowLatencyMode, MF.Variant.OfBool(true));
        // Constant quality (software): every frame at the same quantizer, about QP 25, for the whole session. Windows'
        // encoder in its bit-rate modes paid for every large change (another window, a scene cut) by raising QP to 51,
        // the coarsest, and never came back down on a mostly still screen: the picture grew blocky over seconds and
        // even a requested key frame came out at QP 51 (docs/screen-preview.md §17). The bit rate now follows the
        // content (small for still screens, a few Mbit/s for video), and the flow control drops frames, never quality,
        // when the network can't keep up. Hardware encoders (experimental) keep CBR.
        MF.SetCodecValue(_codecApi, MF.RateControlMode, MF.Variant.OfUInt(_async ? 0u : 3u));
        if (!_async)
        {
            MF.SetCodecValue(_codecApi, MF.CommonQuality, MF.Variant.OfUInt(Quality));
        }

        MF.SetCodecValue(_codecApi, MF.MeanBitRate, MF.Variant.OfUInt((uint)bitrate));
        MF.SetCodecValue(_codecApi, MF.BPictureCount, MF.Variant.OfUInt(0));
        MF.SetCodecValue(_codecApi, MF.GopSize, MF.Variant.OfUInt(30 * 60)); // Key frames when asked for, else once a minute.
        MF.SetCodecValue(_codecApi, MF.QualityVsSpeed, MF.Variant.OfUInt(33)); // Toward speed.
        if (_tuning is not null)
        {
            TuningResults.Clear();
            foreach (var (key, value) in _tuning)
            {
                TuningResults.Add(MF.SetCodecValue(_codecApi, key, MF.Variant.OfUInt(value)));
            }
        }
    }

    private nint MediaType(in Guid subtype)
    {
        Com.Check(MF.MFCreateMediaType(out var type), "MFCreateMediaType");
        MF.SetGuid(type, MF.MajorType, MF.Video);
        MF.SetGuid(type, MF.Subtype, subtype);
        MF.SetUInt64(type, MF.FrameSize, ((ulong)(uint)_width << 32) | (uint)_height);
        MF.SetUInt64(type, MF.FrameRate, (30UL << 32) | 1);
        MF.SetUInt64(type, MF.PixelAspectRatio, (1UL << 32) | 1);
        MF.SetUInt32(type, MF.InterlaceMode, 2); // MFVideoInterlace_Progressive
        return type;
    }

    private void Start()
    {
        Com.Check(MF.ProcessMessage(_transform, MF.MessageNotifyBeginStreaming, 0), "starting the encoder");
        Com.Check(MF.ProcessMessage(_transform, MF.MessageNotifyStartOfStream, 0), "starting the encoder");
        _started = true;
        if (_async && _pump is null)
        {
            _pump = new Thread(Pump) { IsBackground = true, Name = "Companion live encoder events" };
            _pump.Start();
        }
    }

    private void Pump()
    {
        Com.CoInitializeEx(0, Com.CoInitMultithreaded);
        try
        {
            while (MF.GetEvent(_generator, 0, out var mediaEvent) >= 0)
            {
                var type = MF.EventType(mediaEvent);
                Com.Release(ref mediaEvent);
                if (!_events.IsAddingCompleted)
                {
                    _events.Add(type);
                }
            }
        }
        catch (InvalidOperationException)
        {
            // Completed while adding: the encoder is closing.
        }
        finally
        {
            Com.CoUninitialize();
        }
    }

    private void WaitForInput(List<byte[]> outputs)
    {
        var deadline = Stopwatch.StartNew();
        while (_needInput <= 0)
        {
            if (!_events.TryTake(out var type, EventWait - deadline.Elapsed > TimeSpan.Zero ? EventWait - deadline.Elapsed : TimeSpan.Zero))
            {
                throw new TimeoutException("the hardware encoder didn't ask for a frame");
            }

            Handle(type, outputs);
        }
    }

    private void WaitForOutput(List<byte[]> outputs)
    {
        var deadline = Stopwatch.StartNew();
        while (outputs.Count == 0 && deadline.Elapsed < EventWait)
        {
            if (_events.TryTake(out var type, EventWait - deadline.Elapsed))
            {
                Handle(type, outputs);
            }
        }

        // Anything else already waiting (more input wanted) is taken now, without waiting.
        while (_events.TryTake(out var more))
        {
            Handle(more, outputs);
        }
    }

    private void Handle(uint type, List<byte[]> outputs)
    {
        if (type == MF.EventNeedInput)
        {
            _needInput++;
        }
        else if (type == MF.EventHaveOutput && TakeOutput() is { } data)
        {
            outputs.Add(data);
        }
    }

    private void DrainSync(List<byte[]> outputs)
    {
        while (TakeOutput() is { } data)
        {
            outputs.Add(data);
        }
    }

    /// <summary>One ProcessOutput: the access unit, or null when the encoder has nothing (more input needed).</summary>
    private byte[]? TakeOutput()
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (_outputBuffer != 0)
            {
                MF.SetCurrentLength(_outputBuffer, 0);
            }

            var buffer = new MF.OutputDataBuffer { StreamId = 0, Sample = _providesSamples ? 0 : _outputSample };
            var hr = MF.ProcessOutput(_transform, &buffer, out _);
            if (buffer.Events != 0)
            {
                Com.Release(ref buffer.Events);
            }

            if (hr == MF.NeedMoreInput)
            {
                return null;
            }

            if (hr == MF.StreamChange)
            {
                // The encoder settled its output type (some hardware encoders do at the start): take its own and go on.
                if (MF.GetOutputAvailableType(_transform, 0, out var type) >= 0)
                {
                    MF.SetOutputType(_transform, type);
                    Com.Release(ref type);
                }

                continue;
            }

            Com.Check(hr, $"taking the encoded frame (the encoder provides samples: {_providesSamples}, {_outputSize} bytes, input wanted: {_needInput})");
            var sample = buffer.Sample;
            try
            {
                var contiguous = MF.ContiguousBuffer(sample);
                try
                {
                    var bytes = MF.Lock(contiguous, out _, out var length);
                    var result = new ReadOnlySpan<byte>(bytes, length).ToArray();
                    MF.Unlock(contiguous);
                    return result.Length > 0 ? result : null;
                }
                finally
                {
                    Com.Release(ref contiguous);
                }
            }
            finally
            {
                if (_providesSamples)
                {
                    Com.Release(ref sample);
                }
            }
        }

        return null;
    }

    /// <summary>Hardware H.264 encoders for NV12 in system memory, best first (Media Foundation's own order).</summary>
    private static List<(nint Transform, string Name)> HardwareEncoders()
    {
        var found = new List<(nint, string)>();
        LastHardwareProblem = null;
        var input = new MF.RegisterTypeInfo { MajorType = MF.Video, Subtype = MF.Nv12 };
        var output = new MF.RegisterTypeInfo { MajorType = MF.Video, Subtype = MF.H264 };
        nint* activates = null;
        uint count = 0;
        var hr = MF.MFTEnumEx(MF.CategoryVideoEncoder, MF.EnumHardware | MF.EnumSortAndFilter, &input, &output, &activates, &count);
        if (hr < 0 || activates == null)
        {
            LastHardwareProblem = $"MFTEnumEx: 0x{hr:X8}, {count} found";
            return found;
        }

        try
        {
            for (var i = 0; i < count; i++)
            {
                var activate = activates[i];
                var name = MF.GetString(activate, MF.FriendlyName) ?? "hardware H.264 encoder";
                var activated = MF.ActivateObject(activate, MF.IidTransform, out var transform);
                if (activated >= 0 && transform != 0)
                {
                    found.Add((transform, name));
                }
                else
                {
                    // Registered but unusable (on the dev PC: NVIDIA's MFT for a GPU without an encoder unit).
                    LastHardwareProblem = (LastHardwareProblem is null ? "" : LastHardwareProblem + "; ") + $"{name}: not activated (0x{activated:X8})";
                }

                Com.Release(ref activate);
            }
        }
        finally
        {
            Com.CoTaskMemFree((nint)activates);
        }

        return found;
    }

    public void Dispose()
    {
        if (_transform == 0)
        {
            return;
        }

        if (_started)
        {
            MF.ProcessMessage(_transform, MF.MessageNotifyEndOfStream, 0);
            MF.ProcessMessage(_transform, MF.MessageNotifyEndStreaming, 0);
        }

        _events.CompleteAdding();
        if (_shutdown != 0)
        {
            MF.ShutdownObject(_shutdown); // Ends the event thread's GetEvent.
        }

        _pump?.Join(TimeSpan.FromSeconds(2));
        Com.Release(ref _inputBuffer);
        Com.Release(ref _inputSample);
        Com.Release(ref _outputBuffer);
        Com.Release(ref _outputSample);
        Com.Release(ref _codecApi);
        Com.Release(ref _generator);
        Com.Release(ref _shutdown);
        if (_deviceManager != 0)
        {
            MF.ProcessMessage(_transform, 2, 0);
        }

        Com.Release(ref _transform);
        Com.Release(ref _deviceManager);
        Com.Release(ref _inputTexture);
        Com.Release(ref _d3dContext);
        Com.Release(ref _d3dDevice);
        _events.Dispose();
    }
}

/// <summary>COM (multithreaded) and Media Foundation started for the current thread's work, and stopped after.</summary>
internal readonly struct MediaFoundationScope : IDisposable
{
    private readonly bool _com;
    private readonly bool _mf;

    private MediaFoundationScope(bool com, bool mf)
    {
        _com = com;
        _mf = mf;
    }

    public static MediaFoundationScope Enter()
    {
        var com = Com.CoInitializeEx(0, Com.CoInitMultithreaded) >= 0;
        var mf = MF.MFStartup(MF.Version, 0) >= 0;
        if (!mf)
        {
            if (com)
            {
                Com.CoUninitialize();
            }

            throw new COMException("Media Foundation isn't available on this PC");
        }

        return new MediaFoundationScope(com, mf);
    }

    public void Dispose()
    {
        if (_mf)
        {
            MF.MFShutdown();
        }

        if (_com)
        {
            Com.CoUninitialize();
        }
    }
}
