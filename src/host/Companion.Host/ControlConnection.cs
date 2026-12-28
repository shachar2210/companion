using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Companion.Core.Actions;
using Companion.Core.Clipboard;
using Companion.Core.Context;
using Companion.Core.Files;
using Companion.Core.Input;
using Companion.Core.Keyboard;
using Companion.Core.Pairing;
using Companion.Core.Photos;
using Companion.Core.Protocol;
using Companion.Core.Transfers;

namespace Companion.Host;

/// <summary>
/// One phone WebSocket connection: protocol state machine, authentication, heartbeat, message limits,
/// rate budgets, feature gating, input forwarding and text transfer. Phases: awaiting hello ->
/// (awaiting approval) -> active -> closing.
/// Whatever ends the connection (close, error, idle timeout, replacement, revocation, shutdown),
/// the input lease is disposed, which releases every button this session pressed, and any transfer
/// is abandoned before it can reach the clipboard or the keyboard, Screen Preview (M2.1) stops, a photo or video still
/// arriving (M2.3) is kept for its device to resume (M2.4), and an item on its way to the phone (M2.4) waits again.
/// </summary>
public sealed class ControlConnection : ITransferChannel, IScreenChannel, IPhotoChannel, ISendChannel, IButtonsChannel, IMediaChannel, IPowerChannel
{
    private static readonly HostMessageJsonContext Json = HostMessageJsonContext.Default;

    /// <summary>"Unavailable, try again": phones reconnect with backoff and keep their credential.</summary>
    private const int TrustSuspendedCode = (int)WebSocketCloseStatus.EndpointUnavailable;
    private const string TrustSuspendedReason = "trusted devices could not be saved on the PC";

    private readonly WebSocket _socket;
    private readonly CompanionServerOptions _options;
    private readonly SessionManager _sessions;
    private readonly PairingService _pairing;
    private readonly DeviceRegistry _devices;
    private readonly TimeProvider _time;
    private readonly HostClock _clock;
    private readonly HostStallMonitor _stalls;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly SemaphoreSlim _binarySequence = new(1, 1); // M2.2: a picture's or a live frame's parts, never mixed.
    private readonly CancellationTokenSource _receiveDeadline = new();
    private readonly MessageGate _messageGate;
    private readonly TransferSession _transfers;
    private readonly Action? _keysInjecting;
    private readonly AppContextMonitor? _apps;
    private readonly SemaphoreSlim _contextLock = new(1, 1);
    private readonly ScreenPreviewSession? _screen;
    private readonly PhotoSession? _photos;
    private readonly SendSession? _send;
    private readonly ButtonsSession? _buttons;
    private readonly MediaSession? _media;
    private readonly PowerSession? _power;
    private readonly PushService? _push;
    private readonly byte[] _discard = new byte[1024];

    // The receive buffer: 1 KB until the session is active, then 32 KB (see ReceiveMessageAsync).
    private byte[] _frame = new byte[ProtocolConstants.PreAuthFrameBytes];
    private readonly Lock _gate = new();

    private Phase _phase = Phase.AwaitingHello;
    private InputLease? _lease;
    private PairingAttempt? _attempt;
    private TrustedDevice? _device;
    private IReadOnlySet<Feature> _features = new HashSet<Feature>();
    private long _lastSeq;

    // M1.5: the app in front, sent only after session.ready, and only when it changed (under _contextLock).
    private bool _contextLive;
    private bool _contextSent;
    private AppIdentity? _contextLast;

    // Diagnostics reported in each pong; only touched by the receive loop.
    private long _lastMessageAt;
    private TimeSpan _longestGap;
    private long _pongWindowStart;

    internal ControlConnection(
        WebSocket socket,
        string remoteAddress,
        bool viaLan,
        CompanionServerOptions options,
        SessionManager sessions,
        PairingService pairing,
        DeviceRegistry devices,
        TimeProvider time,
        HostClock clock,
        HostStallMonitor stalls,
        IClipboard clipboard,
        Action<TransferReport>? transferReport,
        Action? textInjecting = null,
        KeyboardLabArchive? lab = null,
        AppContextMonitor? apps = null,
        ScreenPreviewService? screen = null,
        PhotoService? photos = null,
        SendService? send = null,
        PushService? push = null,
        ButtonsService? buttons = null,
        MediaService? media = null,
        PowerService? power = null)
    {
        _socket = socket;
        RemoteAddress = remoteAddress;
        ViaLan = viaLan;
        _options = options;
        _sessions = sessions;
        _pairing = pairing;
        _devices = devices;
        _time = time;
        _clock = clock;
        _stalls = stalls;
        _pongWindowStart = clock.Now();
        _messageGate = new MessageGate(options.Budgets, time);
        _keysInjecting = textInjecting;
        _apps = apps;
        _transfers = new TransferSession(clipboard, time, this, () => Device?.Name, transferReport, textInjecting, lab);
        _screen = screen is null ? null : new ScreenPreviewSession(screen, this, () => Device?.Name);
        _photos = photos is null ? null : new PhotoSession(photos, this, () => Device?.Name, () => Device?.DeviceId);
        _send = send is null ? null : new SendSession(send, this, () => Device?.Name);
        _push = push;
        _buttons = buttons is null ? null : new ButtonsSession(buttons, this, () => Device?.Name);
        _media = media is null ? null : new MediaSession(media, this);
        _power = power is null ? null : new PowerSession(power, this, () => Device?.Name);
    }

