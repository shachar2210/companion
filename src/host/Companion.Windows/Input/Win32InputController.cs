using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using Companion.Core.Input;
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
    internal static int InputSize => Unsafe.SizeOf<NativeInput>();

    public bool MoveBy(int dx, int dy) => Send(Mouse(MouseEventFMove, dx, dy));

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
        return Send(Mouse(flags));
    }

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
