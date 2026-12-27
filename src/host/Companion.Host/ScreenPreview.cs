using System.Net.WebSockets;
using Companion.Core.Input;
using Companion.Core.Protocol;
using Companion.Core.Screen;

namespace Companion.Host;

/// <summary>
/// Screen Preview on this PC (M2.1), shared by every connection: the screen source, the owner's switch, one capture at a
/// time, and who is viewing. Each connection has its own <see cref="ScreenPreviewSession"/>.
/// </summary>
/// <remarks>
/// Who may see the screen: a session granted the <c>screen</c> feature (HTTPS, a device paired over HTTPS, an approved
/// network: <see cref="FeaturePolicy"/>), that opened the preview, while the owner's switch (<see cref="Access"/>) is on.
/// Turning the switch off stops every preview at once, including a picture already on its way.
/// </remarks>
public sealed class ScreenPreviewService : IDisposable
{
    private readonly Lock _gate = new();
    private readonly List<ScreenPreviewSession> _sessions = [];

    public ScreenPreviewService(IScreenCapture capture, ScreenAccess access, Func<ScreenQuality, ScreenCaptureLimits>? limits = null, TimeProvider? time = null, ILiveVideo? live = null)
    {
        Capture = capture;
        Live = live;
        Access = access;
        Limits = limits ?? ScreenCaptureLimits.For;
        Time = time ?? TimeProvider.System;
        Access.Changed += OnAccessChanged;
    }

    /// <summary>A session started or stopped viewing the screen: the device's name, and whether it views it now.</summary>
    public event Action<string?, bool>? ViewingChanged;

    public IScreenCapture Capture { get; }

    /// <summary>The owner's switch on the PC. Only the PC changes it.</summary>
    public ScreenAccess Access { get; }

    /// <summary>How large and how compressed a picture of each quality is.</summary>
    public Func<ScreenQuality, ScreenCaptureLimits> Limits { get; }

    /// <summary>This PC's clock for the pictures' ages (pointing from the picture: <see cref="ScreenProtocol.MaxPointAge"/>).</summary>
    public TimeProvider Time { get; }

    /// <summary>Live video (M2.2): the desktop, the dry run's pattern, or null where the host has none.</summary>
    public ILiveVideo? Live { get; }

    /// <summary>One live stream at a time on this PC, whoever asks (one desktop duplication, one encoder).</summary>
    internal SemaphoreSlim LiveLock { get; } = new(1, 1);

    /// <summary>
    /// How long a new stream waits for <see cref="LiveLock"/>: a replaced session's thread may still be finishing a send
    /// to a dead connection (at most the send timeout, 5 s), and the phone that replaced it shouldn't hear "busy" for that.
    /// </summary>
    internal TimeSpan LiveLockWait { get; init; } = TimeSpan.FromSeconds(6);

    /// <summary>One capture at a time on this PC, whoever asks.</summary>
    internal SemaphoreSlim CaptureLock { get; } = new(1, 1);

    /// <summary>The device viewing the screen right now (the one in control; at most one in practice), or null.</summary>
    public string? Viewer
    {
        get
        {
            lock (_gate)
            {
                return _sessions.FirstOrDefault(s => s.IsViewing)?.DeviceName;
            }
        }
    }

    internal void Register(ScreenPreviewSession session)
    {
        lock (_gate)
        {
            if (!_sessions.Contains(session))
            {
                _sessions.Add(session);
            }
        }
    }

    internal void Unregister(ScreenPreviewSession session)
    {
        lock (_gate)
        {
            _sessions.Remove(session);
        }
    }

    internal void RaiseViewing(string? device, bool viewing) => ViewingChanged?.Invoke(device, viewing);

    private void OnAccessChanged()
    {
        ScreenPreviewSession[] sessions;
        lock (_gate)
        {
            sessions = [.. _sessions];
        }

        foreach (var session in sessions)
        {
            _ = session.AccessChangedAsync();
        }
    }

    public void Dispose()
    {
        Access.Changed -= OnAccessChanged;
        CaptureLock.Dispose();
        LiveLock.Dispose();
    }
}

/// <summary>How a connection sends Screen Preview's answers. Each call sends one complete WebSocket message.</summary>
internal interface IScreenChannel
{
    Task SendStateAsync(ScreenStateMessage state);

    Task SendFrameAsync(ScreenFrameMessage frame);

    /// <summary>One binary message: a part of the picture announced by the last <c>screen.frame</c>.</summary>
    Task SendPartAsync(ReadOnlyMemory<byte> part);

    Task SendRefusedAsync(ScreenRefusedMessage refused);

    /// <summary>
    /// Waits for the connection's binary sequence: a still picture's parts and a live frame's parts never interleave (text
    /// messages may pass between parts). Paired with <see cref="ExitBinary"/>.
    /// </summary>
    Task EnterBinaryAsync();

