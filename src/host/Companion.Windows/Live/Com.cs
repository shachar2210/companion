using System.Runtime.InteropServices;

namespace Companion.Windows.Live;

/// <summary>
/// Minimal COM plumbing for Live video (M2.2): calls through an object's vtable by slot, with the slot numbers from the
/// Windows SDK headers (each call site names the method). No runtime COM marshalling, no wrappers kept alive by the GC:
/// every reference is released explicitly by its owner.
/// </summary>
internal static unsafe class Com
{
    public static void* Slot(nint obj, int index) => (*(void***)obj)[index];

    public static void Release(ref nint obj)
    {
        if (obj != 0)
        {
            ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(obj, 2))(obj);
            obj = 0;
        }
    }

    public static int TryQuery(nint obj, in Guid iid, out nint result)
    {
        nint found = 0;
        fixed (Guid* id = &iid)
        {
            var hr = ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(obj, 0))(obj, id, &found);
            result = found;
            return hr;
        }
    }

    public static nint Query(nint obj, in Guid iid, string what)
    {
        Check(TryQuery(obj, iid, out var result), what);
        return result;
    }

    public static void Check(int hr, string what)
    {
        if (hr < 0)
        {
            throw new COMException($"{what} failed (0x{hr:X8})", hr);
        }
    }

    [DllImport("ole32.dll")]
    public static extern int CoInitializeEx(nint reserved, uint coInit);

    [DllImport("ole32.dll")]
    public static extern void CoUninitialize();

    [DllImport("ole32.dll")]
    public static extern int CoCreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint result);

    [DllImport("ole32.dll")]
    public static extern void CoTaskMemFree(nint memory);

    public const uint CoInitMultithreaded = 0x0;
    public const uint ClsctxInprocServer = 0x1;
}

/// <summary>Media Foundation: the few functions, interfaces (by vtable slot) and attributes Live video uses.</summary>
internal static unsafe class MF
{
    public const uint Version = 0x00020070; // MF_SDK_VERSION << 16 | MF_API_VERSION
    public const int NeedMoreInput = unchecked((int)0xC00D6D72); // MF_E_TRANSFORM_NEED_MORE_INPUT
    public const int StreamChange = unchecked((int)0xC00D6D61); // MF_E_TRANSFORM_STREAM_CHANGE
    public const int Shutdown = unchecked((int)0xC00D3E85); // MF_E_SHUTDOWN
    public const int NoEventsAvailable = unchecked((int)0xC00D3E80); // MF_E_NO_EVENTS_AVAILABLE
    public const uint OutputStreamProvidesSamples = 0x100; // MFT_OUTPUT_STREAM_PROVIDES_SAMPLES
    public const uint MessageCommandFlush = 0;
    public const uint MessageNotifyBeginStreaming = 0x10000000;
    public const uint MessageNotifyEndStreaming = 0x10000001;
    public const uint MessageNotifyEndOfStream = 0x10000002;
    public const uint MessageNotifyStartOfStream = 0x10000003;
    public const uint EventNeedInput = 601; // METransformNeedInput
    public const uint EventHaveOutput = 602; // METransformHaveOutput
    public const uint EnumHardware = 0x4;
    public const uint EnumSortAndFilter = 0x40;

    public static readonly Guid CategoryVideoEncoder = new("f79eac7d-e545-4387-bdee-d647d7bde42a");
    public static readonly Guid SoftwareH264Encoder = new("6ca50344-051a-4ded-9779-a43305165e35"); // CLSID_CMSH264EncoderMFT
    public static readonly Guid IidTransform = new("bf94c121-5b05-4e6f-8000-ba598961414d");
    public static readonly Guid IidCodecApi = new("901db4c7-31ce-41a2-85dc-8fa0bf41b8da");
    public static readonly Guid IidEventGenerator = new("2cd0bd52-bcd5-4b89-b62c-eadc0c031e7d");
    public static readonly Guid IidShutdown = new("97ec2ea4-0e42-4937-97ac-9d6d328824e1");

    public static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    public static readonly Guid Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    public static readonly Guid Video = new("73646976-0000-0010-8000-00aa00389b71");
    public static readonly Guid H264 = new("34363248-0000-0010-8000-00aa00389b71");
    public static readonly Guid Nv12 = new("3231564e-0000-0010-8000-00aa00389b71");
    public static readonly Guid FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
    public static readonly Guid FrameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    public static readonly Guid AvgBitrate = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    public static readonly Guid InterlaceMode = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    public static readonly Guid PixelAspectRatio = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    public static readonly Guid Mpeg2Profile = new("ad76a80b-2d5c-4e0b-b375-64e520137036");
    public static readonly Guid DefaultStride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    public static readonly Guid YuvMatrix = new("3e23d450-2c75-4d25-a00e-b91670d12327");
    public static readonly Guid NominalRange = new("c21b8ee5-b956-4071-8daf-325edf5cab11");
    public static readonly Guid TransformAsyncUnlock = new("e5666d6b-3422-4eb6-a421-da7db1f8e207");
    public static readonly Guid FriendlyName = new("314ffbae-5b41-4c95-9c19-4e7d586face3"); // MFT_FRIENDLY_NAME_Attribute

