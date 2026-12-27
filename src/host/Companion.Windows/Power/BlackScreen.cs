using System.Runtime.InteropServices;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace Companion.Windows.Power;

/// <summary>
/// Screen off on a PC with modern standby (alpha.8): every display goes black, with no pointer, until the next input of any
/// kind: the iPhone's touchpad or keys, or the PC's own. Turning the display off for real there (SC_MONITORPOWER) puts the
/// whole PC into standby within seconds, and Windows then pauses every app, Companion with it, so nothing from the phone
/// could wake it (seen on the owner's laptop, 2026-12-27). Black, the PC stays awake and its own power settings still turn
/// the display off later. One at a time; tests never show it.
/// </summary>
internal static class BlackScreen
{
    /// <summary>Input within this time of showing doesn't end it: a finger still on the PC's touchpad, a key let go.</summary>
    internal static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(600);

    /// <summary>A backstop: it never stays longer than this, input or not.</summary>
    internal static readonly TimeSpan Longest = TimeSpan.FromHours(12);

    private static readonly Lock Gate = new();
    private static Thread? _running;

    /// <summary>Whether it shows now.</summary>
    public static bool Showing
    {
        get
        {
            lock (Gate)
            {
                return _running is { IsAlive: true };
            }
        }
    }

    /// <summary>Shows it on every display (unless it shows already); false when Windows wouldn't.</summary>
    public static bool Show()
    {
        lock (Gate)
        {
            if (_running is { IsAlive: true })
            {
                return true;
            }

            var shown = false;
            using var ready = new ManualResetEventSlim();
            var thread = new Thread(() =>
            {
                Blackout? blackout = null;
                try
                {
                    blackout = new Blackout();
                    shown = true;
                }
                catch (Exception ex) when (ex is InvalidOperationException or ExternalException)
                {
                    blackout?.Dispose();
                    blackout = null;
                }
                finally
                {
                    ready.Set();
                }

                if (blackout is not null)
                {
                    using (blackout)
                    {
                        Forms.Application.Run(blackout);
                    }
                }
            })
            {
                IsBackground = true,
                Name = "Companion screen off",
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.Wait(TimeSpan.FromSeconds(5));
            _running = thread;
            return shown;
        }
    }

    /// <summary>Whether input came since <paramref name="since"/> (Windows' last-input tick, which the phone's input moves too).</summary>
    internal static bool InputSince(uint since, uint now) => now != since;

    /// <summary>The black windows, one per display, and the check for input.</summary>
    private sealed class Blackout : Forms.ApplicationContext
    {
        private readonly List<BlackForm> _forms = [];
        private readonly Forms.Timer _timer = new() { Interval = 100 };
        private readonly long _shownAt = Environment.TickCount64;
        private uint _baseline;
        private bool _ended;

        public Blackout()
        {
            foreach (var screen in Forms.Screen.AllScreens)
            {
                var form = new BlackForm(screen.Bounds, End);
                _forms.Add(form);
                form.Show();
            }

            _baseline = LastInput();
            _timer.Tick += (_, _) => Check();
            _timer.Start();
        }

        private void Check()
        {
            var now = LastInput();
            var elapsed = TimeSpan.FromMilliseconds(Environment.TickCount64 - _shownAt);
            if (elapsed < Settle)
            {
                _baseline = now;
                return;
            }

            if (InputSince(_baseline, now) || elapsed >= Longest)
            {
                End();
            }
        }

        private void End()
        {
            if (_ended)
            {
                return;
            }

            _ended = true;
            _timer.Stop();
            foreach (var form in _forms)
            {
                form.Close();
            }

            ExitThread();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Dispose();
                foreach (var form in _forms)
                {
                    form.Dispose();
                }
            }

            base.Dispose(disposing);
        }

        private static uint LastInput()
        {
            var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
            return GetLastInputInfo(ref info) ? info.Time : 0;
        }
    }

    /// <summary>A black window over one whole display, above the taskbar: it never takes the focus, and hides the pointer.</summary>
    private sealed class BlackForm : Forms.Form
    {
        private readonly Action _end;

        public BlackForm(Drawing.Rectangle bounds, Action end)
        {
            _end = end;
            AutoScaleMode = Forms.AutoScaleMode.None;
            FormBorderStyle = Forms.FormBorderStyle.None;
            StartPosition = Forms.FormStartPosition.Manual;
            BackColor = Drawing.Color.Black;
            ShowInTaskbar = false;
            ControlBox = false;
            Text = "Companion";
            Bounds = bounds;
            TopMost = true;
        }

        protected override bool ShowWithoutActivation => true;

        protected override Forms.CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                parameters.ExStyle |= 0x08000000 /* WS_EX_NOACTIVATE */ | 0x80 /* WS_EX_TOOLWINDOW */ | 0x8 /* WS_EX_TOPMOST */;
                return parameters;
            }
        }

        protected override void WndProc(ref Forms.Message m)
        {
            switch (m.Msg)
            {
                case 0x0020: // WM_SETCURSOR: no pointer over black.
                    SetCursor(0);
                    m.Result = 1;
                    return;
                case 0x0021: // WM_MOUSEACTIVATE: a click lands here, never on an app beneath, and never activates.
                    m.Result = 4; // MA_NOACTIVATEANDEAT
                    return;
                case 0x007E: // WM_DISPLAYCHANGE: the displays changed; these windows no longer fit them.
                    BeginInvoke(_end);
                    break;
            }

            base.WndProc(ref m);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint Size;
        public uint Time;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);

    [DllImport("user32.dll")]
    private static extern nint SetCursor(nint cursor);
}