    private enum Phase
    {
        AwaitingHello,
        AwaitingApproval,
        Active,
        Closing,
    }

    public string RemoteAddress { get; }

    /// <summary>True when the connection arrived on the LAN listener rather than from this PC.</summary>
    public bool ViaLan { get; }

    /// <summary>The authenticated device: known from just before the connection becomes active, until it is let go.</summary>
    public TrustedDevice? Device
    {
        get
        {
            lock (_gate)
            {
                return _device;
            }
        }
    }

    /// <summary>Why the connection ended, for diagnostics. Never contains client-supplied data.</summary>
    public string EndReason { get; private set; } = "connection lost";

    /// <summary>Lossy messages (motion/scroll) dropped by the rate limiter.</summary>
    public int DroppedMessages { get; private set; }

    internal async Task RunAsync()
    {
        _sessions.Track(this);
        _receiveDeadline.CancelAfter(_options.HelloTimeout);
        try
        {
            while (true)
            {
                var (kind, length) = await ReceiveMessageAsync();
                var receivedAt = _clock.Now();
                switch (kind)
                {
                    case FrameKind.Close:
                        await CompleteCloseHandshakeAsync();
                        return;
                    case FrameKind.TooLarge:
                        RequestClose((int)WebSocketCloseStatus.MessageTooBig, "message too large");
                        continue;
                    case FrameKind.Binary:
                        if (!IsClosing)
                        {
                            TrackGap(receivedAt);
                            _receiveDeadline.CancelAfter(_options.IdleTimeout);
                            await HandleBinaryAsync(_frame.AsMemory(0, length));
                        }

                        continue;
                }

                if (IsClosing)
                {
                    continue; // Drain until the peer acknowledges our close frame.
                }

                TrackGap(receivedAt);
                _receiveDeadline.CancelAfter(_options.IdleTimeout);
                await HandleAsync(_frame.AsMemory(0, length), receivedAt);
            }
        }
        catch (OperationCanceledException)
        {
            if (!IsClosing)
            {
                EndReason = "no heartbeat (idle timeout)";
            }
        }
        catch (WebSocketException)
        {
            // Peer vanished without a close handshake; EndReason keeps the default or the close reason.
        }
        finally
        {
            EndSession();
            _receiveDeadline.Dispose();
        }
    }

    /// <summary>
    /// Starts closing the connection with an application close code. Thread-safe and idempotent.
    /// Input is released immediately rather than when the close handshake finishes.
    /// </summary>
    public void RequestClose(int closeCode, string reason)
    {
        InputLease? lease;
        PairingAttempt? attempt;
        lock (_gate)
        {
            if (_phase == Phase.Closing)
            {
                return;
            }

            _phase = Phase.Closing;
            lease = _lease;
            attempt = _attempt;
        }

        EndReason = reason;
        _transfers.Abort();
        _screen?.Abort();
        _photos?.Abort(keepForResume: KeepsUploads(closeCode));
        _send?.Abort();
        _buttons?.Abort();
        _media?.Abort();
        _power?.Abort();
        lease?.Dispose();
        attempt?.Cancel();
        _ = SendCloseAsync((WebSocketCloseStatus)closeCode, reason);
    }

    /// <summary>
    /// M2.4: whether a photo or video on its way is kept for its device to resume when the PC closes the session for this
    /// reason. A phone that broke the protocol, flooded the PC or lost its trust gets nothing kept; one replaced by its own
    /// new connection, or cut off by the network or a stopping host, can go on.
    /// </summary>
    private static bool KeepsUploads(int closeCode) => closeCode is not (CloseCodes.ProtocolError or CloseCodes.RateLimited or CloseCodes.FeatureUnavailable
        or CloseCodes.Revoked or (int)WebSocketCloseStatus.MessageTooBig or (int)WebSocketCloseStatus.InvalidMessageType);

    private bool IsActive
    {
        get
        {
            lock (_gate)
            {
                return _phase == Phase.Active;
            }
        }
    }

    private bool IsClosing
    {
        get
        {
            lock (_gate)
            {
                return _phase == Phase.Closing;
            }
        }
    }

