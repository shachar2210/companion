using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using Companion.Core.Networking;
using Companion.Core.Protocol;
using Companion.Core.Screen;

namespace Companion.Core.Tests;

public sealed class FeaturePolicyTests
{
    private static readonly Feature[] Both = [Feature.Keyboard, Feature.Clipboard];

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    public void Features_need_TLS_a_securely_paired_device_and_an_approved_network(bool tls, bool pairedSecurely, bool approvedNetwork)
    {
        Assert.Empty(FeaturePolicy.Grant(new SessionSecurity(tls, pairedSecurely, approvedNetwork), Both));
    }

    [Fact]
    public void A_fully_secure_session_gets_the_implemented_features()
    {
        Assert.Equal(Both.ToHashSet(), FeaturePolicy.Grant(new SessionSecurity(true, true, true), Both));
    }

    [Fact]
    public void Every_feature_is_implemented_and_only_a_fully_secure_session_gets_them()
    {
        Assert.Equal(
            [Feature.Keyboard, Feature.Clipboard, Feature.Context, Feature.Screen, Feature.Photos, Feature.Files, Feature.Notifications, Feature.Buttons, Feature.Media, Feature.Power],
            FeaturePolicy.Implemented);
        Assert.Equal(new HashSet<Feature>(Enum.GetValues<Feature>()), FeaturePolicy.Grant(new SessionSecurity(true, true, true)));
        Assert.Empty(FeaturePolicy.Grant(new SessionSecurity(EncryptedTransport: false, DevicePairedSecurely: true, NetworkApproved: true)));
        Assert.Empty(FeaturePolicy.Grant(new SessionSecurity(EncryptedTransport: true, DevicePairedSecurely: false, NetworkApproved: true)));
        Assert.Empty(FeaturePolicy.Grant(new SessionSecurity(EncryptedTransport: true, DevicePairedSecurely: true, NetworkApproved: false)));
    }
}

public sealed class MessageGateTests
{
    private static readonly IReadOnlySet<Feature> None = new HashSet<Feature>();
    private static readonly MessageRule KeyboardRule = new(MessageBudget.Keyboard, 1024, Feature.Keyboard);
    private static readonly MessageRule TransferRule = new(MessageBudget.Transfer, ProtocolConstants.MaxFrameBytes, Feature.Clipboard);

    private readonly ManualTimeProvider _time = new();

    [Fact]
    public void Screen_preview_requests_need_the_screen_feature_and_flooding_them_closes_the_session()
    {
        var gate = new MessageGate(RateBudgets.Default, _time);
        var screen = new HashSet<Feature> { Feature.Screen };
        var everythingElse = new HashSet<Feature> { Feature.Keyboard, Feature.Clipboard, Feature.Context };

        Assert.Equal(Admission.FeatureUnavailable, gate.Admit(new ScreenOpenMessage(), 40, None));
        Assert.Equal(Admission.FeatureUnavailable, gate.Admit(new ScreenCaptureMessage(1, 0), 60, everythingElse));
        Assert.Equal(Admission.FeatureUnavailable, gate.Admit(new ScreenCloseMessage(), 40, everythingElse));
        Assert.Equal(Admission.TooLarge, gate.Admit(new ScreenCaptureMessage(1, 0), 1025, screen));

        // The burst allows quick taps on Refresh; past it, a reliable request is never dropped: the session closes.
        for (var i = 0; i < RateBudgets.Default.Screen.Burst; i++)
        {
            Assert.Equal(Admission.Accept, gate.Admit(new ScreenCaptureMessage(i + 1, 0), 60, screen));
        }

        Assert.Equal(Admission.RateLimited, gate.Admit(new ScreenCaptureMessage(99, 0), 60, screen));

        // Its own budget: Screen Preview never uses up what the touchpad's buttons and pings need.
        Assert.Equal(Admission.Accept, gate.Admit(new PingMessage(1), 30, screen));
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(Admission.Accept, gate.Admit(new ScreenCaptureMessage(100, 0), 60, screen));
    }

