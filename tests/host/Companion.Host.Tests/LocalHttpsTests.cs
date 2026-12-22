using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Formats.Asn1;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Companion.Core.Networking;
using Companion.Core.Pairing;
using Companion.Host.Https;
using Companion.Host.LocalHttps;

namespace Companion.Host.Tests;

/// <summary>
/// M1.9 Local HTTPS: the certificates Companion makes. Everything stays in memory or in a temporary folder; no
/// certificate store is read or written, and nothing is installed anywhere.
/// </summary>
public sealed class LocalCertificateAuthorityTests
{
    private const string Name = "companion-k7m2xq.local";
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    [Fact]
    public void Makes_a_root_that_can_only_be_a_root_and_a_server_certificate_for_exactly_one_local_name()
    {
        var identity = LocalCertificateAuthority.Create(Name, "DESKTOP-TEST", Now);
        using var root = X509Certificate2.CreateFromPem(identity.RootPem);
        using var server = X509Certificate2.CreateFromPem(identity.ChainPem);

        // The root: a CA with no room for intermediates, self-signed, without its key.
        var rootConstraints = Extension<X509BasicConstraintsExtension>(root);
        Assert.True(rootConstraints is { CertificateAuthority: true, HasPathLengthConstraint: true, PathLengthConstraint: 0, Critical: true });
        Assert.Equal(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, Extension<X509KeyUsageExtension>(root).KeyUsages);
        Assert.Equal(root.SubjectName.RawData, root.IssuerName.RawData);
        Assert.False(root.HasPrivateKey);
        Assert.Contains("Companion on DESKTOP-TEST", root.Subject, StringComparison.Ordinal);

        // The server certificate: one DNS name, no IP address, TLS servers only, can't sign anything.
        var names = Extension<X509SubjectAlternativeNameExtension>(server);
        Assert.Equal([Name], names.EnumerateDnsNames());
        Assert.Empty(names.EnumerateIPAddresses());
        Assert.False(Extension<X509BasicConstraintsExtension>(server).CertificateAuthority);
        Assert.Equal(X509KeyUsageFlags.DigitalSignature, Extension<X509KeyUsageExtension>(server).KeyUsages);
        Assert.Equal([LocalCertificateAuthority.ServerAuthenticationOid], Extension<X509EnhancedKeyUsageExtension>(server).EnhancedKeyUsages.Cast<Oid>().Select(o => o.Value));
        Assert.Equal(root.SubjectName.RawData, server.IssuerName.RawData);
        Assert.Equal(
            Extension<X509SubjectKeyIdentifierExtension>(root).SubjectKeyIdentifierBytes.ToArray(),
            Extension<X509AuthorityKeyIdentifierExtension>(server).KeyIdentifier!.Value.ToArray());
        Assert.True(LocalCertificate.IssuedBy(server, root, Now));
        Assert.NotEqual(root.SerialNumber, server.SerialNumber);
    }

    [Fact]
    public void Follows_apples_rules_for_certificates_from_a_root_the_user_added()
    {
        // Apple (iOS 13+, support.apple.com/103769): a DNS name in the SAN, serverAuth in the EKU, SHA-2 signatures and
        // at most 825 days of validity for certificates that chain to a root the user added.
        var identity = LocalCertificateAuthority.Create(Name, "PC", Now);
        using var root = X509Certificate2.CreateFromPem(identity.RootPem);
        using var server = X509Certificate2.CreateFromPem(identity.ChainPem);

        const string EcdsaWithSha256 = "1.2.840.10045.4.3.2";
        Assert.Equal(EcdsaWithSha256, server.SignatureAlgorithm.Value);
        Assert.Equal(EcdsaWithSha256, root.SignatureAlgorithm.Value);
        Assert.True(server.NotAfter - server.NotBefore <= TimeSpan.FromDays(825));
        Assert.True(server.NotBefore.ToUniversalTime() <= Now.UtcDateTime && Now.UtcDateTime < server.NotAfter.ToUniversalTime());
        Assert.Equal(server.NotAfter, root.NotAfter); // The root can't outlive what it vouches for.
        Assert.Equal(256, server.GetECDsaPublicKey()!.KeySize);
    }

    [Fact]
    public void The_roots_key_is_gone_and_the_only_key_kept_is_the_servers()
    {
        var identity = LocalCertificateAuthority.Create(Name, "PC", Now);

        Assert.DoesNotContain("PRIVATE KEY", identity.RootPem, StringComparison.Ordinal);
        Assert.DoesNotContain("PRIVATE KEY", identity.ChainPem, StringComparison.Ordinal);
        Assert.DoesNotContain("***", identity.KeyPem, StringComparison.Ordinal);
        Assert.DoesNotContain(identity.KeyPem, identity.ToString(), StringComparison.Ordinal); // Never in a log line.

        using var key = ECDsa.Create();
        key.ImportFromPem(identity.KeyPem);
        using var server = X509Certificate2.CreateFromPem(identity.ChainPem);
        using var root = X509Certificate2.CreateFromPem(identity.RootPem);
        var keyPublic = key.ExportSubjectPublicKeyInfo();
        Assert.Equal(server.PublicKey.ExportSubjectPublicKeyInfo(), keyPublic);
        Assert.NotEqual(root.PublicKey.ExportSubjectPublicKeyInfo(), keyPublic);
    }

    [Fact]
    public void Every_installation_gets_its_own_keys_names_and_fingerprints()
    {
        var names = Enumerable.Range(0, 50).Select(_ => LocalCertificateAuthority.RandomHostName()).ToList();
        Assert.All(names, n => Assert.Matches("^companion-[a-km-np-z2-9]{6}\\.local$", n));
        Assert.Equal(names.Count, names.Distinct().Count());

        var first = LocalCertificateAuthority.Create(Name, "PC", Now);
        var second = LocalCertificateAuthority.Create(Name, "PC", Now);
        using var firstRoot = X509Certificate2.CreateFromPem(first.RootPem);
        using var secondRoot = X509Certificate2.CreateFromPem(second.RootPem);
        using var firstServer = X509Certificate2.CreateFromPem(first.ChainPem);

        Assert.NotEqual(LocalCertificateAuthority.Fingerprint(firstRoot), LocalCertificateAuthority.Fingerprint(secondRoot));
        Assert.NotEqual(first.KeyPem, second.KeyPem);
        Assert.False(LocalCertificate.IssuedBy(firstServer, secondRoot, Now)); // Another installation's root vouches for nothing here.
    }

