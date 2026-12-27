using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Companion.Core.Files;
using Companion.Core.Notifications;
using Companion.Core.Protocol;

namespace Companion.Host.Tests;

/// <summary>Records every notification request the PC makes; reaches no push service.</summary>
internal sealed class FakePushTransport : IPushTransport
{
    public ConcurrentQueue<PushRequest> Requests { get; } = new();

    /// <summary>What the push service answers.</summary>
    public PushDelivery Answer { get; set; } = new(201, null);

    public Task<PushDelivery> SendAsync(PushRequest request, CancellationToken cancellationToken)
    {
        Requests.Enqueue(request);
        return Task.FromResult(Answer);
    }
}

/// <summary>
/// M2.4: from the PC to the phone over real WSS sessions (who gets the feature, offers, chunks, acknowledgements, the
/// window, resuming, declines, the owner's cancel, a file that changed), and notifications (subscriptions, what a
/// notification says and how it is encrypted, when one goes and when not). Files come from a temporary folder; the push
/// transport is a fake: no test reaches a push service.
/// </summary>
public sealed class SendToPhoneTests : IDisposable
{
    private const string Name = "companion.test";

    private readonly TestCertificateFiles _files = TestCertificateFiles.Create([Name]);
    private readonly TlsCertificate _tls;
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("companion-send-test-");
    private readonly FakePushTransport _push = new();
    private readonly MemoryPushStore _store = new();
    private readonly ManualTimeProvider _outboxTime = new();
    private readonly Outbox _outbox;

    public SendToPhoneTests()
    {
        _tls = TlsCertificate.Load(_files.CertificatePath, _files.KeyPath, DateTimeOffset.UtcNow);
        _outbox = new Outbox(_outboxTime);
    }

    public void Dispose()
    {
        _tls.Dispose();
        _files.Dispose();
        _root.Delete(recursive: true);
    }

    [Fact]
    public async Task Only_a_secure_host_with_an_outbox_and_a_push_transport_offers_files_and_notifications()
    {
        await using (var host = await StartAsync())
        {
            var (phone, _, _) = await host.PairAsync();
            await using var _ = phone;
            Assert.Contains("files", Features(phone));
            Assert.Contains("notifications", Features(phone));
        }

        await using (var host = await StartAsync(outbox: false, push: false))
        {
            var (phone, _, _) = await host.PairAsync();
            await using var _ = phone;
            Assert.DoesNotContain("files", Features(phone));
            Assert.DoesNotContain("notifications", Features(phone));
            await phone.SendAsync(new { v = 1, type = "file.ack", id = 1, offset = 0 });
            Assert.Equal(CloseCodes.FeatureUnavailable, await phone.ReceiveCloseAsync());
        }

        await using (var host = await HostHarness.StartAsync(o => o with { Outbox = _outbox, PushStore = _store, PushTransport = _push }))
        {
            var (phone, _, _) = await host.PairAsync();
            await using var _ = phone;
            Assert.Empty(Features(phone)); // The development transport: never.
            await phone.SendAsync(new { v = 1, type = "push.test" });
            Assert.Equal(CloseCodes.FeatureUnavailable, await phone.ReceiveCloseAsync());
        }
    }

    [Fact]
    public async Task What_waits_is_offered_once_the_phone_is_in_control_and_arrives_whole_in_acknowledged_chunks()
    {
        var bytes = RandomNumberGenerator.GetBytes(FileProtocol.ChunkBytes * 2 + 12_345); // Three chunks, the last short.
        var path = File("Holiday 2026.jpg", bytes);
        Assert.Equal(1, _outbox.Add([path]).Added);
        Assert.Equal(OutboxState.Waiting, Assert.Single(_outbox.Items).State);
        var reports = new ConcurrentQueue<SendReport>();
        await using var host = await StartAsync();
        host.Server.Send!.Finished += reports.Enqueue;

        var (phone, _, _) = await host.PairAsync("Owner's iPhone");
        await using var _ = phone;
        var offer = await ReceiveTypeAsync(phone, "file.offer");
        Assert.Equal("Holiday 2026.jpg", offer.GetProperty("name").GetString());
        Assert.Equal("photo", offer.GetProperty("kind").GetString());
        Assert.Equal("image/jpeg", offer.GetProperty("mime").GetString());
        Assert.Equal(bytes.Length, offer.GetProperty("bytes").GetInt64());
        var id = offer.GetProperty("id").GetInt32();
        Assert.Equal(OutboxState.Sending, Assert.Single(_outbox.Items).State);

        await phone.SendAsync(new { v = 1, type = "file.accept", id, from = 0 });
        var received = await ReceiveAllAsync(phone, id, bytes.Length, from: 0);

        Assert.Equal(bytes, received);
        await Eventually.TrueAsync(() => _outbox.Items[0].State == OutboxState.Delivered, "the item is delivered");
        var item = Assert.Single(_outbox.Items);
        Assert.Equal(("Owner's iPhone", (long)bytes.Length), (item.Device, item.Sent));
        await Eventually.TrueAsync(() => !reports.IsEmpty, "the send is reported");
        var report = Assert.Single(reports);
        Assert.Equal((1, 0, 0, 0, (long)bytes.Length), (report.Photos, report.Videos, report.Files, report.Failed, report.Bytes));
        Assert.DoesNotContain("Holiday", SendWords.Describe(report), StringComparison.Ordinal); // Counts, never names.
    }

