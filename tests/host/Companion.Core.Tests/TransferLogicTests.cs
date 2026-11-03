using System.Buffers;
using System.Text;
using System.Text.Json;
using Companion.Core.Clipboard;
using Companion.Core.Protocol;
using Companion.Core.Transfers;

namespace Companion.Core.Tests;

public sealed class TransferTextTests
{
    public static TheoryData<string> Samples => new()
    {
        "",
        "plain ascii",
        "שלום עולם",
        "emoji 👋🏽 family 👨‍👩‍👧 flag 🇮🇱",
        "line one\nline two\r\nline three\rend",
        "quotes \" backslash \\ slash / tab \t",
        "controls \u0001\u0007\u001b\u001f and DEL \u007f",
        "separators \u2028 \u2029 BOM \ufeff replacement �",
        "<script>alert(1)</script> & 'single'",
        "mixed RTL: abc אבג 123 גדה xyz",
    };

    [Theory]
    [MemberData(nameof(Samples))]
    public void Quoted_text_is_valid_JSON_that_decodes_to_the_same_text(string text)
    {
        var buffer = new ArrayBufferWriter<byte>();
        TransferText.WriteQuoted(buffer, text);

        using var document = JsonDocument.Parse(buffer.WrittenMemory);
        Assert.Equal(text, document.RootElement.GetString());
        Assert.Equal(TransferText.EscapedLength(text) + 2, buffer.WrittenCount);
    }

    [Fact]
    public void Escaping_matches_JSON_stringify()
    {
        // The phone measures parts with JSON.stringify's rules; the host must agree exactly.
        Assert.Equal(2, TransferText.EscapedLength("\""));
        Assert.Equal(2, TransferText.EscapedLength("\\"));
        Assert.Equal(2, TransferText.EscapedLength("\n"));
        Assert.Equal(2, TransferText.EscapedLength("\t"));
        Assert.Equal(6, TransferText.EscapedLength("\u0001"));
        Assert.Equal(1, TransferText.EscapedLength("/"));
        Assert.Equal(1, TransferText.EscapedLength("\u007f"));
        Assert.Equal(2, TransferText.EscapedLength("ש"));
        Assert.Equal(3, TransferText.EscapedLength("\u2028"));
        Assert.Equal(4, TransferText.EscapedLength("👋"));

        var buffer = new ArrayBufferWriter<byte>();
        TransferText.WriteQuoted(buffer, "\u0001\"ש");
        Assert.Equal("\"\\u0001\\\"ש\"", Encoding.UTF8.GetString(buffer.WrittenSpan));
    }

    [Theory]
    [MemberData(nameof(Samples))]
    public void Parts_rejoin_into_the_original_text(string text)
    {
        var parts = TransferText.Split(text, 7);

        Assert.Equal(text, string.Concat(parts));
        Assert.All(parts, p => Assert.True(TransferText.IsWellFormed(p), "a surrogate pair was split"));
    }

    [Fact]
    public void Every_part_fits_the_escaped_size_limit_and_large_text_needs_many_parts()
    {
        var text = string.Concat(Enumerable.Repeat("שלום 👋 \"quoted\" \\ line\n\u0001", 20_000));

        var parts = TransferText.Split(text);

        Assert.All(parts, p => Assert.True(TransferText.EscapedLength(p) <= ProtocolConstants.PartTextBytes));
        Assert.All(parts, p => Assert.True(Encoding.UTF8.GetByteCount(p) <= ProtocolConstants.PartTextBytes));
        Assert.True(parts.Count > 16);
        Assert.Equal(text, string.Concat(parts));
    }

    [Fact]
    public void Even_the_most_escaped_256_KB_text_fits_the_part_count()
    {
        var worst = new string('\u0001', ProtocolConstants.MaxTransferTextBytes); // 6 escaped bytes per byte.

        var parts = TransferText.Split(worst);

        Assert.True(parts.Count <= ProtocolConstants.MaxTransferParts, $"{parts.Count} parts");
    }

    [Fact]
    public void Empty_text_is_one_empty_part()
    {
        Assert.Equal([""], TransferText.Split(""));
    }

    [Fact]
    public void A_part_message_is_valid_JSON_with_the_contract_fields_and_raw_UTF8()
    {
        var bytes = TransferText.PartMessage("r1", 2, 5, "שלום \"x\"\n👋");

        using var document = JsonDocument.Parse(bytes);
        var root = document.RootElement;
        Assert.Equal(1, root.GetProperty("v").GetInt32());
        Assert.Equal("transfer.text", root.GetProperty("type").GetString());
        Assert.Equal("r1", root.GetProperty("id").GetString());
        Assert.Equal("clipboard", root.GetProperty("source").GetString());
        Assert.Equal(2, root.GetProperty("part").GetInt32());
        Assert.Equal(5, root.GetProperty("parts").GetInt32());
        Assert.Equal("שלום \"x\"\n👋", root.GetProperty("text").GetString());
        Assert.Contains("שלום", Encoding.UTF8.GetString(bytes)); // Not ש escapes: half the size.
    }