    private async Task HandleAsync(ReadOnlyMemory<byte> data, long receivedAt)
    {
        var result = ClientMessageParser.Parse(data);
        if (!result.IsSuccess)
        {
            var code = result.Error == ProtocolError.UnsupportedVersion ? CloseCodes.UnsupportedVersion : CloseCodes.ProtocolError;
            RequestClose(code, result.Detail!);
            return;
        }

        var message = result.Message!;
        Phase phase;
        IReadOnlySet<Feature> features;
        lock (_gate)
        {
            phase = _phase;
            features = _features;
        }

        switch (_messageGate.Admit(message, data.Length, features))
        {
            case Admission.Drop:
                DroppedMessages++;
                return;
            case Admission.TooLarge:
                RequestClose((int)WebSocketCloseStatus.MessageTooBig, "message too large for its type");
                return;
            case Admission.FeatureUnavailable:
                RequestClose(CloseCodes.FeatureUnavailable, "this feature is not available on this connection");
                return;
            case Admission.RateLimited:
                // Never drop a reliable message: closing releases every button instead.
                RequestClose(CloseCodes.RateLimited, "too many messages");
                return;
        }

        switch (phase, message)
        {
            case (Phase.Closing, _):
                return;
            case (Phase.AwaitingHello, PairRequestMessage pair):
                await BeginPairingAsync(pair);
                return;
            case (Phase.AwaitingHello, AuthRequestMessage auth):
                await AuthenticateAsync(auth);
                return;
            case (Phase.AwaitingHello, _):
                RequestClose(CloseCodes.ProtocolError, "expected pair.request or auth.request first");
                return;
            case (_, PingMessage ping):
                await SendAsync(CreatePong(ping, receivedAt), Json.PongMessage);
                break;
            case (Phase.Active, InputMessage input):
                await ApplyInputAsync(input);
                break;
            case (Phase.Active, TransferTextMessage text):
                await _transfers.OnTextAsync(text);
                break;
            case (Phase.Active, TransferAckMessage ack):
                await _transfers.OnAckAsync(ack);
                break;
            case (Phase.Active, TransferCancelMessage cancel):
                await _transfers.OnCancelAsync(cancel);
                break;
            case (Phase.Active, ClipboardGetMessage get):
                await _transfers.OnClipboardGetAsync(get);
                break;
            case (Phase.Active, ScreenOpenMessage or ScreenCaptureMessage or ScreenCloseMessage or ScreenPointMessage
                or LiveStartMessage or LiveStopMessage or LiveAckMessage or LiveKeyMessage) when _screen is null:
                // Never granted without a screen source; a backstop only.
                RequestClose(CloseCodes.FeatureUnavailable, "this feature is not available on this connection");
                return;
            case (Phase.Active, ScreenOpenMessage):
                await _screen!.OnOpenAsync();
                break;
            case (Phase.Active, ScreenCaptureMessage capture):
                await _screen!.OnCaptureAsync(capture); // Returns at once: the picture is made and sent from a worker.
                break;
            case (Phase.Active, ScreenCloseMessage):
                await _screen!.OnCloseAsync();
                break;
            case (Phase.Active, ScreenPointMessage point):
                await PointAsync(point);
                break;
            case (Phase.Active, LiveStartMessage start):
                await _screen!.OnLiveStartAsync(start); // Returns at once: the stream runs on a thread of its own.
                break;
            case (Phase.Active, LiveStopMessage):
                await _screen!.OnLiveStopAsync();
                break;
            case (Phase.Active, LiveAckMessage ack):
                _screen!.OnLiveAck(ack);
                break;
            case (Phase.Active, LiveKeyMessage):
                _screen!.OnLiveKey();
                break;
            case (Phase.Active, PhotoOfferMessage or PhotoCancelMessage or PhotoEndMessage) when _photos is null:
                // Never granted without a place for photos; a backstop only.
                RequestClose(CloseCodes.FeatureUnavailable, "this feature is not available on this connection");
                return;
            case (Phase.Active, PhotoOfferMessage offer):
                await _photos!.OnOfferAsync(offer); // Returns at once: the folder is checked on a worker, then accepted.
                break;
            case (Phase.Active, PhotoCancelMessage cancel):
                await _photos!.OnCancelAsync(cancel);
                break;
            case (Phase.Active, PhotoEndMessage end):
                await _photos!.OnEndAsync(end); // Returns at once: the photos are shown on a worker, then done is sent.
                break;
            case (Phase.Active, FileAcceptMessage or FileDeclineMessage or FileAckMessage or FileHoldMessage) when _send is null:
                // Never granted without an outbox; a backstop only.
                RequestClose(CloseCodes.FeatureUnavailable, "this feature is not available on this connection");
                return;
            case (Phase.Active, FileAcceptMessage accept):
                await _send!.OnAcceptAsync(accept); // Returns at once: the file is read and sent on a task of its own.
                break;
            case (Phase.Active, FileDeclineMessage decline):
                await _send!.OnDeclineAsync(decline);
                break;
            case (Phase.Active, FileAckMessage ack):
                await _send!.OnAckAsync(ack);
                break;
            case (Phase.Active, FileHoldMessage hold):
                _send!.OnHold(hold); // M2.6: connected in the background: nothing new now, a notification instead.
                break;
            case (Phase.Active, PushSubscribeMessage or PushUnsubscribeMessage or PushTestMessage) when _push is null:
                // Never granted without a way to push; a backstop only.
                RequestClose(CloseCodes.FeatureUnavailable, "this feature is not available on this connection");
                return;
            case (Phase.Active, PushSubscribeMessage subscribe):
                await SendPushStateAsync(_push!.Subscribe(Device!.DeviceId, subscribe.Endpoint, subscribe.P256dh, subscribe.Auth));
                break;
            case (Phase.Active, PushUnsubscribeMessage):
                _push!.Unsubscribe(Device!.DeviceId);
                await SendPushStateAsync(null);
                break;
            case (Phase.Active, PushTestMessage):
                // After a few seconds, so the owner can lock the phone to see it arrive; at most every 30 seconds.
                _push!.TryTest(Device!.DeviceId, Device.Name, _options.PushTestDelay);
                break;
            case (Phase.Active, ButtonsRunMessage) when _buttons is null:
            case (Phase.Active, MediaGetMessage or MediaControlMessage or MediaVolumeMessage) when _media is null:
            case (Phase.Active, PowerRunMessage or PowerCancelMessage) when _power is null:
                // Never granted without them; a backstop only.
                RequestClose(CloseCodes.FeatureUnavailable, "this feature is not available on this connection");
                return;
            case (Phase.Active, ButtonsRunMessage press):
                await _buttons!.OnRunAsync(press); // Keys on the receive loop like an action; text and opening on tasks of their own.
                break;
            case (Phase.Active, MediaGetMessage):
                _media!.OnGet(); // Read and answered off the receive loop.
                break;
            case (Phase.Active, MediaControlMessage control):
                _media!.OnControl(control);
                break;
            case (Phase.Active, MediaVolumeMessage volume):
                _media!.OnVolume(volume);
                break;
            case (Phase.Active, PowerRunMessage run):
                _power!.OnRun(run); // Off the receive loop: sleep returns only once the PC is awake again.
                break;
            case (Phase.Active, PowerCancelMessage):
                _power!.OnCancel();
                break;
            default:
                RequestClose(CloseCodes.ProtocolError, "unexpected message in this state");
                return;
        }

        // Any message from an active session (pings arrive every 2 s) also expires stalled transfers and photos.
        await _transfers.CheckTimeoutsAsync();
        if (_photos is not null)
        {
            await _photos.CheckTimeoutsAsync();
        }

        if (_send is not null)
        {
            await _send.CheckTimeoutsAsync();
        }
    }