    [Fact]
    public async Task The_PC_never_runs_more_than_four_chunks_ahead_of_the_phone()
    {
        var bytes = RandomNumberGenerator.GetBytes(FileProtocol.ChunkBytes * 10);
        _outbox.Add([File("film.mov", bytes)]);
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        var id = (await ReceiveTypeAsync(phone, "file.offer")).GetProperty("id").GetInt32();
        await phone.SendAsync(new { v = 1, type = "file.accept", id, from = 0 });

        // Without acknowledgements, exactly MaxInFlight chunks come, then nothing until the phone catches up.
        var headers = 0;
        long offset = 0;
        while (headers < FileProtocol.MaxInFlight)
        {
            var (message, _) = await phone.ReceiveAnyAsync();
            if (message is { } m && m.GetProperty("type").GetString() == "file.data")
            {
                Assert.Equal(offset, m.GetProperty("offset").GetInt64());
                offset += m.GetProperty("bytes").GetInt32();
                headers++;
            }
        }

        await phone.PingAsync(1);
        while (true)
        {
            var (message, binary) = await phone.ReceiveAnyAsync();
            if (binary is not null)
            {
                continue; // The fourth chunk's last parts.
            }

            Assert.NotEqual("file.data", message!.Value.GetProperty("type").GetString());
            if (message.Value.GetProperty("type").GetString() == "pong")
            {
                break;
            }
        }

        await phone.SendAsync(new { v = 1, type = "file.ack", id, offset = (long)FileProtocol.ChunkBytes });
        var next = await ReceiveTypeAsync(phone, "file.data");
        Assert.Equal(offset, next.GetProperty("offset").GetInt64()); // One acknowledged, one more sent.
    }

    [Fact]
    public async Task An_interrupted_delivery_waits_for_the_next_session_and_goes_on_from_what_the_phone_holds()
    {
        var bytes = RandomNumberGenerator.GetBytes(FileProtocol.ChunkBytes * 3 + 7);
        _outbox.Add([File("report.pdf", bytes)]);
        await using var host = await StartAsync();
        var (phone, deviceId, secret) = await host.PairAsync();
        var id = (await ReceiveTypeAsync(phone, "file.offer")).GetProperty("id").GetInt32();
        await phone.SendAsync(new { v = 1, type = "file.accept", id, from = 0 });
        var first = await ReceiveChunkAsync(phone, id);
        Assert.Equal(0, first.Offset);
        await phone.SendAsync(new { v = 1, type = "file.ack", id, offset = (long)first.Data.Length });
        phone.Abort();
        await phone.DisposeAsync();
        await Eventually.TrueAsync(() => _outbox.Items[0].State == OutboxState.Waiting, "the item waits again");

        await using var again = await host.AuthenticateAsync(deviceId, secret);
        var offer = await ReceiveTypeAsync(again, "file.offer");
        Assert.Equal(id, offer.GetProperty("id").GetInt32()); // The same item, under the same number.
        await again.SendAsync(new { v = 1, type = "file.accept", id, from = (long)first.Data.Length });
        var rest = await ReceiveAllAsync(again, id, bytes.Length, from: first.Data.Length);

        Assert.Equal(bytes, first.Data.Concat(rest).ToArray());
        await Eventually.TrueAsync(() => _outbox.Items[0].State == OutboxState.Delivered, "the item is delivered");
    }

