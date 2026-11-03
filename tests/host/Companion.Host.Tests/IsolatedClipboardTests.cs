using System.Runtime.InteropServices;
using System.Text;
using Companion.Core.Clipboard;
using Companion.Windows.Clipboard;

namespace Companion.Host.Tests;

/// <summary>
/// A non-interactive window station for the duration of the clipboard tests. Every window station
/// has its own clipboard, so code running here never sees or changes the user's clipboard, which
/// belongs to the interactive station <c>WinSta0</c>.
/// <para>
/// <c>CreateWindowStation(NULL)</c> opens this logon session's service window station
/// (<c>Service-0x…$</c>), which sandboxes such as Chromium's also use; it is not necessarily new. So
/// before any test writes, the fixture checks that the process is now attached to a station that is not
/// <c>WinSta0</c> and not visible, and that its clipboard is not the user's (different sequence number). It then
/// empties that station's clipboard and creates a uniquely named desktop. Afterwards it checks that the user's
/// clipboard sequence number did not change.
/// </para>
/// </summary>
public sealed class IsolatedClipboardStation : IDisposable
{
    private const uint WindowStationAllAccess = 0x37F;
    private const uint GenericAll = 0x10000000;
    private const int UoiFlags = 1;
    private const int UoiName = 2;
    private const uint WsfVisible = 1;

    private readonly nint _originalStation;
    private readonly nint _station;
    private readonly uint _userSequenceBefore;

    public IsolatedClipboardStation()
    {
        _userSequenceBefore = GetClipboardSequenceNumber();
        _originalStation = GetProcessWindowStation();
        _station = CreateWindowStationW(null, 0, WindowStationAllAccess, 0);
        if (_station == 0)
        {
            Problem = $"CreateWindowStation failed ({Marshal.GetLastWin32Error()})";
            return;
        }

        var name = NameOf(_station);
        if (name is null || name.Equals("WinSta0", StringComparison.OrdinalIgnoreCase) || IsVisible(_station))
        {
            Problem = $"the window station is interactive or unknown ({name})";
            CloseWindowStation(_station);
            _station = 0;
            return;
        }

        if (!SetProcessWindowStation(_station))
        {
            Problem = $"SetProcessWindowStation failed ({Marshal.GetLastWin32Error()})";
            return;
        }

        if (!string.Equals(NameOf(GetProcessWindowStation()), name, StringComparison.OrdinalIgnoreCase))
        {
            Problem = "the process did not switch window stations";
            return;
        }

        Desktop = CreateDesktopW($"Companion-Clipboard-Test-{Guid.NewGuid():N}", 0, 0, 0, GenericAll, 0);
        if (Desktop == 0)
        {
            Problem = $"CreateDesktop failed ({Marshal.GetLastWin32Error()})";
            return;
        }

        var sequence = RunOnDesktop(GetClipboardSequenceNumber);
        if (sequence == _userSequenceBefore)
        {
            Problem = "the station's clipboard may be the user's (same sequence number)";
            return;
        }

        // Start from an empty clipboard in this station (left over from earlier runs, if anything).
        var formats = RunOnDesktop(EmptyStationClipboard);
        Problem = formats == 0 ? null : $"could not empty the station's clipboard ({formats} formats)";
    }

    private static int EmptyStationClipboard()
    {
        var window = CreateWindowExW(0, "STATIC", null, 0, 0, 0, 0, 0, -3, 0, 0, 0);
        if (window != 0 && OpenClipboard(window))
        {
            EmptyClipboard();
            CloseClipboard();
        }

        DestroyWindow(window);
        return CountClipboardFormats();
    }

    public nint Desktop { get; }

    /// <summary>Why the isolated clipboard is unavailable; null when tests may use it.</summary>
    public string? Problem { get; }

