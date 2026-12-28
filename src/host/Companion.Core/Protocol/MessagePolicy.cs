using Companion.Core.RateLimiting;

namespace Companion.Core.Protocol;

/// <summary>
/// Optional capabilities a session may be granted. Wire names: <c>keyboard</c>, <c>clipboard</c>, <c>context</c>,
/// <c>screen</c>, <c>photos</c>, <c>files</c>, <c>notifications</c>, <c>buttons</c>, <c>media</c>, <c>power</c>.
/// </summary>
public enum Feature
{
    Keyboard,
    Clipboard,

    /// <summary>
    /// M1.5: the host tells the phone which known app is in front (<c>context.app</c>), and runs actions
    /// meant for one app (<c>action.run</c> with <c>app</c>) only while it is.
    /// </summary>
    Context,

    /// <summary>
    /// M2.1: Screen Preview, pictures of the PC's screen on the phone. Offered only by hosts that can capture the screen;
    /// on top of the feature, the owner's switch on the PC (<see cref="Companion.Core.Screen.ScreenAccess"/>) decides
    /// every capture.
    /// </summary>
    Screen,

    /// <summary>
    /// M2.3: photos from the phone, saved on the PC. Offered only by hosts that keep received photos; on top of the
    /// feature, the owner's switch on the PC (<see cref="Companion.Core.Photos.PhotoAccess"/>) decides every photo.
    /// Videos too, since M2.4.
    /// </summary>
    Photos,

    /// <summary>
    /// M2.4: things the owner sends from the PC to the phone. Offered only by hosts with a place to send from; the phone
    /// can only accept, decline and acknowledge what the PC offers, never ask for anything.
    /// </summary>
    Files,

    /// <summary>
    /// M2.4: Web Push, so the phone hears when something waits for it while Companion isn't open. Offered only by hosts
    /// that can send it.
    /// </summary>
    Notifications,

    /// <summary>
    /// M2.5: the owner's own buttons, made and kept on the PC (open an app, a folder or a website, type a saved text, press
    /// keys). The phone presses one by its id only; it never sends or learns a path, URL, text or keys.
    /// </summary>
    Buttons,

    /// <summary>
    /// M2.5: Now Playing, what plays on the PC and its volume, and the controls for them. Offered only by hosts that can tell;
    /// on top of the feature, the owner's switch on the PC decides.
    /// </summary>
    Media,

    /// <summary>
    /// M2.5: lock, screen off, sleep or hibernate, restart and shut down. Offered only by hosts that can do them; on top of
    /// the feature, the owner's switch on the PC decides. Restart and shut down wait a grace period that can be cancelled.
    /// </summary>
    Power,
}

/// <summary>
/// The separate rate budgets of a connection. Motion is lossy and dropped when over budget; every
/// other budget is for reliable messages, and exceeding it closes the session (releasing all buttons)
/// rather than dropping a message. Keeping them apart means a burst of typing or a large paste can never
/// use up the budget that button releases and heartbeats need, and motion can never starve either.
/// </summary>
public enum MessageBudget
{
    Motion,
    Control,
    Keyboard,
    Transfer,

    /// <summary>M2.1: Screen Preview's requests (open, capture, close, point; M2.2 Live's start, stop, key).</summary>
    Screen,

    /// <summary>M2.2: Live video's acknowledgements, one per decoded frame.</summary>
    Live,

    /// <summary>
    /// M2.3: photo offers, cancels and the end of a send. A photo's binary parts draw nothing from it: they are bounded by
    /// the size the PC accepted, and acknowledged one by one.
    /// </summary>
    Photo,

    /// <summary>
    /// M2.4: the phone's answers to things the PC sends it (accept, decline, one acknowledgement per 256 KB chunk). Push
    /// subscriptions draw from <see cref="Control"/>: they come once per session at most.
    /// </summary>
    File,

    /// <summary>M2.5: presses of the owner's buttons, one per tap.</summary>
    Buttons,

    /// <summary>M2.5: Now Playing's requests: about one a second while its page is open, plus taps and volume changes.</summary>
    Media,

    /// <summary>M2.5: power actions and cancelling one: a few taps at most.</summary>
    Power,
}

/// <summary>How the host treats one client message type.</summary>
/// <param name="Budget">The rate budget it draws from.</param>
/// <param name="MaxBytes">Its largest allowed size in UTF-8 bytes; larger messages close the session with 1009.</param>
/// <param name="Feature">The feature a session needs to send it; null means any authenticated session may.</param>
public sealed record MessageRule(MessageBudget Budget, int MaxBytes, Feature? Feature);