    /// <summary>
    /// A binary message from the phone. Since M2.3 the parts of a photo the PC accepted are the only ones it takes (and
    /// a few the phone sent before it heard the PC stopped that photo); any other binary message still closes the session.
    /// </summary>
    private async Task HandleBinaryAsync(ReadOnlyMemory<byte> data)
    {
        bool photos;
        lock (_gate)
        {
            photos = _phase == Phase.Active && _features.Contains(Feature.Photos);
        }

        var outcome = photos && _photos is not null ? await _photos.OnBinaryAsync(data) : PhotoBinary.Unexpected;
        switch (outcome)
        {
            case PhotoBinary.Unexpected:
                RequestClose((int)WebSocketCloseStatus.InvalidMessageType, "binary messages only for an accepted photo");
                break;
            case PhotoBinary.Overflow:
                RequestClose(CloseCodes.ProtocolError, "a photo part was empty, too large, or beyond the size offered");
                break;
        }
    }

    InputLease? ITransferChannel.Lease
    {
        get
        {
            lock (_gate)
            {
                return _phase == Phase.Active ? _lease : null;
            }
        }
    }

    Task ITransferChannel.SendAckAsync(string id, int part) =>
        SendAsync(new HostTransferAckMessage(id, part), Json.HostTransferAckMessage);

    Task ITransferChannel.SendResultAsync(TransferResultMessage result) => SendAsync(result, Json.TransferResultMessage);

    Task ITransferChannel.SendPartAsync(string id, int part, int parts, string text) =>
        SendPayloadAsync(TransferText.PartMessage(id, part, parts, text));

    Task IScreenChannel.SendStateAsync(ScreenStateMessage state) => SendAsync(state, Json.ScreenStateMessage);

    Task IScreenChannel.SendFrameAsync(ScreenFrameMessage frame) => SendAsync(frame, Json.ScreenFrameMessage);

    Task IScreenChannel.SendPartAsync(ReadOnlyMemory<byte> part) => SendPayloadAsync(part, WebSocketMessageType.Binary);

    Task IScreenChannel.SendRefusedAsync(ScreenRefusedMessage refused) => SendAsync(refused, Json.ScreenRefusedMessage);

    Task IScreenChannel.EnterBinaryAsync() => _binarySequence.WaitAsync();

    void IScreenChannel.ExitBinary() => _binarySequence.Release();

    Task IScreenChannel.SendLiveStateAsync(LiveStateMessage state) => SendAsync(state, Json.LiveStateMessage);

    Task IScreenChannel.SendLiveFrameAsync(LiveFrameMessage frame) => SendAsync(frame, Json.LiveFrameMessage);

    Task IScreenChannel.SendLiveStatsAsync(LiveStatsMessage stats) => SendAsync(stats, Json.LiveStatsMessage);

    Task IPhotoChannel.SendStateAsync(PhotoStateMessage state) => SendAsync(state, Json.PhotoStateMessage);

    Task IPhotoChannel.SendAcceptAsync(PhotoAcceptMessage accept) => SendAsync(accept, Json.PhotoAcceptMessage);

