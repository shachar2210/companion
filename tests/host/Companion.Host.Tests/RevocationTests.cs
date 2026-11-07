using System.Net;
using System.Windows.Forms;
using Companion.Core.Pairing;
using Companion.Core.Protocol;
using Companion.Desktop;

namespace Companion.Host.Tests;

/// <summary>
/// Revoking trusted phones (bug of 2026-11-07: Revoke and Revoke all crashed in the confirmation dialog, so nothing
/// was revoked). The runtime at the four-device limit, with a connected and a disconnected phone; the window's
/// Revoke buttons through their confirmation; and the dialog itself. Throwaway certificate, in-memory stores,
/// loopback: the owner's trusted devices are never touched.
/// </summary>
public sealed class RevocationTests : IDisposable
{
    private const string Name = "companion.test";
    private readonly TestCertificateFiles _files = TestCertificateFiles.Create([Name]);
    private readonly string _state = Directory.CreateTempSubdirectory("companion-revoke-").FullName;
    private readonly MemoryDeviceStore _store = new();

    public void Dispose()
    {
        _files.Dispose();
        Directory.Delete(_state, recursive: true);
    }

    private async Task<HostRuntime> StartAsync()
    {
        var runtime = new HostRuntime(
            new HostRuntimeOptions { CertificatePath = _files.CertificatePath, KeyPath = _files.KeyPath, Address = IPAddress.Loopback, Port = 0, StateDirectory = _state, DryRun = true, NoDnsUpdate = true },
            (_, _) => throw new InvalidOperationException("no network question expected"),
            new HostPlatform { DeviceStore = _ => _store, ApprovedNetworkStore = _ => new Core.Networking.MemoryApprovedNetworkStore(), Foreground = () => new FakeForegroundApps(), FirewallRules = () => null });
        var result = await runtime.StartAsync();
        Assert.True(result.IsStarted, result.Message);
        return runtime;
    }

    private static Task<PhoneClient> ConnectAsync(HostRuntime runtime) =>
        PhoneClient.ConnectAsync(new Uri($"wss://127.0.0.1:{runtime.Server!.BaseUri.Port}/ws"), $"https://{Name}:{runtime.Server.BaseUri.Port}", runtime.Tls!.Certificate);

    private static async Task<PhoneClient> SignInAsync(HostRuntime runtime, DeviceCredential credential)
    {
        var phone = await ConnectAsync(runtime);
        await phone.SendAsync(new { v = 1, type = "auth.request", deviceId = credential.Device.DeviceId, secret = credential.Secret });
        Assert.Equal("session.ready", (await phone.ReceiveAsync()).GetProperty("type").GetString());
        return phone;
    }

    private static async Task<int?> SignInRefusedAsync(HostRuntime runtime, DeviceCredential credential)
    {
        await using var phone = await ConnectAsync(runtime);
        await phone.SendAsync(new { v = 1, type = "auth.request", deviceId = credential.Device.DeviceId, secret = credential.Secret });
        return await phone.ReceiveCloseAsync();
    }

    private static List<DeviceCredential> FillToLimit(HostRuntime runtime) =>
        [.. Enumerable.Range(1, runtime.DeviceCapacity).Select(i => runtime.Server!.Devices.TryAdd($"Phone {i}", pairedSecurely: true)!)];

    [Fact]
    public async Task At_the_four_device_limit_a_connected_and_a_disconnected_phone_can_both_be_revoked()
    {
        await using var runtime = await StartAsync();
        var phones = FillToLimit(runtime);
        Assert.Equal(4, runtime.ListDevices().Count);
        Assert.Equal(PairingCodeProblem.DeviceLimit, runtime.NewPairingCode(out _));
        await using var connected = await SignInAsync(runtime, phones[0]);
        Assert.Equal(phones[0].Device.DeviceId, runtime.ActiveDeviceId);

        // The connected phone: revoked, saved, and its session closed as revoked.
        var first = runtime.Revoke(phones[0].Device.DeviceId);
        Assert.Equal(RevocationPersistence.Saved, first.Persistence);
        Assert.Equal(CloseCodes.Revoked, await connected.ReceiveCloseAsync());
        Assert.Null(runtime.ActiveDeviceId);

        // A disconnected phone: revoked and saved the same way.
        var second = runtime.Revoke(phones[1].Device.DeviceId);
        Assert.Equal(RevocationPersistence.Saved, second.Persistence);
        Assert.Equal(new[] { phones[2].Device.DeviceId, phones[3].Device.DeviceId }.Order(), runtime.ListDevices().Select(d => d.DeviceId).Order());
        Assert.Equal(2, _store.Load().Devices.Count); // What a restart would load.

        // Neither credential works again; the others still do; the freed slots allow pairing.
        Assert.Equal(CloseCodes.Revoked, await SignInRefusedAsync(runtime, phones[0]));
        Assert.Equal(CloseCodes.Revoked, await SignInRefusedAsync(runtime, phones[1]));
        await using (await SignInAsync(runtime, phones[2]))
        {
        }

        Assert.Equal(PairingCodeProblem.None, runtime.NewPairingCode(out var code));
        Assert.NotNull(code);
    }

