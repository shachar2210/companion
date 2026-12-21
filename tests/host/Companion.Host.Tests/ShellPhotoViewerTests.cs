using Companion.Windows.Shell;

namespace Companion.Host.Tests;

/// <summary>
/// M2.3: Windows' shell for received photos. The regular tests find files the way Reveal does without opening anything;
/// the opt-in one (<c>COMPANION_SHELL_TESTS=1</c>) really opens a photo and a folder on this desktop, so it runs only when
/// the owner asks.
/// </summary>
public sealed class ShellPhotoViewerTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("companion-shell-test-");

    public void Dispose() => _folder.Delete(recursive: true);

    [Fact]
    public void The_shell_finds_a_folder_and_its_files_as_its_children_without_opening_anything()
    {
        var files = new[] { "Photo 2026-12-21 143205.jpg", "Photo 2026-12-21 143205 (2).png" }.Select(n => Path.Combine(_folder.FullName, n)).ToList();
        foreach (var file in files)
        {
            File.WriteAllBytes(file, [0xFF, 0xD8, 0xFF, 0xE0]);
        }

        int? children = null;
        var found = ShellPhotoViewer.OnStaThread(() => ShellPhotoViewer.WithItems(_folder.FullName, files, (folder, items) =>
        {
            children = items.Count(i => i != 0);
            return folder != 0;
        }));

        Assert.True(found);
        Assert.Equal(2, children);
        Assert.False(ShellPhotoViewer.OnStaThread(() => ShellPhotoViewer.WithItems(Path.Combine(_folder.FullName, "gone"), files, (_, _) => true)));
    }

    [Fact]
    public void Nothing_to_show_is_refused_before_the_shell_is_asked()
    {
        var shell = new ShellPhotoViewer();

        Assert.False(shell.Open(Path.Combine(_folder.FullName, "missing.jpg")));
        Assert.False(shell.Reveal([]));
        Assert.False(shell.Reveal([Path.Combine(_folder.FullName, "missing.jpg")]));
    }

    [Fact]
    public void Opt_in_a_photo_opens_in_its_app_and_several_open_selected_in_their_folder()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("COMPANION_SHELL_TESTS") == "1", "Set COMPANION_SHELL_TESTS=1 to open a photo and a folder on this desktop.");
        var files = new[] { "first.png", "second.png" }.Select(n => Path.Combine(_folder.FullName, n)).ToList();
        foreach (var file in files)
        {
            // A 1×1 PNG.
            File.WriteAllBytes(file, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGNgYGD4DwABBAEAwS2OUAAAAABJRU5ErkJggg=="));
        }

        var shell = new ShellPhotoViewer();
        Assert.True(shell.Open(files[0]));
        Assert.True(shell.Reveal(files));
    }
}