    Task IPhotoChannel.SendAckAsync(PhotoAckMessage ack) => SendAsync(ack, Json.PhotoAckMessage);

    Task IPhotoChannel.SendResultAsync(PhotoResultMessage result) => SendAsync(result, Json.PhotoResultMessage);

    Task IPhotoChannel.SendDoneAsync(PhotoDoneMessage done) => SendAsync(done, Json.PhotoDoneMessage);

    bool ISendChannel.CanTake
    {
        get
        {
            lock (_gate)
            {
                return _phase == Phase.Active && _features.Contains(Feature.Files);
            }
        }
    }

    Task ISendChannel.SendOfferAsync(FileOfferMessage offer) => SendAsync(offer, Json.FileOfferMessage);

    Task ISendChannel.SendDataAsync(FileDataMessage data) => SendAsync(data, Json.FileDataMessage);

    Task ISendChannel.SendPartAsync(ReadOnlyMemory<byte> part) => SendPayloadAsync(part, WebSocketMessageType.Binary);

    Task ISendChannel.SendCancelAsync(FileCancelMessage cancel) => SendAsync(cancel, Json.FileCancelMessage);

    Task ISendChannel.EnterBinaryAsync() => _binarySequence.WaitAsync();

    void ISendChannel.ExitBinary() => _binarySequence.Release();

    InputLease? IButtonsChannel.Lease => ((ITransferChannel)this).Lease;

    Task IButtonsChannel.SendButtonsStateAsync(ButtonsStateMessage state) => SendAsync(state, Json.ButtonsStateMessage);

    Task IButtonsChannel.SendButtonsResultAsync(ButtonsResultMessage result) => SendAsync(result, Json.ButtonsResultMessage);

    void IButtonsChannel.Injecting() => _keysInjecting?.Invoke();

    Task IMediaChannel.SendMediaStateAsync(MediaStateMessage state) => SendAsync(state, Json.MediaStateMessage);

    Task IMediaChannel.SendMediaArtAsync(MediaArtMessage art) => SendAsync(art, Json.MediaArtMessage);

    Task IPowerChannel.SendPowerStateAsync(PowerStateMessage state) => SendAsync(state, Json.PowerStateMessage);

    Task IPowerChannel.SendPowerResultAsync(PowerResultMessage result) => SendAsync(result, Json.PowerResultMessage);

    /// <summary>M2.4: this device's notifications: the PC's push key, whether it holds a subscription, and why it refused one.</summary>
    private Task SendPushStateAsync(string? error) =>
        Device is { } device && _push is { } push
            ? SendAsync(new PushStateMessage(push.PublicKey, push.IsSubscribed(device.DeviceId), error), Json.PushStateMessage)
            : Task.CompletedTask;

    /// <summary>
    /// Applies input in arrival order on the receive loop, keyboard included, so keys, text and clicks
    /// reach the PC in exactly the order the phone sent them. Keyboard input the PC could not type is
    /// reported back (<c>input.refused</c>, a code only), never retried.
    /// </summary>
    private async Task ApplyInputAsync(InputMessage input)
    {
        if (input.Seq <= _lastSeq)
        {
            RequestClose(CloseCodes.ProtocolError, "sequence numbers must increase");
            return;
        }

        _lastSeq = input.Seq;
        TextInputOutcome? keyboard = null;
        InputLease lease;
        lock (_gate)
        {
            lease = _lease!;
        }

        switch (input)
        {
            case PointerMoveMessage move:
                lease.Move(move.Dx, move.Dy);
                break;
            case ScrollMessage scroll:
                lease.Scroll(scroll.Dx, scroll.Dy);
                break;
            case ButtonMessage button:
                lease.SetButton(button.Button, button.State);
                break;
            case ZoomMessage zoom:
                lease.Zoom(zoom.Steps);
                break;
            case DragStartMessage drag:
                lease.StartDrag(drag.Dx, drag.Dy);
                break;
            case ReleaseAllMessage:
                lease.ReleaseHeld();
                break;
            case TextInputMessage text:
                _keysInjecting?.Invoke();
                keyboard = lease.Edit(text.Ctx, text.Back, text.Text);
                break;
            case KeyMessage key:
                _keysInjecting?.Invoke();
                keyboard = lease.SendChords([new KeyChord(key.Modifiers, key.Key, key.Repeat)]);
                break;
            case KeyHoldMessage hold:
                _keysInjecting?.Invoke();
                lease.SetModifier(hold.Modifier, hold.State);
                keyboard = lease.IsActive ? TextInputOutcome.Sent : TextInputOutcome.Failed;
                break;
            case ActionRunMessage run:
                _keysInjecting?.Invoke();
                keyboard = run.Action switch
                {
                    // An action meant for one app (M1.5) is checked against the window in front right now,
                    // not the debounced app the phone was told: a shortcut never reaches another app.
                    KeysAction keys => lease.SendChords(keys.Chords, run.App is { } app ? () => IsInFront(app) : null),
                    _ => TextInputOutcome.Failed,
                };
                break;
        }

        // Every keyboard message gets exactly one answer, in order: applied, or refused with a code.
        if (keyboard is { } outcome)
        {
            if (KeyboardErrors.Code(outcome) is { } code)
            {
                await SendAsync(new InputRefusedMessage(input.Seq, code), Json.InputRefusedMessage);
            }
            else
            {
                await SendAsync(new InputAckMessage(input.Seq), Json.InputAckMessage);
            }
        }

        if (keyboard == TextInputOutcome.WrongApp)
        {
            // The phone's row was behind: after the answer, it hears the app really in front, without the debounce.
            _apps?.Refresh();
        }
    }