    [Theory]
    [InlineData("a\nb", "a\r\nb")]
    [InlineData("a\r\nb", "a\r\nb")]
    [InlineData("a\rb", "a\r\nb")]
    [InlineData("a\n\nb\r\n", "a\r\n\r\nb\r\n")]
    [InlineData("no breaks", "no breaks")]
    public void Line_breaks_become_CR_LF_for_the_Windows_clipboard(string text, string expected) =>
        Assert.Equal(expected, TransferText.ToCrLf(text));

    [Theory]
    [InlineData("a\r\nb", "a\nb")]
    [InlineData("a\rb", "a\nb")]
    [InlineData("a\nb", "a\nb")]
    [InlineData("\r\n\r\n", "\n\n")]
    public void Line_breaks_become_LF_for_the_phone(string text, string expected) =>
        Assert.Equal(expected, TransferText.ToLf(text));

    [Fact]
    public void Lone_surrogates_are_repaired_and_valid_text_is_left_alone()
    {
        Assert.Equal("a�b�", TransferText.Repair("a\ud800b\udc00"));
        Assert.False(TransferText.IsWellFormed("x\ud83d"));
        const string Valid = "ok 👋";
        Assert.Same(Valid, TransferText.Repair(Valid));
    }
}

public sealed class TypingPlanTests
{
    [Fact]
    public void Chunks_are_short_rejoin_exactly_and_never_split_a_surrogate_pair()
    {
        var text = string.Concat(Enumerable.Repeat("ab👋", 100)) + "\nend";

        var chunks = TypingPlan.Chunks(text);

        Assert.Equal(text, string.Concat(chunks));
        Assert.All(chunks, c => Assert.True(c.Length <= TypingPlan.MaxChunk));
        Assert.All(chunks, c => Assert.True(TransferText.IsWellFormed(c)));
        Assert.True(chunks.Count > 1);
    }

    [Fact]
    public void Empty_text_types_nothing() => Assert.Empty(TypingPlan.Chunks(""));
}

public sealed class InboundTransferTests
{
    private readonly ManualTimeProvider _time = new();
    private readonly InboundTransfers _inbound;

    public InboundTransferTests() => _inbound = new InboundTransfers(_time, new TransferIds());

    [Fact]
    public void Parts_are_acknowledged_then_completed_in_order()
    {
        Assert.Equal(InboundStatus.Acknowledged, _inbound.Accept(Part("t", 0, 3, "a")).Status);
        Assert.Equal(InboundStatus.Acknowledged, _inbound.Accept(Part("t", 1, 3, "b")).Status);
        var done = _inbound.Accept(Part("t", 2, 3, "c"));

        Assert.Equal(InboundStatus.Completed, done.Status);
        Assert.Equal(new CompletedTransfer("t", TransferDelivery.Clipboard, "abc"), done.Completed);
        Assert.True(_inbound.IsBusy, "busy until delivered");
        Assert.Equal("t", _inbound.Delivering);
        _inbound.Finish("t");
        Assert.False(_inbound.IsBusy);
    }

    [Fact]
    public void A_second_transfer_is_busy_until_the_first_is_delivered()
    {
        _inbound.Accept(Part("a", 0, 1, "x"));

        Assert.Equal(TransferErrors.Busy, _inbound.Accept(Part("b", 0, 1, "y")).Error);
        _inbound.Finish("a");
        Assert.Equal(InboundStatus.Completed, _inbound.Accept(Part("b", 0, 1, "y")).Status);
    }

    [Fact]
    public void Ids_are_single_use()
    {
        _inbound.Accept(Part("a", 0, 1, "x"));
        _inbound.Finish("a");

        Assert.Equal(TransferErrors.Duplicate, _inbound.Accept(Part("a", 0, 1, "again")).Error);
    }

    public static TheoryData<TransferTextMessage> WrongSecondParts => new()
    {
        Part("t", 2, 3, "skipped one"),
        Part("t", 0, 3, "repeated"),
        Part("t", 1, 4, "changed part count"),
        new TransferTextMessage("t", TransferDelivery.Type, 1, 3, "changed delivery"),
    };