/// <summary>Sizes of one token bucket.</summary>
public sealed record BudgetSpec(double Burst, double PerSecond);

/// <summary>The per-connection budget sizes. <see cref="Default"/> matches the protocol fixtures.</summary>
public sealed record RateBudgets(BudgetSpec Motion, BudgetSpec Control, BudgetSpec Keyboard, BudgetSpec Transfer, BudgetSpec Screen)
{
    /// <summary>
    /// Motion: a 120 Hz client uses about half the sustained rate. Control: buttons, release, pings,
    /// hello. Transfer: every transfer message (parts, acknowledgements, cancels, clipboard requests);
    /// the burst covers the largest transfer (at most 128 parts), and parts are paced one at a time by
    /// acknowledgements anyway. Keyboard (M1.2): typed text, keys, holds and actions; a fast typist sends
    /// about 10 messages a second, and iOS key repeat about 20. Screen (M2.1): the phone asks for one picture at a time,
    /// with Auto Refresh at most 4 a second (the fastest rate the owner can choose, fixtures' autoRefreshRates): the
    /// sustained rate is twice that, and the burst leaves room for quick taps on Refresh, Share and the displays.
    /// </summary>
    public static RateBudgets Default { get; } = new(
        Motion: new(250, 250),
        Control: new(60, 30),
        Keyboard: new(120, 60),
        Transfer: new(256, 128),
        Screen: new(20, 8));

    /// <summary>M2.2: one <c>live.ack</c> per decoded frame, at most 30 a second; twice that with room for a burst.</summary>
    public BudgetSpec Live { get; init; } = new(90, 60);

    /// <summary>
    /// M2.3: one <c>photo.offer</c> per photo and one <c>photo.end</c> per send (at most 50 photos), each photo only after
    /// the previous one's answer: a whole send fits the burst, and small photos on a fast network stay well inside the rate.
    /// </summary>
    public BudgetSpec Photo { get; init; } = new(64, 32);

    /// <summary>
    /// M2.4: one <c>file.ack</c> per 256 KB chunk the PC sends: 100 a second at 25 MB/s on a fast Wi-Fi; the rate leaves
    /// room for twice that, and the burst for a whole 1 MB window and the answers around it.
    /// </summary>
    public BudgetSpec File { get; init; } = new(256, 256);

    /// <summary>M2.5: one <c>buttons.run</c> per tap: a fast tapper does about 5 a second; the burst covers a flurry.</summary>
    public BudgetSpec Buttons { get; init; } = new(20, 5);

    /// <summary>
    /// M2.5: <c>media.get</c> about once a second while the page is open (less often for the Lock Screen controls, M2.6), plus
    /// taps, and a volume slider the phone sends at most every 100 ms while a finger moves it.
    /// </summary>
    public BudgetSpec Media { get; init; } = new(30, 12);

    /// <summary>M2.5: power actions are single taps, each confirmed on the phone; a few in a row at most.</summary>
    public BudgetSpec Power { get; init; } = new(6, 1);
}

/// <summary>
/// The rule for every client message type: budget, size limit and required feature. This table is the
/// single place that says what a message may cost and who may send it; the contract tests check it
/// against <c>clientMessageTypes</c> in the protocol fixtures.
/// </summary>
public static class MessagePolicy
{
    private static readonly MessageRule Motion = new(MessageBudget.Motion, ProtocolConstants.DefaultMessageBytes, null);
    private static readonly MessageRule Control = new(MessageBudget.Control, ProtocolConstants.DefaultMessageBytes, null);
    private static readonly MessageRule TransferPart = new(MessageBudget.Transfer, ProtocolConstants.MaxFrameBytes, Feature.Clipboard);
    private static readonly MessageRule TransferControl = new(MessageBudget.Transfer, ProtocolConstants.DefaultMessageBytes, Feature.Clipboard);
    private static readonly MessageRule KeyboardInput = new(MessageBudget.Keyboard, ProtocolConstants.DefaultMessageBytes, Feature.Keyboard);
    private static readonly MessageRule ScreenRequest = new(MessageBudget.Screen, ProtocolConstants.DefaultMessageBytes, Feature.Screen);
    private static readonly MessageRule LiveAck = new(MessageBudget.Live, ProtocolConstants.DefaultMessageBytes, Feature.Screen);
    private static readonly MessageRule PhotoRequest = new(MessageBudget.Photo, ProtocolConstants.DefaultMessageBytes, Feature.Photos);
    private static readonly MessageRule FileAnswer = new(MessageBudget.File, ProtocolConstants.DefaultMessageBytes, Feature.Files);
    private static readonly MessageRule PushSubscription = new(MessageBudget.Control, 2048, Feature.Notifications);
    private static readonly MessageRule PushRequest = new(MessageBudget.Control, ProtocolConstants.DefaultMessageBytes, Feature.Notifications);
    private static readonly MessageRule ButtonPress = new(MessageBudget.Buttons, ProtocolConstants.DefaultMessageBytes, Feature.Buttons);
    private static readonly MessageRule MediaRequest = new(MessageBudget.Media, ProtocolConstants.DefaultMessageBytes, Feature.Media);
    private static readonly MessageRule PowerRequest = new(MessageBudget.Power, ProtocolConstants.DefaultMessageBytes, Feature.Power);