    /// <summary>
    /// M2.1: pointing from Screen Preview's picture, applied here on the receive loop like the touchpad (in order with it
    /// and the keyboard), through this session's input lease; the session checks the picture first. Always answered.
    /// </summary>
    private async Task PointAsync(ScreenPointMessage point)
    {
        InputLease lease;
        lock (_gate)
        {
            lease = _lease!;
        }

        var error = _screen!.Point(point, lease.MoveTo, lease.ClickAt);
        if (error is null)
        {
            await SendAsync(new ScreenPointedMessage(point.Id), Json.ScreenPointedMessage);
        }
        else
        {
            await SendAsync(new ScreenPointRefusedMessage(point.Id, error), Json.ScreenPointRefusedMessage);
        }
    }

    /// <summary>
    /// The pong carries host-side timing so the phone can tell network delay (and its direction) from
    /// host stalls and slow input calls. The maxima cover the time since the previous pong.
    /// </summary>
    private PongMessage CreatePong(PingMessage ping, long receivedAt)
    {
        InputLease? lease;
        lock (_gate)
        {
            lease = _lease;
        }

        var sentAt = _clock.Now();
        var pong = new PongMessage(
            ping.T,
            Math.Round(_clock.ToMilliseconds(receivedAt), 2),
            Math.Round(_clock.ToMilliseconds(sentAt), 2),
            Math.Round(_longestGap.TotalMilliseconds, 2),
            Math.Round(_stalls.LongestStallSince(_pongWindowStart).TotalMilliseconds, 2),
            Math.Round((lease?.TakeSlowestCall() ?? TimeSpan.Zero).TotalMilliseconds, 2));
        _longestGap = TimeSpan.Zero;
        _pongWindowStart = sentAt;
        return pong;
    }

    private void TrackGap(long receivedAt)
    {
        if (_lastMessageAt != 0)
        {
            var gap = _time.GetElapsedTime(_lastMessageAt, receivedAt);
            if (gap > _longestGap)
            {
                _longestGap = gap;
            }
        }

        _lastMessageAt = receivedAt;
    }

    private async Task BeginPairingAsync(PairRequestMessage request)
    {
        // A client pairing again proves its earlier credential, so the new device replaces that record
        // instead of orphaning it. A proof that doesn't verify is ignored: this is then a new device.
        var replaces = request.Replaces is { } proof ? _devices.Verify(proof.DeviceId, proof.Secret) : null;
        PairingRefusal refusal;
        var attempt = request.Token is { } token
            ? _pairing.TryRedeem(token, request.DeviceName, RemoteAddress, replaces, out refusal)
            : _pairing.TryRedeemCode(request.Code!, request.DeviceName, RemoteAddress, replaces, out refusal);
        if (attempt is null)
        {
            // The reason starts with the refusal's wire name, so the phone can say what to do (M1.4).
            RequestClose(CloseCodes.PairingInvalid, PairingRefusals.CloseReason(refusal));
            return;
        }

        lock (_gate)
        {
            if (_phase != Phase.AwaitingHello)
            {
                attempt.Cancel();
                return;
            }

            _phase = Phase.AwaitingApproval;
            _attempt = attempt;
        }

        // Pings keep arriving while the user decides, so the connection stays alive meanwhile.
        _receiveDeadline.CancelAfter(_options.IdleTimeout);
        await SendAsync(new PairPendingMessage(attempt.ConfirmationCode, (int)_options.ApprovalTimeout.TotalMilliseconds), Json.PairPendingMessage);
        _ = CompletePairingAsync(attempt);
    }

