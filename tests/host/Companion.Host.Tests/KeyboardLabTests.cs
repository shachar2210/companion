using System.Globalization;
using System.Text.Json;
using Companion.Core.Protocol;
using Companion.Core.Transfers;

namespace Companion.Host.Tests;

/// <summary>
/// S2 keyboard lab (development only): recordings from the phone's ?lab panel are saved as files on
/// the PC only with <c>--keyboard-lab</c>, only over TLS, never touch the clipboard or the keyboard,
/// and never overwrite anything.
/// </summary>
public sealed class KeyboardLabArchiveTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 3, 18, 30, 5, TimeSpan.Zero);
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "companion-lab-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void Saves_a_recording_under_a_name_chosen_by_the_PC()
    {
        var archive = new KeyboardLabArchive(_directory);
        var json = Recording("hebrew", "שלום עולם 👋");

        var (fileName, error) = archive.Save(json, Now);

        Assert.Null(error);
        Assert.Equal($"s2-hebrew-{Stamp}-1.json", fileName);
        Assert.Equal(json, File.ReadAllText(Path.Combine(_directory, fileName!)));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1,2,3]")]
    [InlineData("{\"kind\":\"something-else\",\"version\":1}")]
    [InlineData("{\"kind\":\"companion-keyboard-lab\",\"version\":2}")]
    [InlineData("{\"kind\":\"companion-keyboard-lab\",\"version\":\"1\"}")]
    [InlineData("{\"kind\":\"companion-keyboard-lab\"}")]
    public void Refuses_anything_that_is_not_a_lab_recording_and_writes_nothing(string content)
    {
        var archive = new KeyboardLabArchive(_directory);

        var (fileName, error) = archive.Save(content, Now);

        Assert.Null(fileName);
        Assert.Equal(TransferErrors.Invalid, error);
        Assert.False(Directory.Exists(_directory) && Directory.EnumerateFiles(_directory).Any());
    }

    [Theory]
    [InlineData("../../Windows/System32/evil", "windowssystem32evil")]
    [InlineData("C:\\temp\\x", "ctempx")]
    [InlineData("", "recording")]
    [InlineData("...", "recording")]
    [InlineData("Delete-Sentinel", "delete-sentinel")]
    [InlineData("a-very-long-scenario-name-that-goes-on-and-on", "a-very-long-scenario-name-that-g")]
    public void Scenario_names_from_the_phone_become_safe_file_name_parts(string scenario, string expected)
    {
        Assert.Equal(expected, KeyboardLabArchive.Sanitize(scenario));
    }

    [Fact]
    public void A_missing_or_non_string_scenario_is_saved_as_recording()
    {
        var archive = new KeyboardLabArchive(_directory);

        var (fileName, _) = archive.Save("{\"kind\":\"companion-keyboard-lab\",\"version\":1,\"scenario\":42}", Now);

        Assert.StartsWith("s2-recording-", fileName, StringComparison.Ordinal);
    }

    [Fact]
    public void Never_overwrites_an_existing_file()
    {
        Directory.CreateDirectory(_directory);
        var taken = Path.Combine(_directory, $"s2-english-{Stamp}-1.json");
        File.WriteAllText(taken, "keep me");
        var archive = new KeyboardLabArchive(_directory);

        var (fileName, error) = archive.Save(Recording("english", "x"), Now);

        Assert.Null(error);
        Assert.Equal($"s2-english-{Stamp}-2.json", fileName);
        Assert.Equal("keep me", File.ReadAllText(taken));
    }

    [Fact]
    public void Reports_a_write_failure_without_throwing()
    {
        // The "directory" is a file, so it can't be created or written into.
        Directory.CreateDirectory(_directory);
        var blocked = Path.Combine(_directory, "not-a-folder");
        File.WriteAllText(blocked, "file");
        var archive = new KeyboardLabArchive(blocked);

        var (fileName, error) = archive.Save(Recording("english", "x"), Now);

        Assert.Null(fileName);
        Assert.Equal(TransferErrors.WriteFailed, error);
    }

    private static string Stamp => Now.ToLocalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);

    internal static string Recording(string scenario, string value) => JsonSerializer.Serialize(new
    {
        kind = KeyboardLabArchive.Kind,
        version = 1,
        scenario,
        events = new object[] { new { t = 0, type = "input", value } },
    });
}

public sealed class KeyboardLabCommandLineTests
{
    [Fact]
    public void The_lab_is_off_unless_asked_for()
    {
        Assert.True(HostCommandLine.TryParse(["--tls-cert", "chain.pem", "--tls-key", "key.pem"], out var commandLine, out _));

        Assert.Null(commandLine.KeyboardLab);
    }