    [Theory]
    [MemberData(nameof(WrongSecondParts))]
    public void A_part_out_of_sequence_abandons_the_transfer_without_delivering_anything(TransferTextMessage wrong)
    {
        _inbound.Accept(Part("t", 0, 3, "first"));

        var outcome = _inbound.Accept(wrong);

        Assert.Equal(TransferErrors.OutOfOrder, outcome.Error);
        Assert.Null(outcome.Completed);
        Assert.False(_inbound.IsBusy);
        Assert.Equal(TransferErrors.OutOfOrder, _inbound.Accept(Part("t", 1, 3, "late")).Error);
    }

    [Fact]
    public void A_part_of_an_unknown_transfer_is_refused()
    {
        Assert.Equal(TransferErrors.OutOfOrder, _inbound.Accept(Part("ghost", 3, 5, "x")).Error);
        Assert.False(_inbound.IsBusy);
    }

    [Fact]
    public void Text_beyond_256_KB_is_refused_as_soon_as_it_exceeds_the_limit()
    {
        var part = new string('x', ProtocolConstants.PartTextBytes);
        var parts = (ProtocolConstants.MaxTransferTextBytes / ProtocolConstants.PartTextBytes) + 1;
        InboundOutcome outcome = null!;
        for (var i = 0; i < parts; i++)
        {
            outcome = _inbound.Accept(Part("big", i, parts, part));
        }

        Assert.Equal(TransferErrors.TooLarge, outcome.Error);
        Assert.Equal(ProtocolConstants.MaxTransferTextBytes + ProtocolConstants.PartTextBytes, outcome.Bytes);
        Assert.False(_inbound.IsBusy);
    }

    [Fact]
    public void Exactly_256_KB_is_accepted()
    {
        var part = new string('x', ProtocolConstants.PartTextBytes);
        var parts = ProtocolConstants.MaxTransferTextBytes / ProtocolConstants.PartTextBytes;
        InboundOutcome outcome = null!;
        for (var i = 0; i < parts; i++)
        {
            outcome = _inbound.Accept(Part("max", i, parts, part));
        }

        Assert.Equal(InboundStatus.Completed, outcome.Status);
        Assert.Equal(ProtocolConstants.MaxTransferTextBytes, outcome.Completed!.Text.Length);
    }

    [Fact]
    public void Type_it_is_limited_to_2000_characters()
    {
        var outcome = _inbound.Accept(new TransferTextMessage("t", TransferDelivery.Type, 0, 1, new string('x', ProtocolConstants.MaxTypeChars + 1)));

        Assert.Equal(TransferErrors.TooLarge, outcome.Error);
        Assert.Equal(
            InboundStatus.Completed,
            _inbound.Accept(new TransferTextMessage("u", TransferDelivery.Type, 0, 1, new string('x', ProtocolConstants.MaxTypeChars))).Status);
    }

    [Fact]
    public void Empty_text_is_refused()
    {
        Assert.Equal(TransferErrors.Empty, _inbound.Accept(Part("e", 0, 1, "")).Error);
        Assert.False(_inbound.IsBusy);
    }

    [Fact]
    public void A_transfer_with_no_part_for_30_seconds_expires()
    {
        _inbound.Accept(Part("slow", 0, 2, "a"));
        _time.Advance(TimeSpan.FromSeconds(29));
        Assert.Null(_inbound.ExpireIdle());
        _time.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal("slow", _inbound.ExpireIdle());
        Assert.False(_inbound.IsBusy);
        Assert.Equal(TransferErrors.OutOfOrder, _inbound.Accept(Part("slow", 1, 2, "b")).Error);
    }

    [Fact]
    public void Each_part_restarts_the_idle_timer()
    {
        _inbound.Accept(Part("t", 0, 3, "a"));
        _time.Advance(TimeSpan.FromSeconds(20));
        _inbound.Accept(Part("t", 1, 3, "b"));
        _time.Advance(TimeSpan.FromSeconds(20));

        Assert.Null(_inbound.ExpireIdle());
    }

    [Fact]
    public void Cancel_abandons_an_arriving_transfer_but_not_one_being_delivered()
    {
        _inbound.Accept(Part("a", 0, 2, "x"));
        Assert.True(_inbound.Cancel("a"));
        Assert.False(_inbound.IsBusy);

        _inbound.Accept(Part("b", 0, 1, "y"));
        Assert.False(_inbound.Cancel("b"));
        Assert.Equal("b", _inbound.Delivering);
    }

    [Fact]
    public void Reset_forgets_everything()
    {
        _inbound.Accept(Part("a", 0, 2, "x"));
        _inbound.Reset();

        Assert.False(_inbound.IsBusy);
    }

