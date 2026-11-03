using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Companion.Core.Clipboard;
using Companion.Core.Protocol;

namespace Companion.Windows.Clipboard;

/// <summary>
/// The Windows clipboard (Win32 API, <c>CF_UNICODETEXT</c>), used only on an explicit request from the
/// phone. All clipboard calls run on one dedicated thread that owns a message-only window:
/// <list type="bullet">
/// <item>Writing needs an owner window (with none, <c>SetClipboardData</c> may fail).</item>
/// <item>The thread pumps messages the whole time. When another app empties the clipboard, Windows sends
/// the owner <c>WM_DESTROYCLIPBOARD</c> and waits, so an owner that stopped pumping would freeze that app.</item>
/// <item>No caller (a session's receive loop in particular) ever blocks on the clipboard.</item>
/// </list>
/// The Win32 clipboard needs no COM apartment (only the OLE clipboard does), so the thread is MTA.
/// <para>
/// Reads check the privacy markers first and never touch the text of private content. Writes mark the
/// text as excluded from Windows clipboard history and cloud sync, and tag it as Companion's own, so
/// that it can still be sent back to the phone. Nothing here logs or echoes text.
/// </para>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class Win32Clipboard : IClipboard, IDisposable
{
    private const uint CfUnicodeText = 13;
    private const int OpenAttempts = 10;
    private const int OpenRetryMs = 20;
    private static int _instances;

    private readonly Func<bool>? _prepareThread;
    private readonly Lock _gate = new();
    private readonly Queue<Action> _work = new();
    private readonly AutoResetEvent _signal = new(false);
    private Thread? _thread;
    private bool _stopping;

    // Only touched on the clipboard thread.
    private nint _window;
    private uint _lastWriteSequence;
    private uint _excludeFormat;
    private uint _historyFormat;
    private uint _cloudFormat;
    private uint _viewerIgnoreFormat;
    private uint _companionFormat;

    public Win32Clipboard()
        : this(prepareThread: null)
    {
    }

    /// <param name="prepareThread">
    /// Runs first on the clipboard thread; returning false leaves the clipboard unusable. Tests use it to
    /// attach the thread to a desktop in a private window station, whose clipboard is not the user's.
    /// </param>
    internal Win32Clipboard(Func<bool>? prepareThread) => _prepareThread = prepareThread;

    public Task<ClipboardReadResult> ReadTextAsync(CancellationToken cancellationToken) =>
        Run(ReadText, ClipboardReadResult.Of(ClipboardReadStatus.Failed), cancellationToken);

    public Task<ClipboardWriteStatus> WriteTextAsync(string text, CancellationToken cancellationToken) =>
        Run(() => WriteText(text), ClipboardWriteStatus.Failed, cancellationToken);

    public void Dispose()
    {
        Thread? thread;
        lock (_gate)
        {
            if (_stopping)
            {
                return;
            }

            _stopping = true;
            thread = _thread;
        }

        _signal.Set();
        thread?.Join(TimeSpan.FromSeconds(5));
        _signal.Dispose();
    }

    /// <summary>
    /// Queues <paramref name="operation"/> for the clipboard thread. A token cancelled before the
    /// operation starts means it never runs, so nothing stale reaches the clipboard after a session ends.
    /// </summary>
    private Task<T> Run<T>(Func<T> operation, T unavailable, CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (_stopping)
            {
                completion.SetResult(unavailable);
                return completion.Task;
            }

            _thread ??= StartThread();
            _work.Enqueue(() =>
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    completion.TrySetCanceled(cancellationToken);
                    return;
                }

                try
                {
                    completion.TrySetResult(_window == 0 ? unavailable : operation());
                }
#pragma warning disable CA1031 // Reported as a failed operation; the exception carries no clipboard content.
                catch (Exception)
#pragma warning restore CA1031
                {
                    completion.TrySetResult(unavailable);
                }
            });
        }

        _signal.Set();
        return completion.Task;
    }

    private Thread StartThread()
    {
        var thread = new Thread(ThreadMain) { IsBackground = true, Name = "Clipboard" };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        return thread;
    }

    private unsafe void ThreadMain()
    {
        var className = $"Companion.Clipboard.{Interlocked.Increment(ref _instances)}.{Environment.ProcessId}";
        var classNamePointer = Marshal.StringToHGlobalUni(className);
        var instance = GetModuleHandleW(null);
        var registered = false;
        try
        {
            if (_prepareThread?.Invoke() ?? true)
            {
                var windowClass = new WindowClass
                {
                    Size = (uint)sizeof(WindowClass),
                    WindowProcedure = GetProcAddress(GetModuleHandleW("user32.dll"), "DefWindowProcW"),
                    Instance = instance,
                    ClassName = classNamePointer,
                };
                registered = RegisterClassExW(&windowClass) != 0;
                if (registered)
                {
                    _window = CreateWindowExW(0, className, null, 0, 0, 0, 0, 0, MessageOnlyParent, 0, instance, 0);
                }

                if (_window != 0)
                {
                    _excludeFormat = RegisterClipboardFormatW(ClipboardPrivacy.ExcludeFormat);
                    _historyFormat = RegisterClipboardFormatW(ClipboardPrivacy.HistoryFormat);
                    _cloudFormat = RegisterClipboardFormatW(ClipboardPrivacy.CloudFormat);
                    _viewerIgnoreFormat = RegisterClipboardFormatW(ClipboardPrivacy.ViewerIgnoreFormat);
                    _companionFormat = RegisterClipboardFormatW(ClipboardPrivacy.CompanionFormat);
                }
            }

            Loop();
        }
        finally
        {
            if (_window != 0)
            {
                DestroyWindow(_window);
                _window = 0;
            }

            if (registered)
            {
                UnregisterClassW(className, instance);
            }

            Marshal.FreeHGlobal(classNamePointer);
        }
    }

    private unsafe void Loop()
    {
        var signalHandle = _signal.SafeWaitHandle;
        var addedRef = false;
        signalHandle.DangerousAddRef(ref addedRef);
        try
        {
            var handle = signalHandle.DangerousGetHandle();
            while (true)
            {
                MsgWaitForMultipleObjectsEx(1, &handle, Infinite, QsAllInput, MwmoInputAvailable);
                PumpMessages();

                while (true)
                {
                    Action? next;
                    bool stopping;
                    lock (_gate)
                    {
                        stopping = _stopping;
                        _work.TryDequeue(out next);
                    }

                    if (next is null)
                    {
                        if (stopping)
                        {
                            return;
                        }

                        break;
                    }

                    next();
                }
            }
        }
        finally
        {
            if (addedRef)
            {
                signalHandle.DangerousRelease();
            }
        }
    }

    private static unsafe void PumpMessages()
    {
        Message message;
        while (PeekMessageW(&message, 0, 0, 0, PmRemove))
        {
            TranslateMessage(&message);
            DispatchMessageW(&message);
        }
    }

    /// <summary>Waits without blocking the message pump.</summary>
    private static unsafe void WaitPumping(int milliseconds)
    {
        var deadline = Environment.TickCount64 + milliseconds;
        for (var remaining = milliseconds; remaining > 0; remaining = (int)(deadline - Environment.TickCount64))
        {
            MsgWaitForMultipleObjectsEx(0, null, (uint)remaining, QsAllInput, MwmoInputAvailable);
            PumpMessages();
        }
    }

    /// <summary>Another app may hold the clipboard open briefly: retry for about 200 ms.</summary>
    private bool TryOpen()
    {
        for (var attempt = 0; attempt < OpenAttempts; attempt++)
        {
            if (OpenClipboard(_window))
            {
                return true;
            }

            WaitPumping(OpenRetryMs);
        }

        return false;
    }

    private unsafe ClipboardReadResult ReadText()
    {
        if (!TryOpen())
        {
            return ClipboardReadResult.Of(ClipboardReadStatus.Busy);
        }

        try
        {
            if (CountClipboardFormats() == 0)
            {
                return ClipboardReadResult.Of(ClipboardReadStatus.Empty);
            }

            // Markers first: the text of private content is never read.
            if (ClipboardPrivacy.IsPrivate(ReadMarkers()))
            {
                return ClipboardReadResult.Of(ClipboardReadStatus.Private);
            }

            if (!IsClipboardFormatAvailable(CfUnicodeText))
            {
                return ClipboardReadResult.Of(ClipboardReadStatus.NotText);
            }

            var data = GetClipboardData(CfUnicodeText);
            if (data == 0)
            {
                return ClipboardReadResult.Of(ClipboardReadStatus.Failed);
            }

            var text = ReadUnicode(data, ProtocolConstants.MaxTransferTextBytes, out var tooLarge);
            if (tooLarge is { } size)
            {
                return new ClipboardReadResult(ClipboardReadStatus.TooLarge, Size: size);
            }

            return text is null ? ClipboardReadResult.Of(ClipboardReadStatus.Failed)
                : text.Length == 0 ? ClipboardReadResult.Of(ClipboardReadStatus.Empty)
                : new ClipboardReadResult(ClipboardReadStatus.Text, text);
        }
        finally
        {
            CloseClipboard();
        }
    }

    /// <summary>
    /// Copies <c>CF_UNICODETEXT</c> data up to its first NUL, bounded by the allocation's size. Text
    /// longer than <paramref name="maxUnits"/> UTF-16 units (each takes at least one UTF-8 byte, so it
    /// can't fit a transfer) is not copied at all; <paramref name="tooLarge"/> then gives a lower bound.
    /// </summary>
    internal static unsafe string? ReadUnicode(nint data, int maxUnits, out long? tooLarge)
    {
        tooLarge = null;
        var units = (long)(GlobalSize(data) / sizeof(char));
        var source = (char*)GlobalLock(data);
        if (source is null)
        {
            return null;
        }

        try
        {
            var visible = new ReadOnlySpan<char>(source, (int)Math.Min(units, maxUnits + 1L));
            var end = visible.IndexOf('\0');
            var length = end >= 0 ? end : visible.Length;
            if (length > maxUnits)
            {
                tooLarge = length;
                return null;
            }

            return new string(visible[..length]);
        }
        finally
        {
            GlobalUnlock(data);
        }
    }

    private ClipboardMarkers ReadMarkers() => new(
        ExcludeFromMonitoring: IsClipboardFormatAvailable(_excludeFormat),
        CanIncludeInHistory: ReadDword(_historyFormat),
        CanUploadToCloud: ReadDword(_cloudFormat),
        ViewerIgnore: IsClipboardFormatAvailable(_viewerIgnoreFormat),
        WrittenByCompanion: _lastWriteSequence != 0
            && IsClipboardFormatAvailable(_companionFormat)
            && GetClipboardSequenceNumber() == _lastWriteSequence);

    /// <summary>A DWORD marker: null if absent, <see cref="uint.MaxValue"/> if present but unreadable (treated as private).</summary>
    private static unsafe uint? ReadDword(uint format)
    {
        if (format == 0 || !IsClipboardFormatAvailable(format))
        {
            return null;
        }

        var data = GetClipboardData(format);
        if (data == 0 || GlobalSize(data) < sizeof(uint))
        {
            return uint.MaxValue;
        }

        var value = (uint*)GlobalLock(data);
        if (value is null)
        {
            return uint.MaxValue;
        }

        try
        {
            return *value;
        }
        finally
        {
            GlobalUnlock(data);
        }
    }

    private ClipboardWriteStatus WriteText(string text)
    {
        if (!TryOpen())
        {
            return ClipboardWriteStatus.Busy;
        }

        var written = false;
        try
        {
            if (!EmptyClipboard() || !SetText(text))
            {
                return ClipboardWriteStatus.Failed;
            }

            written = true;

            // Keep text from the phone out of clipboard history and cloud sync, and mark it as ours.
            // Best effort: the text is already in place if a marker can't be set.
            SetDword(_historyFormat, 0);
            SetDword(_cloudFormat, 0);
            SetDword(_companionFormat, 1);
            return ClipboardWriteStatus.Written;
        }
        finally
        {
            CloseClipboard();
            _lastWriteSequence = written ? GetClipboardSequenceNumber() : 0;
        }
    }

    private static unsafe bool SetText(string text)
    {
        var bytes = (nuint)((text.Length + 1) * sizeof(char));
        var data = GlobalAlloc(GmemMoveable, bytes);
        if (data == 0)
        {
            return false;
        }

        var target = (char*)GlobalLock(data);
        if (target is null)
        {
            GlobalFree(data);
            return false;
        }

        text.AsSpan().CopyTo(new Span<char>(target, text.Length));
        target[text.Length] = '\0';
        GlobalUnlock(data);
        if (SetClipboardData(CfUnicodeText, data) == 0)
        {
            GlobalFree(data); // Ownership passes to Windows only on success.
            return false;
        }

        return true;
    }

    private static unsafe void SetDword(uint format, uint value)
    {
        if (format == 0)
        {
            return;
        }

        var data = GlobalAlloc(GmemMoveable, sizeof(uint));
        if (data == 0)
        {
            return;
        }

        var target = (uint*)GlobalLock(data);
        if (target is null)
        {
            GlobalFree(data);
            return;
        }

        *target = value;
        GlobalUnlock(data);
        if (SetClipboardData(format, data) == 0)
        {
            GlobalFree(data);
        }
    }

    private const uint Infinite = 0xFFFFFFFF;
    private const uint QsAllInput = 0x04FF;
    private const uint MwmoInputAvailable = 0x0004;
    private const uint PmRemove = 0x0001;
    private const uint GmemMoveable = 0x0002;
    private static readonly nint MessageOnlyParent = -3;

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowClass
    {
        public uint Size;
        public uint Style;
        public nint WindowProcedure;
        public int ClassExtra;
        public int WindowExtra;
        public nint Instance;
        public nint Icon;
        public nint Cursor;
        public nint Background;
        public nint MenuName;
        public nint ClassName;
        public nint SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Window;
        public uint Id;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public int X;
        public int Y;
        public uint Private;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenClipboard(nint owner);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseClipboard();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EmptyClipboard();

    [LibraryImport("user32.dll")]
    private static partial nint GetClipboardData(uint format);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint SetClipboardData(uint format, nint data);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsClipboardFormatAvailable(uint format);

    [LibraryImport("user32.dll")]
    private static partial int CountClipboardFormats();

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterClipboardFormatW(string name);

    [LibraryImport("user32.dll")]
    internal static partial uint GetClipboardSequenceNumber();

    [LibraryImport("user32.dll", SetLastError = true)]
    private static unsafe partial ushort RegisterClassExW(WindowClass* windowClass);

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnregisterClassW(string className, nint instance);

    [LibraryImport("user32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWindowExW(
        uint exStyle, string className, string? windowName, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(nint window);

    [LibraryImport("user32.dll")]
    private static unsafe partial uint MsgWaitForMultipleObjectsEx(uint count, nint* handles, uint milliseconds, uint wakeMask, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool PeekMessageW(Message* message, nint window, uint filterMin, uint filterMax, uint remove);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool TranslateMessage(Message* message);

    [LibraryImport("user32.dll")]
    private static unsafe partial nint DispatchMessageW(Message* message);

    [LibraryImport("kernel32.dll")]
    private static partial nint GlobalAlloc(uint flags, nuint bytes);

    [LibraryImport("kernel32.dll")]
    private static partial nint GlobalFree(nint data);

    [LibraryImport("kernel32.dll")]
    private static unsafe partial void* GlobalLock(nint data);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalUnlock(nint data);

    [LibraryImport("kernel32.dll")]
    private static partial nuint GlobalSize(nint data);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandleW(string? name);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GetProcAddress(nint module, string name);
}