    [Fact]
    public async Task A_phone_that_already_has_it_all_finishes_it_at_once()
    {
        var bytes = RandomNumberGenerator.GetBytes(5_000);
        _outbox.Add([File("a.txt", bytes)]);
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        var id = (await ReceiveTypeAsync(phone, "file.offer")).GetProperty("id").GetInt32();

        await phone.SendAsync(new { v = 1, type = "file.accept", id, from = (long)bytes.Length });

        await Eventually.TrueAsync(() => _outbox.Items[0].State == OutboxState.Delivered, "the item is delivered");
    }

    [Fact]
    public async Task A_declined_or_dismissed_item_is_finished_and_the_next_one_comes()
    {
        _outbox.Add([File("big.mov", new byte[1000]), File("second.png", new byte[2000]), File("third.jpg", new byte[3000])]);
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        var first = (await ReceiveTypeAsync(phone, "file.offer")).GetProperty("id").GetInt32();
        await phone.SendAsync(new { v = 1, type = "file.decline", id = first, error = "too_large" });
        var second = await ReceiveTypeAsync(phone, "file.offer");
        Assert.Equal("second.png", second.GetProperty("name").GetString());
        await phone.SendAsync(new { v = 1, type = "file.decline", id = second.GetProperty("id").GetInt32(), error = "dismissed" });
        Assert.Equal("third.jpg", (await ReceiveTypeAsync(phone, "file.offer")).GetProperty("name").GetString());

        var items = _outbox.Items;
        Assert.Contains(items, i => i.Name == "big.mov" && i.State == OutboxState.Failed && i.Error == "too_large");
        Assert.Contains(items, i => i.Name == "second.png" && i.State == OutboxState.Cancelled);
    }

    [Fact]
    public async Task The_owners_cancel_stops_an_item_on_its_way_and_the_phone_hears_it()
    {
        _outbox.Add([File("long.mp4", RandomNumberGenerator.GetBytes(FileProtocol.ChunkBytes * 8)), File("next.jpg", new byte[100])]);
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        var id = (await ReceiveTypeAsync(phone, "file.offer")).GetProperty("id").GetInt32();
        await phone.SendAsync(new { v = 1, type = "file.accept", id, from = 0 });
        await ReceiveTypeAsync(phone, "file.data");

        _outbox.Cancel(id);

        var cancel = await ReceiveTypeAsync(phone, "file.cancel");
        Assert.Equal((id, "cancelled"), (cancel.GetProperty("id").GetInt32(), cancel.GetProperty("error").GetString()));
        Assert.Equal("next.jpg", (await ReceiveTypeAsync(phone, "file.offer")).GetProperty("name").GetString());
        Assert.Contains(_outbox.Items, i => i.Id == id && i.State == OutboxState.Cancelled);
    }

    [Fact]
    public async Task A_file_that_changed_or_went_away_since_the_owner_chose_it_is_not_sent()
    {
        var changed = File("changed.jpg", new byte[1000]);
        var gone = File("gone.jpg", new byte[1000]);
        _outbox.Add([changed, gone]);
        await System.IO.File.WriteAllBytesAsync(changed, new byte[2000], TestContext.Current.CancellationToken);
        System.IO.File.Delete(gone);
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        foreach (var expected in new[] { "changed", "unreadable" })
        {
            var id = (await ReceiveTypeAsync(phone, "file.offer")).GetProperty("id").GetInt32();
            await phone.SendAsync(new { v = 1, type = "file.accept", id, from = 0 });
            var cancel = await ReceiveTypeAsync(phone, "file.cancel");
            Assert.Equal((id, expected), (cancel.GetProperty("id").GetInt32(), cancel.GetProperty("error").GetString()));
        }

        await Eventually.TrueAsync(() => _outbox.Items.All(i => i.State == OutboxState.Failed), "both failed");
    }

    [Fact]
    public async Task A_phone_that_stops_answering_leaves_the_item_for_the_next_session()
    {
        _outbox.Add([File("a.jpg", new byte[1000])]);
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await ReceiveTypeAsync(phone, "file.offer");

        _outboxTime.Advance(FileProtocol.IdleTimeout);
        await phone.PingAsync(1); // Every message from the phone checks the time.
        await ReceiveTypeAsync(phone, "pong");

        await Eventually.TrueAsync(() => _outbox.Items[0].State == OutboxState.Waiting, "the item waits again");
    }