    [Theory]
    [InlineData("pc.example.com")]
    [InlineData("companion.local.example.com")]
    [InlineData("a.b.local")]
    [InlineData("COMPANION-X.local")]
    [InlineData("-x.local")]
    [InlineData("192.168.1.20")]
    [InlineData("")]
    public void Is_made_only_for_one_lowercase_name_under_local(string name)
    {
        Assert.False(LocalCertificateAuthority.IsValidHostName(name));
        Assert.Throws<ArgumentException>(() => LocalCertificateAuthority.Create(name, "PC", Now));
    }

    [Fact]
    public void The_fingerprint_is_the_roots_SHA_256_in_the_iPhones_hex_pairs()
    {
        var identity = LocalCertificateAuthority.Create(Name, "PC", Now);
        using var root = X509Certificate2.CreateFromPem(identity.RootPem);

        var fingerprint = LocalCertificateAuthority.Fingerprint(root);

        Assert.Matches("^([0-9A-F]{2} ){31}[0-9A-F]{2}$", fingerprint);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(root.RawData)), fingerprint.Replace(" ", string.Empty, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_TLS_client_that_trusts_only_this_root_accepts_the_name_and_refuses_any_other_name()
    {
        var identity = LocalCertificateAuthority.Create(Name, "PC", Now);
        using var tls = TlsCertificate.LoadPem(identity.ChainPem, identity.KeyPem, DateTimeOffset.UtcNow);
        using var root = X509Certificate2.CreateFromPem(identity.RootPem);

        Assert.Equal(SslPolicyErrors.None, await HandshakeAsync(tls, root, Name));
        Assert.Equal(SslPolicyErrors.RemoteCertificateNameMismatch, await HandshakeAsync(tls, root, "companion-other.local"));
        Assert.Equal(SslPolicyErrors.RemoteCertificateNameMismatch, await HandshakeAsync(tls, root, "127.0.0.1")); // No IP address in it.

        var stranger = LocalCertificateAuthority.Create(Name, "PC", Now);
        using var strangerRoot = X509Certificate2.CreateFromPem(stranger.RootPem);
        Assert.Equal(SslPolicyErrors.RemoteCertificateChainErrors, await HandshakeAsync(tls, strangerRoot, Name));
    }

    /// <summary>A real TLS handshake on loopback; the client trusts <paramref name="root"/> alone (no certificate store).</summary>
    internal static async Task<SslPolicyErrors> HandshakeAsync(TlsCertificate server, X509Certificate2 root, string targetHost)
    {
        var cancel = TestContext.Current.CancellationToken;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var accept = Task.Run(async () =>
        {
            using var socket = await listener.AcceptTcpClientAsync(cancel);
            await using var stream = new SslStream(socket.GetStream());
            try
            {
                await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = server.Certificate }, cancel);
            }
            catch (Exception ex) when (ex is AuthenticationException or IOException)
            {
                // The client refused us: that's the client's result.
            }
        }, cancel);

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port, cancel);
        var errors = SslPolicyErrors.None;
        await using (var stream = new SslStream(client.GetStream()))
        {
            var policy = new X509ChainPolicy
            {
                TrustMode = X509ChainTrustMode.CustomRootTrust,
                RevocationMode = X509RevocationMode.NoCheck,
                DisableCertificateDownloads = true,
            };
            policy.CustomTrustStore.Add(root);
            try
            {
                await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = targetHost,
                    CertificateChainPolicy = policy,
                    RemoteCertificateValidationCallback = (_, _, _, found) =>
                    {
                        errors = found;
                        return found == SslPolicyErrors.None;
                    },
                }, cancel);
            }
            catch (AuthenticationException)
            {
                // Refused: errors says why.
            }
        }

        await accept;
        return errors;
    }

    private static T Extension<T>(X509Certificate2 certificate)
        where T : X509Extension => certificate.Extensions.OfType<T>().Single();
}

