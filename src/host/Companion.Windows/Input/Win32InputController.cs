using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Companion.Core.Input;
using Companion.Core.Keyboard;
using static Companion.Windows.Input.NativeMethods;

namespace Companion.Windows.Input;

/// <summary>
/// Synthesizes mouse input with <c>SendInput</c>. Notes for callers:
/// <list type="bullet">
/// <item>Relative motion goes through the user's Windows pointer speed and "Enhance pointer precision" settings.</item>
/// <item>UIPI: a non-elevated host cannot inject into elevated windows, and nothing reaches the secure desktop
/// (UAC prompts, lock screen). <c>SendInput</c> then returns 0 without saying why.</item>
/// </list>
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class Win32InputController : IInputController
{
    // Where and when the last left press happened, to keep gesture drags from becoming double clicks.
    private PressRecord? _lastLeftPress;

    internal static int InputSize => Unsafe.SizeOf<NativeInput>();

    public bool MoveBy(int dx, int dy) => Send(Mouse(MouseEventFMove, dx, dy));

    /// <summary>
    /// M2.1, pointing from Screen Preview's picture: <c>SetCursorPos</c> on a per-monitor DPI aware thread, so (x, y) are
    /// the same physical virtual-desktop pixels the capture copied, on any display and at any scaling, negative
    /// coordinates included. One exact move (no pointer acceleration, no rounding through SendInput's 0-65535 scale), no
    /// click; Windows sends the windows under it the usual mouse-move. True only when the pointer is there afterwards
    /// (a <c>ClipCursor</c> confinement, for example, would keep it elsewhere).
    /// </summary>
    public bool MoveTo(int x, int y)
    {
        using var _ = PerMonitorDpi.Enter();
        return SetCursorPos(x, y) && GetCursorPos(out var at) && at.X == x && at.Y == y;
    }

    public bool SetButton(MouseButton button, ButtonState state)
    {
        var down = state == ButtonState.Down;
        var flags = button switch
        {
            MouseButton.Left => down ? MouseEventFLeftDown : MouseEventFLeftUp,
            MouseButton.Right => down ? MouseEventFRightDown : MouseEventFRightUp,
            MouseButton.Middle => down ? MouseEventFMiddleDown : MouseEventFMiddleUp,
            _ => throw new ArgumentOutOfRangeException(nameof(button)),
        };
        var sent = Send(Mouse(flags));
        if (sent && button == MouseButton.Left && down && GetCursorPos(out var at))
        {
            _lastLeftPress = new PressRecord(new ScreenPoint(at.X, at.Y), Environment.TickCount64);
        }

        return sent;
    }

    /// <summary>
    /// Presses for a gesture drag. Right after a click at the same spot (a tap followed by a tap-drag),
    /// the press is placed just outside the double-click rectangle, sideways to the drag, and the
    /// pointer moves straight back. Apps see the press those few pixels to the side; the move back
    /// blends into the drag's first motion, which the phone sends right after this press.
    /// </summary>
    public bool StartDrag(MouseButton button, double directionX, double directionY)
    {
        if (button != MouseButton.Left || !GetCursorPos(out var cursor))
        {
            return SetButton(button, ButtonState.Down);
        }

        var width = GetSystemMetrics(SmCxDoubleClick);
        var height = GetSystemMetrics(SmCyDoubleClick);
        var plan = DragPressPlanner.Plan(
            new ScreenPoint(cursor.X, cursor.Y), _lastLeftPress, Environment.TickCount64, GetDoubleClickTime(), width, height, directionX, directionY);
        if (plan is not { } press || _lastLeftPress is not { } last)
        {
            return SetButton(MouseButton.Left, ButtonState.Down);
        }

        // SetCursorPos clamps at screen edges (and inside ClipCursor), and past an edge shared with another
        // monitor it would press on that monitor's windows, so check where the pointer really went.
        var monitor = MonitorFromPoint(cursor, MonitorDefaultToNearest);
        if (!MoveOutside(press.Primary, last.At, width, height, monitor) && !MoveOutside(press.Alternate, last.At, width, height, monitor))
        {
            // Nowhere to go: press exactly where the user is rather than at a clamped spot nearby.
            SetCursorPos(cursor.X, cursor.Y);
            return SetButton(MouseButton.Left, ButtonState.Down);
        }

        var pressed = SetButton(MouseButton.Left, ButtonState.Down);
        SetCursorPos(cursor.X, cursor.Y);
        return pressed;
    }

    private static bool MoveOutside(ScreenPoint target, ScreenPoint previousPress, int width, int height, nint monitor) =>
        SetCursorPos(target.X, target.Y)
        && GetCursorPos(out var actual)
        && !DragPressPlanner.IsInsideDoubleClickArea(new ScreenPoint(actual.X, actual.Y), previousPress, width, height)
        && MonitorFromPoint(actual, MonitorDefaultToNearest) == monitor;

    public bool Scroll(int horizontal, int vertical)
    {
        // Win32 wheel deltas are positive for "scroll up" (vertical) and "scroll right" (horizontal);
        // the controller contract is positive = down, so the vertical sign flips.
        var ok = true;
        if (vertical != 0)
        {
            ok &= Send(Mouse(MouseEventFWheel, mouseData: unchecked((uint)-vertical)));
        }

        if (horizontal != 0)
        {
            ok &= Send(Mouse(MouseEventFHWheel, mouseData: unchecked((uint)horizontal)));
        }

        return ok;
    }

    /// <summary>
    /// Zoom = Ctrl + mouse wheel, the convention of browsers, Office, VS Code, Explorer and most viewers.
    /// One notch per step, because some apps (e.g. Chromium) zoom one level per wheel event whatever its size.
    /// </summary>
    public bool Zoom(int steps)
    {
        var ctrlAlreadyDown = (GetAsyncKeyState(VirtualKeyControl) & 0x8000) != 0;
        return Send(BuildZoom(steps, ctrlAlreadyDown));
    }

    /// <summary>
    /// One SendInput batch: [Ctrl down], one wheel notch per step, [Ctrl up]. Windows never interleaves a
    /// batch with other input, and no key stays down between calls, so zooming cannot leave Ctrl stuck.
    /// If Ctrl is already held (e.g. on the physical keyboard), it is left alone.
    /// </summary>
    internal static NativeInput[] BuildZoom(int steps, bool ctrlAlreadyDown)
    {
        var inputs = new List<NativeInput>(Math.Abs(steps) + 2);
        if (!ctrlAlreadyDown)
        {
            inputs.Add(Key(VirtualKeyControl, ScanCodeLeftControl, keyUp: false));
        }

        // Wheel forward (away from the user) zooms in.
        var notch = unchecked((uint)(steps > 0 ? WheelDelta : -WheelDelta));
        for (var i = 0; i < Math.Abs(steps); i++)
        {
            inputs.Add(Mouse(MouseEventFWheel, mouseData: notch));
        }

        if (!ctrlAlreadyDown)
        {
            inputs.Add(Key(VirtualKeyControl, ScanCodeLeftControl, keyUp: true));
        }

        return [.. inputs];
    }

    /// <summary>
    /// Ctrl+V as one batch. Refused while Alt or Windows is held (the chord would become another
    /// shortcut), when nothing has the focus, or when the focused app runs at a higher integrity level
    /// (as administrator): Windows would silently drop the input (UIPI), so the caller can say so instead.
    /// </summary>
    public TextInputOutcome Paste()
    {
        if (IsHeld(VirtualKeyAlt) || IsHeld(VirtualKeyLeftWindows) || IsHeld(VirtualKeyRightWindows))
        {
            return TextInputOutcome.ModifierHeld;
        }

        if (CheckTarget() is { } blocked)
        {
            return blocked;
        }

        var scanCode = MapVirtualKey(VirtualKeyV, MapVkVkToVsc) is var mapped and > 0 and <= ushort.MaxValue ? (ushort)mapped : ScanCodeV;
        return Send(BuildPaste(IsHeld(VirtualKeyControl), scanCode)) ? TextInputOutcome.Sent : TextInputOutcome.Failed;
    }

    /// <summary>Types one chunk as Unicode characters (Enter and Tab as keys); see <see cref="BuildTyping"/>.</summary>
    public TextInputOutcome TypeText(string chunk)
    {
        if (IsHeld(VirtualKeyControl) || IsHeld(VirtualKeyAlt) || IsHeld(VirtualKeyLeftWindows) || IsHeld(VirtualKeyRightWindows))
        {
            return TextInputOutcome.ModifierHeld;
        }

        if (CheckTarget() is { } blocked)
        {
            return blocked;
        }

        var inputs = BuildTyping(chunk);
        return inputs.Length == 0 || Send(inputs) ? TextInputOutcome.Sent : TextInputOutcome.Failed;
    }

    /// <summary>
    /// [Ctrl down], V down, V up, [Ctrl up]: one SendInput batch, so no key stays down between calls. If
    /// Ctrl is already held (e.g. on the physical keyboard), it is left alone, as with zoom.
    /// </summary>
    internal static NativeInput[] BuildPaste(bool ctrlAlreadyDown, ushort scanCodeV)
    {
        var inputs = new List<NativeInput>(4);
        if (!ctrlAlreadyDown)
        {
            inputs.Add(Key(VirtualKeyControl, ScanCodeLeftControl, keyUp: false));
        }

        inputs.Add(Key(VirtualKeyV, scanCodeV, keyUp: false));
        inputs.Add(Key(VirtualKeyV, scanCodeV, keyUp: true));
        if (!ctrlAlreadyDown)
        {
            inputs.Add(Key(VirtualKeyControl, ScanCodeLeftControl, keyUp: true));
        }

        return [.. inputs];
    }

    /// <summary>
    /// A down/up pair per UTF-16 unit with <c>KEYEVENTF_UNICODE</c>, so the text arrives exactly whatever
    /// the PC's keyboard layout (Hebrew included); a surrogate pair is two units. LF presses Enter and
    /// TAB presses Tab, as real keys, because apps act on those keys rather than on characters. CR and
    /// other control characters are skipped.
    /// </summary>
    internal static NativeInput[] BuildTyping(string chunk)
    {
        var inputs = new List<NativeInput>(chunk.Length * 2);
        foreach (var c in chunk)
        {
            switch (c)
            {
                case '\n':
                    inputs.Add(Key(VirtualKeyReturn, ScanCodeReturn, keyUp: false));
                    inputs.Add(Key(VirtualKeyReturn, ScanCodeReturn, keyUp: true));
                    break;
                case '\t':
                    inputs.Add(Key(VirtualKeyTab, ScanCodeTab, keyUp: false));
                    inputs.Add(Key(VirtualKeyTab, ScanCodeTab, keyUp: true));
                    break;
                case < ' ' or '\u007f':
                    break;
                default:
                    inputs.Add(Unicode(c, keyUp: false));
                    inputs.Add(Unicode(c, keyUp: true));
                    break;
            }
        }

        return [.. inputs];
    }

    /// <summary>Backspace <paramref name="back"/> times, then one chunk of text, as one batch (<see cref="KeyboardBatch.BuildEdit"/>).</summary>
    public TextInputOutcome Edit(int back, string chunk)
    {
        if (IsHeld(VirtualKeyControl) || IsHeld(VirtualKeyAlt) || IsHeld(VirtualKeyLeftWindows) || IsHeld(VirtualKeyRightWindows))
        {
            return TextInputOutcome.ModifierHeld;
        }

        if (CheckTarget() is { } blocked)
        {
            return blocked;
        }

        var inputs = KeyboardBatch.BuildEdit(back, chunk);
        return inputs.Length == 0 || Send(inputs) ? TextInputOutcome.Sent : TextInputOutcome.Failed;
    }

    /// <summary>
    /// Shortcuts and special keys as one batch (<see cref="KeyboardBatch.BuildChords"/>). Letters, digits
    /// and punctuation get the scan code of the focused app's keyboard layout, so the virtual key and the
    /// scan code agree whatever the layout.
    /// </summary>
    public TextInputOutcome SendChords(IReadOnlyList<KeyChord> chords, Modifiers held)
    {
        if (CheckTarget() is { } blocked)
        {
            return blocked;
        }

        var layout = GetKeyboardLayout(GetWindowThreadProcessId(GetForegroundWindow(), out _));
        var inputs = KeyboardBatch.BuildChords(chords, held | ModifiersDown(), vk => ScanCodeIn(layout, vk));
        return inputs.Length == 0 || Send(inputs) ? TextInputOutcome.Sent : TextInputOutcome.Failed;
    }

    /// <summary>Holds or releases modifiers as one batch (<see cref="KeyboardBatch.BuildModifiers"/>). Releases are never skipped.</summary>
    public bool SetModifiers(Modifiers modifiers, ButtonState state, bool masked)
    {
        var inputs = KeyboardBatch.BuildModifiers(modifiers, state == ButtonState.Down, masked);
        return inputs.Length == 0 || Send(inputs);
    }

    /// <summary>
    /// The foreground window and its thread's focused control (null control when Windows doesn't say,
    /// e.g. for some UWP or elevated windows). Browsers and similar apps draw every field in one window,
    /// so a focus change inside them isn't visible here.
    /// </summary>
    public FocusTarget CurrentFocus()
    {
        var window = GetForegroundWindow();
        if (window == 0)
        {
            return default;
        }

        var thread = GetWindowThreadProcessId(window, out _);
        var info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        return thread != 0 && GetGUIThreadInfo(thread, ref info) ? new FocusTarget(window, info.Focus) : new FocusTarget(window, 0);
    }

    /// <summary>Modifiers that are down right now, whoever pressed them (the PC's keyboard or injected input).</summary>
    private static Modifiers ModifiersDown() =>
        (IsHeld(VirtualKeyControl) ? Modifiers.Ctrl : Modifiers.None)
        | (IsHeld(VirtualKeyAlt) ? Modifiers.Alt : Modifiers.None)
        | (IsHeld(VirtualKeyShift) ? Modifiers.Shift : Modifiers.None)
        | (IsHeld(VirtualKeyLeftWindows) || IsHeld(VirtualKeyRightWindows) ? Modifiers.Win : Modifiers.None);

    /// <summary>The scan code of <paramref name="virtualKey"/> in <paramref name="layout"/>, or 0 when Windows doesn't know it.</summary>
    private static ushort ScanCodeIn(nint layout, ushort virtualKey) =>
        MapVirtualKeyEx(virtualKey, MapVkVkToVsc, layout) is var scanCode and > 0 and <= 0xFF ? (ushort)scanCode : (ushort)0;

    private static bool IsHeld(ushort virtualKey) => (GetAsyncKeyState(virtualKey) & 0x8000) != 0;

    /// <summary>
    /// Null when input can reach the focused window. A foreground window owned by a process at a
    /// higher integrity level (elevated) won't receive our input; when the level can't be read, the
    /// input is sent anyway (Windows then decides).
    /// </summary>
    private static TextInputOutcome? CheckTarget()
    {
        var window = GetForegroundWindow();
        if (window == 0)
        {
            return TextInputOutcome.NoTarget;
        }

        GetWindowThreadProcessId(window, out var processId);
        var target = processId == 0 ? null : IntegrityLevelOf(processId);
        var own = OwnIntegrityLevel.Value;
        return target is { } level && own is { } ours && level > ours ? TextInputOutcome.ElevatedTarget : null;
    }

    private static readonly Lazy<uint?> OwnIntegrityLevel = new(() => IntegrityLevelOf(GetCurrentProcess()));

    private static uint? IntegrityLevelOf(uint processId)
    {
        var process = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (process == 0)
        {
            return null;
        }

        try
        {
            return IntegrityLevelOf(process);
        }
        finally
        {
            CloseHandle(process);
        }
    }

    /// <summary>The mandatory integrity RID of a process (0x2000 medium, 0x3000 high), or null if it can't be read.</summary>
    private static unsafe uint? IntegrityLevelOf(nint process)
    {
        if (!OpenProcessToken(process, TokenQuery, out var token))
        {
            return null;
        }

        try
        {
            var buffer = stackalloc byte[128];
            if (!GetTokenInformation(token, TokenIntegrityLevel, buffer, 128, out _))
            {
                return null;
            }

            // TOKEN_MANDATORY_LABEL starts with SID_AND_ATTRIBUTES, whose first field is the SID pointer.
            var sid = *(nint*)buffer;
            var count = *GetSidSubAuthorityCount(sid);
            return count == 0 ? null : *GetSidSubAuthority(sid, (uint)(count - 1));
        }
        finally
        {
            CloseHandle(token);
        }
    }

    private static NativeInput Unicode(char c, bool keyUp) => new()
    {
        Type = InputKeyboard,
        Data = new InputUnion { Keyboard = new KeyboardInput { ScanCode = c, Flags = KeyEventFUnicode | (keyUp ? KeyEventFKeyUp : 0) } },
    };

    private static NativeInput Mouse(uint flags, int dx = 0, int dy = 0, uint mouseData = 0) => new()
    {
        Type = InputMouse,
        Data = new InputUnion { Mouse = new MouseInput { Dx = dx, Dy = dy, MouseData = mouseData, Flags = flags } },
    };

    private static NativeInput Key(ushort virtualKey, ushort scanCode, bool keyUp) => new()
    {
        Type = InputKeyboard,
        Data = new InputUnion { Keyboard = new KeyboardInput { VirtualKey = virtualKey, ScanCode = scanCode, Flags = keyUp ? KeyEventFKeyUp : 0 } },
    };

    private static unsafe bool Send(NativeInput input) => SendInput(1, &input, InputSize) == 1;

    private static unsafe bool Send(ReadOnlySpan<NativeInput> inputs)
    {
        fixed (NativeInput* first = inputs)
        {
            return SendInput((uint)inputs.Length, first, InputSize) == inputs.Length;
        }
    }
}
