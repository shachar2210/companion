using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Companion.Host.LocalHttps;

/// <summary>Where an mDNS answer is sent.</summary>
internal enum MdnsDestination
{
    /// <summary>To the group (224.0.0.251:5353), so every cache on the network is updated.</summary>
    Multicast,

    /// <summary>Back to the address and port the question came from.</summary>
    Unicast,
}

internal sealed record MdnsReply(byte[] Packet, MdnsDestination Destination);

/// <summary>
/// The few Multicast DNS messages Companion needs (RFC 6762), for its own <c>.local</c> name only (M1.9): the answer
/// to "where is companion-xxxxxx.local?" (an A record with this PC's LAN address), a negative answer for IPv6 (an
/// NSEC record), and the announcement. Pure, so every case is tested without a network.
/// <para>
/// Reading is defensive: anything malformed, too long, looping or not a plain query is ignored, never an exception.
/// Nothing is ever answered for another name, and no other record type is ever sent.
/// </para>
/// </summary>
internal static class MdnsMessage
{
    public const int Port = 5353;

    public static readonly IPAddress Group = IPAddress.Parse("224.0.0.251");

    /// <summary>RFC 6762 §10: records with a host name in them live 120 s in caches.</summary>
    public const uint HostRecordTtl = 120;

    /// <summary>RFC 6762 §6.7: answers to one-shot (legacy) resolvers carry a TTL of at most 10 s.</summary>
    public const uint LegacyTtl = 10;

    public const int MaxPacket = 9000;

    private const ushort TypeA = 1;
    private const ushort TypeAaaa = 28;
    private const ushort TypeNsec = 47;
    private const ushort TypeAny = 255;
    private const ushort ClassIn = 1;
    private const ushort ClassAny = 255;
    private const ushort CacheFlush = 0x8000;
    private const ushort UnicastResponse = 0x8000;
    private const ushort ResponseFlags = 0x8400; // QR (a response) and AA (authoritative).
    private const int MaxQuestions = 16;
    private const int MaxNameLength = 255;
    private const int MaxPointerHops = 16;

    /// <summary>
    /// The answer to <paramref name="query"/> when it asks for <paramref name="hostName"/>'s IPv4 (or IPv6) address;
    /// null for anything else. <paramref name="legacy"/>: it came from a port other than 5353 (a one-shot resolver), so
    /// the answer goes back to it alone, with its id and question, a short TTL and no cache-flush bit (RFC 6762 §6.7).
    /// </summary>
    public static MdnsReply? Answer(ReadOnlySpan<byte> query, string hostName, IPAddress address, bool legacy)
    {
        if (query.Length < 12 || query.Length > MaxPacket || address.AddressFamily != AddressFamily.InterNetwork)
        {
            return null;
        }

        var id = BinaryPrimitives.ReadUInt16BigEndian(query);
        var flags = BinaryPrimitives.ReadUInt16BigEndian(query[2..]);
        if ((flags & 0x8000) != 0 || ((flags >> 11) & 0xF) != 0)
        {
            return null; // A response (Companion never takes other hosts' answers), or not a standard query.
        }

        var count = BinaryPrimitives.ReadUInt16BigEndian(query[4..]);
        if (count is 0 or > MaxQuestions)
        {
            return null;
        }

        var offset = 12;
        bool wantA = false, wantAaaa = false, unicast = false;
        for (var i = 0; i < count; i++)
        {
            if (!TryReadName(query, ref offset, out var name) || offset + 4 > query.Length)
            {
                return null;
            }

            var type = BinaryPrimitives.ReadUInt16BigEndian(query[offset..]);
            var @class = BinaryPrimitives.ReadUInt16BigEndian(query[(offset + 2)..]);
            offset += 4;
            if (!name.Equals(hostName, StringComparison.OrdinalIgnoreCase) || (@class & 0x7FFF) is not (ClassIn or ClassAny))
            {
                continue;
            }

            switch (type)
            {
                case TypeA or TypeAny:
                    wantA = true;
                    break;
                case TypeAaaa:
                    wantAaaa = true;
                    break;
                default:
                    continue;
            }

            unicast |= (@class & UnicastResponse) != 0;
        }

        if (!wantA && !(wantAaaa && !legacy))
        {
            return null; // Not about this name, or only IPv6 from a resolver that wouldn't understand "none".
        }

        var writer = new Writer();
        var questions = legacy ? (wantA ? 1 : 0) + (wantAaaa ? 1 : 0) : 0;
        var answers = (wantA ? 1 : 0) + (wantAaaa && !wantA && !legacy ? 1 : 0);
        var additional = wantA && !legacy ? 1 : 0;
        writer.Header(legacy ? id : (ushort)0, questions, answers, additional);
        if (legacy)
        {
            // A one-shot resolver matches the answer by its id and the repeated question.
            if (wantA)
            {
                writer.Question(hostName, TypeA);
            }

            if (wantAaaa)
            {
                writer.Question(hostName, TypeAaaa);
            }
        }

        var ttl = legacy ? LegacyTtl : HostRecordTtl;
        var @in = legacy ? ClassIn : (ushort)(ClassIn | CacheFlush);
        if (wantA)
        {
            writer.AddressRecord(hostName, @in, ttl, address);
        }

        if (!legacy)
        {
            // "No IPv6 address": in the answers when IPv6 was all that was asked, otherwise alongside the address, so the
            // iPhone doesn't wait for one (RFC 6762 §6.1).
            writer.NoOtherAddress(hostName, @in, ttl);
        }

        return new MdnsReply(writer.ToArray(), legacy || unicast ? MdnsDestination.Unicast : MdnsDestination.Multicast);
    }

