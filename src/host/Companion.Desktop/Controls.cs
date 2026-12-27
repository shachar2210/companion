using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Companion.Desktop;

internal enum ButtonKind
{
    /// <summary>The one main action on a page.</summary>
    Primary,

    Secondary,

    /// <summary>Revoke, forget: destructive (always confirmed).</summary>
    Danger,

    /// <summary>A text-only action, like a link.</summary>
    Quiet,
}

/// <summary>
/// A flat rounded button in Companion's colors. Still a real <see cref="Button"/>: Tab, Enter, Space, access keys
/// and screen readers work as usual, and the keyboard focus is drawn. Under high contrast it is a plain button.
/// </summary>
internal sealed class FlatButton : Button
{
    private bool _hover;
    private bool _pressed;

    public FlatButton(string text, ButtonKind kind = ButtonKind.Secondary)
    {
        Text = text;
        Kind = kind;
        AutoSize = true;
        Font = kind == ButtonKind.Primary ? Theme.Strong : Theme.Body;
        Cursor = Cursors.Hand;
        Margin = new Padding(0, 0, 8, 0);
        Padding = new Padding(14, 7, 14, 7);
        if (!Theme.HighContrast)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
        }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public ButtonKind Kind { get; set; }

    /// <summary>Clicks it from code (tests: PerformClick does nothing on a window that isn't shown).</summary>
    internal void Press() => OnClick(EventArgs.Empty);

    public override Size GetPreferredSize(Size proposedSize)
    {
        var label = Text.Replace("&", string.Empty, StringComparison.Ordinal);
        var text = TextRenderer.MeasureText(label, Font);
        if (MaximumSize.Width > 0 && text.Width + Padding.Horizontal > MaximumSize.Width)
        {
            // Too long for its row on a narrow window: on two lines (or more), never cut off (the owner's window, 2026-12-27).
            var wrapped = TextRenderer.MeasureText(label, Font, new Size(MaximumSize.Width - Padding.Horizontal, 0), TextFormatFlags.WordBreak);
            return new Size(MaximumSize.Width, Math.Max(wrapped.Height + Padding.Vertical, LogicalToDeviceUnits(32)));
        }

        return new Size(text.Width + Padding.Horizontal, Math.Max(text.Height + Padding.Vertical, LogicalToDeviceUnits(32)));
    }

    /// <summary>The label doesn't fit on one line (see <see cref="GetPreferredSize"/>).</summary>
    private bool Wraps => TextRenderer.MeasureText(Text.Replace("&", string.Empty, StringComparison.Ordinal), Font).Width > Width - Padding.Horizontal;

    protected override void OnMouseEnter(EventArgs e)
    {
        _hover = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = _pressed = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs mevent)
    {
        _pressed = mevent.Button == MouseButtons.Left;
        Invalidate();
        base.OnMouseDown(mevent);
    }

    protected override void OnMouseUp(MouseEventArgs mevent)
    {
        _pressed = false;
        Invalidate();
        base.OnMouseUp(mevent);
    }

    protected override void OnPaint(PaintEventArgs pevent)
    {
        if (Theme.HighContrast)
        {
            base.OnPaint(pevent);
            return;
        }

        var g = pevent.Graphics;
        g.Clear(Theme.BackOf(Parent));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var (fill, text) = Colors();
        var bounds = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        var radius = LogicalToDeviceUnits(9);
        if (fill != Color.Empty)
        {
            using var path = Theme.RoundedRectangle(bounds, radius);
            using var brush = new SolidBrush(fill);
            g.FillPath(brush, path);
        }

        if (Kind == ButtonKind.Secondary || Kind == ButtonKind.Danger)
        {
            using var path = Theme.RoundedRectangle(bounds, radius);
            using var pen = new Pen(Kind == ButtonKind.Danger ? Color.FromArgb(90, Theme.Bad) : Theme.Border);
            g.DrawPath(pen, path);
        }

        var area = Wraps ? Rectangle.Inflate(ClientRectangle, -Padding.Left, 0) : ClientRectangle;
        TextRenderer.DrawText(g, Text, Font, area, text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | (Wraps ? TextFormatFlags.WordBreak : TextFormatFlags.SingleLine));

        if (Focused && ShowFocusCues)
        {
            var focus = RectangleF.Inflate(bounds, -2.5f, -2.5f);
            using var path = Theme.RoundedRectangle(focus, radius - 2);
            using var pen = new Pen(Kind == ButtonKind.Primary ? Theme.AccentText : Theme.Accent, LogicalToDeviceUnits(2)) { DashStyle = DashStyle.Solid };
            g.DrawPath(pen, path);
        }
    }

