using System.Runtime.InteropServices;

namespace Companion.Windows.Shell;

/// <summary>Whether Explorer's Send to menu has Companion's entry.</summary>
public enum SendToState
{
    Off,

    /// <summary>The entry starts this copy of Companion.</summary>
    On,

    /// <summary>The entry starts another copy (moved, or an older folder).</summary>
    OtherLocation,
}

/// <summary>
/// M2.4: "iPhone (Companion)" in File Explorer's Send to menu: a shortcut in the user's own SendTo folder that starts
/// Companion with <see cref="Argument"/>; Explorer adds the chosen files after it. Only the owner's click in Settings writes
/// or removes it; a test copy never touches the real folder, and tests give a folder of their own. The shortcut is written
/// with the shell's ShellLink object (IShellLinkW and IPersistFile, called through their vtables on a short-lived STA
/// thread, like <see cref="ShellPhotoViewer"/>).
/// </summary>
public sealed unsafe partial class SendToShortcut(string folder)
{
    /// <summary>What Companion.exe is started with by the entry, before the files.</summary>
    public const string Argument = "--send-to-iphone";

    public const string FileName = "iPhone (Companion).lnk";

    private static readonly Guid ShellLinkClass = new("00021401-0000-0000-C000-000000000046");
    private static readonly Guid ShellLinkInterface = new("000214F9-0000-0000-C000-000000000046");
    private static readonly Guid PersistFileInterface = new("0000010B-0000-0000-C000-000000000046");

    /// <summary>The user's SendTo folder (<c>%APPDATA%\Microsoft\Windows\SendTo</c>).</summary>
    public static string DefaultFolder => Environment.GetFolderPath(Environment.SpecialFolder.SendTo);

    public string Path { get; } = System.IO.Path.Combine(folder, FileName);

    /// <summary>On when the entry starts <paramref name="executable"/> with <see cref="Argument"/>.</summary>
    public SendToState State(string executable)
    {
        if (!File.Exists(Path))
        {
            return SendToState.Off;
        }

        var (target, arguments) = Read();
        return target is not null && SamePath(target, executable) && arguments == Argument ? SendToState.On : SendToState.OtherLocation;
    }

    /// <summary>The program the entry starts, or null when there is none (or it can't be read).</summary>
    public string? Target() => File.Exists(Path) ? Read().Target : null;

    /// <summary>Writes the entry for <paramref name="executable"/>, or removes it. Throws <see cref="IOException"/> when it can't.</summary>
    public void Set(bool on, string executable)
    {
        if (!on)
        {
            if (File.Exists(Path))
            {
                File.Delete(Path);
            }

            return;
        }

        Create(Path, executable, Argument, "Send to your iPhone with Companion");
    }

    /// <summary>
    /// M2.5: writes a shortcut to <paramref name="executable"/> at <paramref name="path"/> (the Start menu entry too): written
    /// beside it first, then moved into place, so a half-written shortcut never shows.
    /// </summary>
    public static void Create(string path, string executable, string arguments, string description)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp";
        var written = RunOnSta(() => Write(temporary, executable, arguments, description));
        if (written < 0)
        {
            File.Delete(temporary);
            throw new IOException($"Windows couldn't write the shortcut (0x{written:X8}).");
        }

        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>The program a shortcut file starts, or null when it can't be read.</summary>
    public static string? TargetOf(string path) => File.Exists(path) ? new SendToShortcut(System.IO.Path.GetDirectoryName(path)!).ReadAt(path).Target : null;

    private (string? Target, string? Arguments) ReadAt(string path) => ReadFile(path);

    private (string? Target, string? Arguments) Read() => ReadFile(Path);

