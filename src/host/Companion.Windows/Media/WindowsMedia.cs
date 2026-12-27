using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Companion.Core.Media;
using Companion.Windows.Live;

namespace Companion.Windows.Media;

/// <summary>
/// Now Playing from Windows (M2.5): the media session Windows itself shows in its volume flyout
/// (<c>Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager</c>) and the default output's volume (Core
/// Audio). WinRT is called through the objects' vtables, like Live's COM (<see cref="Com"/>): the slot numbers and interface
/// ids come from Windows' own metadata (<c>C:\Windows\System32\WinMetadata\Windows.Media.winmd</c>, <c>Windows.Foundation.winmd</c>,
/// <c>Windows.Storage.winmd</c>; each call site names the method). No projection assembly, nothing kept alive by the GC. Every
/// call runs on one MTA thread of its own, one at a time; Windows' failures are answered as "nothing" or "unavailable".
/// </summary>
public sealed unsafe class WindowsMedia : IMediaSource, IDisposable
{
    // Windows.Media.Control (Windows.Media.winmd).
    private static readonly Guid ManagerStaticsId = new("2050c4ee-11a0-57de-aed7-c97c70338245");

    // Windows.Foundation and Windows.Storage.Streams.
    private static readonly Guid AsyncInfoId = new("00000036-0000-0000-c000-000000000046");
    private static readonly Guid RandomAccessStreamId = new("905a0fe1-bc53-11df-8c49-001e4fc686da");
    private static readonly Guid StreamId = new("0000000c-0000-0000-c000-000000000046");

    // Core Audio (mmdeviceapi.h, endpointvolume.h).
    private static readonly Guid DeviceEnumeratorClass = new("bcde0395-e52f-467c-8e3d-c4579291692e");
    private static readonly Guid DeviceEnumeratorId = new("a95664d2-9614-4f35-a746-de8db63617e6");
    private static readonly Guid EndpointVolumeId = new("5cdf2c82-841e-4546-9722-0cf74078229a");

    /// <summary>Artwork larger than this (as the app gives it) is left out.</summary>
    private const int MaxThumbnailBytes = 8 * 1024 * 1024;

    /// <summary>How long to wait for one of Windows' answers before giving up on it.</summary>
    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(3);

    private readonly BlockingCollection<Action> _work = [];
    private readonly Thread _thread;
    private nint _manager;
    private ArtCache? _art;

