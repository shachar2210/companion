using System.Buffers.Text;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Companion.Core.Notifications;
using Companion.Core.Pairing;

namespace Companion.Host;

/// <summary>One Web Push request (M2.4): the endpoint, the VAPID authorization, and the encrypted body.</summary>
/// <param name="Ttl">How long the push service may keep it, in seconds, when the phone is unreachable.</param>
/// <param name="Urgency"><c>normal</c> or <c>high</c>.</param>
/// <remarks>
/// No <c>Topic</c> since alpha.8: every notification is its own (see <see cref="PushNotice.Tag"/>), so there is nothing for
/// the push service to collapse. On the owner's iPhone (2026-12-27) the tests showed and the notices that something waits
/// never did, though Apple took both: this takes away one of the ways they differed.
/// </remarks>
public sealed record PushRequest(string Endpoint, string Authorization, int Ttl, string Urgency, byte[] Body)
{
    public override string ToString() => $"PushRequest {{ Endpoint = ***, Ttl = {Ttl}, Urgency = {Urgency}, Body = {Body.Length} bytes }}";
}

/// <summary>What the push service answered: the HTTP status (0: it couldn't be reached) and its reason code, if it gave one.</summary>
public sealed record PushDelivery(int Status, string? Reason)
{
    public bool Delivered => Status is >= 200 and < 300;

    /// <summary>The subscription is gone for good (the phone turned notifications off, or it expired).</summary>
    public bool Gone => Status is 404 or 410;
}

/// <summary>How the PC posts to push services (M2.4). Tests and the dry run use stand-ins: no test reaches a real one.</summary>
public interface IPushTransport
{
    Task<PushDelivery> SendAsync(PushRequest request, CancellationToken cancellationToken);
}

/// <summary>Posts to the push service over HTTPS. Its reason codes (Apple's: <c>BadJwtToken</c>, …) are kept only when short and plain.</summary>
public sealed partial class HttpPushTransport(HttpClient http) : IPushTransport
{
    /// <summary>The most of an answer the PC reads (push services answer with a few bytes; an error body is a short JSON).</summary>
    internal const int MaxAnswerBytes = 64 * 1024;

    /// <summary>
    /// The client for push services: never follows a redirect (the PC posts only to the endpoint it checked against the
    /// allowlist, so an answer can't send it, or the notification, anywhere else), reads at most <see cref="MaxAnswerBytes"/>
    /// of an answer, and gives up after 20 seconds.
    /// </summary>
    public static HttpClient CreateClient() =>
        new(Handler(), disposeHandler: true) { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = MaxAnswerBytes };

    internal static SocketsHttpHandler Handler() => new()
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = System.Net.DecompressionMethods.None,
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
    };

    public async Task<PushDelivery> SendAsync(PushRequest request, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, request.Endpoint) { Content = new ByteArrayContent(request.Body) };
        message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        message.Content.Headers.ContentEncoding.Add("aes128gcm");
        message.Headers.TryAddWithoutValidation("Authorization", request.Authorization);
        message.Headers.TryAddWithoutValidation("TTL", request.Ttl.ToString(System.Globalization.CultureInfo.InvariantCulture));
        message.Headers.TryAddWithoutValidation("Urgency", request.Urgency);
        try
        {
            using var response = await http.SendAsync(message, cancellationToken);
            string? reason = null;
            if (!response.IsSuccessStatusCode)
            {
                var text = await response.Content.ReadAsStringAsync(cancellationToken);
                reason = Reason(text);
            }

            return new PushDelivery((int)response.StatusCode, reason);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            return new PushDelivery(0, null);
        }
    }

    /// <summary>A reason code from a JSON body (<c>{"reason":"BadJwtToken"}</c>), only when it is a short plain word.</summary>
    internal static string? Reason(string body)
    {
        if (body.Length is 0 or > 4096)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("reason", out var reason)
                && reason.ValueKind == JsonValueKind.String
                && reason.GetString() is { } word
                && PlainWord().IsMatch(word)
                ? word
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    [GeneratedRegex("^[A-Za-z]{1,40}$")]
    private static partial Regex PlainWord();
}

