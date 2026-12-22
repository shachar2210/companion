using Companion.Core.Photos;

namespace Companion.Core.Tests;

/// <summary>M2.3 (videos M2.4): recognizing photos and videos by their bytes, the names the PC gives them, and the owner's settings.</summary>
public sealed class PhotoLogicTests
{
    [Fact]
    public void Every_format_the_PC_keeps_gets_its_own_photo_or_video_extension_and_never_one_Windows_runs()
    {
        var runnable = new[] { ".exe", ".bat", ".cmd", ".com", ".lnk", ".url", ".js", ".vbs", ".ps1", ".scr", ".msi", ".hta", ".html", ".htm", ".svg" };
        Assert.Equal(Enum.GetValues<MediaFormat>(), MediaFormats.All.Order());
        foreach (var format in MediaFormats.All)
        {
            var extension = MediaFormats.Extension(format);
            Assert.Matches("^\\.[a-z][a-z0-9]{2,3}$", extension);
            Assert.DoesNotContain(extension, runnable);
        }

        Assert.Equal([".jpg", ".png", ".heic", ".gif", ".webp", ".mov", ".mp4"], MediaFormats.All.Select(MediaFormats.Extension));
        Assert.Equal([MediaFormat.Mov, MediaFormat.Mp4], MediaFormats.All.Where(MediaFormats.IsVideo));
        Assert.Equal(MediaFormats.Videos, MediaFormats.All.Where(MediaFormats.IsVideo));
    }

    [Theory]
    [InlineData("00000014667479707174202000000000717420200000000877696465", "mov")] // An iPhone video.
    [InlineData("000000206674797069736f6d0000020069736f6d69736f32617663316d703431", "mp4")] // isom.
    [InlineData("00000018667479706d7034320000000069736f6d6d703432", "mp4")] // mp42 (cameras, editors).
    [InlineData("000000186674797061766331000000006176633169736f6d", "mp4")] // avc1.
    [InlineData("0000001c667479704d345620000000014d3456204d3441206d703432", "mp4")] // M4V.
    [InlineData("00000020667479704d344120000000004d3441206d70343269736f6d00000000", null)] // M4A: audio, not a video.
    [InlineData("00000014667479703367703400000000336770340000000877696465", null)] // 3GP.
    [InlineData("0000001c667479706176696600000000617669666d6966316d696166", null)] // AVIF: an image the PC doesn't keep.
    [InlineData("0000001366747970717420200000000071742020", null)] // A box size that isn't a whole number of brands.
    [InlineData("0000000c6674797071742020", null)] // A box too short to hold a minor version.
    [InlineData("000000086d6f6f76000000086d646174", null)] // QuickTime without 'ftyp' (old cameras): not taken.
    public void Videos_are_recognized_by_their_ftyp_box_and_its_major_brand(string hex, string? expected)
    {
        var format = MediaFormats.Detect(Convert.FromHexString(hex));

        Assert.Equal(expected, format is { } f ? MediaFormats.WireName(f) : null);
    }

    [Fact]
    public void A_video_may_be_far_larger_than_a_photo()
    {
        Assert.Equal(PhotoProtocol.MaxVideoBytes, MediaFormats.MaxBytes(MediaFormat.Mov));
        Assert.Equal(PhotoProtocol.MaxVideoBytes, MediaFormats.MaxBytes(MediaFormat.Mp4));
        Assert.Equal(PhotoProtocol.MaxPhotoBytes, MediaFormats.MaxBytes(MediaFormat.Heic));
        Assert.Equal(8L * 1024 * 1024 * 1024, PhotoProtocol.MaxVideoBytes);
        Assert.True(PhotoProtocol.MaxVideoBytes % PhotoProtocol.PartBytes == 0);
        Assert.True(PhotoProtocol.MaxVideoBytes / PhotoProtocol.PartBytes <= int.MaxValue); // Part numbers fit an int.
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
        var format = MediaFormats.Detect(Convert.FromHexString(hex));

        Assert.Equal(expected, format is { } f ? MediaFormats.WireName(f) : null);
    }

    [Fact]
    public void HEIC_is_recognized_only_from_a_whole_ftyp_box_with_an_HEVC_image_brand()
    {
        // Major brand 'heix' (10-bit), as some cameras write.
        Assert.Equal(MediaFormat.Heic, MediaFormats.Detect(Convert.FromHexString("00000014667479706865697800000000" + "6d696631")));

        // 'mif1' whose compatible brands are cut off: can't tell, so not a photo.
        var generic = Convert.FromHexString("0000001c667479706d696631000000006d696631686569636d696166");
        Assert.Equal(MediaFormat.Heic, MediaFormats.Detect(generic));
        Assert.Null(MediaFormats.Detect(generic.AsSpan(0, 20)));

        // A long box (many compatible brands) is judged by the brands within the first bytes; one that isn't a whole
        // number of brands is no HEIF at all.
        Assert.Equal(MediaFormat.Heic, MediaFormats.Detect(Convert.FromHexString("00000100667479706d696631000000006d69663168656963")));
        var late = new byte[MediaFormats.HeadBytes];
        Convert.FromHexString("00000100667479706d69663100000000").CopyTo(late, 0);
        "mif1miafMiHEtmapMiPrmiafMiHAmsf1MiHBMiCCMiPAavif"u8.CopyTo(late.AsSpan(16)); // No HEVC brand in the bytes read.
        Assert.Null(MediaFormats.Detect(late));
        Assert.Null(MediaFormats.Detect(Convert.FromHexString("00000019667479706d696631000000006d6966316865696300")));

        // A first box that isn't 'ftyp' (a QuickTime 'moov' or 'wide' first).
        Assert.Null(MediaFormats.Detect(Convert.FromHexString("0000001877696465686569630000000068656963")));
    }

    [Fact]
    public void Nothing_shorter_than_a_format_needs_is_a_photo()
    {
        Assert.Null(MediaFormats.Detect([]));
        Assert.Null(MediaFormats.Detect([0xFF]));
        Assert.Null(MediaFormats.Detect([0xFF, 0xD8, 0xFF]));
        Assert.Equal(MediaFormat.Jpeg, MediaFormats.Detect([0xFF, 0xD8, 0xFF, 0xE0]));
    }

    [Fact]
    public void The_PC_names_photos_by_their_arrival_time_and_numbers_names_already_taken()
    {
        var arrived = new DateTimeOffset(2026, 12, 21, 14, 32, 5, TimeSpan.FromHours(2));

        Assert.Equal("Photo 2026-12-21 143205", PhotoFileNames.Base(arrived));
        Assert.Equal("Photo 2026-12-21 143205.jpg", PhotoFileNames.Candidate(arrived, MediaFormat.Jpeg, 0));
        Assert.Equal("Photo 2026-12-21 143205 (2).jpg", PhotoFileNames.Candidate(arrived, MediaFormat.Jpeg, 1));
        Assert.Equal("Photo 2026-12-21 143205 (10).heic", PhotoFileNames.Candidate(arrived, MediaFormat.Heic, 9));
        Assert.Equal("Video 2026-12-21 143205.mov", PhotoFileNames.Candidate(arrived, MediaFormat.Mov, 0));
        Assert.Equal("Video 2026-12-21 143205 (3).mp4", PhotoFileNames.Candidate(arrived, MediaFormat.Mp4, 2));
        foreach (var name in Enumerable.Range(0, 20).Select(i => PhotoFileNames.Candidate(arrived, MediaFormat.Png, i)))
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