    void ExitBinary();

    Task SendLiveStateAsync(LiveStateMessage state);

    /// <summary>The header of a live frame; its parts follow through <see cref="SendPartAsync"/>.</summary>
    Task SendLiveFrameAsync(LiveFrameMessage frame);

    Task SendLiveStatsAsync(LiveStatsMessage stats);
}

/// <summary>
/// Screen Preview for one connection (M2.1): open, one capture at a time, close. The receive loop calls the
/// <c>On…</c> methods and never waits for a capture: the picture is made on a worker thread and sent in parts of
/// <see cref="ScreenProtocol.PartBytes"/>, so the touchpad, the keyboard and pongs keep flowing meanwhile.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>A capture needs the preview open (<c>screen.open</c>, which is what shows on the PC as "viewing") and the
/// owner's switch on; a second one while the first is on its way is refused (<c>busy</c>), never queued.</item>
/// <item><c>screen.close</c>, the session's end (<see cref="Abort"/>) and the switch turning off stop a picture between
/// any two parts. The phone hears <c>screen.refused</c> for it (unless the session is gone), and discards the parts.</item>
/// <item>The picture lives only in this method's memory until its last part is sent: never on disk, in a log or kept.</item>
/// </list>
/// </remarks>
internal sealed partial class ScreenPreviewSession(ScreenPreviewService service, IScreenChannel channel, Func<string?> deviceName)
{
    private readonly Lock _gate = new();
    private bool _open;
    private bool _ended;
    private bool _viewing;
    private CancellationTokenSource? _inFlight;

    /// <summary>The last pictures sent whole (newest last), for pointing from them: which display, where it was, when.</summary>
    private readonly List<SentPicture> _pictures = [];

    private sealed record SentPicture(int Id, int Display, DisplayArea Area, long CapturedAt, IReadOnlyList<DesktopWindow> Windows);

    /// <summary>This phone has the preview open and the owner allows it: the PC shows that it is viewing the screen.</summary>
    public bool IsViewing
    {
        get
        {
            lock (_gate)
            {
                return _viewing;
            }
        }
    }

    public string? DeviceName => deviceName();

    /// <summary>The capture now being made or sent, for tests.</summary>
    internal bool Busy
    {
        get
        {
            lock (_gate)
            {
                return _inFlight is not null;
            }
        }
    }

    public async Task OnOpenAsync()
    {
        lock (_gate)
        {
            if (_ended)
            {
                return;
            }

            _open = true;
        }

        service.Register(this);
        UpdateViewing();
        await SendStateAsync();
    }

