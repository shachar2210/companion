using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Companion.Core.Input;
using Companion.Windows.Input;
using Application = System.Windows.Forms.Application;
using Color = System.Drawing.Color;
using CreateParams = System.Windows.Forms.CreateParams;
using Cursor = System.Windows.Forms.Cursor;
using Form = System.Windows.Forms.Form;
using FormBorderStyle = System.Windows.Forms.FormBorderStyle;
using FormStartPosition = System.Windows.Forms.FormStartPosition;
using Message = System.Windows.Forms.Message;
using Point = System.Drawing.Point;
using Rectangle = System.Drawing.Rectangle;

namespace Companion.Host.Tests;

/// <summary>
/// Checks against real Windows input handling. Opt-in (set COMPANION_WIN32_INPUT_TESTS=1) because they
/// need an interactive desktop: they open a small topmost window under the mouse pointer for about two
/// seconds and click only inside it. The window never takes focus, so the active app keeps it. Before
/// every press, <see cref="TestWindow.EnsureOnlyThisWindowCanBePressed"/> checks that the press can only
/// reach the test window; if not (for example, the mouse was moved), the test is skipped without pressing.
/// </summary>
public sealed class RealWindowsInputTests
{
    private const int WmLButtonDown = 0x0201;
    private const int WmLButtonUp = 0x0202;
    private const int WmLButtonDoubleClick = 0x0203;
    private const int SmCxDoubleClick = 36;
    private const int SmCyDoubleClick = 37;
    private const int VirtualKeyLeftButton = 0x01;
    private const int VirtualKeyRightButton = 0x02;
    private const int VirtualKeyMiddleButton = 0x04;

    // GUI_INMOVESIZE | GUI_INMENUMODE | GUI_SYSTEMMENUMODE | GUI_POPUPMENUMODE: the thread runs a move/size or
    // menu loop, which takes all mouse input.
    private const int GuiThreadHoldsMouse = 0x02 | 0x04 | 0x08 | 0x10;

    /// <summary>
    /// M2.1, pointing from Screen Preview's picture: the pointer lands exactly on the pixel the capture's own display
    /// areas name, at each display's corners and middle (scaled displays and negative coordinates included). Only moves
    /// the pointer (never presses), then puts it back where it was.
    /// </summary>
    [Fact]
    public void Pointing_places_the_pointer_exactly_on_every_display()
    {
        Assert.SkipUnless(
            Environment.GetEnvironmentVariable("COMPANION_WIN32_INPUT_TESTS") == "1",
            "Set COMPANION_WIN32_INPUT_TESTS=1 to run real-Windows input tests (moves the pointer, then puts it back).");
        var areas = new Companion.Windows.Screen.Win32ScreenCapture().CurrentAreas();
        Assert.SkipWhen(areas is null, "the PC is locked");
        var controller = new Win32InputController();
        var home = Cursor.Position;
        try
        {
            foreach (var area in areas!)
            {
                foreach (var (x, y) in new[] { (0.0, 0.0), (0.5, 0.5), (0.99999, 0.99999), (0.25, 0.75) })
                {
                    var (px, py) = area.PixelAt(x, y);
                    Assert.True(controller.MoveTo(px, py), $"the pointer should land on ({px}, {py}) of display {area}");
                }
            }
        }
        finally
        {
            Cursor.Position = home;
        }
    }

    [Fact]
    public void A_drag_press_right_after_a_click_is_not_a_double_click()
    {
        Assert.SkipUnless(
            Environment.GetEnvironmentVariable("COMPANION_WIN32_INPUT_TESTS") == "1",
            "Set COMPANION_WIN32_INPUT_TESTS=1 to run real-Windows input tests (opens a small window under the pointer).");

        var (control, drag) = RunInTestWindow(window =>
        {
            var input = new Win32InputController();
            var held = false; // Release only a press this test made.

            void Press(Func<bool> press)
            {
                window.EnsureOnlyThisWindowCanBePressed();
                held = press();
                Pump(window, 20); // The window takes mouse capture on the press, so the release reaches it too.
            }

            void Release()
            {
                input.SetButton(MouseButton.Left, ButtonState.Up);
                held = false;
                Pump(window, 30);
            }

            void Click()
            {
                Press(() => input.SetButton(MouseButton.Left, ButtonState.Down));
                Release();
            }

            try
            {
                // Control: a plain second click at the same spot must be a double click, or this test proves nothing.
                Click();
                Click();
                var plainSecondClick = window.TakeMessages();

                Pump(window, (int)GetDoubleClickTime() + 200);

                // Instant tap-drag: the tap's click, then the drag press right after it.
                Click();
                Press(() => input.StartDrag(MouseButton.Left, directionX: 1, directionY: 0));
                Release();
                return (plainSecondClick, window.TakeMessages());
            }
            finally
            {
                if (held)
                {
                    input.SetButton(MouseButton.Left, ButtonState.Up);
                }
            }
        });

        Assert.Equal([WmLButtonDown, WmLButtonUp, WmLButtonDoubleClick, WmLButtonUp], control);
        Assert.Equal([WmLButtonDown, WmLButtonUp, WmLButtonDown, WmLButtonUp], drag);
    }

