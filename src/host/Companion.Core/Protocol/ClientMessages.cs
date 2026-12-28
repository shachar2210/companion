using Companion.Core.Actions;
using Companion.Core.Input;
using Companion.Core.Keyboard;
using Companion.Core.Screen;

namespace Companion.Core.Protocol;

/// <summary>A validated client-to-host message. Instances are produced only by <see cref="ClientMessageParser"/>.</summary>
public abstract record ClientMessage;

/// <summary>The client's earlier credential, presented so that pairing again replaces its device record.</summary>
public sealed record DeviceProof(string DeviceId, string Secret)
{
    public override string ToString() => $"DeviceProof {{ DeviceId = {DeviceId}, Secret = *** }}";
}

/// <summary>
/// First message of an unpaired phone: redeems the current single-use pairing ticket, either by its
/// token (<paramref name="Token"/>, from the QR code) or by the code shown on the PC
/// (<paramref name="Code"/>, typed). Exactly one of the two is set. <paramref name="Replaces"/> optionally
/// proves the client's earlier credential, which the new one replaces on approval.
/// </summary>
public sealed record PairRequestMessage(string? Token, string? Code, string DeviceName, DeviceProof? Replaces = null) : ClientMessage
{
    public PairRequestMessage(string token, string deviceName)
        : this(token, null, deviceName)
    {
    }

    public override string ToString() =>
        $"PairRequest {{ DeviceName = {DeviceName}, {(Token is null ? "Code" : "Token")} = ***{(Replaces is null ? string.Empty : ", Replaces = ***")} }}";
}

/// <summary>First message of a paired phone: presents the device credential issued at pairing.</summary>
public sealed record AuthRequestMessage(string DeviceId, string Secret) : ClientMessage
{
    public override string ToString() => $"AuthRequest {{ DeviceId = {DeviceId}, Secret = *** }}";
}

/// <summary>Heartbeat. <paramref name="T"/> is an opaque client timestamp echoed back in the pong.</summary>
public sealed record PingMessage(double T) : ClientMessage;

/// <summary>
/// Input carries a per-connection sequence number that must strictly increase. Lossy messages
/// (motion, scroll) may be dropped under load; reliable ones (buttons, release) never are.
/// </summary>
public abstract record InputMessage(long Seq) : ClientMessage
{
    public abstract bool IsLossy { get; }
}

public sealed record PointerMoveMessage(long Seq, double Dx, double Dy) : InputMessage(Seq)
{
    public override bool IsLossy => true;
}

public sealed record ButtonMessage(long Seq, MouseButton Button, ButtonState State) : InputMessage(Seq)
{
    public override bool IsLossy => false;
}

/// <summary>Wheel motion in wheel units (120 = one notch). Positive <c>Dy</c> scrolls down, positive <c>Dx</c> scrolls right.</summary>
public sealed record ScrollMessage(long Seq, double Dx, double Dy) : InputMessage(Seq)
{
    public override bool IsLossy => true;
}

/// <summary>
/// Press the left button to start a gesture drag that will move roughly along (<paramref name="Dx"/>,
/// <paramref name="Dy"/>). The host may place the press slightly away from the pointer so it does not
/// combine with a click just before it into a double click. Released with a normal button "up".
/// </summary>
public sealed record DragStartMessage(long Seq, double Dx, double Dy) : InputMessage(Seq)
{
    public override bool IsLossy => false;
}

/// <summary>Zoom by whole steps (from a pinch): positive zooms in. Lossy, like scrolling.</summary>
public sealed record ZoomMessage(long Seq, int Steps) : InputMessage(Seq)
{
    public override bool IsLossy => true;
}

/// <summary>Releases every mouse button and held modifier (the phone lost focus, or the user asked).</summary>
public sealed record ReleaseAllMessage(long Seq) : InputMessage(Seq)
{
    public override bool IsLossy => false;
}