/// <summary>The dry run's transport: says it would notify, reaches nothing.</summary>
internal sealed class DryRunPushTransport(Action<string> info) : IPushTransport
{
    public Task<PushDelivery> SendAsync(PushRequest request, CancellationToken cancellationToken)
    {
        info("[dry-run] would send a notification to the phone's push service");
        return Task.FromResult(new PushDelivery(201, null));
    }
}

/// <summary>What a notification says (M2.4): words for the lock screen, never a file name.</summary>
/// <param name="Tag">
/// Its own for every notification, its kind first (<c>companion-waiting-12</c>, <c>companion-test-…</c>): iOS doesn't let a
/// newer notification replace one with the same tag, and closing one by code misbehaves there, so nothing relies on either.
/// </param>
public sealed record PushNotice(string Title, string Body, string Tag, bool Urgent = false);

/// <summary>How a notification went, for Activity: the device's name, never its endpoint or keys.</summary>
public sealed record PushReport(string? DeviceName, PushOutcome Outcome, int Status = 0, string? Reason = null);

public enum PushOutcome
{
    Sent,

    /// <summary>The push service refused it (<see cref="PushReport.Status"/>, <see cref="PushReport.Reason"/>).</summary>
    Refused,

    /// <summary>The push service couldn't be reached (no internet).</summary>
    Unreachable,

    /// <summary>The subscription is gone (the phone turned notifications off, or it expired): forgotten.</summary>
    Forgotten,
}

/// <summary>
/// Notifications on this PC (M2.4): its VAPID identity, the subscription of each device that turned them on, and sending.
/// A subscription belongs to one trusted device; forgetting the device forgets it. Payloads are encrypted for the phone
/// alone (RFC 8291) and say what waits, never a file name; endpoints are only ever known push services
/// (<see cref="PushEndpoints"/>). Nothing here runs on a timer: a notification goes when there is something to say.
/// </summary>
public sealed class PushService : IDisposable
{
    /// <summary>How long a push service keeps an undelivered notification (12 hours: what waits on the PC waits up to 24).</summary>
    public const int Ttl = 12 * 60 * 60;

    private readonly Lock _gate = new();
    private readonly IPushStore _store;
    private readonly IPushTransport _transport;
    private readonly DeviceRegistry _devices;
    private readonly TimeProvider _time;
    private readonly VapidIdentity _identity;
    private readonly Dictionary<string, long> _lastTest = new(StringComparer.Ordinal);
    private readonly Func<Uri>? _home;
    private List<PushSubscription> _subscriptions;

