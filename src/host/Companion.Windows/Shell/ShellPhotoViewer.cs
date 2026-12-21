using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Companion.Core.Photos;
using Companion.Windows.Input;

namespace Companion.Windows.Shell;

/// <summary>
/// Shows received photos with Windows' own shell (M2.3): one opens in the app Windows uses for its format (the Photos app
/// for a JPEG), several open in File Explorer with them selected. Only ever paths the PC itself wrote, with the extension of
/// the format their bytes are: the shell never sees a name or a type a phone chose. Never called by tests: a dry run and the
/// tests use stand-ins, so nothing opens on the owner's desktop.
/// <para>
/// The window comes to the front. Windows lets only the app the owner last used bring a window there, so a photo Companion
/// (in the tray) opened would only flash on the taskbar: <see cref="LetTheWindowComeToTheFront"/> first.
/// </para>
/// </summary>
public sealed partial class ShellPhotoViewer : IPhotoShell
{
    /// <summary>How long the shell may take to open a window before Companion stops waiting (the window may still come).</summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    public bool Open(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        // ShellExecuteEx with the "open" verb, on an STA thread, without Windows' "How do you want to open this file?" (no
        // ErrorDialog: when no app takes the format, it fails and the folder opens instead).
        return OnStaThread(() =>
        {
            LetTheWindowComeToTheFront();
            try
            {
                using var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, Verb = "open", ErrorDialog = false });
                return true; // Packaged apps (Photos) and running viewers start no new process to return: still opened.
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException)
            {
                return false;
            }
        });
    }

    public bool Reveal(IReadOnlyList<string> paths)
    {
        var existing = paths.Where(File.Exists).ToList();
        var folder = existing.Count > 0 ? Path.GetDirectoryName(existing[0]) : null;
        return folder is not null && OnStaThread(() => WithItems(folder, existing, (folderItem, children) =>
        {
            LetTheWindowComeToTheFront();
            return SHOpenFolderAndSelectItems(folderItem, (uint)children.Length, children, 0) >= 0;
        }));
    }

    /// <summary>
    /// Lets the window about to open (the photo's app, or File Explorer) come to the front instead of flashing on the
    /// taskbar. Windows gives that right to the process that sent the last input, as it does to the app in use: Companion
    /// sends one empty mouse input (no movement, no button: nothing happens on the PC), then lets whichever process shows
    /// the window take the front until the next input, since that is the shell's choice (the Photos app, another viewer,
    /// Explorer). Any app can do the same, so this hands out nothing new. Best effort: where Windows refuses input (the PC
    /// is locked, a UAC prompt is up) the window opens behind, as before. Verified on the dev PC (2026-12-21) with a
    /// background process started by Task Scheduler: its window couldn't come to the front, and could after this.
    /// </summary>
    private static unsafe void LetTheWindowComeToTheFront()
    {
        var input = new NativeMethods.NativeInput { Type = NativeMethods.InputMouse };
        if (NativeMethods.SendInput(1, &input, sizeof(NativeMethods.NativeInput)) == 1)
        {
            AllowSetForegroundWindow(AnyProcess);
        }
    }

    /// <summary>ASFW_ANY (winuser.h): any process may take the front, until the next input.</summary>
    private const uint AnyProcess = uint.MaxValue;

    /// <summary>
    /// The shell's ID lists for a folder and files in it, as the children of that folder, for <paramref name="use"/>; then
    /// let go of. False when the folder or none of the files can be found. Call on an STA thread.
    /// </summary>
    internal static bool WithItems(string folder, IReadOnlyList<string> paths, Func<nint, nint[], bool> use)
    {
        nint folderItem = 0;
        var items = new List<nint>(paths.Count);
        try
        {
            if (SHParseDisplayName(folder, 0, out folderItem, 0, out _) < 0 || folderItem == 0)
            {
                return false;
            }

            foreach (var path in paths)
            {
                if (SHParseDisplayName(path, 0, out var item, 0, out _) >= 0 && item != 0)
                {
                    items.Add(item);
                }
            }

            // The items as children of the folder: the last part of each one's full ID list (not a copy: freed with it).
            return items.Count > 0 && use(folderItem, [.. items.Select(ILFindLastID)]);
        }
        finally
        {
            foreach (var item in items)
            {
                ILFree(item);
            }

            if (folderItem != 0)
            {
                ILFree(folderItem);
            }
        }
    }

    /// <summary>Runs <paramref name="action"/> on a short-lived STA thread (the shell's COM objects want one); false on a timeout.</summary>
    internal static bool OnStaThread(Func<bool> action)
    {
        var result = false;
        var thread = new Thread(() =>
        {
            try
            {
                result = action();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                result = false;
            }
        })
        {
            IsBackground = true,
            Name = "Companion photo shell",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return thread.Join(Timeout) && result;
    }

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHParseDisplayName(string name, nint bindContext, out nint idList, uint attributesIn, out uint attributesOut);

    [LibraryImport("shell32.dll")]
    private static partial int SHOpenFolderAndSelectItems(nint folder, uint count, [In] nint[] children, uint flags);

    [LibraryImport("shell32.dll")]
    private static partial nint ILFindLastID(nint idList);

    [LibraryImport("shell32.dll")]
    private static partial void ILFree(nint idList);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(uint processId);
}