    /// <summary>Rules by wire type name.</summary>
    public static IReadOnlyDictionary<string, MessageRule> ByType { get; } = new Dictionary<string, MessageRule>(StringComparer.Ordinal)
    {
        ["pair.request"] = Control,
        ["auth.request"] = Control,
        ["ping"] = Control,
        ["input.pointer.move"] = Motion,
        ["input.scroll"] = Motion,
        ["input.zoom"] = Motion,
        ["input.button"] = Control,
        ["input.drag_start"] = Control,
        ["input.release_all"] = Control,
        ["input.text"] = KeyboardInput,
        ["input.key"] = KeyboardInput,
        ["input.key_hold"] = KeyboardInput,
        ["action.run"] = KeyboardInput,
        ["transfer.text"] = TransferPart,
        ["transfer.ack"] = TransferControl,
        ["transfer.cancel"] = TransferControl,
        ["clipboard.get"] = TransferControl,
        ["screen.open"] = ScreenRequest,
        ["screen.capture"] = ScreenRequest,
        ["screen.close"] = ScreenRequest,
        ["screen.point"] = ScreenRequest,
        ["live.start"] = ScreenRequest,
        ["live.stop"] = ScreenRequest,
        ["live.key"] = ScreenRequest,
        ["live.ack"] = LiveAck,
        ["photo.offer"] = PhotoRequest,
        ["photo.cancel"] = PhotoRequest,
        ["photo.end"] = PhotoRequest,
        ["file.accept"] = FileAnswer,
        ["file.decline"] = FileAnswer,
        ["file.ack"] = FileAnswer,
        ["file.hold"] = FileAnswer,
        ["push.subscribe"] = PushSubscription,
        ["push.unsubscribe"] = PushRequest,
        ["push.test"] = PushRequest,
        ["buttons.run"] = ButtonPress,
        ["media.get"] = MediaRequest,
        ["media.control"] = MediaRequest,
        ["media.volume"] = MediaRequest,
        ["power.run"] = PowerRequest,
        ["power.cancel"] = PowerRequest,
    };

    public static string TypeOf(ClientMessage message) => message switch
    {
        PairRequestMessage => "pair.request",
        AuthRequestMessage => "auth.request",
        PingMessage => "ping",
        PointerMoveMessage => "input.pointer.move",
        ScrollMessage => "input.scroll",
        ZoomMessage => "input.zoom",
        ButtonMessage => "input.button",
        DragStartMessage => "input.drag_start",
        ReleaseAllMessage => "input.release_all",
        TextInputMessage => "input.text",
        KeyMessage => "input.key",
        KeyHoldMessage => "input.key_hold",
        ActionRunMessage => "action.run",
        TransferTextMessage => "transfer.text",
        TransferAckMessage => "transfer.ack",
        TransferCancelMessage => "transfer.cancel",
        ClipboardGetMessage => "clipboard.get",
        ScreenOpenMessage => "screen.open",
        ScreenCaptureMessage => "screen.capture",
        ScreenCloseMessage => "screen.close",
        ScreenPointMessage => "screen.point",
        LiveStartMessage => "live.start",
        LiveStopMessage => "live.stop",
        LiveAckMessage => "live.ack",
        LiveKeyMessage => "live.key",
        PhotoOfferMessage => "photo.offer",
        PhotoCancelMessage => "photo.cancel",
        PhotoEndMessage => "photo.end",
        FileAcceptMessage => "file.accept",
        FileDeclineMessage => "file.decline",
        FileAckMessage => "file.ack",
        FileHoldMessage => "file.hold",
        PushSubscribeMessage => "push.subscribe",
        PushUnsubscribeMessage => "push.unsubscribe",
        PushTestMessage => "push.test",
        ButtonsRunMessage => "buttons.run",
        MediaGetMessage => "media.get",
        MediaControlMessage => "media.control",
        MediaVolumeMessage => "media.volume",
        PowerRunMessage => "power.run",
        PowerCancelMessage => "power.cancel",
        _ => throw new ArgumentOutOfRangeException(nameof(message), message.GetType().Name, "No rule for this message type."),
    };