    private (Color Fill, Color Text) Colors()
    {
        if (!Enabled)
        {
            return (Kind is ButtonKind.Quiet ? Color.Empty : Theme.Surface, Color.FromArgb(110, Theme.Muted));
        }

        return Kind switch
        {
            ButtonKind.Primary => (_pressed ? Theme.Accent : _hover ? Theme.AccentHover : Theme.Accent, Theme.AccentText),
            ButtonKind.Danger => (_pressed ? Theme.SurfacePressed : _hover ? Theme.SurfaceRaised : Theme.Surface, Theme.Bad),
            ButtonKind.Quiet => (_hover || _pressed ? Theme.SurfaceRaised : Color.Empty, Theme.Accent),
            _ => (_pressed ? Theme.SurfacePressed : _hover ? Theme.SurfaceRaised : Theme.Surface, Theme.Text),
        };
    }
}

/// <summary>A rounded panel on the page: groups one topic (a device, a setting, a check).</summary>
internal class Card : Panel
{
    public Card()
    {
        BackColor = Theme.Surface;
        ForeColor = Theme.Text;
        Padding = new Padding(16, 14, 16, 14);
        Margin = new Padding(0, 0, 0, 10);
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
    }

    /// <summary>An optional colored edge on the left, for a card that needs attention.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color? Edge { get; set; }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.BackOf(Parent));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var bounds = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        using var path = Theme.RoundedRectangle(bounds, LogicalToDeviceUnits(12));
        using (var brush = new SolidBrush(BackColor))
        {
            g.FillPath(brush, path);
        }

        using (var pen = new Pen(Theme.Border))
        {
            g.DrawPath(pen, path);
        }

        if (Edge is { } edge)
        {
            using var pen = new Pen(edge, LogicalToDeviceUnits(3));
            var inset = LogicalToDeviceUnits(12);
            g.DrawLine(pen, LogicalToDeviceUnits(2), inset, LogicalToDeviceUnits(2), Height - inset);
        }
    }
}

/// <summary>One entry of the window's navigation rail.</summary>
internal sealed class NavItem : Button
{
    private bool _hover;

    public NavItem(string text)
    {
        Text = text;
        Font = Theme.Body;
        Height = LogicalToDeviceUnits(38);
        Dock = DockStyle.Top;
        Margin = Padding.Empty;
        Cursor = Cursors.Hand;
        TextAlign = ContentAlignment.MiddleLeft;
        if (!Theme.HighContrast)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
        }

        AccessibleRole = AccessibleRole.PageTab;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Selected
    {
        get;
        set
        {
            field = value;
            AccessibleDescription = value ? "Selected" : null;
            Invalidate();
        }
    }

    /// <summary>A small dot after the text (e.g. a pairing request waiting).</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color? Badge
    {
        get;
        set
        {
            field = value;
            Invalidate();
        }
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hover = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnPaint(PaintEventArgs pevent)
    {
        if (Theme.HighContrast)
        {
            base.OnPaint(pevent);
            return;
        }

        var g = pevent.Graphics;
        g.Clear(Theme.Rail);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var inset = LogicalToDeviceUnits(8);
        var pill = new RectangleF(inset, 2, Width - (2 * inset), Height - 4);
        if (Selected || _hover)
        {
            using var path = Theme.RoundedRectangle(pill, LogicalToDeviceUnits(8));
            using var brush = new SolidBrush(Selected ? Theme.SurfacePressed : Theme.Surface);
            g.FillPath(brush, path);
        }

        if (Selected)
        {
            using var accent = new SolidBrush(Theme.Accent);
            var bar = LogicalToDeviceUnits(3);
            using var path = Theme.RoundedRectangle(new RectangleF(inset, pill.Y + (pill.Height * 0.25f), bar, pill.Height * 0.5f), bar / 2f);
            g.FillPath(accent, path);
        }

        var textBounds = new Rectangle(inset + LogicalToDeviceUnits(14), 0, Width - inset - LogicalToDeviceUnits(30), Height);
        TextRenderer.DrawText(g, Text, Selected ? Theme.Strong : Font, textBounds, Selected ? Theme.Text : Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        if (Badge is { } badge)
        {
            Theme.Dot(g, new PointF(Width - inset - LogicalToDeviceUnits(14), Height / 2f), LogicalToDeviceUnits(8), badge);
        }

        if (Focused && ShowFocusCues)
        {
            using var path = Theme.RoundedRectangle(RectangleF.Inflate(pill, -1.5f, -1.5f), LogicalToDeviceUnits(7));
            using var pen = new Pen(Theme.Accent, LogicalToDeviceUnits(2));
            g.DrawPath(pen, path);
        }
    }
}

/// <summary>
/// Turns a control's spinner (<see cref="Theme.Spinner"/>) while Companion works on something the owner waits for, so a
/// wait never looks stuck. Its timer runs only while the control is busy, visible and on screen: never while idle, hidden
/// or minimized to the tray, and not at all when Windows' animations are off (the spinner then stands still). It only
/// repaints; it never polls or changes anything.
/// </summary>
internal sealed class BusyAnimation : IDisposable
{
    private readonly Control _owner;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 80 };

    public BusyAnimation(Control owner)
    {
        _owner = owner;
        _timer.Tick += (_, _) =>
        {
            if (!_owner.Visible)
            {
                _timer.Enabled = false; // Hidden without a VisibleChanged (e.g. a parent page swapped out).
                return;
            }

            Frame = (Frame + 1) % 12;
            _owner.Invalidate();
        };
        owner.VisibleChanged += (_, _) => Update();
        owner.HandleCreated += (_, _) => Update();
        owner.HandleDestroyed += (_, _) => _timer.Enabled = false;
        owner.Disposed += (_, _) => Dispose();
    }

    /// <summary>The spinner's position, 0 to 11.</summary>
    public int Frame { get; private set; }

    public bool Busy
    {
        get;
        set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            Update();
            _owner.Invalidate();
        }
    }