    private async Task CompletePairingAsync(PairingAttempt attempt)
    {
        try
        {
            await attempt.Decision.WaitAsync(_options.ApprovalTimeout, _time);
        }
        catch (TimeoutException)
        {
            attempt.Expire();
        }

        try
        {
            switch (await attempt.Decision)
            {
                case PairingDecision.Approved:
                    if (IsClosing)
                    {
                        return; // The phone left before approval landed; don't create an orphan device.
                    }

                    // Only a device paired over TLS counts as paired securely (and is ever saved).
                    var credential = _devices.TryAdd(attempt.DeviceName, pairedSecurely: _options.Tls is not null, replacing: attempt.Replaces?.DeviceId);
                    if (credential is null)
                    {
                        RequestClose(CloseCodes.PairingDenied, _devices.IsSuspended
                            ? "pairing is paused: trusted devices could not be saved on the PC"
                            : "this PC already trusts the maximum number of devices");
                        return;
                    }

                    await ActivateAsync(credential.Device, new PairApprovedMessage(credential.Device.DeviceId, credential.Secret));
                    break;
                case PairingDecision.Denied:
                    RequestClose(CloseCodes.PairingDenied, "pairing was denied on the PC");
                    break;
                case PairingDecision.TimedOut:
                    RequestClose(CloseCodes.PairingTimeout, "pairing was not approved in time");
                    break;
                case PairingDecision.Cancelled:
                    RequestClose(CloseCodes.PairingDenied, "pairing was cancelled on the PC");
                    break;
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            // The connection went away while pairing completed; EndSession has released everything.
        }
    }

    private async Task AuthenticateAsync(AuthRequestMessage request)
    {
        var device = _devices.Authenticate(request.DeviceId, request.Secret);
        if (device is null && _devices.IsSuspended)
        {
            // Fail closed without making the phone forget a credential that may still be valid (SEC-1).
            RequestClose(TrustSuspendedCode, TrustSuspendedReason);
            return;
        }

        if (device is null)
        {
            // A phone that was away when the PC revoked it is told so, like one revoked while connected (M1.4).
            if (_devices.WasRevoked(request.DeviceId, request.Secret))
            {
                RequestClose(CloseCodes.Revoked, "access was revoked on the PC");
                return;
            }

            RequestClose(CloseCodes.AuthFailed, "this phone is not paired with this PC; pair again");
            return;
        }

        await ActivateAsync(device, approval: null);
    }

    private async Task ActivateAsync(TrustedDevice device, PairApprovedMessage? approval)
    {
        if (approval is not null)
        {
            await SendAsync(approval, Json.PairApprovedMessage);
        }

        lock (_gate)
        {
            if (_phase == Phase.Closing)
            {
                return; // A dead connection must not take control away from the active one.
            }

            // Known before the session is announced, so whoever hears of it can say which phone it is.
            _device = device;
        }

        if (_sessions.Activate(this) is not { } lease)
        {
            return; // Ended meanwhile.
        }

        lock (_gate)
        {
            if (_phase == Phase.Closing)
            {
                lease.Dispose();
                return;
            }

            _phase = Phase.Active;
            _lease = lease;
            _features = FeaturePolicy.Grant(
                new SessionSecurity(
                    EncryptedTransport: _options.Tls is not null,
                    DevicePairedSecurely: device.PairedSecurely,
                    NetworkApproved: !ViaLan || _options.LanGate?.IsOpen == true),
                _options.Features);
        }

        // Revocation removes the device first, then closes its sessions. Checking again after _device is
        // set means a revoke that raced with this authentication cannot leave the session running.
        if (!_devices.IsTrusted(device.DeviceId))
        {
            if (_devices.IsSuspended)
            {
                RequestClose(TrustSuspendedCode, TrustSuspendedReason);
            }
            else
            {
                RequestClose(CloseCodes.Revoked, "access was revoked on the PC");
            }

            return;
        }

        // Likewise for LAN access: a LAN connection accepted just before the gate closed may have missed
        // the sweep that closed the others.
        if (ViaLan && _options.LanGate?.IsOpen != true)
        {
            RequestClose((int)WebSocketCloseStatus.EndpointUnavailable, "LAN access is closed");
            return;
        }

        var ready = new SessionReadyMessage(
            $"s{lease.Id}",
            _options.HostName,
            (int)_options.HeartbeatInterval.TotalMilliseconds,
            (int)_options.IdleTimeout.TotalMilliseconds,
            Secure: _options.Tls is not null,
            Features: [.. _features.Select(FeaturePolicy.WireName).Order(StringComparer.Ordinal)]);
        await SendAsync(ready, Json.SessionReadyMessage);

        if (_features.Contains(Feature.Context))
        {
            lock (_gate)
            {
                _contextLive = true;
            }

            await PushContextAsync();
        }

        if (_features.Contains(Feature.Photos) && _photos is not null)
        {
            // M2.3: whether the owner lets the PC take photos, now and whenever that changes.
            await _photos.StartAsync();
        }

        if (_features.Contains(Feature.Notifications) && _push is not null)
        {
            // M2.4: the PC's push key, and whether this device's notifications are on.
            await SendPushStateAsync(null);
        }

        if (_features.Contains(Feature.Buttons) && _buttons is not null)
        {
            // M2.5: the owner's buttons, now and whenever they change.
            _buttons.Start();
        }

        if (_features.Contains(Feature.Power) && _power is not null)
        {
            // M2.5: what this PC lets the phone do to its power, now and whenever it changes.
            _power.Start();
        }

        if (_features.Contains(Feature.Files) && _send is not null)
        {
            // M2.4: what the owner sends to the phone goes now (last: the phone knows everything else first).
            _send.Start();
        }
    }

    /// <summary>
    /// Sends the app in front (M1.5, <c>context.app</c>) when it differs from the last one sent: once after
    /// <c>session.ready</c>, then on every settled change. Only an active session with the context feature
    /// gets it. Serialized and always reading the latest app, so pushes that race end on the newest.
    /// </summary>
    internal async Task PushContextAsync()
    {
        if (_apps is null)
        {
            return;
        }

        await _contextLock.WaitAsync();
        try
        {
            lock (_gate)
            {
                if (_phase != Phase.Active || !_contextLive)
                {
                    return;
                }
            }

            var app = _apps.Current;
            if (_contextSent && app == _contextLast)
            {
                return;
            }

            _contextSent = true;
            _contextLast = app;
            await SendAsync(new ContextAppMessage(app?.Id, app?.Version), Json.ContextAppMessage);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException or IOException)
        {
            // The connection went away meanwhile; its end path has released everything.
        }
        finally
        {
            _contextLock.Release();
        }
    }

    /// <summary>Whether <paramref name="app"/> owns the foreground window right now (live, not debounced).</summary>
    private bool IsInFront(string app)
    {
        try
        {
            return _options.Foreground?.Current()?.Id == app;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false; // Can't tell: refuse rather than guess.
        }
    }

    private void EndSession()
    {
        InputLease? lease;
        PairingAttempt? attempt;
        lock (_gate)
        {
            _phase = Phase.Closing;
            lease = _lease;
            attempt = _attempt;
        }

        _transfers.Abort();
        _screen?.Abort();
        _photos?.Abort();
        _send?.Abort();
        _buttons?.Abort();
        _media?.Abort();
        _power?.Abort();
        lease?.Dispose();
        attempt?.Cancel();
        _sessions.Untrack(this);
    }

    /// <summary>
    /// Reads one message into <see cref="_frame"/>. Strict before authentication: at most 1 KB is read.
    /// Once the session is active, a message that outgrows the buffer gets the full 32 KB, even if
    /// its first bytes were read before activation (pairing approval completes while this loop is
    /// already waiting). Each message must still fit its own type's limit, checked after parsing.
    /// </summary>
    private async Task<(FrameKind Kind, int Length)> ReceiveMessageAsync()
    {
        var count = 0;
        var tooLarge = false;
        while (true)
        {
            if (count == _frame.Length && _frame.Length < ProtocolConstants.MaxFrameBytes && !tooLarge && IsActive)
            {
                var larger = new byte[ProtocolConstants.MaxFrameBytes];
                _frame.AsSpan(0, count).CopyTo(larger);
                _frame = larger;
            }

            var target = count < _frame.Length ? _frame.AsMemory(count) : _discard.AsMemory();
            var result = await _socket.ReceiveAsync(target, _receiveDeadline.Token);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return (FrameKind.Close, 0);
            }

            if (count < _frame.Length)
            {
                count += result.Count;
            }
            else if (result.Count > 0)
            {
                tooLarge = true; // Keep reading into the discard buffer to stay in sync with framing.
            }

            if (result.EndOfMessage)
            {
                if (tooLarge)
                {
                    return (FrameKind.TooLarge, 0);
                }

                return result.MessageType == WebSocketMessageType.Binary ? (FrameKind.Binary, count) : (FrameKind.Text, count);
            }
        }
    }

