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

    private static NativeInput Mouse(uint flags, int dx = 0, int dy = 0, uint mouseData = 0) => new()
    {
        Type = InputMouse,
        Data = new InputUnion { Mouse = new MouseInput { Dx = dx, Dy = dy, MouseData = mouseData, Flags = flags } },
    };

    private static unsafe bool Send(NativeInput input) => SendInput(1, &input, InputSize) == 1;
}