    public Task OnCloseAsync()
    {
        lock (_gate)
        {
            _open = false;
            _inFlight?.Cancel();
            _pictures.Clear();
        }

        StopLive(LiveProtocol.Reasons.Stopped);
        UpdateViewing();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Starts one capture and returns at once; the answer follows from a worker. Refusals that need no capture are
    /// answered right away.
    /// </summary>
    public Task OnCaptureAsync(ScreenCaptureMessage request)
    {
        string? refusal = null;
        CancellationTokenSource? capture = null;
        lock (_gate)
        {
            if (_ended)
            {
                return Task.CompletedTask;
            }

            if (!_open)
            {
                refusal = ScreenProtocol.Errors.NotOpen;
            }
            else if (!service.Access.Enabled)
            {
                refusal = ScreenProtocol.Errors.Disabled;
            }
            else if (_inFlight is not null)
            {
                refusal = ScreenProtocol.Errors.Busy;
            }
            else
            {
                capture = _inFlight = new CancellationTokenSource();
            }
        }

        if (refusal is not null)
        {
            return channel.SendRefusedAsync(new ScreenRefusedMessage(request.Id, refusal));
        }

        _ = RunAsync(request, capture!);
        return Task.CompletedTask;
    }

    /// <summary>The session ended (any reason): stop everything, send nothing more, and stop showing it as viewing.</summary>
    public void Abort()
    {
        lock (_gate)
        {
            _ended = true;
            _open = false;
            _inFlight?.Cancel();
            _pictures.Clear();
        }

        StopLive(null);

        UpdateViewing();
        service.Unregister(this);
    }

    /// <summary>The owner turned the switch on or off: an open preview hears it at once, and off stops a picture on its way.</summary>
    internal async Task AccessChangedAsync()
    {
        lock (_gate)
        {
            if (_ended || !_open)
            {
                return;
            }

            if (!service.Access.Enabled)
            {
                _inFlight?.Cancel();
                _pictures.Clear(); // Withdrawn: nothing seen before may be pointed at, even once it is on again.
            }
        }

        if (!service.Access.Enabled)
        {
            StopLive(LiveProtocol.Reasons.Disabled);
        }

        UpdateViewing();
        try
        {
            await SendStateAsync();
        }
        catch (Exception ex) when (IsConnectionGone(ex))
        {
            // The connection went away meanwhile; its end path stopped everything.
        }
    }

    private async Task RunAsync(ScreenCaptureMessage request, CancellationTokenSource capture)
    {
        var token = capture.Token;
        string? error = null;
        try
        {
            ScreenCaptureResult result;
            long capturedAt = 0;
            await service.CaptureLock.WaitAsync(token);
            try
            {
                // GDI work and JPEG compression on a worker thread, never on the receive loop.
                var limits = service.Limits(request.Quality);
                result = await Task.Run(
                    () =>
                    {
                        // Just before the copy: a picture is never younger than this (pointing checks its age).
                        capturedAt = service.Time.GetTimestamp();
                        var picture = service.Capture.Capture(request.Display, limits);

                        // A full picture of a very busy 4K screen can outgrow the limit: the light one instead, once.
                        return picture.Status == ScreenCaptureStatus.TooLarge && request.Quality == ScreenQuality.Full
                            ? service.Capture.Capture(request.Display, service.Limits(ScreenQuality.Preview))
                            : picture;
                    },
                    CancellationToken.None);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                result = ScreenCaptureResult.Of(ScreenCaptureStatus.Failed);
            }
            finally
            {
                service.CaptureLock.Release();
            }

            if (token.IsCancellationRequested)
            {
                error = StopCode();
            }
            else if (result.Status != ScreenCaptureStatus.Captured || result.Image is not { Length: > 0 } image)
            {
                error = ScreenProtocol.Errors.Of(result.Status);
            }
            else if (image.Length > ScreenProtocol.MaxImageBytes)
            {
                error = ScreenProtocol.Errors.TooLarge;
            }
            else
            {
                error = await SendPictureAsync(request.Id, result, image, token);
                if (error is null)
                {
                    Remember(new SentPicture(request.Id, result.Display, result.Area, capturedAt, result.Windows), token);
                }
            }
        }
        catch (OperationCanceledException)
        {
            error = StopCode();
        }
        catch (Exception ex) when (IsConnectionGone(ex))
        {
            error = null; // Nobody to tell.
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_inFlight, capture))
                {
                    _inFlight = null;
                }
            }

