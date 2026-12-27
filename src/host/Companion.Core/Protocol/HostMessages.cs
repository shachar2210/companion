using System.Text.Json.Serialization;
using Companion.Core.Screen;

namespace Companion.Core.Protocol;

/// <summary>A host-to-client message. Serialize with <see cref="HostMessageJsonContext"/>.</summary>
public abstract record HostMessage(
    [property: JsonPropertyName("type"), JsonPropertyOrder(-1)] string Type)
{
    [JsonPropertyName("v")]
    [JsonPropertyOrder(-2)]
    public int Version => ProtocolConstants.Version;
}

/// <summary>Pairing token accepted; the user must approve on the PC and compare <paramref name="Code"/>.</summary>
public sealed record PairPendingMessage(string Code, int ExpiresInMs) : HostMessage("pair.pending");

/// <summary>Pairing approved. The phone stores this credential and uses it for <c>auth.request</c>.</summary>
public sealed record PairApprovedMessage(string DeviceId, string Secret) : HostMessage("pair.approved")
{
    public override string ToString() => $"PairApproved {{ DeviceId = {DeviceId}, Secret = *** }}";
}

/// <summary>
/// The connection is authenticated and owns input. The client may now send input messages.
/// <paramref name="Secure"/> is true when the session runs over TLS; <paramref name="Features"/> lists the
/// optional features the host granted (wire names, see <see cref="FeaturePolicy"/>).
/// </summary>
public sealed record SessionReadyMessage(
    string SessionId, string HostName, int HeartbeatIntervalMs, int IdleTimeoutMs, bool Secure, IReadOnlyList<string> Features)
    : HostMessage("session.ready");

/// <summary>
/// Heartbeat reply with host-side timing for diagnostics. <paramref name="ReceivedAt"/> and
/// <paramref name="SentAt"/> are host monotonic milliseconds (only differences are meaningful); the
/// maxima cover the time since the previous pong on this connection.
/// </summary>
/// <param name="T">The client's ping timestamp, echoed.</param>
/// <param name="ReceivedAt">When the host received the ping.</param>
/// <param name="SentAt">When the host sent this pong.</param>
/// <param name="MaxGapMs">Longest silence between two messages from this client.</param>
/// <param name="MaxStallMs">Longest host scheduling stall (GC pauses, CPU starvation).</param>
/// <param name="MaxInputMs">Slowest OS input call (SendInput) made for this client.</param>
public sealed record PongMessage(double T, double ReceivedAt, double SentAt, double MaxGapMs, double MaxStallMs, double MaxInputMs)
    : HostMessage("pong");

/// <summary>The host received part <paramref name="Part"/> of the phone's transfer; the phone may send the next one.</summary>
public sealed record HostTransferAckMessage(string Id, int Part) : HostMessage("transfer.ack");

/// <summary>
/// The outcome of a transfer. For text from the phone it follows delivery; for the PC clipboard it
/// is sent only on failure (the parts themselves are the success). <paramref name="Error"/> and
/// <paramref name="Warning"/> are codes from <see cref="TransferErrors"/>, never free text.
/// </summary>
/// <param name="Bytes">For <c>too_large</c>: the size that was refused, in UTF-8 bytes (a lower bound when the text was not read).</param>
public sealed record TransferResultMessage(
    string Id,
    bool Ok,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Error = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Warning = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? Bytes = null) : HostMessage("transfer.result");

/// <summary>
/// Keyboard input <paramref name="Seq"/> was not typed (<c>input.refused</c>), with a code from
/// <see cref="Companion.Core.Keyboard.KeyboardErrors"/>. The PC's text may no longer match the phone's, so
/// the phone starts its text over in a new context. Never carries the text or the key.
/// </summary>
public sealed record InputRefusedMessage(long Seq, string Error) : HostMessage("input.refused");

/// <summary>
/// Keyboard input <paramref name="Seq"/> was applied (<c>input.ack</c>). The host answers every keyboard
/// message exactly once, in order: this, or <see cref="InputRefusedMessage"/>.
/// </summary>
public sealed record InputAckMessage(long Seq) : HostMessage("input.ack");