    private static (string? Target, string? Arguments) ReadFile(string file)
    {
        string? target = null;
        string? arguments = null;
        var hr = RunOnSta(() =>
        {
            var result = WithLink((link, persist) =>
            {
                fixed (char* path = file)
                {
                    var loaded = ((delegate* unmanaged[Stdcall]<nint, char*, uint, int>)Slot(persist, 5))(persist, path, 0); // IPersistFile::Load, STGM_READ
                    if (loaded < 0)
                    {
                        return loaded;
                    }
                }

                var buffer = new char[1024];
                fixed (char* text = buffer)
                {
                    // IShellLinkW::GetPath (raw path, no WIN32_FIND_DATA), then GetArguments.
                    if (((delegate* unmanaged[Stdcall]<nint, char*, int, void*, uint, int>)Slot(link, 3))(link, text, buffer.Length, null, 0x4) >= 0)
                    {
                        target = new string(text);
                    }

                    buffer.AsSpan().Clear();
                    if (((delegate* unmanaged[Stdcall]<nint, char*, int, int>)Slot(link, 10))(link, text, buffer.Length) >= 0)
                    {
                        arguments = new string(text);
                    }
                }

                return 0;
            });
            return result;
        });
        return hr < 0 ? (null, null) : (target, arguments);
    }

    private static int Write(string path, string executable, string arguments, string description) => WithLink((link, persist) =>
    {
        int Call(int slot, string value)
        {
            fixed (char* text = value)
            {
                return ((delegate* unmanaged[Stdcall]<nint, char*, int>)Slot(link, slot))(link, text);
            }
        }

        var hr = Call(20, executable); // SetPath
        if (hr >= 0)
        {
            hr = Call(11, arguments); // SetArguments
        }

        if (hr >= 0)
        {
            hr = Call(9, System.IO.Path.GetDirectoryName(executable) ?? string.Empty); // SetWorkingDirectory
        }

        if (hr >= 0)
        {
            hr = Call(7, description); // SetDescription
        }

        if (hr >= 0)
        {
            fixed (char* icon = executable)
            {
                hr = ((delegate* unmanaged[Stdcall]<nint, char*, int, int>)Slot(link, 17))(link, icon, 0); // SetIconLocation
            }
        }

        if (hr >= 0)
        {
            fixed (char* file = path)
            {
                hr = ((delegate* unmanaged[Stdcall]<nint, char*, int, int>)Slot(persist, 6))(persist, file, 1); // IPersistFile::Save
            }
        }

        return hr;
    });

    /// <summary>A new ShellLink object and its IPersistFile, for <paramref name="use"/>; then released.</summary>
    private static int WithLink(Func<nint, nint, int> use)
    {
        nint link = 0;
        nint persist = 0;
        try
        {
            var clsid = ShellLinkClass;
            var iid = ShellLinkInterface;
            var hr = CoCreateInstance(&clsid, 0, 1 /* CLSCTX_INPROC_SERVER */, &iid, &link);
            if (hr < 0)
            {
                return hr;
            }

            var persistIid = PersistFileInterface;
            hr = ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Slot(link, 0))(link, &persistIid, &persist);
            return hr < 0 ? hr : use(link, persist);
        }
        finally
        {
            Release(persist);
            Release(link);
        }
    }

    private static int RunOnSta(Func<int> action)
    {
        var result = unchecked((int)0x80004005); // E_FAIL
        var thread = new Thread(() =>
        {
            try
            {
                result = action();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                result = unchecked((int)0x80004005);
            }
        })
        {
            IsBackground = true,
            Name = "Companion Send to shortcut",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return thread.Join(TimeSpan.FromSeconds(10)) ? result : unchecked((int)0x80004005);
    }

    private static bool SamePath(string a, string b)
    {
        try
        {
            return string.Equals(System.IO.Path.GetFullPath(a), System.IO.Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static void* Slot(nint obj, int index) => (*(void***)obj)[index];

    private static void Release(nint obj)
    {
        if (obj != 0)
        {
            ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(obj, 2))(obj);
        }
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(Guid* clsid, nint outer, uint context, Guid* iid, nint* result);
}