    public static readonly Guid LowLatencyMode = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
    public static readonly Guid RateControlMode = new("1c0608e9-370c-4710-8a58-cb6181c42423");
    public static readonly Guid MeanBitRate = new("f7222374-2144-4815-b550-a37f8e12ee52");
    public static readonly Guid GopSize = new("95f31b26-95a4-41aa-9303-246a7fc6eef1");
    public static readonly Guid ForceKeyFrame = new("398c1b98-8353-475a-9ef2-8f265d260345");
    public static readonly Guid BPictureCount = new("8d390aac-dc5c-4200-b57f-814d04babab2");
    public static readonly Guid QualityVsSpeed = new("98332df8-03cd-476b-89fa-3f9e442dec9f");
    public static readonly Guid CommonQuality = new("fcbf57a3-7ea5-4b0c-9644-69b40c39c391"); // CODECAPI_AVEncCommonQuality

    [DllImport("mfplat.dll")]
    public static extern int MFStartup(uint version, uint flags);

    [DllImport("mfplat.dll")]
    public static extern int MFShutdown();

    [DllImport("mfplat.dll")]
    public static extern int MFCreateMediaType(out nint mediaType);

    [DllImport("mfplat.dll")]
    public static extern int MFCreateSample(out nint sample);

    [DllImport("mfplat.dll")]
    public static extern int MFCreateMemoryBuffer(uint maxLength, out nint buffer);

    [DllImport("mfplat.dll")]
    public static extern int MFTEnumEx(Guid category, uint flags, RegisterTypeInfo* input, RegisterTypeInfo* output, nint** activates, uint* count);

    [StructLayout(LayoutKind.Sequential)]
    public struct RegisterTypeInfo
    {
        public Guid MajorType;
        public Guid Subtype;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct OutputDataBuffer
    {
        public uint StreamId;
        public nint Sample;
        public uint Status;
        public nint Events;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct OutputStreamInfo
    {
        public uint Flags;
        public uint Size;
        public uint Alignment;
    }

    /// <summary>VARIANT (24 bytes on x64): only VT_UI4 and VT_BOOL are used.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    public struct Variant
    {
        [FieldOffset(0)]
        public ushort Type;

        [FieldOffset(8)]
        public uint UInt;

        [FieldOffset(8)]
        public short Bool;

        public static Variant OfUInt(uint value) => new() { Type = 19 /* VT_UI4 */, UInt = value };

        public static Variant OfBool(bool value) => new() { Type = 11 /* VT_BOOL */, Bool = value ? (short)-1 : (short)0 };
    }

    // ---- IMFAttributes (also the base of IMFMediaType, IMFSample, IMFActivate, IMFMediaEvent)

    public static void SetGuid(nint attributes, in Guid key, in Guid value)
    {
        fixed (Guid* k = &key)
        fixed (Guid* v = &value)
        {
            Com.Check(((delegate* unmanaged[Stdcall]<nint, Guid*, Guid*, int>)Com.Slot(attributes, 24))(attributes, k, v), "IMFAttributes.SetGUID");
        }
    }

    public static void SetUInt32(nint attributes, in Guid key, uint value)
    {
        fixed (Guid* k = &key)
        {
            Com.Check(((delegate* unmanaged[Stdcall]<nint, Guid*, uint, int>)Com.Slot(attributes, 21))(attributes, k, value), "IMFAttributes.SetUINT32");
        }
    }

    public static void SetUInt64(nint attributes, in Guid key, ulong value)
    {
        fixed (Guid* k = &key)
        {
            Com.Check(((delegate* unmanaged[Stdcall]<nint, Guid*, ulong, int>)Com.Slot(attributes, 22))(attributes, k, value), "IMFAttributes.SetUINT64");
        }
    }

    public static string? GetString(nint attributes, in Guid key)
    {
        fixed (Guid* k = &key)
        {
            char* text = null;
            uint length = 0;
            // GetAllocatedString (slot 13).
            if (((delegate* unmanaged[Stdcall]<nint, Guid*, char**, uint*, int>)Com.Slot(attributes, 13))(attributes, k, &text, &length) < 0 || text == null)
            {
                return null;
            }

            var result = new string(text, 0, (int)length);
            Com.CoTaskMemFree((nint)text);
            return result;
        }
    }

    // ---- IMFSample (IMFAttributes 0-32)

    public static void SetSampleTime(nint sample, long time) =>
        Com.Check(((delegate* unmanaged[Stdcall]<nint, long, int>)Com.Slot(sample, 36))(sample, time), "IMFSample.SetSampleTime");

    public static void SetSampleDuration(nint sample, long duration) =>
        Com.Check(((delegate* unmanaged[Stdcall]<nint, long, int>)Com.Slot(sample, 38))(sample, duration), "IMFSample.SetSampleDuration");

    public static void AddBuffer(nint sample, nint buffer) =>
        Com.Check(((delegate* unmanaged[Stdcall]<nint, nint, int>)Com.Slot(sample, 42))(sample, buffer), "IMFSample.AddBuffer");

    public static nint ContiguousBuffer(nint sample)
    {
        nint buffer;
        Com.Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Com.Slot(sample, 41))(sample, &buffer), "IMFSample.ConvertToContiguousBuffer");
        return buffer;
    }