/// <summary>
/// Text from the phone's keyboard (<c>input.text</c>): press Backspace <paramref name="Back"/> times,
/// then type <paramref name="Text"/> as Unicode characters whatever the PC's layout (line feed presses
/// Enter, tab presses Tab). Reliable and ordered with all other input. Never logged: the text is redacted.
/// </summary>
/// <summary>
/// Backspace <see cref="Back"/> times, then type <see cref="Text"/>, within the phone's edit context
/// <see cref="Ctx"/>: the host refuses edits of a context that is closed or whose target changed.
/// </summary>
public sealed record TextInputMessage(long Seq, int Ctx, int Back, string Text) : InputMessage(Seq)
{
    public override bool IsLossy => false;

    public override string ToString() => $"TextInput {{ Seq = {Seq}, Ctx = {Ctx}, Back = {Back}, Text = *** ({Text.Length} chars) }}";
}

/// <summary>
/// One key with <paramref name="Modifiers"/> held around it, pressed <paramref name="Repeat"/> times as one
/// atomic batch (<c>input.key</c>), so no modifier stays down afterwards. Key names stay out of logs.
/// </summary>
public sealed record KeyMessage(long Seq, Key Key, Modifiers Modifiers, int Repeat) : InputMessage(Seq)
{
    public override bool IsLossy => false;

    public override string ToString() => $"Key {{ Seq = {Seq}, Key = ***, Repeat = {Repeat} }}";
}

/// <summary>
/// Holds one modifier down across messages, or releases it (<c>input.key_hold</c>): the Alt+Tab
/// switcher, Ctrl+click. Tracked by the input lease and released at every session end, like a mouse button.
/// </summary>
public sealed record KeyHoldMessage(long Seq, Modifiers Modifier, ButtonState State) : InputMessage(Seq)
{
    public override bool IsLossy => false;

    public override string ToString() => $"KeyHold {{ Seq = {Seq}, Modifier = ***, State = {State} }}";
}

/// <summary>Runs a typed action from the closed set (<c>action.run</c>); see <see cref="ActionDefinition"/>.</summary>
/// <summary>
/// <c>action.run</c>: a typed action. With <paramref name="App"/> (M1.5, one of the known apps) it runs only
/// while that app is in front on the PC, and the session needs the <c>context</c> feature too.
/// </summary>
public sealed record ActionRunMessage(long Seq, ActionDefinition Action, string? App = null) : InputMessage(Seq)
{
    public override bool IsLossy => false;
}

/// <summary>What the PC does with text from the phone once all of it has arrived.</summary>
public enum TransferDelivery
{
    /// <summary>Put it on the PC clipboard.</summary>
    Clipboard,

    /// <summary>Put it on the PC clipboard, then press Ctrl+V in the focused app (the text stays on the clipboard).</summary>
    Paste,

    /// <summary>Type it into the focused app as Unicode characters, without touching the clipboard.</summary>
    Type,

    /// <summary>
    /// Development only (the S2 keyboard lab): save a lab recording as a file on the PC. Accepted only
    /// when the host runs with <c>--keyboard-lab</c>; never touches the clipboard or input.
    /// </summary>
    Lab,
}

/// <summary>
/// One part of text from the phone (<c>transfer.text</c>). Parts arrive in order, one at a time: the
/// phone sends the next part only after the host acknowledged this one. Never logged: the text is redacted.
/// </summary>
public sealed record TransferTextMessage(string Id, TransferDelivery Deliver, int Part, int Parts, string Text) : ClientMessage
{
    public override string ToString() => $"TransferText {{ Id = {Id}, Deliver = {Deliver}, Part = {Part}/{Parts}, Text = *** ({Text.Length} chars) }}";
}

/// <summary>The phone received part <paramref name="Part"/> of a transfer from the PC (<c>transfer.ack</c>).</summary>
public sealed record TransferAckMessage(string Id, int Part) : ClientMessage;

/// <summary>Abandons a transfer in either direction (<c>transfer.cancel</c>). Nothing partial is delivered.</summary>
public sealed record TransferCancelMessage(string Id) : ClientMessage;

/// <summary>Asks for the PC clipboard's text (<c>clipboard.get</c>): only ever on an explicit tap on the phone.</summary>
public sealed record ClipboardGetMessage(string Id) : ClientMessage;

