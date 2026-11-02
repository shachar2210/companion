using Companion.Core.Input;

namespace Companion.Core.Protocol;

/// <summary>A validated client-to-host message. Instances are produced only by <see cref="ClientMessageParser"/>.</summary>
public abstract record ClientMessage;

/// <summary>First message of an unpaired phone: redeems a single-use pairing token from the QR code.</summary>
public sealed record PairRequestMessage(string Token, string DeviceName) : ClientMessage
{
    public override string ToString() => $"PairRequest {{ DeviceName = {DeviceName}, Token = *** }}";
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

public sealed record ReleaseAllMessage(long Seq) : InputMessage(Seq)
{
    public override bool IsLossy => false;
}