    [Fact]
    public void Photo_messages_need_the_photos_feature_and_a_whole_send_fits_their_own_budget()
    {
        var gate = new MessageGate(RateBudgets.Default, _time);
        var photos = new HashSet<Feature> { Feature.Photos };
        var everythingElse = new HashSet<Feature> { Feature.Keyboard, Feature.Clipboard, Feature.Context, Feature.Screen };

        Assert.Equal(Admission.FeatureUnavailable, gate.Admit(new PhotoOfferMessage(1, 1, 1000), 60, None));
        Assert.Equal(Admission.FeatureUnavailable, gate.Admit(new PhotoCancelMessage(1), 40, everythingElse));
        Assert.Equal(Admission.FeatureUnavailable, gate.Admit(new PhotoEndMessage(1), 40, everythingElse));
        Assert.Equal(Admission.TooLarge, gate.Admit(new PhotoOfferMessage(1, 1, 1000), 1025, photos));

        // The largest send (50 offers and its end) at once fits the burst; a flood past it closes the session.
        for (var i = 0; i < Companion.Core.Photos.PhotoProtocol.MaxBatch; i++)
        {
            Assert.Equal(Admission.Accept, gate.Admit(new PhotoOfferMessage(i + 1, 1, 1000), 60, photos));
        }

        Assert.Equal(Admission.Accept, gate.Admit(new PhotoEndMessage(1), 40, photos));
        for (var i = 0; i < RateBudgets.Default.Photo.Burst - Companion.Core.Photos.PhotoProtocol.MaxBatch - 1; i++)
        {
            Assert.Equal(Admission.Accept, gate.Admit(new PhotoCancelMessage(i + 1), 40, photos));
        }

        Assert.Equal(Admission.RateLimited, gate.Admit(new PhotoOfferMessage(99, 2, 1000), 60, photos));

        // Its own budget: photos never use up what the touchpad's buttons and pings need.
        Assert.Equal(Admission.Accept, gate.Admit(new PingMessage(1), 30, photos));
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(Admission.Accept, gate.Admit(new PhotoOfferMessage(100, 2, 1000), 60, photos));
    }

    [Fact]
    public void The_fastest_Auto_Refresh_with_taps_on_Refresh_never_reaches_the_screen_budget()
    {
        // A minute at 4 pictures a second (the fastest the phone offers), plus a tap on Refresh every second and five
        // quick taps at once: all accepted, so a session is never closed for using Screen Preview as designed.
        var gate = new MessageGate(RateBudgets.Default, _time);
        var screen = new HashSet<Feature> { Feature.Screen };
        var id = 0;
        for (var tick = 0; tick < 240; tick++)
        {
            Assert.Equal(Admission.Accept, gate.Admit(new ScreenCaptureMessage(++id, 0), 60, screen));
            if (tick % 4 == 0)
            {
                Assert.Equal(Admission.Accept, gate.Admit(new ScreenCaptureMessage(++id, 0, ScreenQuality.Full), 60, screen));
            }

            if (tick == 120)
            {
                for (var tap = 0; tap < 5; tap++)
                {
                    Assert.Equal(Admission.Accept, gate.Admit(new ScreenCaptureMessage(++id, 0, ScreenQuality.Full), 60, screen));
                }
            }

            _time.Advance(TimeSpan.FromMilliseconds(250));
        }
    }

    [Fact]
    public void A_message_larger_than_its_type_allows_is_rejected()
    {
        var gate = new MessageGate(RateBudgets.Default, _time);
        var ping = new PingMessage(1);

        Assert.Equal(Admission.Accept, gate.Admit(ping, 1024, None));
        Assert.Equal(Admission.TooLarge, gate.Admit(ping, 1025, None));
    }

    [Fact]
    public void A_message_needing_a_feature_the_session_lacks_is_refused_before_it_costs_anything()
    {
        var gate = new MessageGate(RateBudgets.Default with { Keyboard = new(1, 0.001) }, _time);

        Assert.Equal(Admission.FeatureUnavailable, gate.Admit(KeyboardRule, 10, None));
        Assert.Equal(Admission.FeatureUnavailable, gate.Admit(KeyboardRule, 10, new HashSet<Feature> { Feature.Clipboard }));
        Assert.Equal(Admission.Accept, gate.Admit(KeyboardRule, 10, new HashSet<Feature> { Feature.Keyboard }));
    }

