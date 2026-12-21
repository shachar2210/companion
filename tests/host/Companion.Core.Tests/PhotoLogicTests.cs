using Companion.Core.Photos;

namespace Companion.Core.Tests;

/// <summary>M2.3: recognizing photos by their bytes, the names the PC gives them, and the owner's settings.</summary>
public sealed class PhotoLogicTests
{
    [Fact]
    public void Every_format_the_PC_keeps_gets_its_own_photo_extension_and_never_one_Windows_runs()
    {
        var runnable = new[] { ".exe", ".bat", ".cmd", ".com", ".lnk", ".url", ".js", ".vbs", ".ps1", ".scr", ".msi", ".hta", ".html", ".htm", ".svg" };
        Assert.Equal(Enum.GetValues<ImageFormat>(), ImageFormats.All.Order());
        foreach (var format in ImageFormats.All)
        {
            var extension = ImageFormats.Extension(format);
            Assert.Matches("^\\.[a-z]{3,4}$", extension);
            Assert.DoesNotContain(extension, runnable);
        }

        Assert.Equal([".jpg", ".png", ".heic", ".gif", ".webp"], ImageFormats.All.Select(ImageFormats.Extension));
    }

    [Theory]
    [InlineData("ffd8ffdb00430008060607", "jpeg")] // A JPEG that starts straight with its tables.
    [InlineData("ffd8ffee000e41646f6265", "jpeg")] // Adobe.
    [InlineData("ffd8ffff", null)] // FF is padding, not a marker.
    [InlineData("ffd8ffbf", null)] // Below the marker range.
    [InlineData("89504e470d0a1a", null)] // The PNG signature, cut short.
    [InlineData("474946383761", "gif")] // GIF87a.
    [InlineData("474946383861", null)] // GIF88a doesn't exist.
    [InlineData("52494646000000005745425056503858", "webp")] // VP8X (extended).
    [InlineData("5249464600000000574542505650384c", "webp")] // VP8L (lossless).
    [InlineData("52494646000000005745425041424344", null)] // WEBP with an unknown first chunk.
    public void Photos_are_recognized_by_their_first_bytes(string hex, string? expected)
    {
        var format = ImageFormats.Detect(Convert.FromHexString(hex));

        Assert.Equal(expected, format is { } f ? ImageFormats.WireName(f) : null);
    }

    [Fact]
    public void HEIC_is_recognized_only_from_a_whole_ftyp_box_with_an_HEVC_image_brand()
    {
        // Major brand 'heix' (10-bit), as some cameras write.
        Assert.Equal(ImageFormat.Heic, ImageFormats.Detect(Convert.FromHexString("00000014667479706865697800000000" + "6d696631")));

        // 'mif1' whose compatible brands are cut off: can't tell, so not a photo.
        var generic = Convert.FromHexString("0000001c667479706d696631000000006d696631686569636d696166");
        Assert.Equal(ImageFormat.Heic, ImageFormats.Detect(generic));
        Assert.Null(ImageFormats.Detect(generic.AsSpan(0, 20)));

        // A long box (many compatible brands) is judged by the brands within the first bytes; one that isn't a whole
        // number of brands is no HEIF at all.
        Assert.Equal(ImageFormat.Heic, ImageFormats.Detect(Convert.FromHexString("00000100667479706d696631000000006d69663168656963")));
        var late = new byte[ImageFormats.HeadBytes];
        Convert.FromHexString("00000100667479706d69663100000000").CopyTo(late, 0);
        "mif1miafMiHEtmapMiPrmiafMiHAmsf1MiHBMiCCMiPAavif"u8.CopyTo(late.AsSpan(16)); // No HEVC brand in the bytes read.
        Assert.Null(ImageFormats.Detect(late));
        Assert.Null(ImageFormats.Detect(Convert.FromHexString("00000019667479706d696631000000006d6966316865696300")));

        // A first box that isn't 'ftyp' (a QuickTime 'moov' or 'wide' first).
        Assert.Null(ImageFormats.Detect(Convert.FromHexString("0000001877696465686569630000000068656963")));
    }

    [Fact]
    public void Nothing_shorter_than_a_format_needs_is_a_photo()
    {
        Assert.Null(ImageFormats.Detect([]));
        Assert.Null(ImageFormats.Detect([0xFF]));
        Assert.Null(ImageFormats.Detect([0xFF, 0xD8, 0xFF]));
        Assert.Equal(ImageFormat.Jpeg, ImageFormats.Detect([0xFF, 0xD8, 0xFF, 0xE0]));
    }

    [Fact]
    public void The_PC_names_photos_by_their_arrival_time_and_numbers_names_already_taken()
    {
        var arrived = new DateTimeOffset(2026, 12, 21, 14, 32, 5, TimeSpan.FromHours(2));

        Assert.Equal("Photo 2026-12-21 143205", PhotoFileNames.Base(arrived));
        Assert.Equal("Photo 2026-12-21 143205.jpg", PhotoFileNames.Candidate(arrived, ImageFormat.Jpeg, 0));
        Assert.Equal("Photo 2026-12-21 143205 (2).jpg", PhotoFileNames.Candidate(arrived, ImageFormat.Jpeg, 1));
        Assert.Equal("Photo 2026-12-21 143205 (10).heic", PhotoFileNames.Candidate(arrived, ImageFormat.Heic, 9));
        foreach (var name in Enumerable.Range(0, 20).Select(i => PhotoFileNames.Candidate(arrived, ImageFormat.Png, i)))
        {
            Assert.Equal(name, Path.GetFileName(name)); // Never a folder, a drive or a stream in it.
            Assert.DoesNotContain(':', name);
            Assert.Equal(-1, name.IndexOfAny(Path.GetInvalidFileNameChars()));
        }
    }

    [Fact]
    public void The_folder_reads_as_Pictures_and_its_subfolders_and_by_name_and_drive_elsewhere_never_as_a_path()
    {
        var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        Assert.Equal("Pictures › Companion", PhotoSettings.Describe(Path.Combine(pictures, "Companion")));
        Assert.Equal("Pictures › Companion › iPhone", PhotoSettings.Describe(Path.Combine(pictures, "Companion", "iPhone")));
        Assert.Equal("Pictures", PhotoSettings.Describe(pictures));
        Assert.Equal("“Photos” on drive D:", PhotoSettings.Describe(@"D:\Photos"));
        Assert.Equal("“iPhone” on drive D:", PhotoSettings.Describe(@"d:\Photos\iPhone\"));
        Assert.Equal("drive E:", PhotoSettings.Describe(@"E:\"));
        Assert.Equal("“iphone” on “nas”", PhotoSettings.Describe(@"\\nas\photos\iphone"));
        Assert.Equal(Path.Combine(pictures, "Companion"), PhotoSettings.DefaultFolder);
    }

    [Fact]
    public void The_owners_settings_announce_every_change_and_nothing_else()
    {
        var access = new PhotoAccess(new PhotoSettings(true, @"C:\Photos", PhotoAfterReceive.Open));
        var changes = 0;
        access.Changed += () => changes++;

        access.Settings = access.Settings with { };
        Assert.Equal(0, changes);
        access.Settings = access.Settings with { Enabled = false };
        Assert.False(access.Enabled);
        access.Settings = access.Settings with { After = PhotoAfterReceive.Save };
        access.Settings = access.Settings with { After = PhotoAfterReceive.Save };
        Assert.Equal(2, changes);
        Assert.Throws<ArgumentNullException>(() => access.Settings = null!);
    }
}