    private Task SendAsync<T>(T message, JsonTypeInfo<T> typeInfo)
        where T : HostMessage => SendPayloadAsync(JsonSerializer.SerializeToUtf8Bytes(message, typeInfo));

    /// <summary>
    /// Sends one complete frame (text, or a binary part of a Screen Preview picture). Frames never interleave: each
    /// send holds the lock for one frame, so a transfer part (at most ~16 KB) or a picture's part (at most 32 KB) is the
    /// most a pong or result ever waits behind.
    /// </summary>
    private async Task SendPayloadAsync(ReadOnlyMemory<byte> payload, WebSocketMessageType type = WebSocketMessageType.Text)
    {
        await _sendLock.WaitAsync();
        try
        {
            if (_socket.State != WebSocketState.Open)
            {
                return;
            }

            using var timeout = new CancellationTokenSource(_options.SendTimeout);
            await _socket.SendAsync(payload, type, endOfMessage: true, timeout.Token);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private async Task SendCloseAsync(WebSocketCloseStatus status, string reason)
    {
        try
        {
            await _sendLock.WaitAsync();
            try
            {
                if (_socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                {
                    using var timeout = new CancellationTokenSource(_options.SendTimeout);
                    await _socket.CloseOutputAsync(status, reason, timeout.Token);
                }
            }
            finally
            {
                _sendLock.Release();
            }

            // Don't wait forever for the peer to acknowledge.
            _receiveDeadline.CancelAfter(_options.CloseHandshakeTimeout);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    private async Task CompleteCloseHandshakeAsync()
    {
        lock (_gate)
        {
            if (_phase != Phase.Closing)
            {
                EndReason = "closed by phone";
            }
        }

        if (_socket.State != WebSocketState.CloseReceived)
        {
            return; // We initiated; the handshake is now complete.
        }

        await _sendLock.WaitAsync();
        try
        {
            using var timeout = new CancellationTokenSource(_options.SendTimeout);
            await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, timeout.Token);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private enum FrameKind
    {
        Text,
        Binary,
        TooLarge,
        Close,
    }
}