    [Fact]
    public async Task Revoke_all_at_the_limit_disconnects_and_refuses_every_phone()
    {
        await using var runtime = await StartAsync();
        var phones = FillToLimit(runtime);
        await using var connected = await SignInAsync(runtime, phones[3]);

        var result = runtime.RevokeAll();

        Assert.Equal(RevocationPersistence.Saved, result.Persistence);
        Assert.Equal(4, result.Removed.Count);
        Assert.Equal(CloseCodes.Revoked, await connected.ReceiveCloseAsync());
        Assert.Empty(runtime.ListDevices());
        Assert.Empty(_store.Load().Devices);
        foreach (var phone in phones)
        {
            Assert.Equal(CloseCodes.Revoked, await SignInRefusedAsync(runtime, phone));
        }
    }

    // ---- The window: the confirmation, then the revocation

    private sealed class Answers(bool confirm) : IDialogs
    {
        public List<string> Asked { get; } = [];

        public List<string> Told { get; } = [];

        public bool Confirm(string title, string message, string confirm1, bool danger = true)
        {
            Asked.Add($"{title}|{confirm1}|{danger}");
            return confirm;
        }

        public void Inform(string title, string message) => Told.Add(title);
    }

    [Fact]
    public void The_confirmation_dialog_builds_without_showing_and_focuses_Cancel_for_a_destructive_action()
    {
        // The bug: setting the focus in the constructor threw "Invisible or disabled control cannot be activated".
        DesktopUiTests.OnSta(() =>
        {
            using var revoke = new ThemedDialog("Revoke this phone?", "It is disconnected.", "Revoke", "Cancel", danger: true);
            Assert.Equal("Cancel", revoke.InitialFocus.Text);
            Assert.Null(revoke.AcceptButton); // Enter never confirms a destructive action.
            using var allow = new ThemedDialog("Allow phones on “Home”?", "Only your own network.", "Allow", "Cancel", danger: false);
            Assert.Equal("Allow", allow.InitialFocus.Text);
            using var notice = new ThemedDialog("Revocation", "Done.", "OK", null, danger: false);
            Assert.Equal("OK", notice.InitialFocus.Text);
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Revoke_and_Revoke_all_ask_first_and_act_only_on_confirm(bool confirm)
    {
        DesktopUiTests.OnSta(() =>
        {
            var now = DateTimeOffset.UtcNow;
            var host = new FakeDesktopHost { ActiveDeviceId = "a" };
            for (var i = 0; i < 4; i++)
            {
                host.TrustedDevices.Add(new TrustedDevice(((char)('a' + i)).ToString(), $"Phone {i + 1}", now.AddDays(-3), now, now.AddDays(90), true));
            }

            var answers = new Answers(confirm);
            using var window = new MainWindow(host, TrayIcons.LoadMark(new System.Drawing.Size(32, 32))) { DialogsOverride = answers };
            _ = window.Handle;
            window.Navigate(PageKind.Devices);

            var buttons = Descendants(window).OfType<FlatButton>().ToList();
            buttons.First(b => b.AccessibleName == "Revoke Phone 2").Press(); // A disconnected phone.
            buttons.First(b => b.AccessibleName == "Revoke Phone 1").Press(); // The connected one.
            Descendants(window).OfType<FlatButton>().First(b => b.Text == "Revoke all…").Press();

            Assert.Equal(["Revoke this phone?|Revoke|True", "Revoke this phone?|Revoke|True", "Revoke every phone?|Revoke all|True"], answers.Asked);
            Assert.Equal(confirm ? ["Revoke b", "Revoke a", "RevokeAll"] : [], host.Calls.Where(c => c.StartsWith("Revoke", StringComparison.Ordinal)));
        });
    }

    private static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var grandchild in Descendants(child))
            {
                yield return grandchild;
            }
        }
    }
}