    public WindowsMedia()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "Companion media" };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
    }

    private sealed record ArtCache(string Key, MediaArtwork? Art, long ReadAt);

    public Task<MediaReading> ReadAsync(CancellationToken token) => OnThread(Read, token);

    public Task<bool> ControlAsync(MediaAction action, long? positionMs, CancellationToken token) => OnThread(() => Control(action, positionMs), token);

    public Task<bool> SetVolumeAsync(int? level, bool? muted, CancellationToken token) => OnThread(() => SetVolume(level, muted), token);

    private void Run()
    {
        _ = RoInitialize(1); // RO_INIT_MULTITHREADED
        foreach (var work in _work.GetConsumingEnumerable())
        {
            work();
        }

        Com.Release(ref _manager);
    }

    private Task<T> OnThread<T>(Func<T> work, CancellationToken token)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _work.Add(() =>
            {
                try
                {
                    done.TrySetResult(work());
                }
                catch (Exception ex) when (ex is COMException or TimeoutException or ExternalException or ArgumentException or InvalidOperationException)
                {
                    done.TrySetException(ex);
                }
            }, token);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
        {
            done.TrySetCanceled(token);
        }

        return done.Task.WaitAsync(token);
    }

    private MediaReading Read()
    {
        MediaNowPlaying? playing = null;
        var available = true;
        try
        {
            _ = Manager();
        }
        catch (Exception ex) when (ex is COMException or TimeoutException)
        {
            available = false;
            Com.Release(ref _manager); // Made again next time: Windows may have restarted the service.
        }

        if (available)
        {
            try
            {
                playing = ReadSession();
            }
            catch (Exception ex) when (ex is COMException or TimeoutException)
            {
                playing = null; // This session wouldn't say; another read may.
            }
        }

        MediaVolume? volume = null;
        try
        {
            volume = ReadVolume();
        }
        catch (COMException)
        {
            // No output to control right now.
        }

        return available || volume is not null ? new MediaReading(playing, volume) : MediaReading.Unavailable;
    }

    private nint Manager()
    {
        if (_manager != 0)
        {
            return _manager;
        }

        var name = HString.Create("Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager");
        nint statics = 0;
        nint operation = 0;
        try
        {
            var id = ManagerStaticsId;
            Com.Check(RoGetActivationFactory(name, &id, &statics), "RoGetActivationFactory");
            // IGlobalSystemMediaTransportControlsSessionManagerStatics::RequestAsync (slot 6).
            Com.Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Com.Slot(statics, 6))(statics, &operation), "RequestAsync");
            _manager = ResultObject(operation, "RequestAsync");
            return _manager;
        }
        finally
        {
            HString.Delete(name);
            Com.Release(ref operation);
            Com.Release(ref statics);
        }
    }

    /// <summary>The session Windows shows (null: nothing plays), with its timeline and controls.</summary>
    private MediaNowPlaying? ReadSession()
    {
        var manager = Manager();
        nint session = 0, operation = 0, properties = 0, thumbnail = 0, playback = 0, controls = 0, timeline = 0, rate = 0;
        try
        {
            // IGlobalSystemMediaTransportControlsSessionManager::GetCurrentSession (slot 6).
            Com.Check(GetObject(manager, 6, &session), "GetCurrentSession");
            if (session == 0)
            {
                return null;
            }

            // IGlobalSystemMediaTransportControlsSession::GetPlaybackInfo (slot 9): status (slot 7), controls (slot 6), rate (slot 10).
            Com.Check(GetObject(session, 9, &playback), "GetPlaybackInfo");
            var status = GetInt(playback, 7, "PlaybackStatus");
            if (status == 0)
            {
                return null; // Closed.
            }

            Com.Check(GetObject(playback, 6, &controls), "Controls");
            Com.Check(GetObject(playback, 10, &rate), "PlaybackRate");
            var speed = 1.0;
            if (rate != 0)
            {
                // IReference<double>::get_Value (slot 6).
                double value;
                if (((delegate* unmanaged[Stdcall]<nint, double*, int>)Com.Slot(rate, 6))(rate, &value) >= 0 && double.IsFinite(value) && value > 0)
                {
                    speed = value;
                }
            }

            // IGlobalSystemMediaTransportControlsSession::TryGetMediaPropertiesAsync (slot 7).
            Com.Check(GetObject(session, 7, &operation), "TryGetMediaPropertiesAsync");
            properties = ResultObject(operation, "TryGetMediaPropertiesAsync");
            // IGlobalSystemMediaTransportControlsSessionMediaProperties: Title 6, AlbumArtist 8, Artist 9, AlbumTitle 10, Thumbnail 15.
            var title = MediaText.Clean(GetString(properties, 6));
            var artist = MediaText.Clean(GetString(properties, 9)) ?? MediaText.Clean(GetString(properties, 8));
            var album = MediaText.Clean(GetString(properties, 10));
            Com.Check(GetObject(properties, 15, &thumbnail), "Thumbnail");
            var art = Artwork($"{title}\u0001{artist}\u0001{album}", thumbnail);

            // IGlobalSystemMediaTransportControlsSession::GetTimelineProperties (slot 8):
            // StartTime 6, EndTime 7, Position 10, LastUpdatedTime 11 (100 ns units; the last since 1601, UTC).
            Com.Check(GetObject(session, 8, &timeline), "GetTimelineProperties");
            var start = GetLong(timeline, 6, "StartTime");
            var end = GetLong(timeline, 7, "EndTime");
            var position = GetLong(timeline, 10, "Position");
            var updated = GetLong(timeline, 11, "LastUpdatedTime");
            long? positionMs = null;
            long? durationMs = null;
            if (end > start)
            {
                if (status == 4 && updated > 0)
                {
                    // The app says where it was when it last updated: add what has played since.
                    var since = DateTime.UtcNow - DateTime.FromFileTimeUtc(updated);
                    if (since > TimeSpan.Zero && since < TimeSpan.FromHours(12))
                    {
                        position += (long)(since.Ticks * speed);
                    }
                }

                positionMs = (Math.Clamp(position, start, end) - start) / TimeSpan.TicksPerMillisecond;
                durationMs = (end - start) / TimeSpan.TicksPerMillisecond;
            }

            // IGlobalSystemMediaTransportControlsSessionPlaybackControls: Play 6, Pause 7, Next 12, Previous 13, Toggle 16, Position 20.
            var toggle = GetBool(controls, 16);
            return new MediaNowPlaying(
                title ?? "Untitled",
                artist,
                album,
                status switch { 4 => MediaStatus.Playing, 5 => MediaStatus.Paused, 2 => MediaStatus.Changing, _ => MediaStatus.Stopped },
                positionMs,
                durationMs,
                CanPlay: GetBool(controls, 6) || toggle,
                CanPause: GetBool(controls, 7) || toggle,
                CanNext: GetBool(controls, 12),
                CanPrevious: GetBool(controls, 13),
                CanSeek: GetBool(controls, 20) && durationMs is > 0,
                Art: art);
        }
        finally
        {
            Com.Release(ref rate);
            Com.Release(ref timeline);
            Com.Release(ref controls);
            Com.Release(ref playback);
            Com.Release(ref thumbnail);
            Com.Release(ref properties);
            Com.Release(ref operation);
            Com.Release(ref session);
        }
    }

    /// <summary>
    /// The artwork for what plays, read only when the track changes (apps often add theirs a moment later, so a track without
    /// artwork is looked at again after a few seconds), made a small JPEG for the phone.
    /// </summary>
    private MediaArtwork? Artwork(string key, nint thumbnail)
    {
        var now = Environment.TickCount64;
        if (_art is { } cached && cached.Key == key && (cached.Art is not null || now - cached.ReadAt < 3000))
        {
            return cached.Art;
        }

        MediaArtwork? art = null;
        if (thumbnail != 0)
        {
            try
            {
                art = ReadArtwork(thumbnail);
            }
            catch (Exception ex) when (ex is COMException or TimeoutException or ArgumentException or ExternalException)
            {
                art = null; // A picture the app can't give, or one Windows can't read: no artwork.
            }
        }

        _art = new ArtCache(key, art, now);
        return art;
    }

    /// <summary>
    /// Tests: the same artwork path as a session's thumbnail (OpenReadAsync, the stream, its size, reading it, making it
    /// small), over a picture file of the test's own, through Windows' RandomAccessStreamReference.
    /// </summary>
    internal static MediaArtwork? ArtworkFromFile(string path)
    {
        _ = RoInitialize(1);
        nint stream = 0, statics = 0, reference = 0;
        var name = HString.Create("Windows.Storage.Streams.RandomAccessStreamReference");
        try
        {
            var streamId = RandomAccessStreamId;
            Com.Check(CreateRandomAccessStreamOnFile(path, 0 /* read */, &streamId, &stream), "CreateRandomAccessStreamOnFile");
            var staticsId = new Guid("857309dc-3fbf-4e7d-986f-ef3b1a07a964");
            Com.Check(RoGetActivationFactory(name, &staticsId, &statics), "RoGetActivationFactory");
            // IRandomAccessStreamReferenceStatics::CreateFromStream (slot 8).
            Com.Check(((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Com.Slot(statics, 8))(statics, stream, &reference), "CreateFromStream");
            return ReadArtwork(reference);
        }
        finally
        {
            HString.Delete(name);
            Com.Release(ref reference);
            Com.Release(ref statics);
            Com.Release(ref stream);
        }
    }

    private static MediaArtwork? ReadArtwork(nint thumbnail)
    {
        nint operation = 0, stream = 0, random = 0, classic = 0;
        try
        {
            // IRandomAccessStreamReference::OpenReadAsync (slot 6).
            Com.Check(GetObject(thumbnail, 6, &operation), "OpenReadAsync");
            stream = ResultObject(operation, "OpenReadAsync");
            random = Com.Query(stream, RandomAccessStreamId, "IRandomAccessStream");
            ulong size;
            // IRandomAccessStream::get_Size (slot 6).
            Com.Check(((delegate* unmanaged[Stdcall]<nint, ulong*, int>)Com.Slot(random, 6))(random, &size), "get_Size");
            if (size is 0 or > MaxThumbnailBytes)
            {
                return null;
            }

            var id = StreamId;
            Com.Check(CreateStreamOverRandomAccessStream(random, &id, &classic), "CreateStreamOverRandomAccessStream");
            var bytes = new byte[(int)size];
            var total = 0;
            while (total < bytes.Length)
            {
                uint read;
                fixed (byte* into = &bytes[total])
                {
                    // ISequentialStream::Read (slot 3).
                    var hr = ((delegate* unmanaged[Stdcall]<nint, byte*, uint, uint*, int>)Com.Slot(classic, 3))(classic, into, (uint)(bytes.Length - total), &read);
                    Com.Check(hr, "Read");
                }

                if (read == 0)
                {
                    break;
                }

                total += (int)read;
            }

            return total == 0 ? null : Small(bytes.AsSpan(0, total));
        }
        finally
        {
            Com.Release(ref classic);
            Com.Release(ref random);
            Com.Release(ref stream);
            Com.Release(ref operation);
        }
    }

    /// <summary>The picture as a JPEG of at most <see cref="MediaProtocol.ArtPixels"/> on its longer side; the id follows its bytes.</summary>
    internal static MediaArtwork? Small(ReadOnlySpan<byte> picture)
    {
        var id = Convert.ToHexString(SHA256.HashData(picture))[..16].ToLowerInvariant();
        using var source = new MemoryStream(picture.ToArray(), writable: false);
        using var image = Image.FromStream(source, useEmbeddedColorManagement: false, validateImageData: true);
        if (image.Width < 2 || image.Height < 2)
        {
            return null;
        }

        var scale = Math.Min(1.0, (double)MediaProtocol.ArtPixels / Math.Max(image.Width, image.Height));
        var width = Math.Max(1, (int)Math.Round(image.Width * scale));
        var height = Math.Max(1, (int)Math.Round(image.Height * scale));
        using var small = new Bitmap(width, height, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Black);
            g.DrawImage(image, 0, 0, width, height);
        }

        var jpeg = ImageCodecInfo.GetImageEncoders().First(e => e.FormatID == ImageFormat.Jpeg.Guid);
        using var quality = new EncoderParameters(1);
        quality.Param[0] = new EncoderParameter(Encoder.Quality, 85L);
        using var output = new MemoryStream();
        small.Save(output, jpeg, quality);
        return new MediaArtwork(id, output.ToArray());
    }

    private bool Control(MediaAction action, long? positionMs)
    {
        var manager = Manager();
        nint session = 0, timeline = 0, operation = 0;
        try
        {
            Com.Check(GetObject(manager, 6, &session), "GetCurrentSession");
            if (session == 0)
            {
                return false;
            }

            if (action == MediaAction.Seek)
            {
                Com.Check(GetObject(session, 8, &timeline), "GetTimelineProperties");
                var start = GetLong(timeline, 6, "StartTime");
                // IGlobalSystemMediaTransportControlsSession::TryChangePlaybackPositionAsync (slot 24), in 100 ns units.
                var at = start + ((positionMs ?? 0) * TimeSpan.TicksPerMillisecond);
                Com.Check(((delegate* unmanaged[Stdcall]<nint, long, nint*, int>)Com.Slot(session, 24))(session, at, &operation), "TryChangePlaybackPositionAsync");
            }
            else
            {
                // TryPlayAsync 10, TryPauseAsync 11, TrySkipNextAsync 16, TrySkipPreviousAsync 17, TryTogglePlayPauseAsync 20.
                var slot = action switch
                {
                    MediaAction.Play => 10,
                    MediaAction.Pause => 11,
                    MediaAction.Next => 16,
                    MediaAction.Previous => 17,
                    _ => 20,
                };
                Com.Check(GetObject(session, slot, &operation), "Try…Async");
            }

            return ResultBoolean(operation, "media control");
        }
        finally
        {
            Com.Release(ref operation);
            Com.Release(ref timeline);
            Com.Release(ref session);
        }
    }

    private static MediaVolume? ReadVolume()
    {
        var volume = EndpointVolume();
        if (volume == 0)
        {
            return null;
        }

        try
        {
            float level;
            int muted;
            // IAudioEndpointVolume::GetMasterVolumeLevelScalar (slot 9), GetMute (slot 15).
            Com.Check(((delegate* unmanaged[Stdcall]<nint, float*, int>)Com.Slot(volume, 9))(volume, &level), "GetMasterVolumeLevelScalar");
            Com.Check(((delegate* unmanaged[Stdcall]<nint, int*, int>)Com.Slot(volume, 15))(volume, &muted), "GetMute");
            return new MediaVolume((int)Math.Round(Math.Clamp(level, 0f, 1f) * 100), muted != 0);
        }
        finally
        {
            Com.Release(ref volume);
        }
    }

    private static bool SetVolume(int? level, bool? muted)
    {
        var volume = EndpointVolume();
        if (volume == 0)
        {
            return false;
        }

        try
        {
            if (level is { } l)
            {
                // IAudioEndpointVolume::SetMasterVolumeLevelScalar (slot 7); no event context.
                Com.Check(((delegate* unmanaged[Stdcall]<nint, float, Guid*, int>)Com.Slot(volume, 7))(volume, Math.Clamp(l, 0, 100) / 100f, null), "SetMasterVolumeLevelScalar");
            }

            if (muted is { } m)
            {
                // IAudioEndpointVolume::SetMute (slot 14).
                Com.Check(((delegate* unmanaged[Stdcall]<nint, int, Guid*, int>)Com.Slot(volume, 14))(volume, m ? 1 : 0, null), "SetMute");
            }

            return true;
        }
        finally
        {
            Com.Release(ref volume);
        }
    }

    /// <summary>The default output's IAudioEndpointVolume, or 0 when the PC has none.</summary>
    private static nint EndpointVolume()
    {
        nint enumerator = 0, device = 0, volume = 0;
        try
        {
            var hr = Com.CoCreateInstance(DeviceEnumeratorClass, 0, 1 /* CLSCTX_INPROC_SERVER */, DeviceEnumeratorId, out enumerator);
            if (hr < 0)
            {
                return 0;
            }

            // IMMDeviceEnumerator::GetDefaultAudioEndpoint (slot 4): eRender, eMultimedia.
            hr = ((delegate* unmanaged[Stdcall]<nint, int, int, nint*, int>)Com.Slot(enumerator, 4))(enumerator, 0, 1, &device);
            if (hr < 0 || device == 0)
            {
                return 0; // E_NOTFOUND: no speakers or headphones.
            }

            // IMMDevice::Activate (slot 3).
            var id = EndpointVolumeId;
            Com.Check(((delegate* unmanaged[Stdcall]<nint, Guid*, uint, void*, nint*, int>)Com.Slot(device, 3))(device, &id, 1, null, &volume), "Activate");
            return volume;
        }
        finally
        {
            Com.Release(ref device);
            Com.Release(ref enumerator);
        }
    }

    /// <summary>Calls a getter that returns an object (an interface pointer; 0 for null).</summary>
    private static int GetObject(nint obj, int slot, nint* result) =>
        ((delegate* unmanaged[Stdcall]<nint, nint*, int>)Com.Slot(obj, slot))(obj, result);

    private static int GetInt(nint obj, int slot, string what)
    {
        int value;
        Com.Check(((delegate* unmanaged[Stdcall]<nint, int*, int>)Com.Slot(obj, slot))(obj, &value), what);
        return value;
    }

    private static long GetLong(nint obj, int slot, string what)
    {
        long value;
        Com.Check(((delegate* unmanaged[Stdcall]<nint, long*, int>)Com.Slot(obj, slot))(obj, &value), what);
        return value;
    }

    /// <summary>A WinRT boolean (one byte); false when Windows won't say.</summary>
    private static bool GetBool(nint obj, int slot)
    {
        byte value = 0;
        return ((delegate* unmanaged[Stdcall]<nint, byte*, int>)Com.Slot(obj, slot))(obj, &value) >= 0 && value != 0;
    }

    private static string? GetString(nint obj, int slot)
    {
        nint text = 0;
        if (((delegate* unmanaged[Stdcall]<nint, nint*, int>)Com.Slot(obj, slot))(obj, &text) < 0 || text == 0)
        {
            return null;
        }

        try
        {
            return HString.Read(text);
        }
        finally
        {
            HString.Delete(text);
        }
    }

    /// <summary>Waits for an IAsyncOperation&lt;object&gt; (polling its IAsyncInfo, at most <see cref="AnswerTimeout"/>), then takes its result.</summary>
    private static nint ResultObject(nint operation, string what)
    {
        Wait(operation, what);
        nint result = 0;
        // IAsyncOperation<T>::GetResults (slot 8).
        Com.Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Com.Slot(operation, 8))(operation, &result), what);
        if (result == 0)
        {
            throw new COMException($"{what} gave nothing");
        }

        return result;
    }

    private static bool ResultBoolean(nint operation, string what)
    {
        Wait(operation, what);
        byte result = 0;
        Com.Check(((delegate* unmanaged[Stdcall]<nint, byte*, int>)Com.Slot(operation, 8))(operation, &result), what);
        return result != 0;
    }

    private static void Wait(nint operation, string what)
    {
        var info = Com.Query(operation, AsyncInfoId, what);
        try
        {
            var deadline = Environment.TickCount64 + (long)AnswerTimeout.TotalMilliseconds;
            while (true)
            {
                // IAsyncInfo::get_Status (slot 7): Started 0, Completed 1, Canceled 2, Error 3.
                var status = GetInt(info, 7, what);
                switch (status)
                {
                    case 1:
                        return;
                    case 2 or 3:
                        throw new COMException($"{what} didn't complete ({status})");
                }

                if (Environment.TickCount64 > deadline)
                {
                    // IAsyncInfo::Cancel (slot 9).
                    _ = ((delegate* unmanaged[Stdcall]<nint, int>)Com.Slot(info, 9))(info);
                    throw new TimeoutException($"{what} took too long");
                }

                Thread.Sleep(2);
            }
        }
        finally
        {
            Com.Release(ref info);
        }
    }

    public void Dispose()
    {
        _work.CompleteAdding();
        _thread.Join(TimeSpan.FromSeconds(2));
    }

    [DllImport("combase.dll")]
    private static extern int RoInitialize(int type);

    [DllImport("combase.dll")]
    private static extern int RoGetActivationFactory(nint classId, Guid* iid, nint* factory);

    [DllImport("shcore.dll")]
    private static extern int CreateStreamOverRandomAccessStream(nint randomAccessStream, Guid* iid, nint* stream);

    [DllImport("shcore.dll", CharSet = CharSet.Unicode)]
    private static extern int CreateRandomAccessStreamOnFile(string path, uint accessMode, Guid* iid, nint* stream);

    /// <summary>WinRT strings (combase.dll).</summary>
    private static class HString
    {
        public static nint Create(string text)
        {
            nint result;
            fixed (char* chars = text)
            {
                Com.Check(WindowsCreateString(chars, (uint)text.Length, &result), "WindowsCreateString");
            }

            return result;
        }

        public static string Read(nint text)
        {
            uint length;
            var chars = WindowsGetStringRawBuffer(text, &length);
            return chars == null ? string.Empty : new string(chars, 0, (int)Math.Min(length, 4096u));
        }

        public static void Delete(nint text)
        {
            if (text != 0)
            {
                _ = WindowsDeleteString(text);
            }
        }

        [DllImport("combase.dll")]
        private static extern int WindowsCreateString(char* source, uint length, nint* text);

        [DllImport("combase.dll")]
        private static extern int WindowsDeleteString(nint text);

        [DllImport("combase.dll")]
        private static extern char* WindowsGetStringRawBuffer(nint text, uint* length);
    }
}
