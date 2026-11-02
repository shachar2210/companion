using System.Net;
using System.Net.NetworkInformation;
using Companion.Core.Networking;
using Companion.Core.RateLimiting;

namespace Companion.Core.Tests;

public sealed class LanAddressingTests
{
    [Theory]
    [InlineData("10.0.0.5", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("172.31.255.254", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("192.168.1.18", true)]
    [InlineData("192.169.1.18", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("169.254.10.10", false)]
    [InlineData("8.8.8.8", false)]
    [InlineData("::1", false)]
    public void Recognizes_private_IPv4_ranges(string address, bool expected) =>
        Assert.Equal(expected, LanAddressing.IsPrivateIPv4(IPAddress.Parse(address)));

    [Fact]
    public void Peers_must_be_loopback_or_on_the_same_subnet()
    {
        var endpoint = new LanEndpoint(IPAddress.Parse("192.168.1.18"), 24, "Wi-Fi");

        Assert.True(endpoint.AllowsPeer(IPAddress.Parse("192.168.1.23")));
        Assert.True(endpoint.AllowsPeer(IPAddress.Parse("192.168.1.23").MapToIPv6()));
        Assert.True(endpoint.AllowsPeer(IPAddress.Loopback));
        Assert.False(endpoint.AllowsPeer(IPAddress.Parse("192.168.2.23")));
        Assert.False(endpoint.AllowsPeer(IPAddress.Parse("10.0.0.7")));
        Assert.False(endpoint.AllowsPeer(IPAddress.Parse("fe80::1")));
        Assert.False(endpoint.AllowsPeer(null));
    }

    [Fact]
    public void A_loopback_endpoint_accepts_only_loopback_peers()
    {
        Assert.True(LanEndpoint.LoopbackOnly.AllowsPeer(IPAddress.Loopback));
        Assert.True(LanEndpoint.LoopbackOnly.AllowsPeer(IPAddress.Parse("127.0.0.2").MapToIPv6()));
        Assert.False(LanEndpoint.LoopbackOnly.AllowsPeer(IPAddress.Parse("192.168.1.23")));
    }

    [Fact]
    public void Chooses_a_physical_private_interface_with_a_gateway_preferring_wired()
    {
        NetworkCandidate[] candidates =
        [
            new("1", "vEthernet (WSL)", NetworkInterfaceType.Ethernet, IPAddress.Parse("172.20.48.1"), 20, HasDefaultGateway: false),
            new("2", "VPN", NetworkInterfaceType.Ppp, IPAddress.Parse("10.8.0.2"), 24, HasDefaultGateway: true),
            new("3", "Wi-Fi", NetworkInterfaceType.Wireless80211, IPAddress.Parse("192.168.1.18"), 24, HasDefaultGateway: true),
            new("4", "Public NIC", NetworkInterfaceType.Ethernet, IPAddress.Parse("203.0.113.9"), 24, HasDefaultGateway: true),
            new("5", "Ethernet", NetworkInterfaceType.Ethernet, IPAddress.Parse("192.168.1.30"), 24, HasDefaultGateway: true),
        ];

        Assert.Equal("Ethernet", LanAddressing.ChoosePrimary(candidates)?.InterfaceName);
        Assert.Equal("Wi-Fi", LanAddressing.ChoosePrimary(candidates[..4])?.InterfaceName);
        Assert.Null(LanAddressing.ChoosePrimary(candidates[..2]));
    }
}

public sealed class TokenBucketTests
{
    [Fact]
    public void Allows_a_burst_then_refills_over_time()
    {
        var time = new ManualTimeProvider();
        var bucket = new TokenBucket(capacity: 3, refillPerSecond: 10, time);

        Assert.True(bucket.TryTake());
        Assert.True(bucket.TryTake());
        Assert.True(bucket.TryTake());
        Assert.False(bucket.TryTake());

        time.Advance(TimeSpan.FromMilliseconds(100));
        Assert.True(bucket.TryTake());
        Assert.False(bucket.TryTake());

        time.Advance(TimeSpan.FromSeconds(10));
        Assert.True(bucket.TryTake());
        Assert.True(bucket.TryTake());
        Assert.True(bucket.TryTake());
        Assert.False(bucket.TryTake()); // Capped at capacity, not 100 tokens.
    }
}
