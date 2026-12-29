using System.Text;
using Companion.Desktop;
using Microsoft.Win32;

namespace Companion.Host.Tests;

/// <summary>
/// M2.5: installing, updating and uninstalling for this Windows user, version order, the opt-in update check and a second
/// launch's note. Folders are temporary and the registry key is the tests' own: never the real Programs folder, Start menu or
/// Settings › Apps entry. Nothing reaches GitHub.
/// </summary>
public sealed class InstallTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("companion-install-test-");
    private readonly string _key = $@"Software\Companion-Tests\Uninstall\{Guid.NewGuid():N}";
    private readonly List<string> _shortcuts = [];
    private readonly List<string> _recycled = [];

    public void Dispose()
    {
        Registry.CurrentUser.DeleteSubKeyTree(_key, throwOnMissingSubKey: false);
        _root.Delete(recursive: true);
    }

    private (AppInstaller Installer, string Source) Setup(string version = "0.1.0-alpha.8")
    {
        var source = Path.Combine(_root.FullName, "Downloads", $"Companion-{version}-win-x64");
        Directory.CreateDirectory(Path.Combine(source, "wwwroot"));
        File.WriteAllText(Path.Combine(source, "Companion.exe"), version);
        File.WriteAllText(Path.Combine(source, "wwwroot", "index.html"), "<!doctype html>");
        File.WriteAllText(Path.Combine(source, "wwwroot", "sw.js"), "// service worker");
        var paths = new InstallPaths(Path.Combine(_root.FullName, "Programs"), Path.Combine(_root.FullName, "Start Menu"), _key);
        return (new AppInstaller(
            paths,
            (path, exe, args, description) =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, exe);
                _shortcuts.Add(path);
                return true;
            },
            folder =>
            {
                // The tests' Recycle Bin: a folder of their own, never the real one.
                var bin = Path.Combine(_root.FullName, "Recycle Bin", Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(Path.GetDirectoryName(bin)!);
                Directory.Move(folder, bin);
                _recycled.Add(bin);
                return true;
            }), source);
    }

    /// <summary>A release ZIP the owner unzipped into the install folder by hand, as on their PC (alpha.4, November).</summary>
    private string UnzipByHand(AppInstaller installer, string version, bool wholeFolder = false)
    {
        var (_, release) = Setup(version);
        var target = wholeFolder ? installer.Paths.Folder : Path.Combine(installer.Paths.Folder, Path.GetFileName(release));
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        CopyFolder(release, target);
        return target;
    }

    private static void CopyFolder(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
        }
    }

    [Fact]
    public void Installing_copies_the_whole_app_adds_a_Start_menu_entry_and_an_Apps_entry()
    {
        var (installer, source) = Setup();

        Assert.Null(installer.Install(source, "0.1.0-alpha.8"));

        Assert.Equal("0.1.0-alpha.8", File.ReadAllText(installer.Paths.Executable));
        Assert.True(File.Exists(Path.Combine(installer.Paths.Folder, "wwwroot", "index.html")));
        Assert.True(File.Exists(installer.Paths.Marker));
        Assert.Equal([installer.Paths.Shortcut], _shortcuts);
        using var key = Registry.CurrentUser.OpenSubKey(_key)!;
        Assert.Equal("Companion", key.GetValue("DisplayName"));
        Assert.Equal("0.1.0-alpha.8", key.GetValue("DisplayVersion"));
        Assert.Equal($"\"{installer.Paths.Executable}\" --uninstall", key.GetValue("UninstallString"));
        Assert.Equal(1, key.GetValue("NoModify"));
        Assert.True(installer.IsInstalledCopy(installer.Paths.Executable));
        Assert.False(installer.IsInstalledCopy(Path.Combine(source, "Companion.exe")));
        Assert.False(Directory.Exists(installer.Paths.Folder + ".new"));
    }

    [Fact]
    public void An_update_replaces_the_older_installation_whole_and_leaves_nothing_of_it()
    {
        var (installer, older) = Setup("0.1.0-alpha.7");
        File.WriteAllText(Path.Combine(older, "only-in-alpha7.dll"), "old");
        Assert.Null(installer.Install(older, "0.1.0-alpha.7"));
        var (_, newer) = Setup("0.1.0-alpha.8");

        Assert.Null(installer.Install(newer, "0.1.0-alpha.8"));

        Assert.Equal("0.1.0-alpha.8", File.ReadAllText(installer.Paths.Executable));
        Assert.False(File.Exists(Path.Combine(installer.Paths.Folder, "only-in-alpha7.dll"))); // Replaced whole, not merged.
        Assert.False(Directory.Exists(installer.Paths.Folder + ".old"));
        using var key = Registry.CurrentUser.OpenSubKey(_key)!;
        Assert.Equal("0.1.0-alpha.8", key.GetValue("DisplayVersion"));
    }

    [Fact]
    public void A_folder_that_isnt_Companions_own_is_never_replaced()
    {
        var (installer, source) = Setup();
        Directory.CreateDirectory(installer.Paths.Folder);
        File.WriteAllText(Path.Combine(installer.Paths.Folder, "someone-elses.txt"), "keep me");

        Assert.Equal(InstallFolderKind.Other, installer.Existing().Kind);
        Assert.Contains("aren't Companion's", installer.Install(source, "0.1.0-alpha.8"), StringComparison.Ordinal);

        Assert.Equal("keep me", File.ReadAllText(Path.Combine(installer.Paths.Folder, "someone-elses.txt")));
        Assert.False(Directory.Exists(installer.Paths.Folder + ".new"));
        Assert.Empty(_recycled);
    }

    [Fact]
    public void A_Companion_the_owner_unzipped_there_by_hand_goes_to_the_Recycle_Bin_and_Companion_installs()
    {
        // The owner's PC, 2026-12-27: Programs\Companion held Companion-0.1.0-alpha.4-win-x64, unzipped there in November,
        // and Install could only say it wasn't a Companion installation.
        var (installer, source) = Setup();
        var old = UnzipByHand(installer, "0.1.0-alpha.4");
        Assert.Equal((InstallFolderKind.Unzipped, "0.1.0-alpha.4"), installer.Existing());
        Assert.Equal(" The Companion 0.1.0-alpha.4 you unzipped in Programs › Companion goes to the Recycle Bin.", TrayApplication.UnzippedNote(installer.Existing()));

        Assert.Null(installer.Install(source, "0.1.0-alpha.8"));

        Assert.Equal("0.1.0-alpha.8", File.ReadAllText(installer.Paths.Executable));
        Assert.True(File.Exists(installer.Paths.Marker));
        Assert.False(Directory.Exists(Path.Combine(installer.Paths.Folder, Path.GetFileName(old))));
        var bin = Assert.Single(_recycled);
        Assert.Equal("0.1.0-alpha.4", File.ReadAllText(Path.Combine(bin, Path.GetFileName(old), "Companion.exe"))); // Whole, and recoverable.
        Assert.False(Directory.Exists(installer.Paths.Folder + ".unzipped"));
        Assert.Equal(InstallFolderKind.Installed, installer.Existing().Kind);
    }

    [Fact]
    public void A_release_unzipped_straight_into_the_folder_counts_too_and_the_note_names_none_without_a_version()
    {
        var (installer, source) = Setup();
        UnzipByHand(installer, "0.1.0-alpha.5", wholeFolder: true);
        Assert.Equal(InstallFolderKind.Unzipped, installer.Existing().Kind);
        Assert.Equal(" The older Companion you unzipped in Programs › Companion goes to the Recycle Bin.", TrayApplication.UnzippedNote((InstallFolderKind.Unzipped, null)));
        Assert.Equal(string.Empty, TrayApplication.UnzippedNote((InstallFolderKind.Other, null)));

        Assert.Null(installer.Install(source, "0.1.0-alpha.8"));
        Assert.Equal("0.1.0-alpha.8", File.ReadAllText(installer.Paths.Executable));
        Assert.Single(_recycled);
    }

    [Fact]
    public void An_unzipped_Companion_beside_other_files_or_still_running_is_left_alone()
    {
        var (installer, source) = Setup();
        var old = UnzipByHand(installer, "0.1.0-alpha.4");
        File.WriteAllText(Path.Combine(installer.Paths.Folder, "notes.txt"), "mine");
        Assert.Equal(InstallFolderKind.Other, installer.Existing().Kind);
        Assert.Contains("aren't Companion's", installer.Install(source, "0.1.0-alpha.8"), StringComparison.Ordinal);
        File.Delete(Path.Combine(installer.Paths.Folder, "notes.txt"));

        using (new FileStream(Path.Combine(old, "Companion.exe"), FileMode.Open, FileAccess.Read, FileShare.Read)) // Running.
        {
            Assert.Contains("is still running", installer.Install(source, "0.1.0-alpha.8"), StringComparison.Ordinal);
        }

        Assert.True(File.Exists(Path.Combine(old, "Companion.exe")));
        Assert.False(Directory.Exists(installer.Paths.Folder + ".new"));
        Assert.False(Directory.Exists(installer.Paths.Folder + ".unzipped"));
        Assert.Empty(_recycled);
    }

    [Fact]
    public void A_Companion_running_from_inside_the_install_folder_asks_to_be_moved_first()
    {
        var (installer, _) = Setup();
        var inside = UnzipByHand(installer, "0.1.0-alpha.8");

        Assert.Contains("runs from inside", installer.Install(inside, "0.1.0-alpha.8"), StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(inside, "Companion.exe")));
        Assert.Empty(_recycled);
    }

    [Fact]
    public void A_running_installation_isnt_replaced_halfway()
    {
        var (installer, older) = Setup("0.1.0-alpha.7");
        Assert.Null(installer.Install(older, "0.1.0-alpha.7"));
        var (_, newer) = Setup("0.1.0-alpha.8");
        using var running = new FileStream(installer.Paths.Executable, FileMode.Open, FileAccess.Read, FileShare.Read); // Like a running exe.

        Assert.Contains("still running", installer.Install(newer, "0.1.0-alpha.8"), StringComparison.Ordinal);

        running.Dispose();
        Assert.Equal("0.1.0-alpha.7", File.ReadAllText(installer.Paths.Executable));
        Assert.False(Directory.Exists(installer.Paths.Folder + ".new"));
    }

    [Fact]
    public void Uninstalling_removes_the_entries()
    {
        var (installer, source) = Setup();
        Assert.Null(installer.Install(source, "0.1.0-alpha.8"));
        File.Delete(installer.Paths.Marker); // So the test's folder isn't scheduled for deletion by a command.

        Assert.Null(installer.Uninstall(dataFolder: null));

        Assert.False(File.Exists(installer.Paths.Shortcut));
        Assert.Null(Registry.CurrentUser.OpenSubKey(_key));
    }

    [Fact]
    public void Another_copy_works_in_its_own_folder_so_an_update_can_replace_the_installed_one()
    {
        var start = Foreground.InItsOwnFolder(new System.Diagnostics.ProcessStartInfo(@"C:\Downloads\Companion-new\Companion.exe", "--install"));

        Assert.Equal(@"C:\Downloads\Companion-new", start.WorkingDirectory);
        Assert.Equal("--install", start.Arguments);
    }

    [Theory]
    [InlineData("0.1.0-alpha.7", "0.1.0-alpha.8", -1)]
    [InlineData("0.1.0-alpha.9", "0.1.0-alpha.10", -1)]
    [InlineData("0.1.0-alpha.8", "0.1.0", -1)]
    [InlineData("0.1.0", "0.1.1-alpha.1", -1)]
    [InlineData("v0.2.0", "0.1.9", 1)]
    [InlineData("0.1.0-alpha.8", "0.1.0-alpha.8+a1b2c3", 0)]
    [InlineData("0.1.0-alpha.8", "0.1.0-beta.1", -1)]
    [InlineData("0.1.0-alpha.9 (1beeb40)", "0.1.0-alpha.10", -1)] // The running copy names its build: no update was ever offered.
    [InlineData("0.1.0-alpha.10 (25deab2)", "0.1.0-alpha.9 (1beeb40)", 1)]
    [InlineData("0.1.0-alpha.9 (1beeb40)", "0.1.0-alpha.9", 0)]
    [InlineData("not a version", "0.1.0", -1)]
    public void Versions_compare_as_releases_do(string a, string b, int order)
    {
        Assert.Equal(order, Math.Sign(VersionOrder.Compare(a, b)));
        Assert.Equal(-order, Math.Sign(VersionOrder.Compare(b, a)));
    }

    [Fact]
    public void The_update_check_offers_only_a_newer_release_of_this_project()
    {
        var json = Encoding.UTF8.GetBytes("""
            [
              { "tag_name": "v0.1.0-alpha.9", "html_url": "https://github.com/shachar2210/companion/releases/tag/v0.1.0-alpha.9", "prerelease": true, "draft": false },
              { "tag_name": "v0.1.0-alpha.12", "html_url": "https://github.com/shachar2210/companion/releases/tag/v0.1.0-alpha.12", "prerelease": true, "draft": true },
              { "tag_name": "v0.1.0-alpha.11", "html_url": "https://evil.example/releases/v0.1.0-alpha.11", "prerelease": true, "draft": false },
              { "tag_name": "v0.1.0-alpha.10", "html_url": "https://github.com/someone-else/companion/releases/tag/v0.1.0-alpha.10", "draft": false },
              { "tag_name": "v0.1.0-alpha.7", "html_url": "https://github.com/shachar2210/companion/releases/tag/v0.1.0-alpha.7", "prerelease": true }
            ]
            """);

        var offer = UpdateCheck.Newest(json, "0.1.0-alpha.8");

        Assert.Equal("0.1.0-alpha.9", offer?.Version); // Not the draft, nor pages elsewhere.
        Assert.Equal("https://github.com/shachar2210/companion/releases/tag/v0.1.0-alpha.9", offer?.Page.ToString());
        Assert.Equal("0.1.0-alpha.9", UpdateCheck.Newest(json, "0.1.0-alpha.8 (6d40c18)")?.Version); // As the running copy names itself.
        Assert.Null(UpdateCheck.Newest(json, "0.1.0-alpha.9"));
        Assert.Null(UpdateCheck.Newest(json, "0.1.0-alpha.9 (1beeb40)"));
        Assert.Null(UpdateCheck.Newest("{\"message\":\"rate limited\"}"u8, "0.1.0-alpha.8"));
        Assert.Null(UpdateCheck.Newest("not json"u8, "0.1.0-alpha.8"));
    }

    [Fact]
    public async Task The_update_check_asks_GitHub_with_nothing_but_Companions_name_and_version()
    {
        var handler = new RecordingHandler("[]");
        using var http = new HttpClient(handler);

        Assert.Null(await UpdateCheck.CheckAsync(http, "0.1.0-alpha.8", TestContext.Current.CancellationToken));

        var request = Assert.Single(handler.Requests);
        Assert.Equal(UpdateCheck.Releases, request.RequestUri);
        Assert.Equal("Companion/0.1.0-alpha.8", request.Headers.UserAgent.ToString());
        Assert.DoesNotContain(request.Headers, h => h.Key is not ("User-Agent" or "Accept"));
    }

    [Fact]
    public void A_second_launch_says_only_where_it_runs_from_and_which_version_it_is()
    {
        var note = SendToHandoff.ParseLaunch("""{"executable":"C:\\Users\\Sam\\Downloads\\Companion\\Companion.exe","version":"0.1.0-alpha.9"}"""u8);
        Assert.Equal(new LaunchNote(@"C:\Users\Sam\Downloads\Companion\Companion.exe", "0.1.0-alpha.9"), note);
        Assert.Null(SendToHandoff.ParseLaunch("""{"executable":"C:\\Windows\\System32\\cmd.exe","version":"1.0.0"}"""u8));
        Assert.Null(SendToHandoff.ParseLaunch("""{"executable":"Companion.exe","version":"1.0.0"}"""u8)); // Not a full path.
        Assert.Null(SendToHandoff.ParseLaunch("""["C:\\a.txt"]"""u8));
    }

    [Fact]
    public async Task A_second_launch_finds_the_copy_running_at_the_other_end_of_its_pipe()
    {
        // The same pipe options as the launch note's: the second launch writes only, and the pipe is this user's own.
        var name = $"Companion.Tests.Foreground.{Guid.NewGuid():N}";
        using var server = new System.IO.Pipes.NamedPipeServerStream(name, System.IO.Pipes.PipeDirection.In, 1,
            System.IO.Pipes.PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.CurrentUserOnly | System.IO.Pipes.PipeOptions.Asynchronous);
        var connected = server.WaitForConnectionAsync(TestContext.Current.CancellationToken);
        using var client = new System.IO.Pipes.NamedPipeClientStream(".", name, System.IO.Pipes.PipeDirection.Out, System.IO.Pipes.PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await connected.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal((uint)Environment.ProcessId, Foreground.ServerProcessId(client));
    }

    [Fact]
    public void Install_uninstall_and_waiting_are_flags_of_their_own()
    {
        Assert.True(DesktopLaunch.TryParse(["--uninstall"], out var uninstall, out _));
        Assert.True(uninstall.Uninstall);
        Assert.Null(uninstall.Overrides);
        Assert.True(DesktopLaunch.TryParse(["--install", "--wait-for", "4242"], out var install, out _));
        Assert.True(install.Install);
        Assert.Equal(4242, install.WaitFor);
        Assert.Null(install.Overrides);
        Assert.True(DesktopLaunch.TryParse(["--wait-for", "nope"], out var bad, out _));
        Assert.Null(bad.WaitFor);

        // The copy an install or update started: its window opens and confirms it; it doesn't install itself again.
        Assert.True(DesktopLaunch.TryParse(["--installed", "--wait-for", "77"], out var installed, out _));
        Assert.True(installed.Installed);
        Assert.False(installed.Install);
        Assert.False(installed.Background);
        Assert.Equal(77, installed.WaitFor);
        Assert.Null(installed.Overrides);
        Assert.False(install.Installed);
    }

    private sealed class RecordingHandler(string body) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }
}