    [Fact]
    public void Keyboard_lab_takes_a_folder()
    {
        Assert.True(HostCommandLine.TryParse(["--tls-cert", "chain.pem", "--tls-key", "key.pem", "--keyboard-lab", "s2"], out var commandLine, out var error), error);
        Assert.Equal("s2", commandLine.KeyboardLab);

        Assert.False(HostCommandLine.TryParse(["--tls-cert", "chain.pem", "--tls-key", "key.pem", "--keyboard-lab"], out _, out error));
        Assert.Contains("--keyboard-lab", error, StringComparison.Ordinal);
    }
}

/// <summary>The lab delivery end to end: gated like every transfer, and only with --keyboard-lab.</summary>
public sealed class KeyboardLabDeliveryTests : IDisposable
{
    private const string Name = "companion.test";
    private readonly TestCertificateFiles _files = TestCertificateFiles.Create([Name]);
    private readonly TlsCertificate _tls;
    private readonly FakeClipboard _clipboard = new();
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "companion-lab-" + Guid.NewGuid().ToString("N"));

    public KeyboardLabDeliveryTests() => _tls = TlsCertificate.Load(_files.CertificatePath, _files.KeyPath, DateTimeOffset.UtcNow);

    public void Dispose()
    {
        _tls.Dispose();
        _files.Dispose();
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public async Task A_recording_is_saved_as_a_file_and_never_reaches_the_clipboard_or_the_keyboard()
    {
        const string Canary = "CANARY-lab שלום 👋";
        using var logger = new CapturingLoggerProvider();
        await using var host = await HostHarness.StartAsync(o => o with { Tls = _tls, Clipboard = _clipboard, KeyboardLabDirectory = _directory }, logger);
        var reports = new List<TransferReport>();
        host.Server.TransferFinished += reports.Add;
        var announced = 0;
        host.Server.TextInjecting += () => Interlocked.Increment(ref announced);
        var (phone, _, _) = await host.PairAsync("Lab phone");
        await using var _ = phone;
        var recording = KeyboardLabArchiveTests.Recording("emoji", Canary);

        var result = await phone.SendTextAsync("lab-1", "lab", recording);

        Assert.True(result.GetProperty("ok").GetBoolean());
        var file = Assert.Single(Directory.GetFiles(_directory));
        Assert.StartsWith("s2-emoji-", Path.GetFileName(file), StringComparison.Ordinal);
        Assert.Equal(recording, File.ReadAllText(file));
        Assert.Equal(0, _clipboard.Writes);
        Assert.Empty(host.Input.Events);
        Assert.Equal(0, announced);
        await Eventually.TrueAsync(() => reports.Count == 1, "the save was reported");
        Assert.Equal(new TransferReport("Lab phone", TransferDirection.ToPc, TransferDelivery.Lab, recording.Length, null, null), reports[0]);
        Assert.DoesNotContain(logger.Messages, m => m.Contains("CANARY", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Without_keyboard_lab_the_host_refuses_and_writes_nothing()
    {
        await using var host = await HostHarness.StartAsync(o => o with { Tls = _tls, Clipboard = _clipboard });
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        var result = await phone.SendTextAsync("lab-1", "lab", KeyboardLabArchiveTests.Recording("english", "x"));

        Assert.False(result.GetProperty("ok").GetBoolean());
        Assert.Equal(TransferErrors.NotAvailable, result.GetProperty("error").GetString());
        Assert.False(Directory.Exists(_directory));
        Assert.Equal(0, _clipboard.Writes);
    }

    [Fact]
    public async Task Content_that_is_not_a_recording_is_refused()
    {
        await using var host = await HostHarness.StartAsync(o => o with { Tls = _tls, Clipboard = _clipboard, KeyboardLabDirectory = _directory });
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        var result = await phone.SendTextAsync("lab-1", "lab", "plain text, not a recording");

        Assert.False(result.GetProperty("ok").GetBoolean());
        Assert.Equal(TransferErrors.Invalid, result.GetProperty("error").GetString());
        Assert.False(Directory.Exists(_directory) && Directory.EnumerateFiles(_directory).Any());
    }

    [Fact]
    public async Task Over_the_development_transport_a_recording_closes_the_session_with_4009_and_nothing_is_written()
    {
        await using var host = await HostHarness.StartAsync(o => o with { Clipboard = _clipboard, KeyboardLabDirectory = _directory });
        var (phone, _, _) = await host.PairAsync();
        await using var _ = phone;

        await phone.SendPartAsync("lab-1", "lab", 0, 1, KeyboardLabArchiveTests.Recording("english", "x"));

        Assert.Equal(CloseCodes.FeatureUnavailable, await phone.ReceiveCloseAsync());
        Assert.False(Directory.Exists(_directory));
    }
}