    // ---- IMFMediaBuffer (IUnknown 0-2)

    public static byte* Lock(nint buffer, out int maxLength, out int currentLength)
    {
        byte* data;
        uint max, current;
        Com.Check(((delegate* unmanaged[Stdcall]<nint, byte**, uint*, uint*, int>)Com.Slot(buffer, 3))(buffer, &data, &max, &current), "IMFMediaBuffer.Lock");
        maxLength = (int)max;
        currentLength = (int)current;
        return data;
    }

    public static void Unlock(nint buffer) => ((delegate* unmanaged[Stdcall]<nint, int>)Com.Slot(buffer, 4))(buffer);

    public static void SetCurrentLength(nint buffer, int length) =>
        Com.Check(((delegate* unmanaged[Stdcall]<nint, uint, int>)Com.Slot(buffer, 6))(buffer, (uint)length), "IMFMediaBuffer.SetCurrentLength");

    // ---- IMFTransform (IUnknown 0-2)

    public static OutputStreamInfo GetOutputStreamInfo(nint transform)
    {
        OutputStreamInfo info;
        Com.Check(((delegate* unmanaged[Stdcall]<nint, uint, OutputStreamInfo*, int>)Com.Slot(transform, 7))(transform, 0, &info), "IMFTransform.GetOutputStreamInfo");
        return info;
    }

    public static nint GetAttributes(nint transform)
    {
        nint attributes;
        return ((delegate* unmanaged[Stdcall]<nint, nint*, int>)Com.Slot(transform, 8))(transform, &attributes) >= 0 ? attributes : 0;
    }

    public static int SetInputType(nint transform, nint type) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, nint, uint, int>)Com.Slot(transform, 15))(transform, 0, type, 0);

    public static int SetOutputType(nint transform, nint type) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, nint, uint, int>)Com.Slot(transform, 16))(transform, 0, type, 0);

    public static int GetOutputAvailableType(nint transform, uint index, out nint type)
    {
        nint found;
        var hr = ((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, int>)Com.Slot(transform, 14))(transform, 0, index, &found);
        type = found;
        return hr;
    }

    public static int ProcessMessage(nint transform, uint message, nint parameter) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, nint, int>)Com.Slot(transform, 23))(transform, message, parameter);

    public static int ProcessInput(nint transform, nint sample) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, nint, uint, int>)Com.Slot(transform, 24))(transform, 0, sample, 0);

    public static int ProcessOutput(nint transform, OutputDataBuffer* buffer, out uint status)
    {
        uint s;
        var hr = ((delegate* unmanaged[Stdcall]<nint, uint, uint, OutputDataBuffer*, uint*, int>)Com.Slot(transform, 25))(transform, 0, 1, buffer, &s);
        status = s;
        return hr;
    }

    // ---- ICodecAPI (IUnknown 0-2): SetValue is slot 9

    public static int SetCodecValue(nint codecApi, in Guid key, Variant value)
    {
        fixed (Guid* k = &key)
        {
            return ((delegate* unmanaged[Stdcall]<nint, Guid*, Variant*, int>)Com.Slot(codecApi, 9))(codecApi, k, &value);
        }
    }

    // ---- IMFActivate (IMFAttributes 0-32): ActivateObject 33, ShutdownObject 34

    public static int ActivateObject(nint activate, in Guid iid, out nint result)
    {
        nint found;
        fixed (Guid* id = &iid)
        {
            var hr = ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Com.Slot(activate, 33))(activate, id, &found);
            result = found;
            return hr;
        }
    }

    // ---- IMFMediaEventGenerator (IUnknown 0-2): GetEvent 3; IMFMediaEvent (IMFAttributes 0-32): GetType 33

    public static int GetEvent(nint generator, uint flags, out nint mediaEvent)
    {
        nint found;
        var hr = ((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Com.Slot(generator, 3))(generator, flags, &found);
        mediaEvent = found;
        return hr;
    }

    public static uint EventType(nint mediaEvent)
    {
        uint type;
        return ((delegate* unmanaged[Stdcall]<nint, uint*, int>)Com.Slot(mediaEvent, 33))(mediaEvent, &type) >= 0 ? type : 0;
    }

    // ---- IMFShutdown (IUnknown 0-2): Shutdown 3

    public static void ShutdownObject(nint shutdown) => ((delegate* unmanaged[Stdcall]<nint, int>)Com.Slot(shutdown, 3))(shutdown);
}
