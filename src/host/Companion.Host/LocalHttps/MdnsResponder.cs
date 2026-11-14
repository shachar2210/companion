using System.Net;
using System.Net.Sockets;
using Companion.Core.Networking;

namespace Companion.Host.LocalHttps;

/// <summary>Answers for this PC's <c>.local</c> name on the LAN (Local HTTPS, M1.9). Tests use a fake.</summary>
internal interface INameAnnouncer : IDisposable
{
    /// <summary>Null while it answers; otherwise why it can't, in plain words.</summary>
    string? Problem { get; }

    /// <summary>Says the name and address again now (the network reopened).</summary>
    void Announce();
}

/// <summary>What an announcer needs: the name, the LAN endpoint it serves, and whether LAN access is open now.</summary>
internal sealed record NameAnnouncerSetup(string HostName, LanEndpoint Endpoint, Func<bool> IsOpen);

/// <summary>Where the responder's socket listens and sends (tests: loopback, a random port, no multicast).</summary>
internal sealed record MdnsSocketOptions(IPAddress Bind, int Port, bool JoinGroup)
{
    public static MdnsSocketOptions For(LanEndpoint endpoint) => new(endpoint.Address, MdnsMessage.Port, JoinGroup: true);
}

/// <summary>
/// A minimal Multicast DNS responder for one name (M1.9): it answers "where is companion-xxxxxx.local?" with this PC's
/// LAN address, so an iPhone finds Companion by name even after the PC's address changes, with no DNS server, account
/// or internet.
/// <list type="bullet">
/// <item><b>Only while allowed:</b> it answers only while LAN access is open (an approved network) and only peers on
/// the same subnet; on any other network it stays silent.</item>
/// <item><b>Only this name:</b> one A record (and "no IPv6" as NSEC). It never answers for other names, never
/// queries, never forwards, and ignores every response it hears.</item>
/// <item><b>Shares port 5353</b> with Windows' own mDNS (address reuse), on the LAN address only, and sends with
/// TTL 255 to the link-local group, which routers don't forward.</item>
/// <item><b>Event-driven:</b> a receive loop and the two announcements of RFC 6762 §8.3; no timer of its own.
/// Multicast answers are at most one a second, all answers at most 20 a second.</item>
/// </list>
/// It doesn't probe for conflicts first (§8.1): the name is random and made for this PC alone.
/// </summary>
internal sealed class MdnsResponder : INameAnnouncer
{
    private const int MaxRepliesPerSecond = 20;
    private static readonly IPEndPoint GroupEndpoint = new(MdnsMessage.Group, MdnsMessage.Port);

    private readonly NameAnnouncerSetup _setup;
    private readonly MdnsSocketOptions _options;
    private readonly Socket? _socket;
    private readonly CancellationTokenSource _stop = new();
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private long _lastMulticast = long.MinValue;
    private long _windowStart;
    private int _windowReplies;
    private int _disposed;

    internal MdnsResponder(NameAnnouncerSetup setup, MdnsSocketOptions options, TimeProvider? time = null)
    {
        _setup = setup;
        _options = options;
        _time = time ?? TimeProvider.System;
        try
        {
            _socket = Open(options, setup.Endpoint.Address);
        }
        catch (SocketException ex)
        {
            Problem = $"Windows didn't let Companion answer for {setup.HostName} on the network ({ex.SocketErrorCode})";
            return;
        }

        _ = Task.Run(ReceiveLoopAsync);
    }

    /// <summary>The real responder on the LAN endpoint (port 5353, the mDNS group), announcing itself once it is open.</summary>
    public static INameAnnouncer Start(NameAnnouncerSetup setup)
    {
        var responder = new MdnsResponder(setup, MdnsSocketOptions.For(setup.Endpoint));
        responder.Announce();
        return responder;
    }

    public string? Problem { get; }

    /// <summary>The port it listens on (5353; tests: a random one).</summary>
    internal int Port => _socket?.LocalEndPoint is IPEndPoint bound ? bound.Port : 0;

    /// <summary>Answers sent so far (tests and diagnostics).</summary>
    public int Answered => Volatile.Read(ref _answered);

    private int _answered;