    /// <summary>Runs <paramref name="action"/> on a new thread attached to the private desktop.</summary>
    public T RunOnDesktop<T>(Func<T> action)
    {
        T result = default!;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                if (!SetThreadDesktop(Desktop))
                {
                    throw new InvalidOperationException($"SetThreadDesktop failed ({Marshal.GetLastWin32Error()})");
                }

                result = action();
            }
#pragma warning disable CA1031 // Rethrown on the test thread.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                failure = ex;
            }
        });
        thread.Start();
        thread.Join();
        return failure is null ? result : throw new InvalidOperationException("isolated clipboard action failed", failure);
    }

    /// <summary>A clipboard adapter whose thread lives on the private desktop.</summary>
    internal Win32Clipboard CreateClipboard() => new(() => SetThreadDesktop(Desktop));

    public void Dispose()
    {
        if (Problem is null)
        {
            RunOnDesktop(EmptyStationClipboard); // Leave no test text behind in the station.
        }

        if (_station != 0)
        {
            SetProcessWindowStation(_originalStation);
        }

        if (Desktop != 0)
        {
            CloseDesktop(Desktop);
        }

        if (_station != 0)
        {
            CloseWindowStation(_station);
        }

        // Nothing here may ever have touched the user's clipboard.
        if (GetClipboardSequenceNumber() != _userSequenceBefore)
        {
            throw new InvalidOperationException("The user's clipboard changed while the isolated clipboard tests ran.");
        }
    }

    private static string? NameOf(nint handle)
    {
        var buffer = new char[256];
        return GetUserObjectInformationW(handle, UoiName, buffer, (uint)(buffer.Length * sizeof(char)), out _)
            ? new string(buffer).TrimEnd('\0')
            : null;
    }

    private static bool IsVisible(nint station)
    {
        var flags = new uint[3]; // USEROBJECTFLAGS: fInherit, fReserved, dwFlags.
        return !GetUserObjectInformationW(station, UoiFlags, flags, sizeof(uint) * 3, out _) || (flags[2] & WsfVisible) != 0;
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUserObjectInformationW(nint handle, int index, [Out] char[] information, uint length, out uint needed);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetUserObjectInformationW(nint handle, int index, [Out] uint[] information, uint length, out uint needed);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(
        uint exStyle, string className, string? windowName, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(nint window);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(nint owner);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowStationW(string? name, uint flags, uint access, nint attributes);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessWindowStation(nint station);

    [DllImport("user32.dll")]
    private static extern nint GetProcessWindowStation();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseWindowStation(nint station);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateDesktopW(string name, nint device, nint mode, uint flags, uint access, nint attributes);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseDesktop(nint desktop);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetThreadDesktop(nint desktop);

    [DllImport("user32.dll")]
    internal static extern uint GetClipboardSequenceNumber();

    [DllImport("user32.dll")]
    internal static extern int CountClipboardFormats();
}

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class IsolatedClipboardCollection : ICollectionFixture<IsolatedClipboardStation>
{
    public const string Name = "Isolated clipboard";
}

/// <summary>
/// The real Windows clipboard adapter, against the private window station's clipboard: round trips,
/// privacy markers, empty and non-text content, a clipboard held open by another app, oversized and
/// malformed text, and cancellation. Runs unattended and never touches the user's clipboard.
/// </summary>
[Collection(IsolatedClipboardCollection.Name)]
public sealed class Win32ClipboardTests(IsolatedClipboardStation station)
{
    private const uint CfUnicodeText = 13;

    [Fact]
    public async Task Text_round_trips_exactly_and_is_kept_out_of_clipboard_history()
    {
        using var clipboard = Create();
        const string Text = "שלום עולם 👋\r\nsecond line with \"quotes\" and \\ backslash\r\n\tend";

        Assert.Equal(ClipboardWriteStatus.Written, await clipboard.WriteTextAsync(Text, Token));
        var read = await clipboard.ReadTextAsync(Token);

        Assert.Equal(ClipboardReadStatus.Text, read.Status); // Its own history markers don't make it private.
        Assert.Equal(Text, read.Text);
        var markers = station.RunOnDesktop(() => (Dword("CanIncludeInClipboardHistory"), Dword("CanUploadToCloudClipboard")));
        Assert.Equal(((uint?)0, (uint?)0), markers);
    }

    [Theory]
    [InlineData("ExcludeClipboardContentFromMonitorProcessing", null)]
    [InlineData("CanIncludeInClipboardHistory", 0u)]
    [InlineData("CanUploadToCloudClipboard", 0u)]
    [InlineData("Clipboard Viewer Ignore", null)]
    public async Task Text_marked_private_by_the_copying_app_is_refused_unread(string marker, uint? value)
    {
        using var clipboard = Create();
        PutAsOtherApp("my password", (marker, value ?? 1));

        Assert.Equal(ClipboardReadStatus.Private, (await clipboard.ReadTextAsync(Token)).Status);
    }

    [Fact]
    public async Task Text_allowed_into_history_by_its_app_is_sent()
    {
        using var clipboard = Create();
        PutAsOtherApp("public note", ("CanIncludeInClipboardHistory", 1), ("CanUploadToCloudClipboard", 1));

        var read = await clipboard.ReadTextAsync(Token);

        Assert.Equal((ClipboardReadStatus.Text, "public note"), (read.Status, read.Text));
    }

    [Fact]
    public async Task Another_app_reusing_Companions_marker_does_not_bypass_the_privacy_check()
    {
        using var clipboard = Create();
        await clipboard.WriteTextAsync("ours", Token);
        PutAsOtherApp("someone else's secret", ("Companion.TransferredText", 1), ("CanIncludeInClipboardHistory", 0));

        Assert.Equal(ClipboardReadStatus.Private, (await clipboard.ReadTextAsync(Token)).Status);
    }

    [Fact]
    public async Task Empty_and_non_text_clipboards_are_told_apart()
    {
        using var clipboard = Create();

        station.RunOnDesktop(() => AsOtherApp(_ => EmptyClipboard()));
        Assert.Equal(ClipboardReadStatus.Empty, (await clipboard.ReadTextAsync(Token)).Status);

        station.RunOnDesktop(() => AsOtherApp(_ =>
        {
            EmptyClipboard();
            return SetData(RegisterClipboardFormatW("Companion.Test.Binary"), [1, 2, 3, 4]);
        }));
        Assert.Equal(ClipboardReadStatus.NotText, (await clipboard.ReadTextAsync(Token)).Status);
    }

    [Fact]
    public async Task Text_too_large_for_a_transfer_is_not_copied()
    {
        using var clipboard = Create();
        PutAsOtherApp(new string('x', 300_000));

        var read = await clipboard.ReadTextAsync(Token);

        Assert.Equal(ClipboardReadStatus.TooLarge, read.Status);
        Assert.Null(read.Text);
        Assert.True(read.Size > 262_144);
    }

    [Fact]
    public async Task Text_without_a_terminating_NUL_is_read_safely_within_its_allocation()
    {
        using var clipboard = Create();
        station.RunOnDesktop(() => AsOtherApp(_ =>
        {
            EmptyClipboard();
            return SetData(CfUnicodeText, Encoding.Unicode.GetBytes("no terminator")); // No trailing NUL.
        }));

        var read = await clipboard.ReadTextAsync(Token);

        Assert.Equal(ClipboardReadStatus.Text, read.Status);
        // Windows itself terminates such data (replacing its last character); either way the read stays bounded.
        Assert.StartsWith(read.Text!, "no terminator", StringComparison.Ordinal);
        Assert.True(read.Text!.Length >= "no terminator".Length - 1);
    }

    [Fact]
    public async Task A_clipboard_held_open_briefly_is_retried_and_one_held_open_longer_is_busy()
    {
        using var clipboard = Create();
        await clipboard.WriteTextAsync("ready", Token);

        using (HoldOpen(TimeSpan.FromMilliseconds(60)))
        {
            Assert.Equal(ClipboardReadStatus.Text, (await clipboard.ReadTextAsync(Token)).Status);
        }

        using (HoldOpen(TimeSpan.FromSeconds(2)))
        {
            Assert.Equal(ClipboardReadStatus.Busy, (await clipboard.ReadTextAsync(Token)).Status);
            Assert.Equal(ClipboardWriteStatus.Busy, await clipboard.WriteTextAsync("blocked", Token));
        }
    }

    [Fact]
    public async Task A_cancelled_request_never_touches_the_clipboard()
    {
        using var clipboard = Create();
        await clipboard.WriteTextAsync("before", Token);
        var sequence = station.RunOnDesktop(IsolatedClipboardStation.GetClipboardSequenceNumber);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => clipboard.WriteTextAsync("after", cancelled.Token));

        Assert.Equal(sequence, station.RunOnDesktop(IsolatedClipboardStation.GetClipboardSequenceNumber));
        Assert.Equal("before", (await clipboard.ReadTextAsync(Token)).Text);
    }

    [Fact]
    public async Task Another_app_can_take_over_the_clipboard_while_the_adapter_owns_it()
    {
        // The adapter's thread pumps messages: when another app empties the clipboard, Windows sends
        // the owner WM_DESTROYCLIPBOARD and waits for it. A non-pumping owner would hang that app.
        using var clipboard = Create();
        await clipboard.WriteTextAsync("owned by the adapter", Token);

        var taken = Task.Run(() => PutAsOtherApp("taken over"), Token);

        await taken.WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.Equal("taken over", (await clipboard.ReadTextAsync(Token)).Text);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private Win32Clipboard Create()
    {
        Assert.SkipWhen(station.Problem is not null, $"No isolated clipboard: {station.Problem}");
        return station.CreateClipboard();
    }

    /// <summary>Puts text plus extra DWORD formats on the clipboard the way another app would.</summary>
    private void PutAsOtherApp(string text, params (string Format, uint Value)[] extras) =>
        station.RunOnDesktop(() => AsOtherApp(_ =>
        {
            EmptyClipboard();
            var ok = SetData(CfUnicodeText, Encoding.Unicode.GetBytes(text + "\0"));
            foreach (var (format, value) in extras)
            {
                ok &= SetData(RegisterClipboardFormatW(format), BitConverter.GetBytes(value));
            }

            return ok;
        }));

    /// <summary>Another app's window opens the clipboard, acts, closes it, and goes away.</summary>
    private static bool AsOtherApp(Func<nint, bool> action)
    {
        var window = CreateWindowExW(0, "STATIC", null, 0, 0, 0, 0, 0, -3, 0, 0, 0);
        Assert.NotEqual(0, window);
        try
        {
            Assert.True(OpenClipboard(window));
            try
            {
                return action(window);
            }
            finally
            {
                CloseClipboard();
            }
        }
        finally
        {
            DestroyWindow(window);
        }
    }

    private IDisposable HoldOpen(TimeSpan duration)
    {
        using var opened = new ManualResetEventSlim();
        var thread = new Thread(() => station.RunOnDesktop(() => AsOtherApp(_ =>
        {
            opened.Set();
            Thread.Sleep(duration);
            return true;
        })));
        thread.Start();
        opened.Wait(TimeSpan.FromSeconds(5));
        return new Joiner(thread);
    }

    private static uint? Dword(string format)
    {
        var id = RegisterClipboardFormatW(format);
        if (!IsClipboardFormatAvailable(id))
        {
            return null;
        }

        return AsOtherAppRead(id);
    }

    private static uint? AsOtherAppRead(uint format)
    {
        uint? value = null;
        AsOtherApp(_ =>
        {
            var data = GetClipboardData(format);
            var pointer = GlobalLock(data);
            value = (uint)Marshal.ReadInt32(pointer);
            GlobalUnlock(data);
            return true;
        });
        return value;
    }

    private static bool SetData(uint format, byte[] bytes)
    {
        var data = GlobalAlloc(0x0002, (nuint)bytes.Length);
        var pointer = GlobalLock(data);
        Marshal.Copy(bytes, 0, pointer, bytes.Length);
        GlobalUnlock(data);
        return SetClipboardData(format, data) != 0;
    }

    private sealed class Joiner(Thread thread) : IDisposable
    {
        public void Dispose() => thread.Join();
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowExW(
        uint exStyle, string className, string? windowName, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(nint window);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(nint owner);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll")]
    private static extern nint SetClipboardData(uint format, nint data);

    [DllImport("user32.dll")]
    private static extern nint GetClipboardData(uint format);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterClipboardFormatW(string name);

    [DllImport("kernel32.dll")]
    private static extern nint GlobalAlloc(uint flags, nuint bytes);

    [DllImport("kernel32.dll")]
    private static extern nint GlobalLock(nint data);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(nint data);
}