/// <summary>
/// M2.1: the phone opened Screen Preview (<c>screen.open</c>). From now until <see cref="ScreenCloseMessage"/> or the
/// session's end, the PC shows that this phone is viewing its screen (while the owner allows it). The host answers
/// with <c>screen.state</c>.
/// </summary>
public sealed record ScreenOpenMessage : ClientMessage;

/// <summary>
/// M2.1: asks for one picture of display <paramref name="Display"/> (<c>screen.capture</c>), only while the preview is
/// open. <paramref name="Id"/> is the phone's own counter: the answer (<c>screen.frame</c> or <c>screen.refused</c>)
/// carries it, so a late answer to an older request is recognized and dropped. <paramref name="Quality"/> (optional,
/// default <see cref="ScreenQuality.Preview"/>): <see cref="ScreenQuality.Full"/> for a picture the owner asked for.
/// </summary>
public sealed record ScreenCaptureMessage(int Id, int Display, ScreenQuality Quality = ScreenQuality.Preview) : ClientMessage;

/// <summary>M2.1: the phone closed Screen Preview (<c>screen.close</c>); a picture still on its way is stopped.</summary>
public sealed record ScreenCloseMessage : ClientMessage;

/// <summary>What a tap on the picture does (<c>screen.point</c> <c>action</c>).</summary>
public enum PointAction
{
    /// <summary>Only moves the pointer there (a long press: hover).</summary>
    Move,

    /// <summary>Moves the pointer there and clicks the left button (a tap).</summary>
    Click,

    /// <summary>
    /// M2.2: moves the pointer there and double-clicks the left button (a double tap): both clicks at the same pixel,
    /// under one hold of the input lock, so Windows always sees a double click and nothing comes between.
    /// </summary>
    DoubleClick,
}

/// <summary>
/// M2.1/M2.2: act where the owner tapped a picture (<c>screen.point</c>): at (<paramref name="X"/>, <paramref name="Y"/>),
/// fractions of the picture's width and height in [0, 1). The picture is either a still one (<paramref name="Frame"/>, a
/// <c>screen.frame</c> id) or a Live frame (<paramref name="Live"/>, a <c>live.frame</c> seq): exactly one. The host
/// checks the picture itself (sent by this session, fresh, the display unchanged, not locked; for a click also the window
/// under the point unchanged) and maps the point to the display as it was captured. <paramref name="Id"/> is the phone's
/// own counter, echoed in the answer (<c>screen.pointed</c> or <c>screen.point_refused</c>).
/// </summary>
public sealed record ScreenPointMessage(int Id, int? Frame, int? Live, double X, double Y, PointAction Action = PointAction.Move) : ClientMessage;

/// <summary>
/// M2.2: start Live video of display <paramref name="Display"/> at <paramref name="Quality"/> (<c>live.start</c>), only
/// while the preview is open and the owner allows it. Starting again changes the display or quality.
/// </summary>
public sealed record LiveStartMessage(int Display, LiveQuality Quality) : ClientMessage;

/// <summary>M2.2: stop Live video (<c>live.stop</c>). Closing the preview or the session stops it too.</summary>
public sealed record LiveStopMessage : ClientMessage;

/// <summary>M2.2: the phone decoded every live frame up to <paramref name="Seq"/> (<c>live.ack</c>): the PC's flow control.</summary>
public sealed record LiveAckMessage(int Seq) : ClientMessage;

/// <summary>M2.2: the phone needs a key frame (<c>live.key</c>): its decoder started over or lost its place.</summary>
public sealed record LiveKeyMessage : ClientMessage;

/// <summary>
/// M2.3: the phone offers a photo (M2.4: or a video) of <paramref name="Bytes"/> bytes (<c>photo.offer</c>), as part of the
/// owner's send <paramref name="Batch"/>. <paramref name="Id"/> is the phone's own counter, strictly increasing in a
/// session. Nothing of the file comes along (no name, no type): the PC answers <c>photo.accept</c> or <c>photo.result</c>,
/// and only after an accept does the phone send the bytes, as binary messages. <paramref name="Resume"/> (M2.4) is the key
/// of an upload a lost connection interrupted, from an earlier <c>photo.accept</c> to this device.
/// </summary>
public sealed record PhotoOfferMessage(int Id, int Batch, long Bytes, string? Resume = null) : ClientMessage
{
    public override string ToString() => $"PhotoOffer {{ Id = {Id}, Batch = {Batch}, Bytes = {Bytes}, Resume = {(Resume is null ? "none" : "***")} }}";
}