    [Fact]
    public void Over_budget_motion_is_dropped_and_reliable_messages_close_the_session()
    {
        var gate = new MessageGate(RateBudgets.Default with { Motion = new(1, 0.001), Control = new(1, 0.001) }, _time);
        var move = new PointerMoveMessage(1, 1, 1);
        var button = new ButtonMessage(2, Input.MouseButton.Left, Input.ButtonState.Up);

        Assert.Equal(Admission.Accept, gate.Admit(move, 50, None));
        Assert.Equal(Admission.Drop, gate.Admit(move, 50, None));
        Assert.Equal(Admission.Accept, gate.Admit(button, 50, None));
        Assert.Equal(Admission.RateLimited, gate.Admit(button, 50, None));
    }

    [Fact]
    public void Each_budget_is_separate_so_no_category_can_starve_another()
    {
        var all = new HashSet<Feature> { Feature.Keyboard, Feature.Clipboard };
        var gate = new MessageGate(RateBudgets.Default, _time);

        // Use up the transfer and keyboard budgets (a big paste, fast typing) and the motion budget.
        while (gate.Admit(TransferRule, 30_000, all) == Admission.Accept)
        {
        }

        while (gate.Admit(KeyboardRule, 100, all) == Admission.Accept)
        {
        }

        while (gate.Admit(new PointerMoveMessage(1, 1, 1), 50, None) == Admission.Accept)
        {
        }

        // A button release and a heartbeat still go through.
        Assert.Equal(Admission.Accept, gate.Admit(new ReleaseAllMessage(1), 40, None));
        Assert.Equal(Admission.Accept, gate.Admit(new PingMessage(1), 40, None));
    }

    [Fact]
    public void Budgets_refill_over_time()
    {
        var gate = new MessageGate(RateBudgets.Default with { Control = new(1, 10) }, _time);

        Assert.Equal(Admission.Accept, gate.Admit(new PingMessage(1), 40, None));
        Assert.Equal(Admission.RateLimited, gate.Admit(new PingMessage(2), 40, None));
        _time.Advance(TimeSpan.FromMilliseconds(100));
        Assert.Equal(Admission.Accept, gate.Admit(new PingMessage(3), 40, None));
    }
}

public sealed class LanAccessPolicyTests
{
    private static readonly Guid Home = Guid.Parse("6f0d1e1a-2b3c-4d5e-8f90-a1b2c3d4e5f6");
    private static readonly Guid Cafe = Guid.Parse("0a1b2c3d-4e5f-4a6b-9c7d-8e9f0a1b2c3d");
    private static readonly LanEndpoint Endpoint = new(IPAddress.Parse("10.0.0.5"), 24, "Wi-Fi", "adapter-1");

    private static NetworkCandidate Candidate(string address = "10.0.0.5", string adapter = "adapter-1", int prefix = 24) =>
        new(adapter, "Wi-Fi", NetworkInterfaceType.Wireless80211, IPAddress.Parse(address), prefix, HasDefaultGateway: true);

    private static bool IsApproved(Guid id) => id == Home;

    [Fact]
    public void Open_on_an_approved_network_with_the_address_still_in_place()
    {
        Assert.Equal(LanAccessState.Open, LanAccessPolicy.Evaluate(Endpoint, [Candidate()], new(Home, "Home"), IsApproved));
    }

    [Fact]
    public void Closed_on_an_unapproved_network_even_with_the_same_name()
    {
        Assert.Equal(LanAccessState.NetworkNotApproved, LanAccessPolicy.Evaluate(Endpoint, [Candidate()], new(Cafe, "Home"), IsApproved));
    }

    [Fact]
    public void Closed_when_Windows_cannot_identify_the_network()
    {
        Assert.Equal(LanAccessState.NetworkUnidentified, LanAccessPolicy.Evaluate(Endpoint, [Candidate()], null, IsApproved));
        Assert.Equal(LanAccessState.NetworkUnidentified, LanAccessPolicy.Evaluate(Endpoint, [Candidate()], new(Guid.Empty, "?"), IsApproved));
    }

