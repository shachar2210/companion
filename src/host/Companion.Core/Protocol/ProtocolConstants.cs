namespace Companion.Core.Protocol;

/// <summary>
/// Wire-level constants for protocol v1. Keep in sync with
/// <c>src/shared/protocol/fixtures/protocol-v1.json</c> (the contract tests enforce this).
/// </summary>
public static class ProtocolConstants
{
    public const int Version = 1;

    /// <summary>Largest client-to-host frame read before the connection is authenticated, in UTF-8 bytes.</summary>
    public const int PreAuthFrameBytes = 1024;

    /// <summary>
    /// Largest frame read from an authenticated session, in UTF-8 bytes. Each message must also fit
    /// its own type's limit (<see cref="MessagePolicy"/>); today every type allows 1 KB.
    /// </summary>
    public const int MaxFrameBytes = 32 * 1024;

    /// <summary>The size limit of every message type that is not a transfer.</summary>
    public const int DefaultMessageBytes = 1024;

    /// <summary>Largest pointer delta per message, in pointer units.</summary>
    public const double MaxPointerDelta = 4096;

    /// <summary>Largest scroll delta per message, in wheel units (120 = one notch).</summary>
    public const double MaxScrollDelta = 12000;

    /// <summary>Largest zoom change per message, in steps.</summary>
    public const int MaxZoomSteps = 10;

    /// <summary>JavaScript's <c>Number.MAX_SAFE_INTEGER</c>; sequence numbers must stay exact on both sides.</summary>
    public const long MaxSeq = 9_007_199_254_740_991;

    /// <summary>Largest text in one transfer, in UTF-8 bytes (256 KiB). Larger content belongs to file transfer later.</summary>
    public const int MaxTransferTextBytes = 256 * 1024;

    /// <summary>
    /// Largest text in one <c>transfer.text</c> part. Senders split so that each part's JSON-escaped
    /// text is at most this many UTF-8 bytes, which also bounds the unescaped text.
    /// </summary>
    public const int PartTextBytes = 16 * 1024;

    /// <summary>Most parts in one transfer (heavily escaped text needs more than the 16 of plain text).</summary>
    public const int MaxTransferParts = 128;

    /// <summary>"Type it" limit, in UTF-16 code units; longer text goes through the clipboard.</summary>
    public const int MaxTypeChars = 2000;

    /// <summary>Transfer ids: 1 to this many characters of <c>[A-Za-z0-9_-]</c>, chosen by whoever starts the transfer.</summary>
    public const int MaxTransferIdLength = 32;

    /// <summary>A transfer waiting this long for its next part or acknowledgement is abandoned.</summary>
    public const int TransferIdleTimeoutMs = 30_000;

    /// <summary>The pairing code typed from the PC screen: this many ASCII digits.</summary>
    public const int PairingCodeDigits = 8;

    /// <summary>After this many wrong pairing codes, the ticket is withdrawn until the PC shows a new one.</summary>
    public const int MaxPairingCodeAttempts = 5;
}

/// <summary>Application-defined WebSocket close codes (RFC 6455 private range 4000-4999).</summary>
public static class CloseCodes
{
    public const int ProtocolError = 4000;
    public const int UnsupportedVersion = 4001;
    public const int AuthFailed = 4002;
    public const int PairingInvalid = 4003;
    public const int PairingDenied = 4004;
    public const int PairingTimeout = 4005;
    public const int SessionReplaced = 4006;
    public const int Revoked = 4007;
    public const int RateLimited = 4008;

    /// <summary>The message needs a feature this session was not granted (e.g. keyboard over unencrypted HTTP).</summary>
    public const int FeatureUnavailable = 4009;
}