/// <summary>M1.9: this PC's local certificate on disk: made only when asked, encrypted, checked on every load.</summary>
public sealed class LocalCertificateStoreTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("companion-local-https-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private LocalCertificate Local(TimeProvider? time = null) => new(new LocalHttpsOptions(_directory), time);

    [Fact]
    public void Is_made_only_when_asked_and_is_never_replaced_unless_that_is_asked_too()
    {
        var local = Local();
        Assert.False(local.Exists);
        Assert.Contains("no local certificate yet", Assert.Throws<InvalidOperationException>(() => local.Load()).Message, StringComparison.Ordinal);

        var made = local.Create("PC", replace: false);

        Assert.True(local.Exists);
        Assert.True(LocalCertificateAuthority.IsValidHostName(made.HostName));
        Assert.Throws<InvalidOperationException>(() => local.Create("PC", replace: false));
        Assert.Equal(made, local.Describe(out _)); // Untouched.

        var replaced = local.Create("PC", replace: true);

        Assert.Equal(made.HostName, replaced.HostName); // Same name: same address, Home Screen app and pairing.
        Assert.NotEqual(made.Fingerprint, replaced.Fingerprint); // A new root, to install again.
        var (tls, info) = local.Load();
        using (tls)
        {
            Assert.Equal(replaced, info);
            Assert.Equal(made.HostName, tls.HostName);
        }
    }

    [Fact]
    public void The_key_is_never_written_in_plain_text_and_only_one_encrypted_file_is_kept()
    {
        var local = Local();
        local.Create("PC", replace: false);

        var files = Directory.GetFiles(_directory);
        var file = Assert.Single(files);
        Assert.Equal("certificate.dpapi", Path.GetFileName(file));
        var bytes = File.ReadAllBytes(file);
        var text = Encoding.ASCII.GetString(bytes);
        Assert.DoesNotContain("PRIVATE KEY", text, StringComparison.Ordinal);
        Assert.DoesNotContain("BEGIN CERTIFICATE", text, StringComparison.Ordinal);
        Assert.DoesNotContain("companion-", text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_damaged_file_is_set_aside_and_the_start_says_what_to_do()
    {
        var local = Local();
        local.Create("PC", replace: false);
        var file = Path.Combine(_directory, "certificate.dpapi");
        var bytes = File.ReadAllBytes(file);
        bytes[^5] ^= 0x5A;
        File.WriteAllBytes(file, bytes);

        var error = Assert.Throws<InvalidOperationException>(() => local.Load());

        Assert.Contains("Windows user", error.Message, StringComparison.Ordinal);
        Assert.True(File.Exists(file + ".unreadable"));
        Assert.Null(local.Describe(out _));
        Assert.Null(local.RootCertificate(out var problem));
        Assert.NotNull(problem);
    }

    [Fact]
    public void An_expired_certificate_is_refused_and_the_owner_is_told_to_make_a_new_one()
    {
        var clock = new ShiftedTime();
        var local = Local(clock);
        var made = local.Create("PC", replace: false);

        clock.Shift = LocalCertificateAuthority.Lifetime + TimeSpan.FromDays(1);
        var error = Assert.Throws<InvalidOperationException>(() => Local(clock).Load());

        Assert.Contains($"expired on {made.Expires:yyyy-MM-dd}", error.Message, StringComparison.Ordinal);
        Assert.Contains("Settings › Connection", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_server_certificate_its_root_didnt_make_is_never_served()
    {
        var local = Local();
        var made = local.Create("PC", replace: false);
        var stranger = LocalCertificateAuthority.Create(made.HostName, "PC", DateTimeOffset.UtcNow);
        var mine = LocalCertificateAuthority.Create(made.HostName, "PC", DateTimeOffset.UtcNow);

        // A file whose parts don't belong together (only possible by tampering, which DPAPI already refuses).
        local.Store.Save(mine with { RootPem = stranger.RootPem });

        Assert.Contains("doesn't match its root", Assert.Throws<InvalidOperationException>(() => local.Load()).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Only_public_facts_and_the_public_root_ever_leave_the_store()
    {
        var local = Local();
        var made = local.Create("PC", replace: false);

        var root = local.RootCertificate(out _)!;
        using var certificate = X509CertificateLoader.LoadCertificate(root);

        Assert.False(certificate.HasPrivateKey);
        Assert.Equal(made.Fingerprint, LocalCertificateAuthority.Fingerprint(certificate));
        Assert.StartsWith("Companion on PC (", made.RootName, StringComparison.Ordinal);
        Assert.DoesNotContain("KEY", made.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    private sealed class ShiftedTime : TimeProvider
    {
        public TimeSpan Shift { get; set; }

        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Shift;
    }
}

/// <summary>M1.9: the Multicast DNS answers for this PC's .local name, without a network.</summary>
public sealed class MdnsMessageTests
{
    private const string Name = "companion-k7m2xq.local";
    private static readonly IPAddress Address = IPAddress.Parse("192.168.1.20");

    [Fact]
    public void Answers_where_its_name_is_with_this_PCs_address_and_says_it_has_no_IPv6_address()
    {
        var reply = MdnsMessage.Answer(Query(0x1234, (Name, 1, 1)), Name, Address, legacy: false)!;

        Assert.Equal(MdnsDestination.Multicast, reply.Destination);
        var packet = Parse(reply.Packet);
        Assert.Equal((0, 0x8400, 0, 1, 1), (packet.Id, packet.Flags, packet.Questions, packet.Answers.Count, packet.Additional.Count));
        var a = packet.Answers[0];
        Assert.Equal((Name, 1, 0x8001, 120u), (a.Name, a.Type, a.Class, a.Ttl));
        Assert.Equal(Address.GetAddressBytes(), a.Data);
        var nsec = packet.Additional[0];
        Assert.Equal((Name, 47, 0x8001), (nsec.Name, nsec.Type, nsec.Class));
        Assert.Equal([0x00, 0x01, 0x40], nsec.Data[^3..]); // Only A exists for this name.
    }

    [Fact]
    public void Matches_its_name_in_any_case_and_through_a_compressed_name()
    {
        Assert.NotNull(MdnsMessage.Answer(Query(1, ("Companion-K7M2XQ.Local", 1, 1)), Name, Address, legacy: false));

        // Two questions; the second points at the first one's "local" label.
        var compressed = new List<byte>(Header(1, 2));
        compressed.AddRange(EncodeName("other.local"));
        compressed.AddRange([0, 1, 0, 1]);
        var localLabel = 12 + 1 + "other".Length;
        compressed.AddRange([(byte)"companion-k7m2xq".Length, .. Encoding.ASCII.GetBytes("companion-k7m2xq"), (byte)(0xC0 | (localLabel >> 8)), (byte)localLabel]);
        compressed.AddRange([0, 1, 0, 1]);

        Assert.NotNull(MdnsMessage.Answer(compressed.ToArray(), Name, Address, legacy: false));
    }

    [Fact]
    public void An_IPv6_question_gets_only_the_answer_that_there_is_none()
    {
        var packet = Parse(MdnsMessage.Answer(Query(1, (Name, 28, 1)), Name, Address, legacy: false)!.Packet);

        var nsec = Assert.Single(packet.Answers);
        Assert.Equal(47, nsec.Type);
        Assert.Empty(packet.Additional);
    }

    [Fact]
    public void A_question_that_asks_for_a_unicast_answer_gets_one()
    {
        Assert.Equal(MdnsDestination.Unicast, MdnsMessage.Answer(Query(1, (Name, 1, 0x8001)), Name, Address, legacy: false)!.Destination);
    }

    [Fact]
    public void A_one_shot_resolver_gets_its_id_its_question_a_short_TTL_and_no_cache_flush()
    {
        var reply = MdnsMessage.Answer(Query(0xBEEF, (Name, 1, 1)), Name, Address, legacy: true)!;

        Assert.Equal(MdnsDestination.Unicast, reply.Destination);
        var packet = Parse(reply.Packet);
        Assert.Equal((0xBEEF, 1), (packet.Id, packet.Questions));
        var a = Assert.Single(packet.Answers);
        Assert.Equal((1, 1, 10u), (a.Type, a.Class, a.Ttl));
        Assert.Empty(packet.Additional);
        Assert.Null(MdnsMessage.Answer(Query(1, (Name, 28, 1)), Name, Address, legacy: true)); // It wouldn't understand "none".
    }

    [Theory]
    [InlineData("other.local", 1)]
    [InlineData("companion-k7m2xq.local.example", 1)]
    [InlineData("companion-k7m2xq", 1)]
    [InlineData(Name, 16)] // TXT
    [InlineData(Name, 33)] // SRV
    [InlineData(Name, 12)] // PTR
    public void Other_names_and_other_kinds_of_record_are_never_answered(string name, int type)
    {
        Assert.Null(MdnsMessage.Answer(Query(1, (name, (ushort)type, 1)), Name, Address, legacy: false));
    }

    [Fact]
    public void Responses_and_other_kinds_of_message_are_ignored()
    {
        var response = Query(1, (Name, 1, 1));
        response[2] |= 0x80; // QR: another host's answer.
        var update = Query(1, (Name, 1, 1));
        update[2] |= 5 << 3; // Opcode 5 (update).

        Assert.Null(MdnsMessage.Answer(response, Name, Address, legacy: false));
        Assert.Null(MdnsMessage.Answer(update, Name, Address, legacy: false));
        Assert.Null(MdnsMessage.Answer(Query(1, (Name, 1, 3)), Name, Address, legacy: false)); // Class CH, not IN.
        Assert.Null(MdnsMessage.Answer(Query(1, (Name, 1, 1)), Name, IPAddress.IPv6Loopback, legacy: false));
    }

    [Fact]
    public void Malformed_and_hostile_packets_are_ignored_without_an_exception()
    {
        byte[] Patch(Action<List<byte>> change)
        {
            var bytes = new List<byte>(Query(1, (Name, 1, 1)));
            change(bytes);
            return [.. bytes];
        }

        static byte[] LongName()
        {
            var label = new byte[64];
            label[0] = 63;
            Array.Fill(label, (byte)'a', 1, 63);
            return [.. label, .. label, .. label, .. label, .. label]; // Five labels of 63: 320 bytes.
        }

        List<byte[]> cases =
        [
            [],
            [0, 1, 0, 0, 0, 1],                                            // Shorter than a header.
            Header(1, 0),                                                    // No question.
            Header(1, 1000),                                                 // Too many questions.
            Patch(b => b.RemoveRange(b.Count - 3, 3)),                       // The question's type and class cut off.
            Patch(b => b[12] = 60),                                          // A label running past the end.
            Patch(b => b[12] = 0x40),                                        // A reserved label type.
            [.. Header(1, 1), 0xC0, 12, 0, 1, 0, 1],                         // A pointer to itself: a loop.
            [.. Header(1, 1), 0xC0, 40, 0, 1, 0, 1],                         // A pointer forwards.
            [.. Header(1, 1), 0xC0, 2, 0, 1, 0, 1],                          // A pointer into the header.
            [.. Header(1, 1), .. LongName(), 0, 0, 1, 0, 1],               // Over 255 bytes.
            new byte[MdnsMessage.MaxPacket + 1],
        ];

        foreach (var packet in cases)
        {
            Assert.Null(MdnsMessage.Answer(packet, Name, Address, legacy: false));
        }

        // And random bytes, a lot of them, after a valid header or not.
        var random = new Random(1909);
        for (var i = 0; i < 20000; i++)
        {
            var packet = new byte[random.Next(0, 120)];
            random.NextBytes(packet);
            if (packet.Length > 12 && i % 2 == 0)
            {
                packet[2] = 0;
                packet[3] = 0;
                packet[4] = 0;
                packet[5] = (byte)random.Next(1, 4);
            }

            _ = MdnsMessage.Answer(packet, Name, Address, legacy: i % 3 == 0);
        }
    }

    [Fact]
    public void The_announcement_says_the_address_and_goodbye_takes_it_back()
    {
        var hello = Parse(MdnsMessage.Announcement(Name, Address));
        var goodbye = Parse(MdnsMessage.Goodbye(Name, Address));

        Assert.Equal(120u, hello.Answers[0].Ttl);
        Assert.Equal(Address.GetAddressBytes(), hello.Answers[0].Data);
        Assert.Equal(0u, goodbye.Answers[0].Ttl);
        Assert.Equal(0u, goodbye.Additional[0].Ttl);
    }

    // ---- Building and reading packets (independently of the code under test)

    internal static byte[] Query(ushort id, params (string Name, ushort Type, ushort Class)[] questions)
    {
        var bytes = new List<byte>(Header(id, questions.Length));
        foreach (var (name, type, @class) in questions)
        {
            bytes.AddRange(EncodeName(name));
            bytes.AddRange([(byte)(type >> 8), (byte)type, (byte)(@class >> 8), (byte)@class]);
        }

        return [.. bytes];
    }

    private static byte[] Header(ushort id, int questions) =>
        [(byte)(id >> 8), (byte)id, 0, 0, (byte)(questions >> 8), (byte)questions, 0, 0, 0, 0, 0, 0];

    private static byte[] EncodeName(string name) =>
        [.. name.Split('.').SelectMany(label => new[] { (byte)label.Length }.Concat(Encoding.ASCII.GetBytes(label))), 0];

    internal sealed record Record(string Name, int Type, int Class, uint Ttl, byte[] Data);

    internal sealed record Packet(int Id, int Flags, int Questions, List<Record> Answers, List<Record> Additional);

    internal static Packet Parse(byte[] bytes)
    {
        var span = bytes.AsSpan();
        var questions = BinaryPrimitives.ReadUInt16BigEndian(span[4..]);
        var answers = BinaryPrimitives.ReadUInt16BigEndian(span[6..]);
        var additional = BinaryPrimitives.ReadUInt16BigEndian(span[10..]);
        var offset = 12;
        for (var i = 0; i < questions; i++)
        {
            Assert.True(MdnsMessage.TryReadName(bytes, ref offset, out _));
            offset += 4;
        }

        Record Read()
        {
            Assert.True(MdnsMessage.TryReadName(bytes, ref offset, out var name));
            var at = bytes.AsSpan(offset);
            var type = BinaryPrimitives.ReadUInt16BigEndian(at);
            var @class = BinaryPrimitives.ReadUInt16BigEndian(at[2..]);
            var ttl = BinaryPrimitives.ReadUInt32BigEndian(at[4..]);
            var length = BinaryPrimitives.ReadUInt16BigEndian(at[8..]);
            var data = at.Slice(10, length).ToArray();
            offset += 10 + length;
            return new Record(name, type, @class, ttl, data);
        }

        var answerRecords = Enumerable.Range(0, answers).Select(_ => Read()).ToList();
        var additionalRecords = Enumerable.Range(0, additional).Select(_ => Read()).ToList();
        Assert.Equal(bytes.Length, offset); // Nothing left over.
        return new Packet(BinaryPrimitives.ReadUInt16BigEndian(span), BinaryPrimitives.ReadUInt16BigEndian(span[2..]), questions, answerRecords, additionalRecords);
    }
}

/// <summary>M1.9: the responder's socket, on loopback only (a random port, no multicast, nothing on the LAN).</summary>
public sealed class MdnsResponderTests
{
    private const string Name = "companion-k7m2xq.local";
    private static readonly LanEndpoint Endpoint = new(IPAddress.Parse("127.0.0.2"), 8, "test LAN", "test-adapter");

    [Fact]
    public async Task Answers_a_question_for_its_name_and_stays_silent_while_LAN_access_is_closed()
    {
        var open = true;
        using var responder = new MdnsResponder(new NameAnnouncerSetup(Name, Endpoint, () => open), new MdnsSocketOptions(IPAddress.Loopback, 0, JoinGroup: false));
        Assert.Null(responder.Problem);
        using var client = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var to = new IPEndPoint(IPAddress.Loopback, responder.Port);

        await client.SendAsync(MdnsMessageTests.Query(7, (Name, 1, 1)), to, TestContext.Current.CancellationToken);
        var reply = MdnsMessageTests.Parse((await ReceiveAsync(client, TimeSpan.FromSeconds(5)))!);

        Assert.Equal(7, reply.Id); // A one-shot question (not from port 5353): its own id back.
        Assert.Equal(Endpoint.Address.GetAddressBytes(), Assert.Single(reply.Answers).Data);

        await client.SendAsync(MdnsMessageTests.Query(8, ("someone-else.local", 1, 1)), to, TestContext.Current.CancellationToken);
        Assert.Null(await ReceiveAsync(client, TimeSpan.FromMilliseconds(400)));

        open = false; // Another network: not a word.
        await client.SendAsync(MdnsMessageTests.Query(9, (Name, 1, 1)), to, TestContext.Current.CancellationToken);
        Assert.Null(await ReceiveAsync(client, TimeSpan.FromMilliseconds(400)));
        Assert.Equal(1, responder.Answered);
    }

    [Fact]
    public void An_address_it_cant_listen_on_is_reported_in_words_not_thrown()
    {
        // 192.0.2.1 (TEST-NET-1) is never this PC's: Windows refuses the bind.
        using var responder = new MdnsResponder(new NameAnnouncerSetup(Name, Endpoint, () => true), new MdnsSocketOptions(IPAddress.Parse("192.0.2.1"), 0, JoinGroup: false));

        Assert.Contains("didn't let Companion answer", responder.Problem, StringComparison.Ordinal);
        responder.Announce(); // Harmless.
    }

    private static async Task<byte[]?> ReceiveAsync(UdpClient client, TimeSpan within)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(within);
        try
        {
            return (await client.ReceiveAsync(timeout.Token)).Buffer;
        }
        catch (OperationCanceledException) when (!TestContext.Current.CancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }
}

/// <summary>M1.9: the plain-HTTP certificate download: one public file, briefly, on this network only.</summary>
public sealed class CertificateDownloadTests
{
    private static readonly byte[] Root = LocalRoot();

    private static byte[] LocalRoot()
    {
        using var root = X509Certificate2.CreateFromPem(LocalCertificateAuthority.Create("companion-k7m2xq.local", "PC", DateTimeOffset.UtcNow).RootPem);
        return root.RawData;
    }

    private static Task<CertificateDownloadServer> StartAsync(ILanGate? gate = null, TimeSpan? lifetime = null) =>
        CertificateDownloadServer.StartAsync(new CertificateDownloadOptions
        {
            Endpoint = LanEndpoint.LoopbackOnly,
            Certificate = Root,
            Fingerprint = "AB CD",
            Gate = gate,
            Lifetime = lifetime ?? TimeSpan.FromMinutes(10),
        }, TestContext.Current.CancellationToken);

    [Fact]
    public async Task Serves_the_root_certificate_at_its_random_link_as_a_certificate_and_counts_the_download()
    {
        await using var download = await StartAsync();
        var downloaded = 0;
        var announced = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        download.Downloaded += () =>
        {
            Interlocked.Increment(ref downloaded);
            announced.TrySetResult();
        };
        using var http = new HttpClient();

        using var response = await http.GetAsync(download.Link, TestContext.Current.CancellationToken);
        // The server counts and announces a download once the body went out, so the client may have it a moment earlier
        // (CI, 2026-12-22: counted, not yet announced).
        await announced.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/x-x509-ca-cert", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal(Root, await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        Assert.True(response.Headers.CacheControl!.NoStore);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal((1, 1), (download.Downloads, Volatile.Read(ref downloaded)));
        Assert.Matches("^http://127\\.0\\.0\\.1:\\d+/[A-Za-z0-9_-]{22}/Companion\\.cer$", download.Link.AbsoluteUri);
        Assert.Equal("AB CD", download.Describe().Fingerprint);
        Assert.DoesNotContain(download.Link.AbsolutePath, download.Describe().ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/index.html")]
    [InlineData("/ws")]
    [InlineData("/Companion.cer")]
    [InlineData("/AAAAAAAAAAAAAAAAAAAAAA/Companion.cer")]
    public async Task Everything_else_is_404_no_page_no_app_no_socket(string path)
    {
        await using var download = await StartAsync();
        using var http = new HttpClient();

        using var response = await http.GetAsync(new Uri(download.Link, path), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, response.Content.Headers.ContentLength ?? 0);
    }

    [Fact]
    public async Task It_takes_nothing_from_the_phone_and_upgrades_nothing()
    {
        await using var download = await StartAsync();
        using var http = new HttpClient();

        using var post = await http.PostAsync(download.Link, new StringContent("x"), TestContext.Current.CancellationToken);
        using var query = await http.GetAsync(new Uri(download.Link.AbsoluteUri + "?pair=x"), TestContext.Current.CancellationToken);
        using var socket = new System.Net.WebSockets.ClientWebSocket();
        socket.Options.CollectHttpResponseDetails = true;
        await Assert.ThrowsAsync<System.Net.WebSockets.WebSocketException>(
            () => socket.ConnectAsync(new Uri($"ws://127.0.0.1:{download.Link.Port}/ws"), TestContext.Current.CancellationToken));

        Assert.NotEqual(HttpStatusCode.OK, post.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, query.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, socket.HttpStatusCode);
        Assert.Equal(0, download.Downloads);
    }

    [Fact]
    public async Task Off_the_approved_network_or_once_closed_or_expired_the_link_stops_working()
    {
        var gate = new SwitchGate { IsOpen = false };
        await using (var download = await StartAsync(gate))
        {
            using var http = new HttpClient();
            await Assert.ThrowsAnyAsync<HttpRequestException>(() => http.GetAsync(download.Link, TestContext.Current.CancellationToken));
            gate.IsOpen = true;
            using var ok = await http.GetAsync(download.Link, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

            download.Close();
            Assert.False(download.IsOpen);
            await Assert.ThrowsAnyAsync<HttpRequestException>(() => http.GetAsync(download.Link, TestContext.Current.CancellationToken));
        }

        await using var brief = await StartAsync(lifetime: TimeSpan.FromMilliseconds(300));
        await Eventually.TrueAsync(() => !brief.IsOpen, "the link expired");
        using var later = new HttpClient();
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => later.GetAsync(brief.Link, TestContext.Current.CancellationToken));
    }

    private sealed class SwitchGate : ILanGate
    {
        public bool IsOpen { get; set; }
    }
}

/// <summary>
/// M1.9: the host with Local HTTPS, over <see cref="HostRuntime"/> and the desktop's controller, on loopback in a dry
/// run, with a temporary state folder: the same server, pairing and security checks as Trusted HTTPS.
/// </summary>
public sealed class LocalHttpsRuntimeTests : IDisposable
{
    private readonly string _state = Directory.CreateTempSubdirectory("companion-local-runtime-").FullName;

    public void Dispose() => Directory.Delete(_state, recursive: true);

    private LocalHttpsOptions LocalOptions => new(LocalHttpsOptions.DefaultDirectory(_state));

    private LocalTrustInfo MakeCertificate() => new LocalCertificate(LocalOptions).Create("PC", replace: false);

    private HostRuntimeOptions Options() => new() { Local = LocalOptions, Address = IPAddress.Loopback, Port = 0, StateDirectory = _state, DryRun = true };

    private static HostPlatform Platform(Func<NameAnnouncerSetup, INameAnnouncer>? announcer = null) => new()
    {
        DeviceStore = _ => new MemoryDeviceStore(),
        ApprovedNetworkStore = _ => new MemoryApprovedNetworkStore(),
        Foreground = () => new FakeForegroundApps(),
        FirewallRules = () => null,
        Http = () => throw new InvalidOperationException("Local HTTPS never calls dynv6 or a CA"),
        ResolveName = (_, _) => throw new InvalidOperationException("a .local name is never looked up in DNS"),
        Announcer = announcer ?? (_ => throw new InvalidOperationException("no announcer on loopback")),
    };

    private static readonly Func<NetworkApprovalRequest, CancellationToken, Task<bool>> NeverAsked =
        (_, _) => throw new InvalidOperationException("no network question expected");

    [Fact]
    public async Task Serves_HTTPS_under_its_local_name_and_a_phone_still_has_to_pair_and_be_approved()
    {
        var made = MakeCertificate();
        await using var runtime = new HostRuntime(Options(), NeverAsked, Platform());

        var result = await runtime.StartAsync();

        Assert.True(result.IsStarted, result.Message);
        var server = runtime.Server!;
        Assert.Equal($"https://{made.HostName}:{server.BaseUri.Port}/", server.BaseUri.AbsoluteUri);
        var https = runtime.GetStatus().Https!;
        Assert.Equal((HttpsMethod.Local, made.HostName, made.Fingerprint, false), (https.Method, https.HostName, https.Local!.Fingerprint, https.Managed));
        Assert.Equal(made.Expires, https.Expires);
        Assert.Contains(runtime.StartupNotes, n => n.Text.Contains(made.Fingerprint, StringComparison.Ordinal));

        // Input before pairing or signing in: refused, as with any certificate.
        await using (var stranger = await ConnectAsync(runtime, made.HostName))
        {
            await stranger.MoveAsync(5, 5);
            Assert.NotNull(await stranger.ReceiveCloseAsync());
        }

        // Pairing: a ticket, a request, and the owner's approval; only then a session.
        await using var phone = await ConnectAsync(runtime, made.HostName);
        var ticket = server.Pairing.IssueTicket();
        await phone.SendAsync(new { v = 1, type = "pair.request", token = ticket.Token, deviceName = "iPhone · Safari" });
        Assert.Equal("pair.pending", (await phone.ReceiveAsync()).GetProperty("type").GetString());
        Assert.Empty(runtime.ListDevices());
        Assert.True(runtime.Approve(Assert.Single(runtime.PendingPairings)));
        Assert.Equal("pair.approved", (await phone.ReceiveAsync()).GetProperty("type").GetString());
        var ready = await phone.ReceiveAsync();
        Assert.Equal("session.ready", ready.GetProperty("type").GetString());
        var features = ready.GetProperty("features").EnumerateArray().Select(f => f.GetString()).ToList();
        Assert.Contains("clipboard", features); // The same features as Trusted HTTPS: it is HTTPS.
        Assert.Contains("keyboard", features);
        Assert.Single(runtime.ListDevices());
    }

    [Theory]
    [InlineData("192.168.1.20")] // The PC's address would fail the certificate check: not this page's origin.
    [InlineData("pc-k7m2x9qa4t.dynv6.net")]
    [InlineData("companion-other.local")]
    public async Task Refuses_any_other_host_name_or_origin(string other)
    {
        var made = MakeCertificate();
        await using var runtime = new HostRuntime(Options(), NeverAsked, Platform());
        Assert.True((await runtime.StartAsync()).IsStarted);
        var port = runtime.Server!.BaseUri.Port;
        using var socket = new System.Net.WebSockets.ClientWebSocket();
        socket.Options.SetRequestHeader("Origin", $"https://{other}:{port}");
        socket.Options.RemoteCertificateValidationCallback = (_, certificate, _, _) => certificate?.GetCertHashString() == runtime.Tls!.Certificate.GetCertHashString();
        socket.Options.CollectHttpResponseDetails = true;

        await Assert.ThrowsAsync<System.Net.WebSockets.WebSocketException>(() => socket.ConnectAsync(new Uri($"wss://127.0.0.1:{port}/ws"), TestContext.Current.CancellationToken));

        Assert.Equal(HttpStatusCode.Forbidden, socket.HttpStatusCode);
        Assert.NotEqual(other, made.HostName);
    }

    [Fact]
    public async Task Without_its_certificate_it_does_not_start_never_makes_one_by_itself_and_never_falls_back_to_HTTP()
    {
        await using var runtime = new HostRuntime(Options(), NeverAsked, Platform());

        var result = await runtime.StartAsync();

        Assert.Equal(HostStartFailure.Certificate, result.Failure);
        Assert.Contains("Local HTTPS: this PC has no local certificate yet", result.Message, StringComparison.Ordinal);
        Assert.Contains("Settings › Connection", result.Message, StringComparison.Ordinal);
        Assert.Null(runtime.Server);
        Assert.False(new LocalCertificate(LocalOptions).Exists); // Made only when the owner asks.
    }

    [Fact]
    public async Task With_its_local_certificate_the_desktop_host_restarts_stops_and_quits_and_still_says_what_it_had()
    {
        var made = MakeCertificate();
        var controller = new Companion.Desktop.HostController(Options, NeverAsked, Platform());
        var phases = new ConcurrentQueue<HostPhase>();
        controller.Changed += () => phases.Enqueue(controller.Status.Phase);

        Assert.True((await controller.StartAsync(mayAsk: false)).IsStarted);
        Assert.True((await controller.StartAsync(mayAsk: false)).IsStarted); // Restart Companion.
        Assert.Equal(HostPhase.Running, controller.Status.Phase);

        await controller.StopAsync();
        var stopped = controller.Status;
        Assert.Equal(HostPhase.Stopped, stopped.Phase);
        Assert.Equal((made.HostName, made.Fingerprint, HttpsMethod.Local), (stopped.Https!.HostName, stopped.Https.Local!.Fingerprint, stopped.Https.Method));

        Assert.True((await controller.StartAsync(mayAsk: false)).IsStarted);
        await controller.DisposeAsync(); // Quit.
        Assert.Null(controller.Runtime);
        Assert.DoesNotContain(HostPhase.Failed, phases);
    }

    [Fact]
    public async Task The_certificate_download_serves_only_the_root_while_running_and_stops_with_the_host()
    {
        var made = MakeCertificate();
        var runtime = new HostRuntime(Options(), NeverAsked, Platform());
        var downloaded = 0;
        runtime.CertificateDownloaded += () => Interlocked.Increment(ref downloaded);
        Assert.True((await runtime.StartAsync()).IsStarted);

        var offered = await runtime.OpenCertificateDownloadAsync();

        var download = offered.Download!;
        Assert.Equal(made.Fingerprint, download.Fingerprint);
        Assert.Equal("http", download.Link.Scheme);
        using var http = new HttpClient();
        var bytes = await http.GetByteArrayAsync(download.Link, TestContext.Current.CancellationToken);
        using (var root = X509CertificateLoader.LoadCertificate(bytes))
        {
            Assert.Equal(made.Fingerprint, LocalCertificateAuthority.Fingerprint(root));
            Assert.False(root.HasPrivateKey);
        }

        await Eventually.TrueAsync(() => Volatile.Read(ref downloaded) == 1, "the download was announced");
        var again = (await runtime.OpenCertificateDownloadAsync()).Download!; // A new link replaces the old one.
        Assert.NotEqual(download.Link, again.Link);
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => http.GetAsync(download.Link, TestContext.Current.CancellationToken));

        await runtime.DisposeAsync();
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => http.GetAsync(again.Link, TestContext.Current.CancellationToken));

        // Asked once the host has stopped (a click racing a restart): words, never an exception.
        var late = await runtime.OpenCertificateDownloadAsync();
        Assert.Null(late.Download);
        Assert.Contains("restarting", late.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_host_with_certificate_files_offers_no_certificate_download()
    {
        using var files = TestCertificateFiles.Create(["companion.test"]);
        await using var runtime = new HostRuntime(
            new HostRuntimeOptions { CertificatePath = files.CertificatePath, KeyPath = files.KeyPath, Address = IPAddress.Loopback, Port = 0, StateDirectory = _state, DryRun = true, NoDnsUpdate = true },
            NeverAsked,
            Platform() with { ResolveName = (_, _) => Task.FromResult<IReadOnlyList<IPAddress>?>(null) });
        Assert.True((await runtime.StartAsync()).IsStarted);

        var offered = await runtime.OpenCertificateDownloadAsync();

        Assert.Null(offered.Download);
        Assert.Equal(HttpsMethod.Files, runtime.GetStatus().Https!.Method);
    }

    [Fact]
    public async Task On_the_LAN_it_answers_for_its_name_only_while_the_network_is_allowed_and_never_touches_DNS()
    {
        var made = MakeCertificate();
        var network = new FakeNetwork().AllowHome().Join(FakeNetwork.Home, "Home Wi-Fi");
        var announcers = new ConcurrentQueue<FakeAnnouncer>();
        var platform = network.Platform() with
        {
            Http = () => throw new InvalidOperationException("Local HTTPS never calls dynv6 or a CA"),
            Announcer = setup =>
            {
                var fake = new FakeAnnouncer(setup);
                announcers.Enqueue(fake);
                return fake;
            },
        };
        var dns = 0;
        await using var runtime = new HostRuntime(Options() with { Address = null, Port = FreePort() }, NeverAsked, platform);
        runtime.DnsReported += _ => Interlocked.Increment(ref dns);

        Assert.True((await runtime.StartAsync()).IsStarted);

        var announcer = Assert.Single(announcers);
        Assert.Equal(made.HostName, announcer.Setup.HostName);
        Assert.Equal(IPAddress.Parse("192.168.77.5"), announcer.Setup.Endpoint.Address); // The real LAN address, not the test's stand-in.
        Assert.True(announcer.Setup.IsOpen());
        Assert.Contains(runtime.StartupNotes, n => n.Text.Contains("is answered on this network (mDNS)", StringComparison.Ordinal));

        // A café: LAN access closes, and so does the answer.
        network.Join(FakeNetwork.Cafe, "Café");
        runtime.CheckNetwork();
        Assert.False(announcer.Setup.IsOpen());
        var reopenedBefore = announcer.Announcements;

        // Home again: open, and the name is announced again at once.
        network.Join(FakeNetwork.Home, "Home Wi-Fi");
        runtime.CheckNetwork();
        Assert.True(announcer.Setup.IsOpen());
        Assert.Equal(reopenedBefore + 1, announcer.Announcements);

        await runtime.DisposeAsync();
        Assert.True(announcer.Disposed);
        Assert.Equal(0, Volatile.Read(ref dns)); // No dynv6 upkeep for a .local name.
    }

    [Fact]
    public async Task A_name_that_cant_be_answered_is_reported_without_stopping_the_host()
    {
        MakeCertificate();
        var network = new FakeNetwork().AllowHome().Join(FakeNetwork.Home, "Home Wi-Fi");
        await using var runtime = new HostRuntime(
            Options() with { Address = null, Port = FreePort() },
            NeverAsked,
            network.Platform() with { Announcer = setup => new FakeAnnouncer(setup) { Problem = "Windows didn't let Companion answer (AccessDenied)" } });

        Assert.True((await runtime.StartAsync()).IsStarted);

        var https = runtime.GetStatus().Https!;
        Assert.Equal("Windows didn't let Companion answer (AccessDenied)", https.Problem);
        Assert.Equal(HostPhase.Running, runtime.GetStatus().Phase);
    }

    private static Task<PhoneClient> ConnectAsync(HostRuntime runtime, string hostName)
    {
        var port = runtime.Server!.BaseUri.Port;
        return PhoneClient.ConnectAsync(new Uri($"wss://127.0.0.1:{port}/ws"), $"https://{hostName}:{port}", runtime.Tls!.Certificate, host: $"{hostName}:{port}");
    }

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    private sealed class FakeAnnouncer(NameAnnouncerSetup setup) : INameAnnouncer
    {
        private int _announcements;

        public NameAnnouncerSetup Setup { get; } = setup;

        public string? Problem { get; init; }

        public int Announcements => Volatile.Read(ref _announcements);

        public bool Disposed { get; private set; }

        public void Announce() => Interlocked.Increment(ref _announcements);

        public void Dispose() => Disposed = true;
    }
}

/// <summary>M1.9: the console host's --local-https option.</summary>
public sealed class LocalHttpsCommandLineTests
{
    [Fact]
    public void Local_HTTPS_is_HTTPS_and_goes_with_no_other_transport()
    {
        Assert.True(HostCommandLine.TryParse(["--local-https", "--dry-run"], out var commandLine, out var error), error);
        Assert.True(commandLine is { LocalHttps: true, UsesTls: true, InsecureDevHttp: false, TlsCertificate: null });
        Assert.NotNull(HostRuntimeOptions.From(commandLine).Local);

        Assert.False(HostCommandLine.TryParse(["--local-https", "--insecure-dev-http"], out _, out error));
        Assert.Contains("Choose one transport", error, StringComparison.Ordinal);
        Assert.False(HostCommandLine.TryParse(["--local-https", "--tls-cert", "a.pem", "--tls-key", "b.pem"], out _, out _));
    }
}