    [Theory]
    [InlineData("10.0.0.6", "adapter-1", 24)]
    [InlineData("10.0.0.5", "adapter-2", 24)]
    [InlineData("10.0.0.5", "adapter-1", 16)]
    public void Closed_when_the_listening_address_is_no_longer_on_its_adapter(string address, string adapter, int prefix)
    {
        Assert.Equal(
            LanAccessState.AddressGone,
            LanAccessPolicy.Evaluate(Endpoint, [Candidate(address, adapter, prefix)], new(Home, "Home"), IsApproved));
        Assert.Equal(LanAccessState.AddressGone, LanAccessPolicy.Evaluate(Endpoint, [], new(Home, "Home"), IsApproved));
    }
}

public sealed class ApprovedNetworksTests
{
    private readonly ManualTimeProvider _time = new();

    [Fact]
    public void Approvals_are_saved_and_survive_a_restart()
    {
        var store = new MemoryApprovedNetworkStore();
        var id = Guid.NewGuid();
        Assert.Null(new ApprovedNetworks(store, _time).Approve(new(id, "Home")));

        var restarted = new ApprovedNetworks(store, _time);

        Assert.True(restarted.IsApproved(id));
        Assert.False(restarted.IsApproved(Guid.NewGuid()));
    }

    [Fact]
    public void Forgetting_removes_every_approval()
    {
        var store = new MemoryApprovedNetworkStore();
        var networks = new ApprovedNetworks(store, _time);
        var id = Guid.NewGuid();
        networks.Approve(new(id, "Home"));

        Assert.Equal(1, networks.ForgetAll(out var error));

        Assert.Null(error);
        Assert.False(networks.IsApproved(id));
        Assert.False(new ApprovedNetworks(store, _time).IsApproved(id));
    }

    [Fact]
    public void Network_names_are_sanitized_before_they_are_stored()
    {
        var networks = new ApprovedNetworks(new MemoryApprovedNetworkStore(), _time);

        networks.Approve(new(Guid.NewGuid(), "Free\u001b[2J WiFi‮"));

        Assert.Equal("Free?[2J WiFi?", Assert.Single(networks.List()).Name);
    }

    [Fact]
    public void Round_trips_and_rejects_invalid_files()
    {
        var network = new ApprovedNetwork(Guid.NewGuid(), "Home", new DateTimeOffset(2026, 11, 3, 0, 0, 0, TimeSpan.Zero));
        var loaded = ApprovedNetworkFormat.Deserialize(ApprovedNetworkFormat.Serialize([network]));
        Assert.Null(loaded.Problem);
        Assert.Equal(network, Assert.Single(loaded.Networks));

        foreach (var bad in new[]
        {
            "nope",
            """{"format":1,"networks":[{"id":"00000000-0000-0000-0000-000000000000","name":"x","approvedAt":"2026-11-03T00:00:00+00:00"}]}""",
            """{"format":1,"networks":[{"id":"6f0d1e1a-2b3c-4d5e-8f90-a1b2c3d4e5f6","name":"","approvedAt":"2026-11-03T00:00:00+00:00"}]}""",
            """{"format":3,"networks":[]}""",
        })
        {
            var result = ApprovedNetworkFormat.Deserialize(Encoding.UTF8.GetBytes(bad));
            Assert.NotNull(result.Problem);
            Assert.Empty(result.Networks);
        }
    }
}

public sealed class DisplayTextTests
{
    [Theory]
    [InlineData("Home", "Home")]
    [InlineData("  Home  ", "Home")]
    [InlineData("Café 📶", "Café 📶")]
    [InlineData("evil\u001b]0;title\u0007", "evil?]0;title?")]
    [InlineData("", "?")]
    [InlineData(null, "?")]
    public void Replaces_characters_that_could_spoof_the_console(string? input, string expected)
    {
        Assert.Equal(expected, DisplayText.Sanitize(input, 64));
    }

    [Fact]
    public void Shortens_long_text()
    {
        Assert.Equal(new string('x', 10) + "…", DisplayText.Sanitize(new string('x', 40), 10));
    }
}