    /// <param name="home">
    /// Companion's own address (the page the phone opened, <c>https://name:port/</c>): a notification opens it when tapped.
    /// </param>
    public PushService(IPushStore store, IPushTransport transport, DeviceRegistry devices, TimeProvider? time = null, Func<Uri>? home = null)
    {
        _home = home;
        _store = store;
        _transport = transport;
        _devices = devices;
        _time = time ?? TimeProvider.System;
        var contents = store.Load();
        LoadProblem = contents.Problem;
        VapidIdentity? identity = null;
        if (contents.PrivateKey is { } key)
        {
            try
            {
                identity = VapidIdentity.FromPrivateKey(key);
            }
            catch (CryptographicException)
            {
                LoadProblem ??= "its key couldn't be used";
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }

        // A new identity means the old subscriptions were made for another key: they can't be used any more.
        _subscriptions = identity is null ? [] : [.. contents.Subscriptions];
        _identity = identity ?? VapidIdentity.Create();
        if (identity is null || contents.Problem is not null)
        {
            Save();
        }
    }

    /// <summary>A notification went, failed, or forgot a subscription (from a worker thread).</summary>
    public event Action<PushReport>? Reported;

    /// <summary>The VAPID public key phones subscribe with (base64url).</summary>
    public string PublicKey => _identity.PublicKey;

    /// <summary>Why the stored identity or subscriptions couldn't be used (they were replaced), else null.</summary>
    public string? LoadProblem { get; }

    /// <summary>The trusted devices with notifications on, by id.</summary>
    public IReadOnlyList<string> SubscribedDevices
    {
        get
        {
            lock (_gate)
            {
                return [.. _subscriptions.Select(s => s.DeviceId).Where(_devices.IsTrusted)];
            }
        }
    }

    public bool IsSubscribed(string deviceId)
    {
        lock (_gate)
        {
            return _devices.IsTrusted(deviceId) && _subscriptions.Exists(s => s.DeviceId == deviceId);
        }
    }

    /// <summary>Keeps a device's subscription (replacing an older one of it); null, or the code why not.</summary>
    public string? Subscribe(string deviceId, string endpoint, string p256dh, string auth)
    {
        if (!PushEndpoints.IsAllowed(endpoint))
        {
            return PushProtocol.Errors.UnsupportedService;
        }

        if (!PushKeys.IsPublicKey(p256dh) || !PushKeys.IsAuthSecret(auth) || !_devices.IsTrusted(deviceId))
        {
            return PushProtocol.Errors.Failed;
        }

        try
        {
            // The key must be a point on the curve: an encryption to it would fail later otherwise.
            using var _ = ECDiffieHellman.Create(PushKeys.PublicParameters(Base64Url.DecodeFromChars(p256dh)));
        }
        catch (Exception ex) when (ex is CryptographicException or PlatformNotSupportedException or FormatException)
        {
            // Windows reports a point off the curve as PlatformNotSupportedException.
            return PushProtocol.Errors.Failed;
        }

        lock (_gate)
        {
            var existing = _subscriptions.Find(s => s.DeviceId == deviceId);
            if (existing is not null && existing.Endpoint == endpoint && existing.P256dh == p256dh && existing.Auth == auth)
            {
                return null; // Every session sends it again: nothing to save when nothing changed.
            }

            _subscriptions.RemoveAll(s => s.DeviceId == deviceId);
            _subscriptions.Add(new PushSubscription(deviceId, endpoint, p256dh, auth, _time.GetUtcNow()));
            Save();
        }

        return null;
    }

    /// <summary>Forgets a device's subscription (the phone turned notifications off, or the device was forgotten).</summary>
    public void Unsubscribe(string deviceId)
    {
        lock (_gate)
        {
            if (_subscriptions.RemoveAll(s => s.DeviceId == deviceId) > 0)
            {
                Save();
            }
        }
    }

    /// <summary>
    /// Asks for a test notification to <paramref name="deviceId"/>; false when it isn't subscribed or asked less than
    /// <see cref="PushProtocol.TestInterval"/> ago. It goes after a few seconds, so the owner can lock the phone first.
    /// </summary>
    public bool TryTest(string deviceId, string? deviceName, TimeSpan delay)
    {
        lock (_gate)
        {
            if (!_subscriptions.Exists(s => s.DeviceId == deviceId)
                || (_lastTest.TryGetValue(deviceId, out var last) && _time.GetElapsedTime(last) < PushProtocol.TestInterval))
            {
                return false;
            }

            _lastTest[deviceId] = _time.GetTimestamp();
        }

        _ = Task.Run(async () =>
        {
            await Task.Delay(delay, _time);
            // Sent exactly as the real ones are (alpha.8): the owner's test proved the way while the real notices didn't arrive.
            var tag = $"companion-test-{_time.GetUtcNow().ToUnixTimeMilliseconds()}";
            await NotifyAsync(new PushNotice("Companion", "Notifications work. Your PC will tell you here when it sends you something.", tag, Urgent: true), deviceId);
        });
        return true;
    }

    /// <summary>
    /// Sends <paramref name="notice"/> to every trusted device with notifications on (or only <paramref name="onlyDevice"/>);
    /// how many push services took it. A subscription the service says is gone is forgotten.
    /// </summary>
    public async Task<int> NotifyAsync(PushNotice notice, string? onlyDevice = null)
    {
        List<PushSubscription> targets;
        lock (_gate)
        {
            // Subscriptions of devices no longer trusted go first: a forgotten phone hears nothing more.
            if (_subscriptions.RemoveAll(s => !_devices.IsTrusted(s.DeviceId)) > 0)
            {
                Save();
            }

            targets = [.. _subscriptions.Where(s => onlyDevice is null || s.DeviceId == onlyDevice)];
        }

        // Declarative Web Push (iOS and iPadOS 18.4 and later): the message describes its own notification, and the phone shows
        // it by itself, whatever its service worker does; elsewhere the service worker shows it from these same words.
        var home = _home?.Invoke() is { Scheme: "https" } uri ? uri.GetLeftPart(UriPartial.Authority) + "/" : null;
        var payload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
            new PushPayload(PushPayload.DeclarativeMarker, new PushPayloadNotice(notice.Title, notice.Body, home, notice.Tag)),
            PushPayloadJson.Default.PushPayload));
        var delivered = 0;
        foreach (var target in targets)
        {
            var name = _devices.List().FirstOrDefault(d => d.DeviceId == target.DeviceId)?.Name;
            PushDelivery answer;
            try
            {
                var body = WebPushEncryption.Encrypt(payload, Base64Url.DecodeFromChars(target.P256dh), Base64Url.DecodeFromChars(target.Auth));
                var request = new PushRequest(target.Endpoint, _identity.Authorization(target.Endpoint, _time.GetUtcNow()), Ttl, notice.Urgent ? "high" : "normal", body);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                answer = await _transport.SendAsync(request, timeout.Token);
            }
            catch (Exception ex) when (ex is CryptographicException or PlatformNotSupportedException or FormatException or ArgumentException or OperationCanceledException)
            {
                answer = new PushDelivery(0, null);
            }

            if (answer.Delivered)
            {
                delivered++;
                Reported?.Invoke(new PushReport(name, PushOutcome.Sent));
            }
            else if (answer.Gone)
            {
                Unsubscribe(target.DeviceId);
                Reported?.Invoke(new PushReport(name, PushOutcome.Forgotten, answer.Status, answer.Reason));
            }
            else
            {
                Reported?.Invoke(new PushReport(name, answer.Status == 0 ? PushOutcome.Unreachable : PushOutcome.Refused, answer.Status, answer.Reason));
            }
        }

