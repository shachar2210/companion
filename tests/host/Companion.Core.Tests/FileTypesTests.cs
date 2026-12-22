using Companion.Core.Files;

namespace Companion.Core.Tests;

/// <summary>M2.4: what the PC says about a file it sends to the phone: its kind, its type and the name the phone shows.</summary>
public sealed class FileTypesTests
{
    [Theory]
    [InlineData(@"C:\Users\someone\Pictures\Holiday.JPG", "photo", "image/jpeg")]
    [InlineData("scan.heic", "photo", "image/heic")]
    [InlineData("clip.MOV", "video", "video/quicktime")]
    [InlineData("clip.mp4", "video", "video/mp4")]
    [InlineData("invoice.pdf", "file", "application/pdf")]
    [InlineData("notes.txt", "file", "text/plain")]
    [InlineData("setup.exe", "file", "application/octet-stream")]
    [InlineData("page.html", "file", "application/octet-stream")]
    [InlineData("drawing.svg", "file", "application/octet-stream")]
    [InlineData("no-extension", "file", "application/octet-stream")]
    public void Kind_and_type_come_from_the_extension_and_anything_unknown_is_a_plain_file(string name, string kind, string mime)
    {
        Assert.Equal((kind, mime), FileTypes.Of(name));
    }

    [Fact]
    public void A_page_or_a_drawing_never_goes_as_a_type_a_browser_would_run()
    {
        // The phone saves what it receives and never opens it in its own page; the types make sure of that too.
        foreach (var name in new[] { "a.html", "a.htm", "a.svg", "a.xhtml", "a.js", "a.xml", "a.mhtml" })
        {
            Assert.Equal("application/octet-stream", FileTypes.Of(name).Mime);
        }
    }

    [Theory]
    [InlineData(@"C:\Users\someone\Desktop\Holiday 2026.jpg", "Holiday 2026.jpg")]
    [InlineData(@"\\nas\share\חשבונית מרץ.pdf", "חשבונית מרץ.pdf")]
    [InlineData("C:\\a\\photo\u202Egpj.exe", "photo_gpj.exe")] // A bidi override would make it read "photoexe.jpg".
    [InlineData("C:\\a\\bad\u200Bname.png", "bad_name.png")] // A zero-width space.
    [InlineData("C:\\a\\tab\tname.txt", "tab_name.txt")]
    [InlineData(@"C:\a\...", "file")]
    [InlineData(@"C:\a\ spaced .jpg ", "spaced .jpg")]
    public void The_name_the_phone_sees_is_the_files_own_name_with_nothing_hidden_in_it(string path, string expected)
    {
        Assert.Equal(expected, FileTypes.DisplayName(path));
    }

    [Fact]
    public void A_long_name_is_shortened_to_the_limit_and_keeps_its_extension()
    {
        var name = FileTypes.DisplayName(@"C:\a\" + new string('x', 300) + ".jpeg");

        Assert.Equal(FileProtocol.MaxNameLength, name.Length);
        Assert.EndsWith("….jpeg", name, StringComparison.Ordinal);

        // Never half of a surrogate pair at the cut.
        var emoji = FileTypes.DisplayName(@"C:\a\" + string.Concat(Enumerable.Repeat("📷", 100)) + ".png");
        Assert.True(emoji.Length <= FileProtocol.MaxNameLength);
        Assert.False(char.IsHighSurrogate(emoji[emoji.IndexOf('…', StringComparison.Ordinal) - 1]));
        Assert.EndsWith(".png", emoji, StringComparison.Ordinal);
    }
}