    /// <summary>An unsolicited answer (RFC 6762 §8.3), sent when Companion starts listening or the network reopens.</summary>
    public static byte[] Announcement(string hostName, IPAddress address) => Unsolicited(hostName, address, HostRecordTtl);

    /// <summary>The same with a TTL of 0 ("goodbye", §10.1): caches forget the address at once, e.g. before it changes.</summary>
    public static byte[] Goodbye(string hostName, IPAddress address) => Unsolicited(hostName, address, 0);

    private static byte[] Unsolicited(string hostName, IPAddress address, uint ttl)
    {
        var writer = new Writer();
        writer.Header(0, 0, 1, 1);
        writer.AddressRecord(hostName, ClassIn | CacheFlush, ttl, address);
        writer.NoOtherAddress(hostName, ClassIn | CacheFlush, ttl);
        return writer.ToArray();
    }

    /// <summary>
    /// Reads a (possibly compressed) name. Pointers may only point backwards, at most <see cref="MaxPointerHops"/>
    /// times, and the name is at most 255 bytes: a hostile packet can't loop or run off the end.
    /// </summary>
    internal static bool TryReadName(ReadOnlySpan<byte> packet, ref int offset, out string name)
    {
        name = string.Empty;
        var text = new StringBuilder();
        var position = offset;
        var jumped = false;
        var hops = 0;
        var length = 0;
        while (true)
        {
            if (position >= packet.Length)
            {
                return false;
            }

            var label = packet[position];
            if (label == 0)
            {
                position++;
                break;
            }

            if ((label & 0xC0) == 0xC0)
            {
                if (position + 1 >= packet.Length || ++hops > MaxPointerHops)
                {
                    return false;
                }

                var target = ((label & 0x3F) << 8) | packet[position + 1];
                if (target < 12 || target >= position)
                {
                    return false; // Into the header, or forwards (a loop): not a name.
                }

                if (!jumped)
                {
                    offset = position + 2;
                    jumped = true;
                }

                position = target;
                continue;
            }

            if ((label & 0xC0) != 0 || position + 1 + label > packet.Length)
            {
                return false; // Reserved label types, or past the end.
            }

            length += label + 1;
            if (length > MaxNameLength)
            {
                return false;
            }

            if (text.Length > 0)
            {
                text.Append('.');
            }

            foreach (var b in packet.Slice(position + 1, label))
            {
                text.Append(b is > 0x20 and < 0x7F ? (char)b : '?'); // Never matches Companion's ASCII name.
            }

            position += 1 + label;
        }

        if (!jumped)
        {
            offset = position;
        }

        name = text.ToString();
        return true;
    }

    private sealed class Writer
    {
        private readonly MemoryStream _buffer = new();

        public void Header(ushort id, int questions, int answers, int additional)
        {
            Write16(id);
            Write16(ResponseFlags);
            Write16((ushort)questions);
            Write16((ushort)answers);
            Write16(0);
            Write16((ushort)additional);
        }

        public void Question(string name, ushort type)
        {
            Name(name);
            Write16(type);
            Write16(ClassIn);
        }

        public void AddressRecord(string name, ushort @class, uint ttl, IPAddress address)
        {
            Name(name);
            Write16(TypeA);
            Write16(@class);
            Write32(ttl);
            Write16(4);
            Span<byte> bytes = stackalloc byte[4];
            address.TryWriteBytes(bytes, out _);
            _buffer.Write(bytes);
        }

        /// <summary>An NSEC record whose type bitmap lists only A: this name has an IPv4 address and nothing else.</summary>
        public void NoOtherAddress(string name, ushort @class, uint ttl)
        {
            Name(name);
            Write16(TypeNsec);
            Write16(@class);
            Write32(ttl);
            var encoded = EncodedLength(name);
            Write16((ushort)(encoded + 3));
            Name(name); // "Next domain name": the record's own name in mDNS (RFC 6762 §6.1).
            _buffer.Write([0x00, 0x01, 0x40]); // Window 0, one byte of bitmap, bit 1 (type A) set.
        }

        public byte[] ToArray() => _buffer.ToArray();

        private void Name(string name)
        {
            foreach (var label in name.Split('.'))
            {
                var bytes = Encoding.ASCII.GetBytes(label);
                _buffer.WriteByte((byte)bytes.Length);
                _buffer.Write(bytes);
            }

            _buffer.WriteByte(0);
        }

        private static int EncodedLength(string name) => name.Split('.').Sum(label => label.Length + 1) + 1;

        private void Write16(ushort value)
        {
            Span<byte> bytes = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(bytes, value);
            _buffer.Write(bytes);
        }

        private void Write32(uint value)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
            _buffer.Write(bytes);
        }
    }
}