/// <summary>M2.3: abandon photo <paramref name="Id"/> while it arrives (<c>photo.cancel</c>); nothing partial is written.</summary>
public sealed record PhotoCancelMessage(int Id) : ClientMessage;

/// <summary>M2.3: the owner's send <paramref name="Batch"/> is over (<c>photo.end</c>): the PC shows what it saved, as the owner chose.</summary>
public sealed record PhotoEndMessage(int Batch) : ClientMessage;

/// <summary>
/// M2.4: the phone takes item <paramref name="Id"/> the PC offered (<c>file.accept</c>), from byte <paramref name="From"/>
/// (what it still holds of an interrupted delivery; 0 for all of it).
/// </summary>
public sealed record FileAcceptMessage(int Id, long From) : ClientMessage;

/// <summary>M2.4: the phone doesn't take item <paramref name="Id"/> (<c>file.decline</c>); <paramref name="Error"/> says why.</summary>
public sealed record FileDeclineMessage(int Id, string Error) : ClientMessage;

/// <summary>M2.4: the phone now holds <paramref name="Offset"/> bytes of item <paramref name="Id"/> (<c>file.ack</c>, one per chunk).</summary>
public sealed record FileAckMessage(int Id, long Offset) : ClientMessage;

/// <summary>
/// M2.6: while <paramref name="Hold"/>, the phone takes nothing new (<c>file.hold</c>): Companion stays connected in the background
/// for its Lock Screen controls, where nobody would see a file arrive. What waits is announced by a notification instead.
/// </summary>
public sealed record FileHoldMessage(bool Hold) : ClientMessage;

/// <summary>
/// M2.4: this device's Web Push subscription (<c>push.subscribe</c>): where its notifications go and the keys that encrypt
/// them for it alone. Kept on the PC for this device only; never logged.
/// </summary>
public sealed record PushSubscribeMessage(string Endpoint, string P256dh, string Auth) : ClientMessage
{
    public override string ToString() => "PushSubscribe { Endpoint = ***, P256dh = ***, Auth = *** }";
}

/// <summary>M2.4: forget this device's subscription (<c>push.unsubscribe</c>).</summary>
public sealed record PushUnsubscribeMessage : ClientMessage;

/// <summary>M2.4: send this device one notification now (<c>push.test</c>), at most every 30 seconds.</summary>
public sealed record PushTestMessage : ClientMessage;

/// <summary>
/// M2.5: press the owner's button <paramref name="Id"/> (<c>buttons.run</c>); <paramref name="Req"/> numbers the press for its
/// answer (<c>buttons.result</c>). Only the id: what the button does is kept on the PC.
/// </summary>
public sealed record ButtonsRunMessage(string Id, int Req) : ClientMessage;

/// <summary>
/// M2.5: what plays on the PC and its volume, please (<c>media.get</c>), while the phone's Media page is open or its Lock Screen
/// controls run (M2.6).
/// </summary>
public sealed record MediaGetMessage : ClientMessage;

/// <summary>M2.5: ask the app that plays to do <paramref name="Action"/> (<c>media.control</c>); a seek carries <paramref name="PositionMs"/>.</summary>
public sealed record MediaControlMessage(Companion.Core.Media.MediaAction Action, long? PositionMs) : ClientMessage;

/// <summary>M2.5: set the PC's volume (0 to 100), its mute, or both (<c>media.volume</c>).</summary>
public sealed record MediaVolumeMessage(int? Level, bool? Muted) : ClientMessage;

/// <summary>M2.5: lock, screen off, sleep, hibernate, restart or shut down the PC (<c>power.run</c>).</summary>
public sealed record PowerRunMessage(Companion.Core.Power.PowerAction Action) : ClientMessage;

/// <summary>M2.5: stop a restart or shutdown that is counting down (<c>power.cancel</c>).</summary>
public sealed record PowerCancelMessage : ClientMessage;