        return delivered;
    }

    /// <summary>Writes the identity and subscriptions (under <see cref="_gate"/>, or from the constructor). A failure keeps them in memory.</summary>
    private void Save()
    {
        var key = _identity.ExportPrivateKey();
        try
        {
            _store.Save(new PushStoreContents(key, [.. _subscriptions]));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            // Notifications keep working until Companion quits; the next change tries again.
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public void Dispose() => _identity.Dispose();

    /// <summary>
    /// A Declarative Web Push message: <c>{"web_push": 8030, "notification": {title, body, navigate, tag}}</c>. "navigate" is
    /// the page a tap opens (left out when unknown: then only the service worker shows it).
    /// </summary>
    internal sealed record PushPayload(
        [property: System.Text.Json.Serialization.JsonPropertyName("web_push")] int WebPush,
        PushPayloadNotice Notification)
    {
        /// <summary>The value that makes a push message declarative (an homage to RFC 8030).</summary>
        public const int DeclarativeMarker = 8030;
    }

    internal sealed record PushPayloadNotice(
        string Title,
        string Body,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Navigate,
        string Tag);
}

[System.Text.Json.Serialization.JsonSourceGenerationOptions(PropertyNamingPolicy = System.Text.Json.Serialization.JsonKnownNamingPolicy.CamelCase)]
[System.Text.Json.Serialization.JsonSerializable(typeof(PushService.PushPayload))]
internal sealed partial class PushPayloadJson : System.Text.Json.Serialization.JsonSerializerContext;

/// <summary>The owner's words for notifications (M2.4): Activity and the console. Device names, never endpoints or keys.</summary>
internal static class PushWords
{
    public static string Describe(PushReport report)
    {
        var device = report.DeviceName is { Length: > 0 } name ? $"“{name}”" : "your phone";
        return report.Outcome switch
        {
            PushOutcome.Sent => $"Notifications: {device} was notified.",
            PushOutcome.Forgotten => $"Notifications: {device} no longer takes notifications (turned off, or expired), so the PC forgot them. Turn them on again in Companion on the iPhone (Settings › Notifications).",
            PushOutcome.Unreachable => $"Notifications: {device} couldn't be notified: the push service didn't answer (is this PC online?).",
            _ => $"Notifications: {device}'s push service refused the notification ({report.Status}{(report.Reason is { } reason ? " " + reason : string.Empty)}).",
        };
    }
}