    private static void Pump(TestWindow window, int milliseconds)
    {
        var until = Environment.TickCount64 + milliseconds;
        while (Environment.TickCount64 < until)
        {
            Application.DoEvents();
            Thread.Sleep(5);
        }

        window.Refresh();
    }

    private static T RunInTestWindow<T>(Func<TestWindow, T> body)
    {
        T result = default!;
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var window = new TestWindow();
                window.Show(); // Without activation (see TestWindow): the active app keeps focus.
                Pump(window, 300);
                result = body(window);
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
        return result;
    }

    [DllImport("user32.dll")]
    private static extern uint GetDoubleClickTime();

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(Point point);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetGUIThreadInfo(uint threadId, ref GuiThreadInfo info);

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int Size;
        public int Flags;
        public IntPtr Active;
        public IntPtr Focus;
        public IntPtr Capture;
        public IntPtr MenuOwner;
        public IntPtr MoveSize;
        public IntPtr Caret;
        public int CaretLeft;
        public int CaretTop;
        public int CaretRight;
        public int CaretBottom;
    }

    /// <summary>A borderless topmost window centered on the pointer that records left-button messages and never takes focus.</summary>
    private sealed class TestWindow : Form
    {
        private const int ClassStyleDoubleClicks = 0x0008; // CS_DBLCLKS: the window receives WM_LBUTTONDBLCLK.
        private const int ExStyleTopmost = 0x0000_0008;
        private const int ExStyleToolWindow = 0x0000_0080; // Not in the taskbar or Alt+Tab.
        private const int ExStyleNoActivate = 0x0800_0000; // Showing or clicking it doesn't take focus.

        private readonly List<int> _messages = [];

        public TestWindow()
        {
            var pointer = Cursor.Position;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = new Rectangle(pointer.X - 120, pointer.Y - 80, 240, 160);
            ShowInTaskbar = false;
            BackColor = Color.SteelBlue;
            Text = "Companion input test";
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                parameters.ClassStyle |= ClassStyleDoubleClicks;
                // Topmost through the style, not the TopMost property, which would activate the window.
                parameters.ExStyle |= ExStyleTopmost | ExStyleToolWindow | ExStyleNoActivate;
                return parameters;
            }
        }

        /// <summary>
        /// Skips the test, without pressing, unless a press now can only reach this window:
        /// <list type="bullet">
        /// <item>the pointer, and every spot a drag press may step to, is over this window with nothing on top;</item>
        /// <item>no mouse button is held;</item>
        /// <item>no window holds the mouse (an open menu, a drag, a window being moved), which would get the press instead.</item>
        /// </list>
        /// </summary>
        public void EnsureOnlyThisWindowCanBePressed()
        {
            var pointer = Cursor.Position;
            var reach = Math.Max(GetSystemMetrics(SmCxDoubleClick), GetSystemMetrics(SmCyDoubleClick)) / 2 + 16;
            Point[] spots =
            [
                pointer,
                new(pointer.X - reach, pointer.Y),
                new(pointer.X + reach, pointer.Y),
                new(pointer.X, pointer.Y - reach),
                new(pointer.X, pointer.Y + reach),
            ];
            if (spots.Any(spot => WindowFromPoint(spot) != Handle))
            {
                Stop("the pointer is not well inside the test window (was the mouse moved, or is it near a screen edge?)");
            }

            if (IsDown(VirtualKeyLeftButton) || IsDown(VirtualKeyRightButton) || IsDown(VirtualKeyMiddleButton))
            {
                Stop("a mouse button is held");
            }

            // Thread 0 = the foreground thread. A background thread's capture only applies while a button is held.
            var info = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };
            if (!GetGUIThreadInfo(0, ref info)
                || info.Capture != IntPtr.Zero
                || info.MenuOwner != IntPtr.Zero
                || info.MoveSize != IntPtr.Zero
                || (info.Flags & GuiThreadHoldsMouse) != 0)
            {
                Stop("another window holds the mouse (an open menu, a drag or a window being moved), or it could not be checked");
            }
        }

        public int[] TakeMessages()
        {
            var messages = _messages.ToArray();
            _messages.Clear();
            return messages;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg is WmLButtonDown or WmLButtonUp or WmLButtonDoubleClick)
            {
                _messages.Add(m.Msg);
            }

            base.WndProc(ref m);
            if (m.Msg is WmLButtonDown or WmLButtonDoubleClick)
            {
                Capture = true; // Until the button is released, mouse input goes to this window wherever the pointer is.
            }
        }

        private static bool IsDown(int virtualKey) => (GetAsyncKeyState(virtualKey) & 0x8000) != 0;

        private static void Stop(string reason) => Assert.Skip($"Stopped before pressing: {reason}.");
    }
}