            capture.Dispose();
        }

        if (error is not null && !Ended)
        {
            try
            {
                await channel.SendRefusedAsync(new ScreenRefusedMessage(request.Id, error));
            }
            catch (Exception ex) when (IsConnectionGone(ex))
            {
            }
        }
    }

    /// <summary>
    /// <c>screen.point</c>, on the receive loop in order with the touchpad and keyboard: puts the pointer where the phone
    /// tapped a still picture (<c>Frame</c>) or a live frame (<c>Live</c>), through the session's input lease
    /// (<paramref name="moveTo"/>), and for <c>click</c> or <c>double</c> clicks there (<paramref name="clickAt"/>).
    /// Checked here, whatever the phone believes: the preview open and the owner's switch on; a picture this session sent
    /// whole and at most <see cref="ScreenProtocol.MaxPointAge"/> old (<see cref="ScreenProtocol.MaxClickAge"/> to click),
    /// or a live frame of the running stream still current; the PC not locked; its display exactly where it was; for a
    /// click, the same window under the point. Null when done, else the code to send.
    /// </summary>
    public string? Point(ScreenPointMessage point, Func<int, int, PointOutcome> moveTo, Func<int, int, int, PointOutcome>? clickAt = null)
    {
        SentPicture? picture = null;
        LiveFrameRecord? liveFrame = null;
        lock (_gate)
        {
            if (_ended || !_open)
            {
                return ScreenProtocol.PointErrors.NotOpen;
            }

            if (point.Frame is { } frame)
            {
                picture = _pictures.LastOrDefault(p => p.Id == frame);
            }
        }

        if (point.Live is { } seq)
        {
            liveFrame = FindLiveFrame(seq);
        }

        if (!service.Access.Enabled)
        {
            return ScreenProtocol.PointErrors.Disabled;
        }

        var click = point.Action is PointAction.Click or PointAction.DoubleClick;
        DisplayArea area;
        int display;
        IReadOnlyList<DesktopWindow> windows;
        if (liveFrame is not null)
        {
            // A live frame shows the desktop until its image changes; then the newer frame is on its way or just shown,
            // so a tap that left the finger a moment before still counts.
            if (liveFrame.SupersededAt != 0 && service.Time.GetElapsedTime(liveFrame.SupersededAt) > LiveProtocol.SupersededGrace)
            {
                return ScreenProtocol.PointErrors.Stale;
            }

            (area, display, windows) = (liveFrame.Area, liveFrame.Display, liveFrame.Windows);
        }
        else if (picture is not null && picture.Area.IsKnown
            && service.Time.GetElapsedTime(picture.CapturedAt) <= (click ? ScreenProtocol.MaxClickAge : ScreenProtocol.MaxPointAge))
        {
            (area, display, windows) = (picture.Area, picture.Display, picture.Windows);
        }
        else
        {
            return ScreenProtocol.PointErrors.Stale;
        }

        IReadOnlyList<DisplayArea>? areas;
        try
        {
            areas = service.Capture.CurrentAreas();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return ScreenProtocol.PointErrors.Failed;
        }

        if (areas is null)
        {
            return ScreenProtocol.PointErrors.Locked;
        }

        if (display >= areas.Count || areas[display] != area)
        {
            return ScreenProtocol.PointErrors.DisplayChanged;
        }

        var (x, y) = area.PixelAt(point.X, point.Y);
        if (click)
        {
            // What the picture showed at that pixel must be what is there now: the same window, in the same place. A
            // window opened, closed or moved since (a dialog, a menu, a notification) and nothing is clicked.
            IReadOnlyList<DesktopWindow> now;
            try
            {
                now = service.Capture.CurrentWindows();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return ScreenProtocol.PointErrors.Failed;
            }

            if (DesktopWindow.At(windows, x, y) != DesktopWindow.At(now, x, y))
            {
                return ScreenProtocol.PointErrors.Changed;
            }
        }

        return (click && clickAt is not null ? clickAt(x, y, point.Action == PointAction.DoubleClick ? 2 : 1) : moveTo(x, y)) switch
        {
            PointOutcome.Moved => null,
            PointOutcome.ButtonHeld => ScreenProtocol.PointErrors.ButtonHeld,
            _ => ScreenProtocol.PointErrors.Failed,
        };
    }

    /// <summary>
    /// A picture the phone now has may be pointed at, unless its capture was stopped meanwhile: closing, the switch and the
    /// session's end cancel it under this same lock, so a picture sent just before the preview closed and reopened never
    /// counts in the reopened one (seen under load in a test, 2026-12-27).
    /// </summary>
    private void Remember(SentPicture picture, CancellationToken capture)
    {
        lock (_gate)
        {
            if (capture.IsCancellationRequested || !_open || _ended || !service.Access.Enabled)
            {
                return;
            }

            _pictures.Add(picture);
            if (_pictures.Count > ScreenProtocol.RememberedPictures)
            {
                _pictures.RemoveAt(0);
            }
        }
    }

    /// <summary>The header, then the parts in order; stops between parts when asked. Null when sent, else the code to send.</summary>
    private async Task<string?> SendPictureAsync(int id, ScreenCaptureResult result, byte[] image, CancellationToken token)
    {
        var parts = (image.Length + ScreenProtocol.PartBytes - 1) / ScreenProtocol.PartBytes;
        // One binary sequence: a live frame's parts never come between this picture's (M2.2).
        await channel.EnterBinaryAsync();
        try
        {
            await channel.SendFrameAsync(new ScreenFrameMessage(id, result.Display, result.Width, result.Height, "jpeg", image.Length, parts, result.Displays));
            for (var part = 0; part < parts; part++)
            {
                if (token.IsCancellationRequested)
                {
                    return StopCode();
                }

                var offset = part * ScreenProtocol.PartBytes;
                await channel.SendPartAsync(image.AsMemory(offset, Math.Min(ScreenProtocol.PartBytes, image.Length - offset)));
            }
        }
        finally
        {
            channel.ExitBinary();
        }

        return null;
    }

    private bool Ended
    {
        get
        {
            lock (_gate)
            {
                return _ended;
            }
        }
    }

    /// <summary>Why a picture was stopped: the owner's switch, or the phone closing the preview.</summary>
    private string StopCode() => service.Access.Enabled ? ScreenProtocol.Errors.Stopped : ScreenProtocol.Errors.Disabled;

    private Task SendStateAsync()
    {
        var enabled = service.Access.Enabled;
        IReadOnlyList<DisplayInfo> displays = [];
        if (enabled)
        {
            try
            {
                displays = service.Capture.ListDisplays();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                displays = []; // The phone shows the primary display; a capture says what is wrong.
            }
        }

        return channel.SendStateAsync(new ScreenStateMessage(enabled, displays));
    }

    /// <summary>Recomputes whether this phone views the screen, and tells the service when that changed.</summary>
    private void UpdateViewing()
    {
        bool viewing;
        bool changed;
        lock (_gate)
        {
            viewing = _open && !_ended && service.Access.Enabled;
            changed = viewing != _viewing;
            _viewing = viewing;
        }

        if (changed)
        {
            service.RaiseViewing(DeviceName, viewing);
        }
    }

    private static bool IsConnectionGone(Exception ex) => ex is WebSocketException or ObjectDisposedException or IOException or OperationCanceledException;
}
