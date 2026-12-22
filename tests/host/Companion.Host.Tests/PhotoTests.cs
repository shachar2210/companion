using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.Json;
using Companion.Core.Photos;
using Companion.Core.Protocol;

namespace Companion.Host.Tests;

/// <summary>Records what the PC would have shown; opens nothing on this desktop.</summary>
internal sealed class FakePhotoShell : IPhotoShell
{
    public ConcurrentQueue<string> Opened { get; } = new();

    public ConcurrentQueue<IReadOnlyList<string>> Revealed { get; } = new();

    public bool OpenWorks { get; set; } = true;

    public bool RevealWorks { get; set; } = true;

    public bool Open(string path)
    {
        Opened.Enqueue(path);
        return OpenWorks;
    }

    public bool Reveal(IReadOnlyList<string> paths)
    {
        Revealed.Enqueue([.. paths]);
        return RevealWorks;
    }
}

/// <summary>
/// M2.3 photos from the phone over real WSS sessions: who gets the feature, the owner's switch, offer, accept, binary
/// parts, the checks on the bytes, the files the PC writes, what it shows when a send ends, and everything that stops a
/// photo on its way. Photos go to a temporary folder and the shell is a fake: no test writes into Pictures or opens a
/// window on this PC.
/// </summary>
public sealed class PhotoTests : IDisposable
{
    private const string Name = "companion.test";

    private readonly TestCertificateFiles _files = TestCertificateFiles.Create([Name]);
    private readonly TlsCertificate _tls;
    private readonly FakePhotoShell _shell = new();
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("companion-photos-test-");
    private readonly PhotoAccess _access;
    private readonly ConcurrentQueue<PhotoBatchReport> _reports = new();

    public PhotoTests()
    {
        _tls = TlsCertificate.Load(_files.CertificatePath, _files.KeyPath, DateTimeOffset.UtcNow);
        _access = new PhotoAccess(new PhotoSettings(true, Folder, PhotoAfterReceive.Open));
    }

    private string Folder => Path.Combine(_root.FullName, "Photos");

    public void Dispose()
    {
        _tls.Dispose();
        _files.Dispose();
        _root.Delete(recursive: true);
    }

    [Fact]
    public async Task A_secure_session_gets_photos_only_from_a_host_that_keeps_them_and_hears_the_owners_switch()
    {
        await using (var host = await StartAsync())
        {
            var (phone, _, _) = await host.PairAsync();
            await using var _ = phone;
            Assert.Contains("photos", Features(phone));
            AssertState(await phone.ReceiveAsync(), enabled: true);

            // The owner changes the switch on the PC: the phone hears it at once; other settings don't concern it.
            _access.Settings = _access.Settings with { Enabled = false };
            AssertState(await phone.ReceiveAsync(), enabled: false);
            _access.Settings = _access.Settings with { After = PhotoAfterReceive.Save };
            _access.Settings = _access.Settings with { Enabled = true };
            AssertState(await phone.ReceiveAsync(), enabled: true);
        }

        await using (var host = await StartAsync(photos: false))
        {
            var (phone, _, _) = await host.PairAsync();
            await using var _ = phone;
            Assert.DoesNotContain("photos", Features(phone));
            Assert.Null(host.Server.Photos);

            // Offering anyway closes the session, like any feature it wasn't granted.
            await phone.SendAsync(new { v = 1, type = "photo.offer", id = 1, batch = 1, bytes = 100 });
            Assert.Equal(CloseCodes.FeatureUnavailable, await phone.ReceiveCloseAsync());
        }
    }

    [Fact]
    public async Task The_development_transport_never_gets_photos_and_its_binary_messages_still_close_it()
    {
        await using var host = await HostHarness.StartAsync(o => o with { Photos = _access, PhotoShell = _shell });
        var (phone, _, _) = await host.PairAsync();
        await using (phone)
        {
            Assert.Empty(Features(phone));
            await phone.SendAsync(new { v = 1, type = "photo.offer", id = 1, batch = 1, bytes = 100 });
            Assert.Equal(CloseCodes.FeatureUnavailable, await phone.ReceiveCloseAsync());
        }

        var (other, _, _) = await host.PairAsync();
        await using var __ = other;
        await other.SendBinaryAsync(Jpeg(100));
        Assert.Equal((int)WebSocketCloseStatus.InvalidMessageType, await other.ReceiveCloseAsync());
        Assert.False(Directory.Exists(Folder));
    }

    [Fact]
    public async Task A_photo_arrives_in_parts_is_saved_whole_under_a_name_the_PC_chooses_and_opens_when_the_send_ends()
    {
        await using var host = await StartAsync();
        var phone = await PairAsync(host, "Owner's iPhone");
        await using var _ = phone;
        var photo = Jpeg(100_000); // Four parts: 3 × 32 KB and the rest.

        var result = await SendPhotoAsync(phone, id: 1, batch: 1, photo, expectParts: 4);

        AssertSaved(result, 1, "jpeg");
        var file = Assert.Single(Directory.GetFiles(Folder));
        Assert.Matches(@"^Photo \d{4}-\d{2}-\d{2} \d{6}\.jpg$", Path.GetFileName(file));
        Assert.Equal(photo, await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken));
        Assert.Empty(_shell.Opened); // Nothing shows before the phone says the send is over.

        await phone.SendAsync(new { v = 1, type = "photo.end", batch = 1 });
        AssertDone(await phone.ReceiveAsync(), batch: 1, saved: 1, shown: "opened");
        Assert.Equal([file], _shell.Opened);
        Assert.Empty(_shell.Revealed);

