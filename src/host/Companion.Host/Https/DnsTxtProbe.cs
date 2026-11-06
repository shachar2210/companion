using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Companion.Host.Https;

internal enum TxtProbeResult
{
    /// <summary>Every name server that answered serves the value.</summary>
    Visible,

    /// <summary>The name servers answered, but not all with the value, before the time ran out.</summary>
    NotYet,

    /// <summary>No name server could be asked (UDP port 53 blocked, no internet): nothing is known.</summary>
    Unreachable,
}

/// <summary>
/// Asks a DNS zone's own (authoritative) name servers whether a TXT record is there yet, so the CA is told to
/// look only once it can see the proof. A failed validation counts against Let's Encrypt's limits (5 per name
/// per hour), so waiting here is cheaper than asking too early. A minimal RFC 1035 query over UDP: one
/// question, no recursion, the answer's TXT strings only.
/// </summary>
internal static class DnsTxtProbe
{
    public static readonly IReadOnlyList<string> Dynv6NameServers = ["ns1.dynv6.com", "ns2.dynv6.com", "ns3.dynv6.com"];

    private const ushort TypeTxt = 16;
    private const ushort ClassIn = 1;

    public static async Task<TxtProbeResult> WaitForAsync(
        string name,
        string value,
        IReadOnlyList<string> nameServers,
        TimeSpan timeout,
        Func<TimeSpan, CancellationToken, Task> delay,
        CancellationToken cancellationToken)
    {
        var servers = new List<IPAddress>();
        foreach (var server in nameServers)
        {
            try
            {
                servers.AddRange((await Dns.GetHostAddressesAsync(server, AddressFamily.InterNetwork, cancellationToken).ConfigureAwait(false)).Take(1));
            }
            catch (SocketException)
            {
                // That one can't be found; ask the others.
            }
        }

        if (servers.Count == 0)
        {
            return TxtProbeResult.Unreachable;
        }

        var deadline = DateTimeOffset.UtcNow + timeout;
        var everAnswered = false;
        while (true)
        {
            var answered = 0;
            var seen = 0;
            foreach (var server in servers)
            {
                var values = await QueryAsync(server, name, cancellationToken).ConfigureAwait(false);
                if (values is null)
                {
                    continue;
                }

                answered++;
                if (values.Contains(value, StringComparer.Ordinal))
                {
                    seen++;
                }
            }

            everAnswered |= answered > 0;
            if (answered > 0 && seen == answered)
            {
                return TxtProbeResult.Visible;
            }

            if (DateTimeOffset.UtcNow >= deadline)
            {
                return everAnswered ? TxtProbeResult.NotYet : TxtProbeResult.Unreachable;
            }

            await delay(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>The TXT values for <paramref name="name"/> from one server; null when it didn't answer usably.</summary>
    private static async Task<IReadOnlyList<string>?> QueryAsync(IPAddress server, string name, CancellationToken cancellationToken)
    {
        var id = (ushort)RandomNumberGenerator.GetInt32(ushort.MaxValue + 1);
        try
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            await udp.SendAsync(BuildQuery(id, name), new IPEndPoint(server, 53), timeout.Token).ConfigureAwait(false);
            var reply = await udp.ReceiveAsync(timeout.Token).ConfigureAwait(false);
            return reply.RemoteEndPoint.Address.Equals(server) ? ParseTxt(reply.Buffer, id) : null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (SocketException)
        {
            return null;
        }
    }

    internal static byte[] BuildQuery(ushort id, string name)
    {
        var message = new List<byte>(64);
        Span<byte> header = stackalloc byte[12];
        BinaryPrimitives.WriteUInt16BigEndian(header, id);
        BinaryPrimitives.WriteUInt16BigEndian(header[4..], 1); // One question; flags 0: an iterative query.
        message.AddRange(header.ToArray());
        foreach (var label in name.TrimEnd('.').Split('.'))
        {
            var bytes = Encoding.ASCII.GetBytes(label);
            if (bytes.Length is 0 or > 63)
            {
                throw new ArgumentException("Not a DNS name.", nameof(name));
            }

            message.Add((byte)bytes.Length);
            message.AddRange(bytes);
        }

        message.AddRange([0, 0, (byte)TypeTxt, 0, (byte)ClassIn]);
        return [.. message];
    }

    /// <summary>The TXT strings in a response to our query (null if it isn't one, or is an error other than "no such name").</summary>
    internal static IReadOnlyList<string>? ParseTxt(ReadOnlySpan<byte> response, ushort id)
    {
        try
        {
            if (response.Length < 12 || BinaryPrimitives.ReadUInt16BigEndian(response) != id || (response[2] & 0x80) == 0)
            {
                return null;
            }

            var rcode = response[3] & 0x0F;
            if (rcode == 3)
            {
                return []; // NXDOMAIN: the record isn't there (yet).
            }

            if (rcode != 0)
            {
                return null;
            }

            int questions = BinaryPrimitives.ReadUInt16BigEndian(response[4..]);
            int answers = BinaryPrimitives.ReadUInt16BigEndian(response[6..]);
            var offset = 12;
            for (var i = 0; i < questions; i++)
            {
                offset = SkipName(response, offset) + 4;
            }

            var values = new List<string>();
            for (var i = 0; i < answers; i++)
            {
                offset = SkipName(response, offset);
                var type = BinaryPrimitives.ReadUInt16BigEndian(response[offset..]);
                var length = BinaryPrimitives.ReadUInt16BigEndian(response[(offset + 8)..]);
                var data = response.Slice(offset + 10, length);
                offset += 10 + length;
                if (type != TypeTxt)
                {
                    continue;
                }

                var text = new StringBuilder();
                for (var at = 0; at < data.Length;)
                {
                    var part = data[at];
                    text.Append(Encoding.ASCII.GetString(data.Slice(at + 1, part)));
                    at += 1 + part;
                }

                values.Add(text.ToString());
            }

            return values;
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or IndexOutOfRangeException)
        {
            return null; // Truncated or malformed.
        }
    }

    private static int SkipName(ReadOnlySpan<byte> message, int offset)
    {
        while (true)
        {
            var length = message[offset];
            if ((length & 0xC0) == 0xC0)
            {
                return offset + 2; // A compression pointer ends the name.
            }

            if (length == 0)
            {
                return offset + 1;
            }

            offset += 1 + length;
        }
    }
}