    public static MessageRule For(ClientMessage message) => ByType[TypeOf(message)];

    /// <summary>
    /// A feature a message needs because of a field, on top of its type's rule: <c>action.run</c> with
    /// <c>app</c> needs <see cref="Feature.Context"/> (M1.5; the fixtures' <c>context.actionRunApp</c>).
    /// </summary>
    public static Feature? FieldFeature(ClientMessage message) => message is ActionRunMessage { App: not null } ? Feature.Context : null;
}

public enum Admission
{
    Accept,

    /// <summary>Lossy message over its budget: discard it, keep the session.</summary>
    Drop,

    /// <summary>Larger than its type allows: close with 1009.</summary>
    TooLarge,

    /// <summary>Needs a feature the session does not have: close with 4009.</summary>
    FeatureUnavailable,

    /// <summary>Reliable message over its budget: close with 4008 (never drop it).</summary>
    RateLimited,
}

/// <summary>
/// Decides, per message, whether a connection accepts it: size, then feature, then budget. One per
/// connection; not thread-safe (only the receive loop calls it).
/// </summary>
public sealed class MessageGate(RateBudgets budgets, TimeProvider time)
{
    private readonly TokenBucket _motion = Bucket(budgets.Motion, time);
    private readonly TokenBucket _control = Bucket(budgets.Control, time);
    private readonly TokenBucket _keyboard = Bucket(budgets.Keyboard, time);
    private readonly TokenBucket _transfer = Bucket(budgets.Transfer, time);
    private readonly TokenBucket _screen = Bucket(budgets.Screen, time);
    private readonly TokenBucket _live = Bucket(budgets.Live, time);
    private readonly TokenBucket _photo = Bucket(budgets.Photo, time);
    private readonly TokenBucket _file = Bucket(budgets.File, time);
    private readonly TokenBucket _buttons = Bucket(budgets.Buttons, time);
    private readonly TokenBucket _media = Bucket(budgets.Media, time);
    private readonly TokenBucket _power = Bucket(budgets.Power, time);

    public Admission Admit(ClientMessage message, int sizeBytes, IReadOnlySet<Feature> granted)
    {
        var rule = MessagePolicy.For(message);
        if (sizeBytes <= rule.MaxBytes && MessagePolicy.FieldFeature(message) is { } extra && !granted.Contains(extra))
        {
            return Admission.FeatureUnavailable;
        }

        return Admit(rule, sizeBytes, granted);
    }

    public Admission Admit(MessageRule rule, int sizeBytes, IReadOnlySet<Feature> granted)
    {
        if (sizeBytes > rule.MaxBytes)
        {
            return Admission.TooLarge;
        }

        if (rule.Feature is { } feature && !granted.Contains(feature))
        {
            return Admission.FeatureUnavailable;
        }

        var bucket = rule.Budget switch
        {
            MessageBudget.Motion => _motion,
            MessageBudget.Control => _control,
            MessageBudget.Keyboard => _keyboard,
            MessageBudget.Screen => _screen,
            MessageBudget.Live => _live,
            MessageBudget.Photo => _photo,
            MessageBudget.File => _file,
            MessageBudget.Buttons => _buttons,
            MessageBudget.Media => _media,
            MessageBudget.Power => _power,
            _ => _transfer,
        };
        if (bucket.TryTake())
        {
            return Admission.Accept;
        }

        return rule.Budget == MessageBudget.Motion ? Admission.Drop : Admission.RateLimited;
    }

    private static TokenBucket Bucket(BudgetSpec spec, TimeProvider time) => new(spec.Burst, spec.PerSecond, time);
}