    /// <summary>Whether the timer is running right now (tests).</summary>
    internal bool Turning => _timer.Enabled;

    public void Dispose() => _timer.Dispose();

    private void Update() => _timer.Enabled = Busy && _owner.Visible && _owner.IsHandleCreated && Theme.Animations;
}

/// <summary>A line with a colored status dot in front: "● Connected"; while <see cref="Busy"/>, a turning ring instead.</summary>
internal sealed class DotLabel : Label
{
    private readonly BusyAnimation _busy;

    public DotLabel()
    {
        AutoSize = true;
        Font = Theme.Body;
        ForeColor = Theme.Text;
        Padding = new Padding(LogicalToDeviceUnits(16), 0, 0, 0);
        _busy = new BusyAnimation(this);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Tone Tone
    {
        get;
        set
        {
            field = value;
            Invalidate();
        }
    }

    /// <summary>Companion is still working on this line: a turning ring replaces the dot.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Busy
    {
        get => _busy.Busy;
        set => _busy.Busy = value;
    }

    /// <summary>Whether the ring is turning right now (tests).</summary>
    internal bool Turning => _busy.Turning;

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var lineHeight = TextRenderer.MeasureText("Ag", Font).Height;
        var center = new PointF(LogicalToDeviceUnits(5), lineHeight / 2f);
        if (Busy)
        {
            Theme.Spinner(e.Graphics, center, LogicalToDeviceUnits(10), Theme.Accent, _busy.Frame);
        }
        else
        {
            Theme.Dot(e.Graphics, center, LogicalToDeviceUnits(8), Theme.ToneColor(Tone));
        }
    }
}

/// <summary>A point in a list: a small dot, and text whose wrapped lines start under the first, not under the dot.</summary>
internal sealed class BulletLabel : Label
{
    public BulletLabel()
    {
        AutoSize = true;
        Font = Theme.Small;
        ForeColor = Theme.Muted;
        UseMnemonic = false;
        Padding = new Padding(LogicalToDeviceUnits(14), 0, 0, 0);
        Margin = new Padding(0, 0, 0, 6);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var lineHeight = TextRenderer.MeasureText("Ag", Font).Height;
        Theme.Dot(e.Graphics, new PointF(LogicalToDeviceUnits(4), lineHeight / 2f), LogicalToDeviceUnits(4), ForeColor);
    }
}

/// <summary>Small layout helpers: labels and stacks in Companion's style.</summary>
internal static class Ui
{
    /// <summary>A point in a list (see <see cref="BulletLabel"/>).</summary>
    public static Label Bullet(string text) => new BulletLabel { Text = text };

    public static Label Text(string text = "", Font? font = null, Color? color = null, int maxWidth = 0) => new()
    {
        Text = text,
        AutoSize = true,
        Font = font ?? Theme.Body,
        ForeColor = color ?? Theme.Text,
        MaximumSize = new Size(maxWidth, 0),
        Margin = new Padding(0, 0, 0, 6),
        UseMnemonic = false,
    };

    public static Label Muted(string text = "", int maxWidth = 0) => Text(text, Theme.Small, Theme.Muted, maxWidth);