    public void Announce()
    {
        if (_socket is null || !_options.JoinGroup || !_setup.IsOpen())
        {
            return;
        }

        // Twice, a second apart (RFC 6762 §8.3), so a phone that missed the first still updates its cache.
        var packet = MdnsMessage.Announcement(_setup.HostName, _setup.Endpoint.Address);
        _ = Task.Run(async () =>
        {
            try
            {
                await SendAsync(packet, GroupEndpoint).ConfigureAwait(false);
                await Task.Delay(TimeSpan.FromSeconds(1), _time, _stop.Token).ConfigureAwait(false);
                if (_setup.IsOpen())
                {
                    await SendAsync(packet, GroupEndpoint).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                // Stopping, or the network went away: the next start or reopening announces again.
            }
        });
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _stop.Cancel();
        if (_socket is not null)
        {
            if (_options.JoinGroup && _setup.IsOpen())
            {
                // "Goodbye": caches forget this address now, so after a restart on a new address phones don't try the old one.
                try
                {
                    _socket.SendTo(MdnsMessage.Goodbye(_setup.HostName, _setup.Endpoint.Address), GroupEndpoint);
                }
                catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
                {
                }
            }

            _socket.Dispose();
        }

        _stop.Dispose();
    }

    private static Socket Open(MdnsSocketOptions options, IPAddress lanAddress)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            // Windows' own mDNS (the DNS Client service) has port 5353 too: share it, never take it over.
            socket.ExclusiveAddressUse = false;
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);

            // A peer that isn't listening must not end the receive loop (Windows reports it on the next receive).
            const int SioUdpConnReset = -1744830452;
            socket.IOControl(SioUdpConnReset, [0, 0, 0, 0], null);
            socket.Bind(new IPEndPoint(options.Bind, options.Port));
            if (options.JoinGroup)
            {
                socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(MdnsMessage.Group, lanAddress));
                socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, lanAddress.GetAddressBytes());
                socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
                socket.MulticastLoopback = false;
                socket.Ttl = 255; // RFC 6762 §11: link-local only, and receivers check it.
            }

            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private async Task ReceiveLoopAsync()
    {
        var buffer = new byte[MdnsMessage.MaxPacket];
        var token = _stop.Token;
        while (!token.IsCancellationRequested)
        {
            SocketReceiveFromResult received;
            try
            {
                received = await _socket!.ReceiveFromAsync(buffer, SocketFlags.None, new IPEndPoint(IPAddress.Any, 0), token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }
            catch (SocketException ex) when (ex.SocketErrorCode is SocketError.ConnectionReset or SocketError.MessageSize)
            {
                continue;
            }
            catch (SocketException)
            {
                return; // The adapter went away: the host restarts on the new network and opens a new responder.
            }

            if (received.RemoteEndPoint is not IPEndPoint from || !_setup.IsOpen() || !_setup.Endpoint.AllowsPeer(from.Address))
            {
                continue; // Closed (another network), or not from this LAN: silence.
            }

            var legacy = from.Port != MdnsMessage.Port;
            if (MdnsMessage.Answer(buffer.AsSpan(0, received.ReceivedBytes), _setup.HostName, _setup.Endpoint.Address, legacy) is not { } reply || !MayReply(reply.Destination))
            {
                continue;
            }

            try
            {
                await SendAsync(reply.Packet, reply.Destination == MdnsDestination.Multicast && _options.JoinGroup ? GroupEndpoint : from).ConfigureAwait(false);
                Interlocked.Increment(ref _answered);
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException or OperationCanceledException)
            {
                // A failed answer is just a missed one: the iPhone asks again.
            }
        }
    }

    /// <summary>At most one multicast answer a second (RFC 6762 §6) and 20 answers of any kind a second.</summary>
    private bool MayReply(MdnsDestination destination)
    {
        var now = _time.GetTimestamp();
        var second = _time.TimestampFrequency;
        lock (_gate)
        {
            if (now - _windowStart >= second)
            {
                _windowStart = now;
                _windowReplies = 0;
            }

            if (_windowReplies >= MaxRepliesPerSecond)
            {
                return false;
            }

            if (destination == MdnsDestination.Multicast && _options.JoinGroup)
            {
                if (_lastMulticast != long.MinValue && now - _lastMulticast < second)
                {
                    return false; // Everyone heard the last one less than a second ago.
                }

                _lastMulticast = now;
            }

            _windowReplies++;
            return true;
        }
    }

    private Task SendAsync(byte[] packet, IPEndPoint to) => _socket!.SendToAsync(packet, SocketFlags.None, to, _stop.Token).AsTask();
}