        var report = Assert.Single(_reports);
        Assert.Equal(((string?)"Owner's iPhone", 1, 0, 100_000L, "opened", false), (report.DeviceName, report.Saved, report.Failed, report.Bytes, report.Shown, report.Interrupted));
        Assert.DoesNotContain(file, PhotoWords.Describe(report)); // Activity says how many and where, never the file.
    }

    [Fact]
    public async Task Several_photos_of_one_send_open_in_their_folder_selected_each_with_the_extension_of_its_format()
    {
        await using var host = await StartAsync();
        var phone = await PairAsync(host);
        await using var _ = phone;
        byte[][] photos = [Jpeg(40_000), Png(70_000), Heic(33_000)];
        string[] formats = ["jpeg", "png", "heic"];

        for (var i = 0; i < photos.Length; i++)
        {
            AssertSaved(await SendPhotoAsync(phone, id: i + 1, batch: 7, photos[i]), i + 1, formats[i]);
        }

        await phone.SendAsync(new { v = 1, type = "photo.end", batch = 7 });
        AssertDone(await phone.ReceiveAsync(), batch: 7, saved: 3, shown: "folder");
        var revealed = Assert.Single(_shell.Revealed);
        Assert.Equal([".jpg", ".png", ".heic"], revealed.Select(p => Path.GetExtension(p)).ToArray());
        Assert.Equal(3, revealed.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        for (var i = 0; i < photos.Length; i++)
        {
            Assert.Equal(photos[i], await File.ReadAllBytesAsync(revealed[i], TestContext.Current.CancellationToken));
        }

        Assert.Empty(_shell.Opened);
        var report = Assert.Single(_reports);
        Assert.True(report.Heic);
        Assert.Contains("HEIF", PhotoWords.Describe(report), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Photos_that_arrive_in_the_same_second_get_numbered_names_and_nothing_is_overwritten()
    {
        Directory.CreateDirectory(Folder);
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 21, 12, 32, 5, TimeSpan.Zero));
        var taken = Path.Combine(Folder, PhotoFileNames.Candidate(clock.GetLocalNow(), MediaFormat.Jpeg, 0));
        await File.WriteAllTextAsync(taken, "the owner's own file", TestContext.Current.CancellationToken);
        await using var host = await StartAsync(time: clock);
        var phone = await PairAsync(host);
        await using var _ = phone;

        for (var id = 1; id <= 3; id++)
        {
            AssertSaved(await SendPhotoAsync(phone, id, batch: 1, Jpeg(2_000)), id, "jpeg");
        }

        Assert.Equal("the owner's own file", await File.ReadAllTextAsync(taken, TestContext.Current.CancellationToken));
        var names = Directory.GetFiles(Folder).Select(p => Path.GetFileName(p)).Order(StringComparer.Ordinal).ToList();
        var stem = PhotoFileNames.Base(clock.GetLocalNow());
        Assert.Equal([$"{stem} (2).jpg", $"{stem} (3).jpg", $"{stem} (4).jpg", $"{stem}.jpg"], names);
    }

    [Theory]
    [InlineData(PhotoAfterReceive.ShowInFolder, 1, "folder")]
    [InlineData(PhotoAfterReceive.Save, 1, "none")]
    [InlineData(PhotoAfterReceive.Save, 3, "none")]
    [InlineData(PhotoAfterReceive.Open, 2, "folder")]
    public async Task What_the_PC_shows_follows_the_owners_choice(PhotoAfterReceive after, int count, string shown)
    {
        _access.Settings = _access.Settings with { After = after };
        await using var host = await StartAsync();
        var phone = await PairAsync(host);
        await using var _ = phone;

        for (var id = 1; id <= count; id++)
        {
            AssertSaved(await SendPhotoAsync(phone, id, batch: 1, Jpeg(5_000)), id, "jpeg");
        }

        await phone.SendAsync(new { v = 1, type = "photo.end", batch = 1 });
        AssertDone(await phone.ReceiveAsync(), batch: 1, saved: count, shown);
        Assert.Empty(_shell.Opened);
        Assert.Equal(shown == "folder" ? 1 : 0, _shell.Revealed.Count);
        Assert.Equal(count, Directory.GetFiles(Folder).Length);
    }

    [Fact]
    public async Task When_Windows_cannot_open_a_photo_its_folder_opens_and_when_neither_works_it_is_still_saved()
    {
        _shell.OpenWorks = false;
        await using var host = await StartAsync();
        var phone = await PairAsync(host);
        await using var _ = phone;

        AssertSaved(await SendPhotoAsync(phone, 1, batch: 1, Heic(10_000)), 1, "heic");
        await phone.SendAsync(new { v = 1, type = "photo.end", batch = 1 });
        AssertDone(await phone.ReceiveAsync(), batch: 1, saved: 1, shown: "folder");

        _shell.RevealWorks = false;
        AssertSaved(await SendPhotoAsync(phone, 2, batch: 2, Jpeg(10_000)), 2, "jpeg");
        await phone.SendAsync(new { v = 1, type = "photo.end", batch = 2 });
        AssertDone(await phone.ReceiveAsync(), batch: 2, saved: 1, shown: "none");
        Assert.Equal(2, Directory.GetFiles(Folder).Length);
    }

    [Fact]
    public async Task Bytes_that_are_not_a_photo_are_refused_at_their_first_part_and_nothing_is_written()
    {
        await using var host = await StartAsync();
        var phone = await PairAsync(host);
        await using var _ = phone;
        var program = new byte[300_000];
        "MZ"u8.CopyTo(program); // A Windows program.
        RandomNumberGenerator.Fill(program.AsSpan(2));

        await phone.SendAsync(new { v = 1, type = "photo.offer", id = 1, batch = 1, bytes = program.Length });
        AssertAccepted(await phone.ReceiveAsync(), 1);

        // The phone sends a full window before it hears anything: those parts are discarded, the session goes on.
        for (var part = 0; part < PhotoProtocol.MaxInFlight; part++)
        {
            await phone.SendBinaryAsync(program[(part * PhotoProtocol.PartBytes)..((part + 1) * PhotoProtocol.PartBytes)]);
        }

        AssertRefused(await phone.ReceiveAsync(), 1, "not_image");
        await phone.PingAsync(1);
        Assert.Equal("pong", (await phone.ReceiveAsync()).GetProperty("type").GetString());
        Assert.False(Directory.Exists(Folder) && Directory.EnumerateFiles(Folder).Any());

        // The next photo goes through as usual.
        AssertSaved(await SendPhotoAsync(phone, 2, batch: 1, Png(50_000)), 2, "png");
        Assert.Single(Directory.GetFiles(Folder));
    }

    [Fact]
    public async Task Offers_the_PC_cannot_take_are_refused_without_being_accepted()
    {
        await using var host = await StartAsync();
        var phone = await PairAsync(host);
        await using var _ = phone;

        // M2.4: an offer larger than a photo may be a video, so it is accepted; its first bytes show it is a photo, and a
        // photo can't be that large.
        await phone.SendAsync(new { v = 1, type = "photo.offer", id = 1, batch = 1, bytes = PhotoProtocol.MaxPhotoBytes + 1 });
        AssertAccepted(await phone.ReceiveAsync(), 1);
        await phone.SendBinaryAsync(Jpeg(PhotoProtocol.PartBytes));
        AssertRefused(await phone.ReceiveAsync(), 1, "too_large");

        // One at a time: an offer while a photo is arriving is busy, and the first one carries on.
        await phone.SendAsync(new { v = 1, type = "photo.offer", id = 2, batch = 1, bytes = 50_000 });
        AssertAccepted(await phone.ReceiveAsync(), 2);
        await phone.SendAsync(new { v = 1, type = "photo.offer", id = 3, batch = 1, bytes = 50_000 });
        AssertRefused(await phone.ReceiveAsync(), 3, "busy");
        var photo = Jpeg(50_000);
        await phone.SendBinaryAsync(photo[..PhotoProtocol.PartBytes]);
        AssertAck(await phone.ReceiveAsync(), 2, 0);
        await phone.SendBinaryAsync(photo[PhotoProtocol.PartBytes..]);
        AssertAck(await phone.ReceiveAsync(), 2, 1);
        AssertSaved(await phone.ReceiveAsync(), 2, "jpeg");

        // Ids only increase within a session.
        await phone.SendAsync(new { v = 1, type = "photo.offer", id = 2, batch = 1, bytes = 100 });
        AssertRefused(await phone.ReceiveAsync(), 2, "duplicate");

        // Off on the PC: refused, whatever the size.
        _access.Settings = _access.Settings with { Enabled = false };
        AssertState(await phone.ReceiveAsync(), enabled: false);
        await phone.SendAsync(new { v = 1, type = "photo.offer", id = 9, batch = 2, bytes = 100 });
        AssertRefused(await phone.ReceiveAsync(), 9, "disabled");
        Assert.Single(Directory.GetFiles(Folder));
    }

    [Fact]
    public async Task Turning_photos_off_on_the_PC_stops_a_photo_on_its_way()
    {
        await using var host = await StartAsync();
        var phone = await PairAsync(host);
        await using var _ = phone;
        var photo = Jpeg(300_000);
        await phone.SendAsync(new { v = 1, type = "photo.offer", id = 1, batch = 1, bytes = photo.Length });
        AssertAccepted(await phone.ReceiveAsync(), 1);
        await phone.SendBinaryAsync(photo[..PhotoProtocol.PartBytes]);
        AssertAck(await phone.ReceiveAsync(), 1, 0);

        _access.Settings = _access.Settings with { Enabled = false };
        var answers = new[] { await phone.ReceiveAsync(), await phone.ReceiveAsync() };
        AssertRefused(answers.Single(a => a.GetProperty("type").GetString() == "photo.result"), 1, "disabled");
        AssertState(answers.Single(a => a.GetProperty("type").GetString() == "photo.state"), enabled: false);

        // Parts the phone sent before it heard so are discarded; the session goes on.
        for (var part = 1; part < PhotoProtocol.MaxInFlight; part++)
        {
            await phone.SendBinaryAsync(photo[(part * PhotoProtocol.PartBytes)..((part + 1) * PhotoProtocol.PartBytes)]);
        }

        await phone.PingAsync(1);
        Assert.Equal("pong", (await phone.ReceiveAsync()).GetProperty("type").GetString());
        Assert.False(Directory.Exists(Folder) && Directory.EnumerateFiles(Folder).Any());
    }

    [Fact]
    public async Task Cancel_drops_a_photo_still_arriving_and_the_next_one_goes_through()
    {
        await using var host = await StartAsync();
        var phone = await PairAsync(host);
        await using var _ = phone;
        var photo = Jpeg(200_000);
        await phone.SendAsync(new { v = 1, type = "photo.offer", id = 1, batch = 1, bytes = photo.Length });
        AssertAccepted(await phone.ReceiveAsync(), 1);
        await phone.SendBinaryAsync(photo[..PhotoProtocol.PartBytes]);
        await phone.SendAsync(new { v = 1, type = "photo.cancel", id = 1 });

        // M2.4: the part is acknowledged once written, unless the cancel came first; either way never after the answer.
        var answer = await phone.ReceiveAsync();
        if (answer.GetProperty("type").GetString() == "photo.ack")
        {
            AssertAck(answer, 1, 0);
            answer = await phone.ReceiveAsync();
        }

        AssertRefused(answer, 1, "cancelled");

        AssertSaved(await SendPhotoAsync(phone, 2, batch: 1, Jpeg(1_000)), 2, "jpeg");
        await phone.SendAsync(new { v = 1, type = "photo.end", batch = 1 });
        AssertDone(await phone.ReceiveAsync(), batch: 1, saved: 1, shown: "opened");
        Assert.Single(Directory.GetFiles(Folder));
        Assert.Equal(1, Assert.Single(_reports).Failed);
    }

    [Fact]
    public async Task A_binary_message_without_an_accepted_photo_closes_the_session()
    {
        await using var host = await StartAsync();
        var phone = await PairAsync(host);
        await using var _ = phone;

        await phone.SendBinaryAsync(Jpeg(1_000));

        Assert.Equal((int)WebSocketCloseStatus.InvalidMessageType, await phone.ReceiveCloseAsync());
    }

    [Fact]
    public async Task More_bytes_than_offered_close_the_session_and_nothing_is_written()
    {
        await using var host = await StartAsync();
        var phone = await PairAsync(host);
        await using var _ = phone;
        await phone.SendAsync(new { v = 1, type = "photo.offer", id = 1, batch = 1, bytes = 100 });
        AssertAccepted(await phone.ReceiveAsync(), 1);

        await phone.SendBinaryAsync(Jpeg(101));

        Assert.Equal(CloseCodes.ProtocolError, await phone.ReceiveCloseAsync());

        // A session closed for breaking the protocol keeps nothing for resuming: its temporary file goes.
        await Eventually.TrueAsync(() => !(Directory.Exists(Folder) && Directory.EnumerateFiles(Folder).Any()), "the temporary file is deleted");
        Assert.Equal(0, host.Server.Photos!.ParkedCount);
    }

    [Fact]
    public async Task An_empty_or_oversized_binary_message_closes_the_session()
    {
        await using var host = await StartAsync();
        var phone = await PairAsync(host);
        await using (phone)
        {
            await phone.SendAsync(new { v = 1, type = "photo.offer", id = 1, batch = 1, bytes = 1_000 });
            AssertAccepted(await phone.ReceiveAsync(), 1);
            await phone.SendBinaryAsync([]);
            Assert.Equal(CloseCodes.ProtocolError, await phone.ReceiveCloseAsync());
        }

        var other = await PairAsync(host);
        await using var _ = other;
        await other.SendAsync(new { v = 1, type = "photo.offer", id = 1, batch = 1, bytes = 100_000 });
        AssertAccepted(await other.ReceiveAsync(), 1);
        await other.SendBinaryAsync(Jpeg(PhotoProtocol.PartBytes + 1)); // Larger than a session reads.
        Assert.Equal((int)WebSocketCloseStatus.MessageTooBig, await other.ReceiveCloseAsync());
    }

    [Fact]
    public async Task A_session_that_ends_while_a_photo_arrives_keeps_it_hidden_for_resuming_and_shows_nothing()
    {
        await using var host = await StartAsync();
        var phone = await PairAsync(host);
        AssertSaved(await SendPhotoAsync(phone, 1, batch: 1, Jpeg(20_000)), 1, "jpeg");
        var photo = Jpeg(200_000);
        await phone.SendAsync(new { v = 1, type = "photo.offer", id = 2, batch = 1, bytes = photo.Length });
        AssertAccepted(await phone.ReceiveAsync(), 2);
        await phone.SendBinaryAsync(photo[..PhotoProtocol.PartBytes]);
        AssertAck(await phone.ReceiveAsync(), 2, 0);

        phone.Abort(); // Wi-Fi gone, the app in the background: no photo.end.
        await phone.DisposeAsync();

        await Eventually.TrueAsync(() => !_reports.IsEmpty, "the send is reported");
        var report = Assert.Single(_reports);
        Assert.Equal((1, 0, "none", true), (report.Saved, report.Failed, report.Shown, report.Interrupted)); // The second may still come.
        Assert.Empty(_shell.Opened);
        Assert.Empty(_shell.Revealed);
        Assert.Contains("before the connection ended", PhotoWords.Describe(report), StringComparison.Ordinal);

        // M2.4: the first photo under its name; of the second, only a hidden temporary file, kept for its device to go on.
        await Eventually.TrueAsync(() => host.Server.Photos!.ParkedCount == 1, "the upload is kept");
        var files = Directory.GetFiles(Folder);
        Assert.Single(files, f => (File.GetAttributes(f) & FileAttributes.Hidden) == 0 && Path.GetFileName(f).StartsWith("Photo ", StringComparison.Ordinal));
        var kept = Assert.Single(files, f => Path.GetFileName(f).StartsWith(".companion-", StringComparison.Ordinal));
        Assert.True((File.GetAttributes(kept) & FileAttributes.Hidden) != 0);
        Assert.Equal(PhotoProtocol.PartBytes, new FileInfo(kept).Length);
    }

    [Fact]
    public async Task A_photo_with_nothing_new_for_30_seconds_is_abandoned()
    {
        var clock = new ManualTimeProvider();
        await using var host = await HostHarness.StartAsync(
            o => o with { Tls = _tls, Photos = _access, PhotoShell = _shell, IdleTimeout = TimeSpan.FromSeconds(60) }, time: clock);
        var phone = await PairAsync(host);
        await using var _ = phone;
        var photo = Jpeg(100_000);
        await phone.SendAsync(new { v = 1, type = "photo.offer", id = 1, batch = 1, bytes = photo.Length });
        AssertAccepted(await phone.ReceiveAsync(), 1);
        await phone.SendBinaryAsync(photo[..PhotoProtocol.PartBytes]);
        AssertAck(await phone.ReceiveAsync(), 1, 0);

        clock.Advance(PhotoProtocol.IdleTimeout - TimeSpan.FromMilliseconds(1));
        await phone.PingAsync(1);
        Assert.Equal("pong", (await phone.ReceiveAsync()).GetProperty("type").GetString());
        clock.Advance(TimeSpan.FromMilliseconds(1));
        await phone.PingAsync(2);
        Assert.Equal("pong", (await phone.ReceiveAsync()).GetProperty("type").GetString());
        AssertRefused(await phone.ReceiveAsync(), 1, "timeout");

        // A part that was still on its way is discarded; the session goes on.
        await phone.SendBinaryAsync(photo[PhotoProtocol.PartBytes..(2 * PhotoProtocol.PartBytes)]);
        await phone.PingAsync(3);
        Assert.Equal("pong", (await phone.ReceiveAsync()).GetProperty("type").GetString());
        Assert.False(Directory.Exists(Folder) && Directory.EnumerateFiles(Folder).Any());
    }

    [Fact]
    public async Task A_drive_without_room_or_a_folder_that_cannot_be_made_refuses_the_photo_before_it_is_sent()
    {
        await using (var host = await StartAsync(freeSpace: _ => 10_000_000))
        {
            var phone = await PairAsync(host);
            await using var _ = phone;
            await phone.SendAsync(new { v = 1, type = "photo.offer", id = 1, batch = 1, bytes = 1_000 });
            AssertRefused(await phone.ReceiveAsync(), 1, "no_space");
        }

        var blocker = Path.Combine(_root.FullName, "a file");
        await File.WriteAllTextAsync(blocker, "not a folder", TestContext.Current.CancellationToken);
        _access.Settings = _access.Settings with { Folder = Path.Combine(blocker, "Photos") };
        await using (var host = await StartAsync())
        {
            var phone = await PairAsync(host);
            await using var _ = phone;
            await phone.SendAsync(new { v = 1, type = "photo.offer", id = 1, batch = 1, bytes = 1_000 });
            AssertRefused(await phone.ReceiveAsync(), 1, "write_failed");
        }
    }

    [Fact]
    public async Task A_new_send_may_start_before_the_PC_showed_the_last_one()
    {
        await using var host = await StartAsync();
        var phone = await PairAsync(host);
        await using var _ = phone;
        AssertSaved(await SendPhotoAsync(phone, 1, batch: 1, Jpeg(5_000)), 1, "jpeg");

        await phone.SendAsync(new { v = 1, type = "photo.end", batch = 1 });
        await phone.SendAsync(new { v = 1, type = "photo.offer", id = 2, batch = 2, bytes = 5_000 });
        AssertDone(await phone.ReceiveAsync(), batch: 1, saved: 1, shown: "opened");
        AssertAccepted(await phone.ReceiveAsync(), 2);
        await phone.SendBinaryAsync(Jpeg(5_000));
        AssertAck(await phone.ReceiveAsync(), 2, 0);
        AssertSaved(await phone.ReceiveAsync(), 2, "jpeg");
        await phone.SendAsync(new { v = 1, type = "photo.end", batch = 2 });
        AssertDone(await phone.ReceiveAsync(), batch: 2, saved: 1, shown: "opened");
        Assert.Equal(2, _shell.Opened.Count);

        // The end of a send the PC doesn't know (or already ended) shows nothing.
        await phone.SendAsync(new { v = 1, type = "photo.end", batch = 1 });
        AssertDone(await phone.ReceiveAsync(), batch: 1, saved: 0, shown: "none");
        Assert.Equal(2, _shell.Opened.Count);
    }

    [Fact]
    public async Task The_touchpad_keeps_moving_the_pointer_while_a_photo_arrives()
    {
        await using var host = await StartAsync();
        var phone = await PairAsync(host);
        await using var _ = phone;
        var photo = Jpeg(6 * PhotoProtocol.PartBytes);
        await phone.SendAsync(new { v = 1, type = "photo.offer", id = 1, batch = 1, bytes = photo.Length });
        AssertAccepted(await phone.ReceiveAsync(), 1);

        for (var part = 0; part < 6; part++)
        {
            await phone.SendBinaryAsync(photo[(part * PhotoProtocol.PartBytes)..((part + 1) * PhotoProtocol.PartBytes)]);
            await phone.MoveAsync(3, 0);
        }

        for (var part = 0; part < 6; part++)
        {
            AssertAck(await phone.ReceiveAsync(), 1, part);
        }

        AssertSaved(await phone.ReceiveAsync(), 1, "jpeg");
        await Eventually.TrueAsync(() => host.Input.Events.Count(e => e.StartsWith("move", StringComparison.Ordinal)) == 6, "every move arrived");
    }

    [Fact]
    public async Task Nothing_of_a_photo_or_its_file_reaches_the_host_logs()
    {
        var logs = new CapturingLoggerProvider();
        await using var host = await HostHarness.StartAsync(o => o with { Tls = _tls, Photos = _access, PhotoShell = _shell }, logs);
        var phone = await PairAsync(host);
        await using (phone)
        {
            AssertSaved(await SendPhotoAsync(phone, 1, batch: 1, Jpeg(40_000)), 1, "jpeg");
            await phone.SendAsync(new { v = 1, type = "photo.end", batch = 1 });
            AssertDone(await phone.ReceiveAsync(), batch: 1, saved: 1, shown: "opened");
        }

        Assert.DoesNotContain(logs.Messages, m => m.Contains("Photo 20", StringComparison.Ordinal) || m.Contains(_root.FullName, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<HostHarness> StartAsync(bool photos = true, Func<string, long?>? freeSpace = null, TimeProvider? time = null)
    {
        var host = await HostHarness.StartAsync(
            o => o with
            {
                Tls = _tls,
                Photos = photos ? _access : null,
                PhotoShell = _shell,
                PhotoFreeSpace = freeSpace,
            },
            time: time);
        if (host.Server.Photos is { } service)
        {
            service.BatchFinished += _reports.Enqueue;
        }

        return host;
    }

    /// <summary>A PC clock that stays on one second, so photos arrive "in the same second" every time.</summary>
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>Pairs and reads the switch's state the PC sends right after <c>session.ready</c>.</summary>
    private static async Task<PhoneClient> PairAsync(HostHarness host, string name = "Test phone")
    {
        var (phone, _, _) = await host.PairAsync(name);
        AssertState(await phone.ReceiveAsync(), enabled: host.Server.Photos!.Access.Enabled);
        return phone;
    }

    /// <summary>
    /// Sends a photo the way the phone does: the offer, then (once accepted) its parts, never more than the window ahead of
    /// the acknowledgements. Returns the photo.result (or the refusal of the offer).
    /// </summary>
    private static async Task<JsonElement> SendPhotoAsync(PhoneClient phone, int id, int batch, byte[] photo, int? expectParts = null)
    {
        await phone.SendAsync(new { v = 1, type = "photo.offer", id, batch, bytes = photo.Length });
        var answer = await phone.ReceiveAsync();
        if (answer.GetProperty("type").GetString() == "photo.result")
        {
            return answer;
        }

        AssertAccepted(answer, id);
        var parts = photo.Chunk(PhotoProtocol.PartBytes).ToList();
        if (expectParts is { } count)
        {
            Assert.Equal(count, parts.Count);
        }

        var (sent, acknowledged) = (0, 0);
        while (acknowledged < parts.Count)
        {
            while (sent < parts.Count && sent - acknowledged < PhotoProtocol.MaxInFlight)
            {
                await phone.SendBinaryAsync(parts[sent++]);
            }

            var reply = await phone.ReceiveAsync();
            if (reply.GetProperty("type").GetString() == "photo.result")
            {
                return reply;
            }

            AssertAck(reply, id, acknowledged++);
        }

        var result = await phone.ReceiveAsync();
        Assert.Equal("photo.result", result.GetProperty("type").GetString());
        return result;
    }

    [Fact]
    public async Task Videos_arrive_like_photos_are_named_Video_open_when_the_send_ends_and_the_phone_hears_the_PC_takes_them()
    {
        await using var host = await StartAsync();
        var (phone, _, _) = await host.PairAsync("Owner's iPhone");
        await using var _ = phone;
        var state = await phone.ReceiveAsync();
        AssertState(state, enabled: true);
        Assert.True(state.GetProperty("videos").GetBoolean()); // M2.4: a phone offers videos only to a PC that says so.

        var video = Mov(300_000);
        AssertSaved(await SendPhotoAsync(phone, id: 1, batch: 1, video, expectParts: 10), 1, "mov");
        AssertSaved(await SendPhotoAsync(phone, id: 2, batch: 1, Mp4(70_000)), 2, "mp4");
        AssertSaved(await SendPhotoAsync(phone, id: 3, batch: 1, Jpeg(20_000)), 3, "jpeg");
        await phone.SendAsync(new { v = 1, type = "photo.end", batch = 1 });
        AssertDone(await phone.ReceiveAsync(), batch: 1, saved: 3, shown: "folder");

        var files = Directory.GetFiles(Folder).Select(p => Path.GetFileName(p)).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(3, files.Count);
        Assert.Matches(@"^Photo \d{4}-\d{2}-\d{2} \d{6}\.jpg$", files[0]);
        Assert.Matches(@"^Video \d{4}-\d{2}-\d{2} \d{6}\.mov$", files[1]);
        Assert.Matches(@"^Video \d{4}-\d{2}-\d{2} \d{6}\.mp4$", files[2]);
        Assert.Equal(video, await File.ReadAllBytesAsync(Path.Combine(Folder, files[1]), TestContext.Current.CancellationToken));
        Assert.DoesNotContain(Directory.GetFiles(Folder), f => (File.GetAttributes(f) & FileAttributes.Hidden) != 0); // None left hidden.

        var report = Assert.Single(_reports);
        Assert.Equal((3, 2), (report.Saved, report.Videos));
        Assert.Contains("a photo and 2 videos", PhotoWords.Describe(report), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_lost_connection_keeps_what_arrived_and_the_same_phone_goes_on_from_there()
    {
        await using var host = await StartAsync();
        var (phone, deviceId, secret) = await host.PairAsync();
        AssertState(await phone.ReceiveAsync(), enabled: true);
        var photo = Jpeg(200_000); // Seven parts.
        await phone.SendAsync(new { v = 1, type = "photo.offer", id = 1, batch = 1, bytes = photo.Length });
        var accept = await phone.ReceiveAsync();
        AssertAccepted(accept, 1);
        var key = accept.GetProperty("key").GetString()!;
        Assert.Matches("^[A-Za-z0-9_-]{22}$", key);
        Assert.False(accept.TryGetProperty("from", out _)); // A new upload starts at the beginning.
        for (var part = 0; part < 3; part++)
        {
            await phone.SendBinaryAsync(photo.AsSpan(part * PhotoProtocol.PartBytes, PhotoProtocol.PartBytes).ToArray());
            AssertAck(await phone.ReceiveAsync(), 1, part);
        }

        phone.Abort(); // The app went to the background.
        await phone.DisposeAsync();
        await Eventually.TrueAsync(() => host.Server.Photos!.ParkedCount == 1, "the upload is kept");

        await using var again = await host.AuthenticateAsync(deviceId, secret);
        AssertState(await again.ReceiveAsync(), enabled: true);
        await again.SendAsync(new { v = 1, type = "photo.offer", id = 1, batch = 1, bytes = photo.Length, resume = key });
        var resumed = await again.ReceiveAsync();
        AssertAccepted(resumed, 1);
        Assert.Equal(key, resumed.GetProperty("key").GetString());
        var from = resumed.GetProperty("from").GetInt64();
        Assert.Equal(3L * PhotoProtocol.PartBytes, from);
        for (var part = 3; part * PhotoProtocol.PartBytes < photo.Length; part++)
        {
            var start = part * PhotoProtocol.PartBytes;
            await again.SendBinaryAsync(photo.AsSpan(start, Math.Min(PhotoProtocol.PartBytes, photo.Length - start)).ToArray());
            AssertAck(await again.ReceiveAsync(), 1, part); // Counted from the start of the file.
        }

        AssertSaved(await again.ReceiveAsync(), 1, "jpeg");
        var file = Assert.Single(Directory.GetFiles(Folder));
        Assert.Equal(photo, await File.ReadAllBytesAsync(file, TestContext.Current.CancellationToken));
        Assert.Equal(0, host.Server.Photos!.ParkedCount);
    }

    [Fact]
    public async Task Only_the_same_phone_can_resume_and_an_upload_already_saved_is_never_saved_twice()
    {
        await using var host = await StartAsync();
        var (owner, ownerId, ownerSecret) = await host.PairAsync("Owner's iPhone");
        AssertState(await owner.ReceiveAsync(), enabled: true);
        var photo = Jpeg(100_000);
        await owner.SendAsync(new { v = 1, type = "photo.offer", id = 1, batch = 1, bytes = photo.Length });
        var key = (await owner.ReceiveAsync()).GetProperty("key").GetString()!;
        await owner.SendBinaryAsync(photo[..PhotoProtocol.PartBytes]);
        AssertAck(await owner.ReceiveAsync(), 1, 0);
        owner.Abort();
        await owner.DisposeAsync();
        await Eventually.TrueAsync(() => host.Server.Photos!.ParkedCount == 1, "the upload is kept");

        // Another paired phone with the same key and size starts over: it never sees the owner's bytes.
        var (other, _, _) = await host.PairAsync("Other iPhone");
        await using (other)
        {
            AssertState(await other.ReceiveAsync(), enabled: true);
            await other.SendAsync(new { v = 1, type = "photo.offer", id = 1, batch = 1, bytes = photo.Length, resume = key });
            var fresh = await other.ReceiveAsync();
            AssertAccepted(fresh, 1);
            Assert.False(fresh.TryGetProperty("from", out _));
            Assert.NotEqual(key, fresh.GetProperty("key").GetString());
            await other.SendAsync(new { v = 1, type = "photo.cancel", id = 1 });
            AssertRefused(await other.ReceiveAsync(), 1, "cancelled");
        }

        Assert.Equal(1, host.Server.Photos!.ParkedCount); // Still the owner's.

        // The owner finishes it; the answer is lost with the connection, so the phone offers it again: answered, not repeated.
        await using var again = await host.AuthenticateAsync(ownerId, ownerSecret);
        AssertState(await again.ReceiveAsync(), enabled: true);
        await again.SendAsync(new { v = 1, type = "photo.offer", id = 1, batch = 1, bytes = photo.Length, resume = key });
        Assert.Equal(PhotoProtocol.PartBytes, (await again.ReceiveAsync()).GetProperty("from").GetInt64());
        for (var part = 1; part * PhotoProtocol.PartBytes < photo.Length; part++)
        {
            var start = part * PhotoProtocol.PartBytes;
            await again.SendBinaryAsync(photo.AsSpan(start, Math.Min(PhotoProtocol.PartBytes, photo.Length - start)).ToArray());
            AssertAck(await again.ReceiveAsync(), 1, part);
        }

        AssertSaved(await again.ReceiveAsync(), 1, "jpeg");
        await again.SendAsync(new { v = 1, type = "photo.offer", id = 2, batch = 1, bytes = photo.Length, resume = key });
        AssertSaved(await again.ReceiveAsync(), 2, "jpeg");
        await again.SendAsync(new { v = 1, type = "photo.end", batch = 1 });
        AssertDone(await again.ReceiveAsync(), batch: 1, saved: 2, shown: "folder"); // The same file, counted for this send.
        Assert.Single(Directory.GetFiles(Folder));
    }

    [Fact]
    public async Task An_upload_kept_for_resuming_is_deleted_when_its_time_is_up_and_when_the_host_stops()
    {
        var clock = new MovableClock(DateTimeOffset.UtcNow);
        var host = await StartAsync(time: clock);
        try
        {
            var (phone, deviceId, secret) = await host.PairAsync();
            AssertState(await phone.ReceiveAsync(), enabled: true);
            var photo = Jpeg(100_000);
            await phone.SendAsync(new { v = 1, type = "photo.offer", id = 1, batch = 1, bytes = photo.Length });
            var key = (await phone.ReceiveAsync()).GetProperty("key").GetString()!;
            await phone.SendBinaryAsync(photo[..PhotoProtocol.PartBytes]);
            AssertAck(await phone.ReceiveAsync(), 1, 0);
            phone.Abort();
            await phone.DisposeAsync();
            await Eventually.TrueAsync(() => host.Server.Photos!.ParkedCount == 1, "the upload is kept");

            clock.Now += PhotoProtocol.ResumeGrace;
            host.Server.Photos!.CollectExpired();

            Assert.Equal(0, host.Server.Photos.ParkedCount);
            Assert.Empty(Directory.GetFiles(Folder));
            await using var again = await host.AuthenticateAsync(deviceId, secret);
            AssertState(await again.ReceiveAsync(), enabled: true);
            await again.SendAsync(new { v = 1, type = "photo.offer", id = 1, batch = 1, bytes = photo.Length, resume = key });
            Assert.False((await again.ReceiveAsync()).TryGetProperty("from", out _)); // Too late: it starts over.
            await again.SendBinaryAsync(photo[..PhotoProtocol.PartBytes]);
            AssertAck(await again.ReceiveAsync(), 1, 0);
            again.Abort();
        }
        finally
        {
            await Eventually.TrueAsync(() => host.Server.Photos!.ParkedCount == 1, "the second upload is kept");
            await host.DisposeAsync();
        }

        Assert.Empty(Directory.GetFiles(Folder)); // The host stopped: nothing can resume it any more.
    }

    [Fact]
    public async Task A_temporary_file_left_over_from_a_crash_is_cleaned_up_after_a_day_and_never_anything_else()
    {
        Directory.CreateDirectory(Folder);
        var stale = Path.Combine(Folder, $".companion-{Guid.NewGuid():N}.tmp");
        var recent = Path.Combine(Folder, $".companion-{Guid.NewGuid():N}.tmp");
        var lookalike = Path.Combine(Folder, ".companion-notes.tmp");
        foreach (var path in new[] { stale, recent, lookalike })
        {
            await File.WriteAllBytesAsync(path, [1, 2, 3], TestContext.Current.CancellationToken);
        }

        File.SetLastWriteTimeUtc(stale, DateTime.UtcNow.AddDays(-2));
        File.SetLastWriteTimeUtc(lookalike, DateTime.UtcNow.AddDays(-2));
        await using var host = await StartAsync();
        var phone = await PairAsync(host);
        await using var _ = phone;

        AssertSaved(await SendPhotoAsync(phone, 1, batch: 1, Jpeg(5_000)), 1, "jpeg");

        Assert.False(File.Exists(stale));
        Assert.True(File.Exists(recent)); // Maybe another upload's.
        Assert.True(File.Exists(lookalike)); // Not Companion's name: never touched.
    }

    /// <summary>A PC clock the test moves (time of day only; timestamps keep running).</summary>
    private sealed class MovableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }


    private static IEnumerable<string?> Features(PhoneClient phone) =>
        phone.Ready.GetProperty("features").EnumerateArray().Select(f => f.GetString());

    private static void AssertState(JsonElement message, bool enabled)
    {
        Assert.Equal("photo.state", message.GetProperty("type").GetString());
        Assert.Equal(enabled, message.GetProperty("enabled").GetBoolean());
    }

    private static void AssertAccepted(JsonElement message, int id)
    {
        Assert.Equal("photo.accept", message.GetProperty("type").GetString());
        Assert.Equal(id, message.GetProperty("id").GetInt32());
    }

    private static void AssertAck(JsonElement message, int id, int part)
    {
        Assert.Equal("photo.ack", message.GetProperty("type").GetString());
        Assert.Equal((id, part), (message.GetProperty("id").GetInt32(), message.GetProperty("part").GetInt32()));
    }

    private static void AssertSaved(JsonElement message, int id, string format)
    {
        Assert.Equal("photo.result", message.GetProperty("type").GetString());
        Assert.Equal(id, message.GetProperty("id").GetInt32());
        Assert.True(message.GetProperty("ok").GetBoolean(), message.GetRawText());
        Assert.Equal(format, message.GetProperty("format").GetString());
    }

    private static void AssertRefused(JsonElement message, int id, string error)
    {
        Assert.Equal("photo.result", message.GetProperty("type").GetString());
        Assert.Equal(id, message.GetProperty("id").GetInt32());
        Assert.False(message.GetProperty("ok").GetBoolean());
        Assert.Equal(error, message.GetProperty("error").GetString());
    }

    private static void AssertDone(JsonElement message, int batch, int saved, string shown)
    {
        Assert.Equal("photo.done", message.GetProperty("type").GetString());
        Assert.Equal((batch, saved, shown), (message.GetProperty("batch").GetInt32(), message.GetProperty("saved").GetInt32(), message.GetProperty("shown").GetString()));
    }

    private static byte[] Jpeg(int size) => WithHead(size, Convert.FromHexString("ffd8ffe000104a46494600010100000100010000"));

    private static byte[] Png(int size) => WithHead(size, Convert.FromHexString("89504e470d0a1a0a0000000d49484452"));

    private static byte[] Heic(int size) => WithHead(size, Convert.FromHexString("000000186674797068656963000000006d69663168656963"));

    private static byte[] Mov(int size) => WithHead(size, Convert.FromHexString("00000014667479707174202000000000717420200000000877696465"));

    private static byte[] Mp4(int size) => WithHead(size, Convert.FromHexString("00000018667479706d7034320000000069736f6d6d703432"));

    private static byte[] WithHead(int size, byte[] head)
    {
        var bytes = new byte[size];
        RandomNumberGenerator.Fill(bytes);
        head.AsSpan(0, Math.Min(head.Length, size)).CopyTo(bytes);
        return bytes;
    }
}