    [Fact]
    public void Completed_transfers_never_print_their_text()
    {
        var done = new CompletedTransfer("t", TransferDelivery.Paste, "very secret");

        Assert.DoesNotContain("secret", done.ToString());
        Assert.DoesNotContain("secret", Part("t", 0, 1, "very secret").ToString());
    }

    private static TransferTextMessage Part(string id, int part, int parts, string text) =>
        new(id, TransferDelivery.Clipboard, part, parts, text);
}

public sealed class OutboundTransferTests
{
    private readonly ManualTimeProvider _time = new();

    [Fact]
    public void Each_acknowledgement_releases_exactly_the_next_part()
    {
        var outbound = new OutboundTransfer("r", ["a", "b", "c"], _time);

        Assert.Equal(0, outbound.Current);
        Assert.Null(outbound.Acknowledge(1)); // Not the part in flight: ignored.
        Assert.Equal(1, outbound.Acknowledge(0));
        Assert.Null(outbound.Acknowledge(0)); // Stale duplicate: ignored.
        Assert.Equal(2, outbound.Acknowledge(1));
        Assert.Null(outbound.Acknowledge(2));
        Assert.True(outbound.IsFinished);
        Assert.Equal("c", outbound.TextOf(2));
    }

    [Fact]
    public void A_transfer_waiting_30_seconds_for_an_acknowledgement_is_idle()
    {
        var outbound = new OutboundTransfer("r", ["a", "b"], _time);
        _time.Advance(TimeSpan.FromSeconds(29));
        Assert.False(outbound.IsIdle);
        outbound.Acknowledge(0);
        _time.Advance(TimeSpan.FromSeconds(29));
        Assert.False(outbound.IsIdle);
        _time.Advance(TimeSpan.FromSeconds(1));

        Assert.True(outbound.IsIdle);
    }

    [Fact]
    public void Ids_are_remembered_with_a_bounded_history()
    {
        var ids = new TransferIds();
        Assert.True(ids.TryUse("first"));
        Assert.False(ids.TryUse("first"));
        for (var i = 0; i < 300; i++)
        {
            ids.TryUse($"id{i}");
        }

        Assert.True(ids.TryUse("first")); // Forgotten after 256 newer ids.
    }
}

public sealed class ClipboardPrivacyTests
{
    public static TheoryData<ClipboardMarkers, bool> Cases => new()
    {
        { default, false },
        { new ClipboardMarkers(ExcludeFromMonitoring: true, null, null, false, false), true },
        { new ClipboardMarkers(false, CanIncludeInHistory: 0, null, false, false), true },
        { new ClipboardMarkers(false, CanIncludeInHistory: 1, null, false, false), false },
        { new ClipboardMarkers(false, CanIncludeInHistory: uint.MaxValue, null, false, false), true },
        { new ClipboardMarkers(false, null, CanUploadToCloud: 0, false, false), true },
        { new ClipboardMarkers(false, null, CanUploadToCloud: 1, false, false), false },
        { new ClipboardMarkers(false, null, null, ViewerIgnore: true, false), true },
        { new ClipboardMarkers(false, CanIncludeInHistory: 0, CanUploadToCloud: 0, false, WrittenByCompanion: true), false },
        { new ClipboardMarkers(ExcludeFromMonitoring: true, 1, 1, false, false), true },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Recognized_markers_keep_content_on_the_PC(ClipboardMarkers markers, bool isPrivate) =>
        Assert.Equal(isPrivate, ClipboardPrivacy.IsPrivate(markers));

    [Fact]
    public void Read_results_never_print_their_text()
    {
        var result = new ClipboardReadResult(ClipboardReadStatus.Text, "very secret");

        Assert.DoesNotContain("secret", result.ToString());
    }
}

public sealed class TransferParserTests
{
    [Fact]
    public void A_part_may_carry_exactly_16_KB_of_text_but_not_more()
    {
        var limit = new string('a', ProtocolConstants.PartTextBytes);

        Assert.True(Parse(limit).IsSuccess);
        Assert.Equal(ProtocolError.InvalidField, Parse(limit + "a").Error);
        Assert.Equal(ProtocolError.InvalidField, Parse(new string('ש', (ProtocolConstants.PartTextBytes / 2) + 1)).Error);
    }

    [Fact]
    public void Parse_errors_never_echo_the_text()
    {
        var result = Parse("secret\u0000value");

        Assert.False(result.IsSuccess);
        Assert.DoesNotContain("secret", result.Detail);
    }

    private static ParseResult Parse(string text) => ClientMessageParser.Parse(Encoding.UTF8.GetBytes(
        JsonSerializer.Serialize(new { v = 1, type = "transfer.text", id = "t", deliver = "clipboard", part = 0, parts = 1, text })));
}