    /// <summary>A vertical stack that sizes to its content.</summary>
    public static FlowLayoutPanel Stack(params Control[] children)
    {
        var stack = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = Color.Transparent,
        };
        stack.Controls.AddRange(children);
        return stack;
    }

    /// <summary>The space above a row of buttons, and between its lines when it wraps.</summary>
    private const int RowGap = 6;

    /// <summary>
    /// A horizontal row (buttons), sized to its content. Its buttons carry the space above them, so a row that wraps on a
    /// narrow window keeps that space between its lines too (the owner's window, 2026-12-27: Uninstall… touched Restart
    /// Companion above it).
    /// </summary>
    public static FlowLayoutPanel Row(params Control[] children)
    {
        var row = Stack(children);
        row.FlowDirection = FlowDirection.LeftToRight;
        row.WrapContents = true;
        row.Margin = new Padding(0, RowGap, 0, 0);
        row.ControlAdded += (_, _) => SpaceLines(row);
        SpaceLines(row);
        return row;
    }

    /// <summary>A row with buttons: every control in it gets the gap above it (one line or several), the row none of its own.</summary>
    private static void SpaceLines(FlowLayoutPanel row)
    {
        if (!row.Controls.OfType<FlatButton>().Any())
        {
            return;
        }

        var top = row.Margin.Top;
        row.Margin = row.Margin with { Top = 0 };
        foreach (Control child in row.Controls)
        {
            child.Margin = child.Margin with { Top = Math.Max(child.Margin.Top, top == 0 ? RowGap : top) };
        }
    }

    /// <summary>A card holding a vertical stack, filling the page's width.</summary>
    public static Card CardOf(params Control[] children)
    {
        var card = new Card { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top };
        var stack = Stack(children);
        stack.Dock = DockStyle.Top;
        card.Controls.Add(stack);
        return card;
    }
}

/// <summary>What the window's pages ask the owner: themed dialogs in the app, answers given in advance in tests.</summary>
internal interface IDialogs
{
    /// <summary>Asks before something that can't be undone; true only when the owner chose the confirm button.</summary>
    bool Confirm(string title, string message, string confirm, bool danger = true);

    void Inform(string title, string message);
}

/// <summary>A dark confirmation or notice dialog in place of the light system message box.</summary>
internal sealed class ThemedDialog : Form
{
    private readonly Control _initialFocus;

    internal ThemedDialog(string title, string message, string confirm, string? cancel, bool danger)
    {
        Text = title;
        Font = Theme.Body;
        BackColor = Theme.Background;
        ForeColor = Theme.Text;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(20, 18, 20, 16);

        var heading = Ui.Text(title, Theme.Heading, maxWidth: 420);
        var body = Ui.Text(message, maxWidth: 420);
        body.Margin = new Padding(0, 4, 0, 14);
        var ok = new FlatButton(confirm, danger ? ButtonKind.Danger : ButtonKind.Primary) { DialogResult = DialogResult.OK };
        var buttons = Ui.Row(ok);
        if (cancel is not null)
        {
            var no = new FlatButton(cancel) { DialogResult = DialogResult.Cancel };
            buttons.Controls.Add(no);
            CancelButton = no;
            AcceptButton = danger ? null : ok;
            _initialFocus = danger ? no : ok; // Destructive actions never confirm on Enter by default.
        }
        else
        {
            AcceptButton = CancelButton = ok;
            _initialFocus = ok;
        }

        // An auto-sized form keeps its padding on the right and below, but places its child at the corner: placed by hand
        // (before 2026-12-27 every dialog's text touched its left and top edges).
        var content = Ui.Stack(heading, body, buttons);
        content.Location = new Point(LogicalToDeviceUnits(Padding.Left), LogicalToDeviceUnits(Padding.Top));
        Controls.Add(content);
    }

    /// <summary>The button with the keyboard focus once the dialog shows: Cancel for a destructive action.</summary>
    internal Control InitialFocus => _initialFocus;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyTitleBar(this);
    }

    /// <summary>
    /// The focus is set once the dialog is on screen. Setting ActiveControl in the constructor threw
    /// "Invisible or disabled control cannot be activated" (nothing is visible before Show), so no
    /// confirmation ever appeared and Revoke and Revoke all failed every time (fixed 2026-11-07).
    /// </summary>
    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        ActiveControl = _initialFocus;
    }

    /// <summary>Asks before something that can't be undone; true only on the confirm button.</summary>
    public static bool Confirm(IWin32Window? owner, string title, string message, string confirm, bool danger = true)
    {
        using var dialog = new ThemedDialog(title, message, confirm, "Cancel", danger);
        return dialog.ShowDialog(owner) == DialogResult.OK;
    }

    public static void Inform(IWin32Window? owner, string title, string message)
    {
        using var dialog = new ThemedDialog(title, message, "OK", null, danger: false);
        dialog.ShowDialog(owner);
    }
}