    [Fact]
    public void The_outbox_takes_only_files_the_owner_can_send_and_says_why_not()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root.FullName, "folder")).FullName;
        var empty = File("empty.txt", []);
        var many = Enumerable.Range(0, FileProtocol.MaxWaiting + 2).Select(i => File($"p{i}.jpg", new byte[10])).ToList();
        using var large = System.IO.File.Create(Path.Combine(_root.FullName, "large.mov"));
        large.SetLength(FileProtocol.MaxFileBytes + 1);
        large.Close();

        var result = _outbox.Add([folder, empty, Path.Combine(_root.FullName, "large.mov"), Path.Combine(_root.FullName, "missing.jpg"), "", .. many]);

        Assert.Equal((FileProtocol.MaxWaiting, 1, 1, 1, 1, 2), (result.Added, result.Folders, result.Empty, result.TooLarge, result.Unreadable, result.OverLimit));
        var words = SendWords.Added(result, phoneConnected: false);
        Assert.Contains("wait for your iPhone", words, StringComparison.Ordinal);
        Assert.Contains("folder was skipped", words, StringComparison.Ordinal);
        Assert.DoesNotContain("p1.jpg", words, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_phone_turns_notifications_on_and_off_and_the_PC_keeps_only_known_push_services()
    {
        await using var host = await StartAsync();
        var (phone, deviceId, _) = await host.PairAsync();
        await using var _ = phone;
        var state = await ReceiveTypeAsync(phone, "push.state");
        Assert.Equal(host.Server.Push!.PublicKey, state.GetProperty("key").GetString());
        Assert.False(state.GetProperty("subscribed").GetBoolean());
        using var browser = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var p256dh = Base64Url.EncodeToString(PushKeys.Uncompressed(browser.ExportParameters(false)));

        await phone.SendAsync(new { v = 1, type = "push.subscribe", endpoint = "https://push.example.net/abc", p256dh, auth = "BTBZMqHH6r4Tts7J_aSIgg" });
        var refused = await ReceiveTypeAsync(phone, "push.state");
        Assert.Equal((false, "unsupported_service"), (refused.GetProperty("subscribed").GetBoolean(), refused.GetProperty("error").GetString()));

        await phone.SendAsync(new { v = 1, type = "push.subscribe", endpoint = "https://web.push.apple.com/QGuQ", p256dh, auth = "BTBZMqHH6r4Tts7J_aSIgg" });
        Assert.True((await ReceiveTypeAsync(phone, "push.state")).GetProperty("subscribed").GetBoolean());
        Assert.True(host.Server.Push.IsSubscribed(deviceId));
        var kept = Assert.Single(_store.Load().Subscriptions);
        Assert.Equal(deviceId, kept.DeviceId);

        await phone.SendAsync(new { v = 1, type = "push.unsubscribe" });
        Assert.False((await ReceiveTypeAsync(phone, "push.state")).GetProperty("subscribed").GetBoolean());
        Assert.Empty(_store.Load().Subscriptions);
    }

    [Fact]
    public async Task What_waits_while_the_phone_is_away_is_announced_once_encrypted_for_the_phone_and_never_by_name()
    {
        await using var host = await StartAsync();
        var (phone, deviceId, _) = await host.PairAsync("Owner's iPhone");
        using var browser = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var auth = RandomNumberGenerator.GetBytes(16);
        await ReceiveTypeAsync(phone, "push.state");
        await phone.SendAsync(new
        {
            v = 1,
            type = "push.subscribe",
            endpoint = "https://web.push.apple.com/QGuQyavXutnMH",
            p256dh = Base64Url.EncodeToString(PushKeys.Uncompressed(browser.ExportParameters(false))),
            auth = Base64Url.EncodeToString(auth),
        });
        await ReceiveTypeAsync(phone, "push.state");
        await phone.DisposeAsync();
        await Eventually.TrueAsync(() => host.Server.Sessions.Active is null, "the phone is gone");

        _outbox.Add([File("Secret plans.jpg", new byte[10]), File("b.jpg", new byte[10])]);
        await host.Server.Send!.NotifyIfAwayAsync();

        var request = Assert.Single(_push.Requests);
        Assert.Equal("https://web.push.apple.com/QGuQyavXutnMH", request.Endpoint);
        // Urgent: Apple delivers it at once ("normal" may wait for the phone's power considerations).
        Assert.Equal((PushService.Ttl, "high", "companion-waiting"), (request.Ttl, request.Urgency, request.Topic));
        Assert.StartsWith("vapid t=", request.Authorization, StringComparison.Ordinal);
        Assert.EndsWith($"k={host.Server.Push!.PublicKey}", request.Authorization, StringComparison.Ordinal);
        using var payload = JsonDocument.Parse(PushDecryption.Decrypt(request.Body, browser, auth));
        Assert.Equal("From TEST-PC", payload.RootElement.GetProperty("title").GetString());
        Assert.Equal("2 photos are waiting. Tap to receive them.", payload.RootElement.GetProperty("body").GetString());
        Assert.DoesNotContain("Secret", payload.RootElement.GetRawText(), StringComparison.Ordinal);

        // The same items aren't announced again; a new one is.
        await host.Server.Send.NotifyIfAwayAsync();
        Assert.Single(_push.Requests);
        _outbox.Add([File("c.mov", new byte[10])]);
        await host.Server.Send.NotifyIfAwayAsync();
        Assert.Equal(2, _push.Requests.Count);
        using var second = JsonDocument.Parse(PushDecryption.Decrypt(_push.Requests.Last().Body, browser, auth));
        Assert.Equal("2 photos and a video are waiting. Tap to receive them.", second.RootElement.GetProperty("body").GetString());
        Assert.True(host.Server.Push.IsSubscribed(deviceId));
    }

    [Fact]
    public async Task Nothing_is_announced_while_the_phone_takes_it_or_when_the_owner_turned_it_off()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await SubscribeAsync(phone);

        _outbox.Add([File("a.jpg", new byte[10])]);
        await host.Server.Send!.NotifyIfAwayAsync();
        Assert.Empty(_push.Requests); // The phone is here: it receives it now.

        await phone.DisposeAsync();
        await Eventually.TrueAsync(() => host.Server.Sessions.Active is null, "the phone is gone");
        _outbox.NotifyPhone = false;
        _outbox.Add([File("b.jpg", new byte[10])]);
        await host.Server.Send.NotifyIfAwayAsync();
        Assert.Empty(_push.Requests);
    }

    [Fact]
    public async Task A_phone_that_leaves_while_something_waits_for_it_hears_of_it_once_it_is_gone()
    {
        // The owner's iPhone, 2026-12-22: a photo sent while Companion went to the background brought no notification. The PC
        // checked once, 3 seconds after the photo was added, while the phone still looked connected, and never again.
        await using var host = await StartAsync();
        host.Server.Send!.NotifyAfter = TimeSpan.FromMilliseconds(50);
        var (phone, deviceId, secret) = await host.PairAsync();
        await SubscribeAsync(phone);

        _outbox.Add([File("a.jpg", new byte[1000])]);
        await ReceiveTypeAsync(phone, "file.offer"); // Not answered: Companion is on its way to the background.
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Empty(_push.Requests); // It still looked connected.

        phone.Abort(); // iOS let go of it.
        await phone.DisposeAsync();
        await Eventually.TrueAsync(() => _push.Requests.Count == 1, "the phone hears what waits once it is gone");
        Assert.Equal(("high", "companion-waiting"), (_push.Requests.Single().Urgency, _push.Requests.Single().Topic));
        Assert.Equal(OutboxState.Waiting, Assert.Single(_outbox.Items).State);

        // Told once: the phone looking in and leaving again without taking it doesn't repeat it.
        var again = await host.AuthenticateAsync(deviceId, secret);
        await ReceiveTypeAsync(again, "file.offer");
        again.Abort();
        await again.DisposeAsync();
        await Eventually.TrueAsync(() => _outbox.Items[0].State == OutboxState.Waiting, "the item waits again");
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Single(_push.Requests);
    }

    [Fact]
    public async Task A_phone_that_stops_answering_hears_what_waits()
    {
        // Its socket stays open (an iPhone that froze the app before closing it): after 30 s without an answer the item waits
        // again, that session takes nothing more, and the phone is told.
        await using var host = await StartAsync();
        host.Server.Send!.NotifyAfter = TimeSpan.FromMilliseconds(50);
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await SubscribeAsync(phone);
        _outbox.Add([File("a.mov", new byte[1000])]);
        await ReceiveTypeAsync(phone, "file.offer");
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Empty(_push.Requests);

        _outboxTime.Advance(FileProtocol.IdleTimeout);
        await phone.PingAsync(1); // Every message from the phone checks the time.
        await ReceiveTypeAsync(phone, "pong");

        await Eventually.TrueAsync(() => _push.Requests.Count == 1, "the phone hears what waits");
        Assert.Equal(OutboxState.Waiting, Assert.Single(_outbox.Items).State);
    }

    [Fact]
    public async Task A_phone_whose_app_went_to_the_background_is_notified_instead_and_gets_it_once_back()
    {
        // The owner's iPhone, 2026-12-27: iOS kept Companion running in the background, so its session stayed and the PC sent
        // the photo to it unseen: no notification. Now the app says it's away, and the PC holds what waits and notifies it.
        await using var host = await StartAsync();
        host.Server.Send!.NotifyAfter = TimeSpan.FromMilliseconds(50);
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await SubscribeAsync(phone);

        await phone.SendAsync(new { v = 1, type = "file.away", away = true });
        await phone.PingAsync(1);
        await ReceiveTypeAsync(phone, "pong"); // The PC has read it.
        _outbox.Add([File("a.jpg", new byte[1000])]);
        await Eventually.TrueAsync(() => _push.Requests.Count == 1, "the phone hears what waits");
        Assert.Equal(("high", "companion-waiting"), (_push.Requests.Single().Urgency, _push.Requests.Single().Topic));
        Assert.Equal(OutboxState.Waiting, Assert.Single(_outbox.Items).State);

        // Nothing was offered while it was away: the next message is the answer to a ping, not an offer.
        await phone.PingAsync(2);
        var (next, _) = await phone.ReceiveAnyAsync();
        Assert.Equal("pong", next?.GetProperty("type").GetString());

        // The owner tapped the notification: the app is in front, and what waits comes.
        await phone.SendAsync(new { v = 1, type = "file.away", away = false });
        var id = (await ReceiveTypeAsync(phone, "file.offer")).GetProperty("id").GetInt32();
        await phone.SendAsync(new { v = 1, type = "file.accept", id, from = 0 });
        await ReceiveAllAsync(phone, id, 1000, from: 0);
        await Eventually.TrueAsync(() => _outbox.Items[0].State == OutboxState.Delivered, "the item is delivered");
        Assert.Single(_push.Requests);
    }

    [Fact]
    public async Task An_item_on_its_way_goes_on_when_the_app_goes_away_and_what_waits_after_it_is_announced()
    {
        await using var host = await StartAsync();
        host.Server.Send!.NotifyAfter = TimeSpan.FromMilliseconds(50);
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await SubscribeAsync(phone);
        _outbox.Add([File("a.jpg", new byte[1000]), File("b.jpg", new byte[1000])]);
        var id = (await ReceiveTypeAsync(phone, "file.offer")).GetProperty("id").GetInt32();
        await phone.SendAsync(new { v = 1, type = "file.away", away = true });
        await phone.SendAsync(new { v = 1, type = "file.accept", id, from = 0 });
        await ReceiveAllAsync(phone, id, 1000, from: 0);
        await Eventually.TrueAsync(() => _outbox.Items.Count(i => i.State == OutboxState.Delivered) == 1, "the first is delivered");

        // The second waits, and the phone hears of it; nothing more is offered while away.
        await Eventually.TrueAsync(() => _push.Requests.Count == 1, "the phone hears what waits");
        Assert.Single(_outbox.Items, i => i.State == OutboxState.Waiting);
        await phone.PingAsync(1);
        var (next, _) = await phone.ReceiveAnyAsync();
        Assert.Equal("pong", next?.GetProperty("type").GetString());
    }

    [Fact]
    public async Task A_phone_back_within_the_delay_hears_nothing_and_gets_it()
    {
        // A short drop (the Wi-Fi, a quick look at another app): the phone is back before the check, and takes it.
        await using var host = await StartAsync();
        host.Server.Send!.NotifyAfter = TimeSpan.FromSeconds(2);
        var (phone, deviceId, secret) = await host.PairAsync();
        await SubscribeAsync(phone);
        _outbox.Add([File("a.jpg", new byte[1000])]);
        await ReceiveTypeAsync(phone, "file.offer");
        phone.Abort();
        await phone.DisposeAsync();

        await using var again = await host.AuthenticateAsync(deviceId, secret);
        var id = (await ReceiveTypeAsync(again, "file.offer")).GetProperty("id").GetInt32();
        await again.SendAsync(new { v = 1, type = "file.accept", id, from = 0 });
        await ReceiveAllAsync(again, id, 1000, from: 0);
        await Eventually.TrueAsync(() => _outbox.Items[0].State == OutboxState.Delivered, "the item is delivered");
        await Task.Delay(2500, TestContext.Current.CancellationToken);
        Assert.Empty(_push.Requests);
    }

    [Fact]
    public async Task A_subscription_the_push_service_says_is_gone_or_of_a_forgotten_phone_is_dropped()
    {
        await using var host = await StartAsync();
        var (phone, deviceId, _) = await host.PairAsync();
        await SubscribeAsync(phone);
        var reports = new ConcurrentQueue<PushReport>();
        host.Server.Push!.Reported += reports.Enqueue;

        _push.Answer = new PushDelivery(410, null);
        Assert.Equal(0, await host.Server.Push.NotifyAsync(new PushNotice("t", "b", "tag")));
        Assert.False(host.Server.Push.IsSubscribed(deviceId));
        Assert.Equal(PushOutcome.Forgotten, Assert.Single(reports).Outcome);
        Assert.Contains("Turn them on again", PushWords.Describe(reports.Single()), StringComparison.Ordinal);

        _push.Answer = new PushDelivery(201, null);
        await phone.SendAsync(new { v = 1, type = "push.subscribe", endpoint = "https://web.push.apple.com/QGuQ", p256dh = Key(), auth = "BTBZMqHH6r4Tts7J_aSIgg" });
        Assert.True((await ReceiveTypeAsync(phone, "push.state")).GetProperty("subscribed").GetBoolean());
        await phone.DisposeAsync();
        host.Server.RevokeDevice(deviceId);
        Assert.Empty(host.Server.Push.SubscribedDevices);
        Assert.Equal(0, await host.Server.Push.NotifyAsync(new PushNotice("t", "b", "tag")));
        Assert.Empty(_store.Load().Subscriptions);
    }

    [Fact]
    public async Task A_test_notification_goes_to_the_phone_that_asked_at_most_every_30_seconds()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;
        await SubscribeAsync(phone);

        await phone.SendAsync(new { v = 1, type = "push.test" });
        await phone.SendAsync(new { v = 1, type = "push.test" });
        await phone.PingAsync(1);
        await ReceiveTypeAsync(phone, "pong");

        await Eventually.TrueAsync(() => _push.Requests.Count == 1, "the test notification goes");
        await Task.Delay(200, TestContext.Current.CancellationToken);
        var request = Assert.Single(_push.Requests);
        Assert.Equal("high", request.Urgency);
    }

    [Fact]
    public async Task The_push_identity_stays_the_same_across_restarts_and_a_damaged_store_starts_over()
    {
        string key;
        await using (var host = await StartAsync())
        {
            key = host.Server.Push!.PublicKey;
        }

        await using (var host = await StartAsync())
        {
            Assert.Equal(key, host.Server.Push!.PublicKey);
        }

        _store.Save(PushStoreContents.Empty with { PrivateKey = [1, 2, 3] });
        await using (var host = await StartAsync())
        {
            Assert.NotEqual(key, host.Server.Push!.PublicKey);
            Assert.NotNull(host.Server.Push.LoadProblem);
        }
    }

    private async Task<HostHarness> StartAsync(bool outbox = true, bool push = true) =>
        await HostHarness.StartAsync(o => o with
        {
            Tls = _tls,
            Outbox = outbox ? _outbox : null,
            PushStore = push ? _store : null,
            PushTransport = push ? _push : null,
            PushTestDelay = TimeSpan.Zero,
        });

    private string File(string name, byte[] bytes)
    {
        var path = Path.Combine(_root.FullName, name);
        System.IO.File.WriteAllBytes(path, bytes);
        return path;
    }

    private static string Key()
    {
        using var key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        return Base64Url.EncodeToString(PushKeys.Uncompressed(key.ExportParameters(false)));
    }

    private static async Task SubscribeAsync(PhoneClient phone)
    {
        await ReceiveTypeAsync(phone, "push.state");
        await phone.SendAsync(new { v = 1, type = "push.subscribe", endpoint = "https://web.push.apple.com/QGuQ", p256dh = Key(), auth = "BTBZMqHH6r4Tts7J_aSIgg" });
        Assert.True((await ReceiveTypeAsync(phone, "push.state")).GetProperty("subscribed").GetBoolean());
    }

    private static IEnumerable<string?> Features(PhoneClient phone) =>
        phone.Ready.GetProperty("features").EnumerateArray().Select(f => f.GetString());

    /// <summary>The next text message of this type; others (and binary parts) are skipped.</summary>
    private static async Task<JsonElement> ReceiveTypeAsync(PhoneClient phone, string type)
    {
        while (true)
        {
            var (message, _) = await phone.ReceiveAnyAsync();
            if (message is { } m && m.GetProperty("type").GetString() == type)
            {
                return m;
            }
        }
    }

    /// <summary>One chunk: its header, then its parts, checked against the header.</summary>
    private static async Task<(long Offset, byte[] Data)> ReceiveChunkAsync(PhoneClient phone, int id)
    {
        var header = await ReceiveTypeAsync(phone, "file.data");
        Assert.Equal(id, header.GetProperty("id").GetInt32());
        var length = header.GetProperty("bytes").GetInt32();
        var parts = header.GetProperty("parts").GetInt32();
        Assert.Equal((length + FileProtocol.PartBytes - 1) / FileProtocol.PartBytes, parts);
        Assert.True(length <= FileProtocol.ChunkBytes);
        using var data = new MemoryStream();
        for (var part = 0; part < parts;)
        {
            var (message, binary) = await phone.ReceiveAnyAsync();
            if (binary is null)
            {
                Assert.NotEqual("file.data", message!.Value.GetProperty("type").GetString()); // Never another chunk between parts.
                continue;
            }

            Assert.True(binary.Length <= FileProtocol.PartBytes);
            data.Write(binary);
            part++;
        }

        Assert.Equal(length, data.Length);
        return (header.GetProperty("offset").GetInt64(), data.ToArray());
    }

    /// <summary>Receives and acknowledges chunks until the item is whole, as the phone does.</summary>
    private static async Task<byte[]> ReceiveAllAsync(PhoneClient phone, int id, int total, int from)
    {
        using var all = new MemoryStream();
        long held = from;
        while (held < total)
        {
            var (offset, data) = await ReceiveChunkAsync(phone, id);
            Assert.Equal(held, offset);
            all.Write(data);
            held += data.Length;
            await phone.SendAsync(new { v = 1, type = "file.ack", id, offset = held });
        }

        return all.ToArray();
    }
}