/// <summary>
/// The known app in front on the PC (M1.5, <c>context.app</c>): one of the fixtures' <c>context.apps</c>, or null
/// for anything else. Only sessions with the <c>context</c> feature get it: once after <c>session.ready</c>, then
/// when the app in front settles on another. Never a window title, document, path or URL.
/// </summary>
/// <param name="App">The app id, or null (no known app in front).</param>
/// <param name="AppVersion">For Ableton Live, its major version when the program name says it (wire name <c>version</c>).</param>
public sealed record ContextAppMessage(
    string? App,
    [property: JsonPropertyName("version"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? AppVersion = null) : HostMessage("context.app");

/// <summary>
/// M2.1: whether the owner allows Screen Preview on the PC right now (<c>screen.state</c>), and the PC's displays (only
/// while allowed). Sent in answer to <c>screen.open</c>, then whenever the owner turns the switch on or off while the
/// preview is open. Phones that never opened the preview never get it.
/// </summary>
public sealed record ScreenStateMessage(bool Enabled, IReadOnlyList<DisplayInfo> Displays) : HostMessage("screen.state");

/// <summary>
/// M2.1: a picture follows (<c>screen.frame</c>): exactly <paramref name="Parts"/> binary WebSocket messages, in order,
/// together <paramref name="Bytes"/> bytes of <paramref name="Format"/> (JPEG). Other text messages may arrive between
/// the parts; a <c>screen.refused</c> with the same id ends the picture early (its parts are discarded).
/// </summary>
/// <param name="Width">The picture's width in pixels (the display's, or less when it was scaled down).</param>
public sealed record ScreenFrameMessage(int Id, int Display, int Width, int Height, string Format, int Bytes, int Parts, IReadOnlyList<DisplayInfo> Displays)
    : HostMessage("screen.frame");

/// <summary>M2.1: no picture for capture <paramref name="Id"/> (<c>screen.refused</c>); <paramref name="Error"/> is a code from <see cref="ScreenProtocol.Errors"/>.</summary>
public sealed record ScreenRefusedMessage(int Id, string Error) : HostMessage("screen.refused");

/// <summary>M2.1: the pointer is where <c>screen.point</c> <paramref name="Id"/> asked (<c>screen.pointed</c>). Nothing was clicked.</summary>
public sealed record ScreenPointedMessage(int Id) : HostMessage("screen.pointed");

/// <summary>
/// M2.1: the pointer wasn't moved for <c>screen.point</c> <paramref name="Id"/> (<c>screen.point_refused</c>);
/// <paramref name="Error"/> is a code from <see cref="ScreenProtocol.PointErrors"/>.
/// </summary>
public sealed record ScreenPointRefusedMessage(int Id, string Error) : HostMessage("screen.point_refused");

/// <summary>
/// M2.2: Live video's state (<c>live.state</c>): <c>running</c> (frames follow, of <paramref name="Width"/> ×
/// <paramref name="Height"/>), <c>paused</c> (the PC is locked; it resumes by itself) or <c>stopped</c>, with a
/// <paramref name="Reason"/> from <see cref="LiveProtocol.Reasons"/> when paused or stopped. <paramref name="Encoder"/>:
/// the encoder and capture in use, for diagnostics.
/// </summary>
public sealed record LiveStateMessage(
    string State,
    int Display,
    int Width,
    int Height,
    string Quality,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Encoder = null) : HostMessage("live.state");

/// <summary>
/// M2.2: one live frame follows (<c>live.frame</c>): exactly <paramref name="Parts"/> binary messages, together
/// <paramref name="Bytes"/> bytes of one H.264 access unit (Annex B). <paramref name="Key"/>: an IDR frame with its SPS
/// and PPS, where a decoder can start. Text messages may arrive between the parts; still pictures never do.
/// </summary>
public sealed record LiveFrameMessage(int Seq, bool Key, int Bytes, int Parts) : HostMessage("live.frame");

/// <summary>
/// M2.2: Live video's numbers over the last couple of seconds (<c>live.stats</c>), for the phone's diagnostics: frames a
/// second sent, the bit rate, the PC's capture and encode time per frame, the round trip until the phone decoded a frame,
/// and the frames skipped because the phone hadn't caught up.
/// </summary>
public sealed record LiveStatsMessage(double Fps, int Kbps, double CaptureMs, double EncodeMs, double RttMs, int Skipped) : HostMessage("live.stats");

/// <summary>
/// M2.3: whether the owner lets the PC take photos right now (<c>photo.state</c>): once after <c>session.ready</c> to a
/// session with the <c>photos</c> feature, then whenever the owner changes it. <paramref name="Videos"/> (M2.4): true from
/// a PC that takes videos too (absent from older ones).
/// </summary>
public sealed record PhotoStateMessage(
    bool Enabled,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Videos = null) : HostMessage("photo.state");

/// <summary>
/// M2.3: send photo <paramref name="Id"/> now (<c>photo.accept</c>): its parts follow as binary messages. M2.4:
/// <paramref name="Key"/> resumes this upload in a later session if this one ends; <paramref name="From"/> is where to go
/// on when the PC already has part of it (absent: from the start).
/// </summary>
public sealed record PhotoAcceptMessage(
    int Id,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Key = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? From = null) : HostMessage("photo.accept")
{
    public override string ToString() => $"PhotoAccept {{ Id = {Id}, Key = {(Key is null ? "none" : "***")}, From = {From} }}";
}

/// <summary>
/// M2.3: part <paramref name="Part"/> of photo <paramref name="Id"/> arrived (<c>photo.ack</c>), counted from the start of
/// the file (offset / part size), also when an upload resumed (M2.4).
/// </summary>
public sealed record PhotoAckMessage(int Id, int Part) : HostMessage("photo.ack");

/// <summary>
/// M2.3: photo <paramref name="Id"/> was saved (<paramref name="Ok"/>, with the <paramref name="Format"/> its bytes are) or
/// not (<paramref name="Error"/>, a code from <see cref="Companion.Core.Photos.PhotoProtocol.Errors"/>). Never a file name
/// or a path.
/// </summary>
public sealed record PhotoResultMessage(
    int Id,
    bool Ok,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Error = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Format = null) : HostMessage("photo.result");

/// <summary>
/// M2.3: the owner's send <paramref name="Batch"/> is over on the PC too (<c>photo.done</c>): <paramref name="Saved"/>
/// photos of it were saved, and <paramref name="Shown"/> says what the PC did (a code from
/// <see cref="Companion.Core.Photos.PhotoProtocol.Shown"/>).
/// </summary>
public sealed record PhotoDoneMessage(int Batch, int Saved, string Shown) : HostMessage("photo.done");

/// <summary>
/// M2.4: the PC offers item <paramref name="Id"/> the owner sends to the phone (<c>file.offer</c>): its name (no path),
/// <paramref name="Kind"/> (<c>photo</c>, <c>video</c>, <c>file</c>), the type the PC derives from its extension and its
/// size. The name never reaches a log: <see cref="ToString"/> leaves it out.
/// </summary>
public sealed record FileOfferMessage(int Id, string Name, string Kind, string Mime, long Bytes) : HostMessage("file.offer")
{
    public override string ToString() => $"FileOffer {{ Id = {Id}, Name = ***, Kind = {Kind}, Mime = {Mime}, Bytes = {Bytes} }}";
}

/// <summary>
/// M2.4: a chunk of item <paramref name="Id"/> (<c>file.data</c>): <paramref name="Bytes"/> bytes from
/// <paramref name="Offset"/>, in the <paramref name="Parts"/> binary messages that follow.
/// </summary>
public sealed record FileDataMessage(int Id, long Offset, int Bytes, int Parts) : HostMessage("file.data");

/// <summary>M2.4: the PC stopped item <paramref name="Id"/> on its way (<c>file.cancel</c>); <paramref name="Error"/> says why.</summary>
public sealed record FileCancelMessage(int Id, string Error) : HostMessage("file.cancel");

/// <summary>
/// M2.4: notifications for this device (<c>push.state</c>): the PC's VAPID public key to subscribe with, whether the PC
/// holds a subscription for this device, and why it refused one (<paramref name="Error"/>).
/// </summary>
public sealed record PushStateMessage(
    string Key,
    bool Subscribed,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Error = null) : HostMessage("push.state");

/// <summary>
/// M2.5: one of the owner's buttons as the phone shows it: its label, kind and color, its icon (an id from the shared icon set)
/// or an app's own icon (a PNG in base64) and, for keys, the shortcut it presses. Never the path, web address or text it uses.
/// </summary>
public sealed record ButtonInfo(
    string Id,
    string Label,
    string Kind,
    string Color,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Icon = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Image = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Hint = null)
{
    public override string ToString() => $"ButtonInfo {{ Id = {Id}, Kind = {Kind} }}";
}

/// <summary>M2.5: the owner's buttons, in their order (<c>buttons.state</c>); sent after session.ready and whenever they change.</summary>
public sealed record ButtonsStateMessage(IReadOnlyList<ButtonInfo> Buttons) : HostMessage("buttons.state")
{
    public override string ToString() => $"ButtonsState {{ {Buttons.Count} button(s) }}";
}

/// <summary>M2.5: press <paramref name="Req"/> of button <paramref name="Id"/> happened (<paramref name="Ok"/>) or not (<paramref name="Error"/>).</summary>
public sealed record ButtonsResultMessage(
    int Req,
    string Id,
    bool Ok,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Error = null) : HostMessage("buttons.result");

/// <summary>M2.5: what plays on the PC, for the phone's Now Playing (titles never reach a log: <see cref="ToString"/>).</summary>
public sealed record MediaSessionInfo(
    string Title,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Artist,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Album,
    string Status,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? PositionMs,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? DurationMs,
    bool CanPlay,
    bool CanPause,
    bool CanNext,
    bool CanPrevious,
    bool CanSeek,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Art = null)
{
    public override string ToString() => $"MediaSessionInfo {{ Status = {Status}, Title = ***, Art = {Art ?? "none"} }}";
}

/// <summary>M2.5: the PC's output volume, 0 to 100, and its mute.</summary>
public sealed record MediaVolumeInfo(int Level, bool Muted);

/// <summary>
/// M2.5: what plays and the volume (<c>media.state</c>), the answer to every media request. Both null with
/// <paramref name="Error"/> <c>disabled</c> when the owner's switch is off.
/// </summary>
public sealed record MediaStateMessage(
    MediaSessionInfo? Session,
    MediaVolumeInfo? Volume,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Error = null) : HostMessage("media.state");

/// <summary>M2.5: artwork <paramref name="Id"/> (<c>media.art</c>), a JPEG in base64, sent once per session before the state that names it.</summary>
public sealed record MediaArtMessage(string Id, string Mime, string Data) : HostMessage("media.art")
{
    public override string ToString() => $"MediaArt {{ Id = {Id}, {Data.Length} characters }}";
}

/// <summary>M2.5: a restart or shutdown Windows counts down: which, and how long is left.</summary>
public sealed record PowerPendingInfo(string Action, int RemainingMs);

/// <summary>
/// M2.5: what the phone may do to this PC's power right now (<c>power.state</c>): whether the owner allows it, the actions this
/// PC offers, and a restart or shutdown on its way.
/// </summary>
public sealed record PowerStateMessage(
    bool Enabled,
    IReadOnlyList<string> Actions,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PowerPendingInfo? Pending = null) : HostMessage("power.state");

/// <summary>M2.5: the answer to <c>power.run</c> or <c>power.cancel</c> (<paramref name="Action"/> is what was asked).</summary>
public sealed record PowerResultMessage(
    string Action,
    bool Ok,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Error = null) : HostMessage("power.result");

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(PairPendingMessage))]
[JsonSerializable(typeof(PairApprovedMessage))]
[JsonSerializable(typeof(SessionReadyMessage))]
[JsonSerializable(typeof(PongMessage))]
[JsonSerializable(typeof(HostTransferAckMessage))]
[JsonSerializable(typeof(TransferResultMessage))]
[JsonSerializable(typeof(InputRefusedMessage))]
[JsonSerializable(typeof(InputAckMessage))]
[JsonSerializable(typeof(ContextAppMessage))]
[JsonSerializable(typeof(ScreenStateMessage))]
[JsonSerializable(typeof(ScreenFrameMessage))]
[JsonSerializable(typeof(ScreenRefusedMessage))]
[JsonSerializable(typeof(ScreenPointedMessage))]
[JsonSerializable(typeof(ScreenPointRefusedMessage))]
[JsonSerializable(typeof(LiveStateMessage))]
[JsonSerializable(typeof(LiveFrameMessage))]
[JsonSerializable(typeof(LiveStatsMessage))]
[JsonSerializable(typeof(PhotoStateMessage))]
[JsonSerializable(typeof(PhotoAcceptMessage))]
[JsonSerializable(typeof(PhotoAckMessage))]
[JsonSerializable(typeof(PhotoResultMessage))]
[JsonSerializable(typeof(PhotoDoneMessage))]
[JsonSerializable(typeof(FileOfferMessage))]
[JsonSerializable(typeof(FileDataMessage))]
[JsonSerializable(typeof(FileCancelMessage))]
[JsonSerializable(typeof(PushStateMessage))]
[JsonSerializable(typeof(ButtonsStateMessage))]
[JsonSerializable(typeof(ButtonsResultMessage))]
[JsonSerializable(typeof(MediaStateMessage))]
[JsonSerializable(typeof(MediaArtMessage))]
[JsonSerializable(typeof(PowerStateMessage))]
[JsonSerializable(typeof(PowerResultMessage))]
public sealed partial class HostMessageJsonContext : JsonSerializerContext;