/// <summary>What a browser does with a push message (RFC 8291): the tests' way to read what the PC sends.</summary>
internal static class PushDecryption
{
    public static byte[] Decrypt(byte[] body, ECDiffieHellman phone, byte[] authSecret)
    {
        var salt = body[..16];
        var idLength = body[20];
        var serverPublic = body[21..(21 + idLength)];
        var cipher = body[(21 + idLength)..^16];
        var tag = body[^16..];
        var uaPublic = PushKeys.Uncompressed(phone.ExportParameters(false));
        using var server = ECDiffieHellman.Create(PushKeys.PublicParameters(serverPublic));
        var secret = phone.DeriveRawSecretAgreement(server.PublicKey);
        var keyInfo = Encoding.ASCII.GetBytes("WebPush: info\0").Concat(uaPublic).Concat(serverPublic).ToArray();
        var ikm = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 32, authSecret, keyInfo);
        var prk = HKDF.Extract(HashAlgorithmName.SHA256, ikm, salt);
        var cek = HKDF.Expand(HashAlgorithmName.SHA256, prk, 16, Encoding.ASCII.GetBytes("Content-Encoding: aes128gcm\0"));
        var nonce = HKDF.Expand(HashAlgorithmName.SHA256, prk, 12, Encoding.ASCII.GetBytes("Content-Encoding: nonce\0"));
        var record = new byte[cipher.Length];
        using var aes = new AesGcm(cek, 16);
        aes.Decrypt(nonce, cipher, tag, record);
        return record[..Array.LastIndexOf(record, (byte)0x02)];
    }
}
