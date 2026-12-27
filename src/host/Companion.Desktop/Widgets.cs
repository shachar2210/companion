using System.ComponentModel;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using Companion.Core.Pairing;
using Companion.Host;
using QRCoder;

namespace Companion.Desktop;

/// <summary>Controls that lay themselves out for a given width (wrapping text).</summary>
internal interface IReflow
{
    void Reflow(int width);
}

internal static class Layouts
{
    /// <summary>
    /// Fits a tree of controls to a width: wrapping labels get it as their maximum width, cards and stacks pass it
    /// on minus their padding. WinForms doesn't wrap auto-sized text by itself, so pages call this on resize.
    /// </summary>
    public static void Reflow(Control control, int width)
    {
        width = Math.Max(width, 120);
        switch (control)
        {
            case IReflow custom:
                custom.Reflow(width);
                return;
            case Label { AutoSize: true } label when label.Tag as string != "nowrap":
                label.MaximumSize = new Size(Math.Max(width - label.Margin.Horizontal, 60), 0);
                return;
            case ButtonBase choice when IsPlainChoice(choice):
                FitChoice(choice, Math.Max(width - choice.Margin.Horizontal, 60));
                return;
            case FlowLayoutPanel { FlowDirection: FlowDirection.LeftToRight } row:
                row.MaximumSize = new Size(width - row.Margin.Horizontal, 0);
                foreach (Control child in row.Controls)
                {
                    if (child is Label)
                    {
                        Reflow(child, width - row.Margin.Horizontal);
                    }
                    else if (child is FlatButton button)
                    {
                        // A button never wider than its row: a long label wraps instead of being cut off.
                        button.MaximumSize = new Size(Math.Max(width - row.Margin.Horizontal - button.Margin.Horizontal, 60), 0);
                    }
                }

                return;
        }

        if (control is Card { Dock: DockStyle.None } loose)
        {
            loose.MinimumSize = new Size(width, 0); // A card in a stack still spans the page.
        }

        var inner = width - control.Padding.Horizontal;
        foreach (Control child in control.Controls)
        {
            Reflow(child, inner - child.Margin.Horizontal);
        }
    }

    /// <summary>A Windows checkbox or radio button with its own box and text (not a toggle button or one drawn by Companion).</summary>
    private static bool IsPlainChoice(ButtonBase choice) =>
        (choice.GetType() == typeof(CheckBox) || choice.GetType() == typeof(RadioButton))
        && ((choice as CheckBox)?.Appearance ?? ((RadioButton)choice).Appearance) == Appearance.Normal
        && choice.Tag as string != "nowrap";

    /// <summary>
    /// A choice on one line when it fits, else wrapped to <paramref name="width"/> with its box beside the first line. Windows
    /// draws a checkbox's text on one line when it sizes itself, so a long one ran past its card (the owner's window,
    /// 2026-12-27: "Open them: one in its app, several in their folder, selecte").
    /// </summary>
    private static void FitChoice(ButtonBase choice, int width)
    {
        var single = choice.GetPreferredSize(Size.Empty);
        if (single.Width <= width)
        {
            if (!choice.AutoSize)
            {
                choice.AutoSize = true;
                SetAlignment(choice, ContentAlignment.MiddleLeft);
            }

            return;
        }

        var text = TextRenderer.MeasureText(choice.Text, choice.Font, Size.Empty, TextFormatFlags.NoPadding);
        var box = single.Width - text.Width; // The box, the gap after it and the control's own padding.
        var wrapped = TextRenderer.MeasureText(choice.Text, choice.Font, new Size(width - box, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
        choice.AutoSize = false;
        SetAlignment(choice, ContentAlignment.TopLeft);
        choice.Size = new Size(width, wrapped.Height + (single.Height - text.Height));
    }

    /// <summary>
    /// <paramref name="text"/> with line breaks inside its words that are wider than <paramref name="width"/> (addresses,
    /// paths), after a separator (/ \ . - : …) where one fits, else where the line is full. Windows only wraps text at spaces,
    /// so a long address or path was cut off at the card's edge (the owner's window, 2026-12-27). Spaces still wrap as usual.
    /// </summary>
    public static string WrapLongWords(string text, Font font, int width, TextFormatFlags flags = TextFormatFlags.Default)
    {
        if (width <= 0 || TextRenderer.MeasureText(text, font, new Size(width, 0), flags | TextFormatFlags.WordBreak).Width <= width)
        {
            return text;
        }

        var words = text.Split(' ');
        for (var i = 0; i < words.Length; i++)
        {
            var word = words[i];
            if (TextRenderer.MeasureText(word, font, Size.Empty, flags).Width <= width)
            {
                continue;
            }

            var lines = new List<string>();
            var start = 0;
            while (start < word.Length)
            {
                // The longest piece that fits (at least one character), ending after a separator when one is in it.
                var end = start + 1;
                var separator = -1;
                for (var next = start + 1; next <= word.Length; next++)
                {
                    if (TextRenderer.MeasureText(word[start..next], font, Size.Empty, flags).Width > width)
                    {
                        break;
                    }

                    end = next;
                    if (word[next - 1] is '/' or '\\' or '.' or '-' or ':' or '?' or '&' or '=' or '_' or '@' or '#')
                    {
                        separator = next;
                    }
                }

                if (end < word.Length && separator > start + ((end - start) / 3))
                {
                    end = separator;
                }

                lines.Add(word[start..end]);
                start = end;
            }

            words[i] = string.Join('\n', lines);
        }

        return string.Join(' ', words);
    }

    private static void SetAlignment(ButtonBase choice, ContentAlignment alignment)
    {
        choice.TextAlign = alignment;
        switch (choice)
        {
            case CheckBox check:
                check.CheckAlign = alignment;
                break;
            case RadioButton radio:
                radio.CheckAlign = alignment;
                break;
        }
    }
}

/// <summary>Label / value rows with a status dot ("Network · Home Wi-Fi · phones can connect").</summary>
internal sealed class InfoTable : Control, IReflow
{
    private readonly BusyAnimation _busy;
    private IReadOnlyList<OverviewRow> _rows = [];
    private int[] _heights = [];
    private string[] _values = [];

    public InfoTable()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Font = Theme.Body;
        BackColor = Theme.Surface;
        Margin = Padding.Empty;
        AccessibleRole = AccessibleRole.Table;
        _busy = new BusyAnimation(this);
    }

    /// <summary>
    /// A neutral row is one still being checked (the setup's Getting ready): it shows a turning ring instead of a grey dot.
    /// Elsewhere neutral only means "for your information", so this is off by default.
    /// </summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool NeutralIsBusy { get; set; }

    /// <summary>Whether a row's ring is turning right now (tests).</summary>
    internal bool Turning => _busy.Turning;

    /// <summary>Whether a row shows the ring (tests).</summary>
    internal bool Busy => _busy.Busy;

    private int LabelWidth => LogicalToDeviceUnits(150);

    /// <summary>The narrowest the values get beside their labels; narrower, each label goes above its value.</summary>
    private int NarrowestValues => LogicalToDeviceUnits(150);

    private int DotSpace => LogicalToDeviceUnits(ShowDots ? 18 : 6);

    // Laid out by Reflow: the label above the value (a narrow window), where values start, and the values, wrapped.
    private bool _stacked;
    private int _valueX;

    private int RowPadding => LogicalToDeviceUnits(9);

    /// <summary>A status dot before each value (M1.9: details and technical lists have none).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool ShowDots { get; set; } = true;

    /// <summary>Values in a fixed-width font (fingerprints, paths).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Font? ValueFont { get; set; }

    /// <summary>The rows shown (they are painted, not labels), for tests.</summary>
    internal IReadOnlyList<OverviewRow> Rows => _rows;

    public void SetRows(IReadOnlyList<OverviewRow> rows)
    {
        _rows = rows;
        _busy.Busy = ShowDots && NeutralIsBusy && rows.Any(r => r.Tone == Tone.Neutral);
        AccessibleDescription = string.Join("; ", rows.Select(r => $"{r.Label}: {r.Value}"));
        Reflow(Width);
    }

    public void Reflow(int width)
    {
        Width = width;
        // The owner's narrow window, 2026-12-27: beside a 150-pixel label column the values had a few words' room and broke
        // mid-word into the next row. Below NarrowestValues, the label goes above its value, which then has the full width.
        _stacked = width - LabelWidth - DotSpace < NarrowestValues;
        _valueX = _stacked ? (ShowDots ? DotSpace : 0) : LabelWidth + DotSpace;
        var valueWidth = Math.Max(width - _valueX, LogicalToDeviceUnits(60));
        var labelHeight = _stacked ? TextRenderer.MeasureText("Ag", Theme.Body).Height + LogicalToDeviceUnits(2) : 0;
        _values = [.. _rows.Select(r => Layouts.WrapLongWords(r.Value, ValueFont ?? Font, valueWidth))];
        _heights = [.. _values.Select(v => labelHeight + TextRenderer.MeasureText(v, ValueFont ?? Font, new Size(valueWidth, 0), TextFormatFlags.WordBreak).Height + (2 * RowPadding))];
        Height = Math.Max(_heights.Sum(), 1);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        var y = 0;
        var dot = LogicalToDeviceUnits(8);
        var valueX = _valueX;
        var valueWidth = Math.Max(Width - valueX, LogicalToDeviceUnits(60));
        var labelHeight = _stacked ? TextRenderer.MeasureText("Ag", Theme.Body).Height + LogicalToDeviceUnits(2) : 0;
        using var line = new Pen(Theme.Border);
        for (var i = 0; i < _rows.Count && i < _heights.Length; i++)
        {
            var row = _rows[i];
            var h = _heights[i];
            TextRenderer.DrawText(g, row.Label, Theme.Body, new Rectangle(0, y + RowPadding, _stacked ? Width : LabelWidth, h), Theme.Muted, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.EndEllipsis);
            var lineHeight = TextRenderer.MeasureText("Ag", Font).Height;
            var valueTop = y + RowPadding + labelHeight;
            if (ShowDots)
            {
                var center = new PointF((_stacked ? 0 : LabelWidth) + (dot / 2f) + 2, valueTop + (lineHeight / 2f));
                if (_busy.Busy && row.Tone == Tone.Neutral)
                {
                    Theme.Spinner(g, center, LogicalToDeviceUnits(10), Theme.Accent, _busy.Frame);
                }
                else
                {
                    Theme.Dot(g, center, dot, Theme.ToneColor(row.Tone));
                }
            }

            // The same width the row was measured with, so its text never runs into the next row.
            TextRenderer.DrawText(g, i < _values.Length ? _values[i] : row.Value, ValueFont ?? Font, new Rectangle(valueX, valueTop, valueWidth, h - RowPadding - labelHeight), Theme.Text, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak);
            y += h;
            if (i < _rows.Count - 1)
            {
                g.DrawLine(line, 0, y, Width, y);
            }
        }
    }
}

/// <summary>Activity: time, a colored dot, and the text, wrapped; newest first; selectable with the keyboard.</summary>
internal sealed class ActivityList : ListBox
{
    private readonly List<ActivityEntry> _entries = [];

    public ActivityList()
    {
        DrawMode = DrawMode.OwnerDrawVariable;
        BorderStyle = BorderStyle.None;
        BackColor = Theme.Surface;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        IntegralHeight = false;
        Dock = DockStyle.Fill;
        Theme.DarkScrollbars(this);
    }

    private int TimeWidth => LogicalToDeviceUnits(70);

    public void SetEntries(IEnumerable<ActivityEntry> entries)
    {
        _entries.Clear();
        _entries.AddRange(entries.Reverse());
        Rebuild();
    }

    public void Add(ActivityEntry entry)
    {
        _entries.Insert(0, entry);
        if (_entries.Count > 200)
        {
            _entries.RemoveAt(_entries.Count - 1);
        }

        Rebuild();
    }

    private void Rebuild()
    {
        BeginUpdate();
        Items.Clear();
        foreach (var entry in _entries)
        {
            Items.Add(entry.Text); // The text also serves screen readers.
        }

        EndUpdate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (IsHandleCreated && Items.Count > 0)
        {
            Rebuild(); // Heights depend on the width.
        }
    }

    protected override void OnMeasureItem(MeasureItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _entries.Count)
        {
            return;
        }

        var width = Math.Max(ClientSize.Width - TimeWidth - LogicalToDeviceUnits(40), 100);
        e.ItemHeight = Math.Min(255, TextRenderer.MeasureText(_entries[e.Index].Text, Font, new Size(width, 0), TextFormatFlags.WordBreak).Height + LogicalToDeviceUnits(12));
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _entries.Count)
        {
            return;
        }

        var entry = _entries[e.Index];
        var selected = (e.State & DrawItemState.Selected) != 0;
        using (var background = new SolidBrush(selected ? Theme.SurfacePressed : Theme.Surface))
        {
            e.Graphics.FillRectangle(background, e.Bounds);
        }

        var pad = LogicalToDeviceUnits(6);
        var x = e.Bounds.X + LogicalToDeviceUnits(10);
        TextRenderer.DrawText(e.Graphics, entry.At.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture), Theme.Small, new Point(x, e.Bounds.Y + pad + 1), Theme.Muted);
        var lineHeight = TextRenderer.MeasureText("Ag", Font).Height;
        Theme.Dot(e.Graphics, new PointF(x + TimeWidth, e.Bounds.Y + pad + (lineHeight / 2f)), LogicalToDeviceUnits(7), Theme.ToneColor(entry.Tone));
        var textX = x + TimeWidth + LogicalToDeviceUnits(14);
        TextRenderer.DrawText(e.Graphics, entry.Text, Font, new Rectangle(textX, e.Bounds.Y + pad, e.Bounds.Right - textX - LogicalToDeviceUnits(10), e.Bounds.Height - pad), Theme.Text, TextFormatFlags.WordBreak | TextFormatFlags.Left | TextFormatFlags.Top);
        e.DrawFocusRectangle();
    }
}

/// <summary>
/// Pairing a phone (shared by the Pair page and the setup): the QR code and 8-digit code with a countdown, and a
/// request to approve or deny. Only a click here decides a request; a used code is hidden at once.
/// </summary>
internal sealed class PairingPanel : Panel, IReflow
{
    private readonly IDesktopHost _host;
    private readonly PictureBox _qr = new() { SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.White, Margin = new Padding(0, 0, 20, 0) };
    private readonly Label _code = Ui.Text(string.Empty, Theme.Code);
    private readonly Label _countdown = Ui.Muted();
    private readonly Label _how = Ui.Text("In Companion on your iPhone, tap Scan QR code and point it at this code. Or tap Enter code and type it.");
    private readonly Label _message = Ui.Text(string.Empty, color: Theme.Warning);
    private readonly FlatButton _newCode = new("New code", ButtonKind.Secondary);
    private readonly Panel _codeArea = new() { Dock = DockStyle.Top, BackColor = Color.Transparent };
    private readonly FlowLayoutPanel _codeText;
    private readonly Card _request = new() { Dock = DockStyle.Top, Visible = false, Edge = Theme.Accent };
    private readonly Label _requestTitle = Ui.Text(string.Empty, Theme.Heading);
    private readonly Label _requestText = Ui.Text();
    private readonly Label _confirmCode = Ui.Text(string.Empty, Theme.Code, Theme.Accent);
    private readonly FlatButton _approve = new("Approve", ButtonKind.Primary);
    private readonly FlatButton _deny = new("Deny", ButtonKind.Secondary);
    private readonly System.Windows.Forms.Timer _clock = new() { Interval = 1000 };
    private PairingCode? _shown;
    private PairingAttempt? _request0;

    public PairingPanel(IDesktopHost host)
    {
        _host = host;
        BackColor = Theme.Background;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Dock = DockStyle.Top;

        _code.Tag = "nowrap";
        _code.Margin = new Padding(0, 4, 0, 0);
        _codeText = Ui.Stack(_how, _code, _countdown, Ui.Row(_newCode), _message);
        _codeText.Location = Point.Empty;
        _codeArea.Controls.Add(_qr);
        _codeArea.Controls.Add(_codeText);
        _newCode.Click += (_, _) => NewCode();

        var question = Ui.Muted("Approve only if your iPhone shows this code:");
        question.Margin = new Padding(0, 6, 0, 0);
        var requestStack = Ui.Stack(_requestTitle, _requestText, question, _confirmCode, Ui.Row(_approve, _deny));
        requestStack.Dock = DockStyle.Top;
        _request.AutoSize = true;
        _request.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        _request.Controls.Add(requestStack);
        _approve.Click += (_, _) => Decide(approve: true);
        _deny.Click += (_, _) => Decide(approve: false);

        Controls.Add(_codeArea);
        Controls.Add(_request);
        _clock.Tick += (_, _) => UpdateCountdown();
        Clear("Choose New code to show a pairing code.");
    }

    /// <summary>A request was approved and its phone is now trusted (the setup moves on).</summary>
    public event Action<PairingAttempt>? Approved;

    public bool HasRequest => _request0 is not null;

    public void Reflow(int width)
    {
        Width = width;
        var qrSize = Math.Min(LogicalToDeviceUnits(200), Math.Max(width / 3, LogicalToDeviceUnits(140)));
        _qr.Size = new Size(qrSize, qrSize);
        _qr.Location = Point.Empty;
        // Beside the QR code when the words and the whole code fit there, else under it: on a narrow window the code was cut
        // off after its first four digits (the owner's window, 2026-12-27).
        var beside = width - qrSize - LogicalToDeviceUnits(22);
        var under = _qr.Visible && beside < Math.Max(LogicalToDeviceUnits(230), _code.PreferredSize.Width + LogicalToDeviceUnits(8));
        var textX = _qr.Visible && !under ? qrSize + LogicalToDeviceUnits(22) : 0;
        var textY = under ? qrSize + LogicalToDeviceUnits(16) : 0;
        _codeText.Location = new Point(textX, textY);
        Layouts.Reflow(_codeText, width - textX);
        _codeArea.Height = (under ? textY + _codeText.PreferredSize.Height : Math.Max(_qr.Visible ? qrSize : 0, _codeText.PreferredSize.Height)) + LogicalToDeviceUnits(4);
        Layouts.Reflow(_request, width);
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        _clock.Enabled = Visible && _shown is not null; // No timer while hidden.
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _clock.Dispose();
            _qr.Image?.Dispose();
        }

        base.Dispose(disposing);
    }

    /// <summary>Shows a new single-use code (the previous one stops working).</summary>
    public void NewCode()
    {
        if (_host.Status.Phase != HostPhase.Running)
        {
            Clear("Companion isn't running, so phones can't pair right now.");
            return;
        }

        switch (_host.NewPairingCode(out var code))
        {
            case PairingCodeProblem.Paused:
                Clear("Pairing is paused: trusted devices couldn't be saved. Companion keeps retrying (see Activity).");
                return;
            case PairingCodeProblem.DeviceLimit:
                Clear($"This PC already trusts {_host.DeviceCapacity} phones, the most it allows. Revoke one under Devices, then choose New code.");
                return;
        }

        _shown = code!;
        _qr.Image?.Dispose();
        using (var generator = new QRCodeGenerator())
        using (var data = generator.CreateQrCode(code!.Link.AbsoluteUri, QRCodeGenerator.ECCLevel.M))
        {
            var png = new PngByteQRCode(data).GetGraphic(8, [0, 0, 0], [255, 255, 255], drawQuietZones: true);
            _qr.Image = Image.FromStream(new MemoryStream(png));
        }

        _qr.Visible = _how.Visible = true;
        _code.Text = $"{code.TypedCode[..4]} {code.TypedCode[4..]}";
        _code.AccessibleName = $"Pairing code {string.Join(' ', code.TypedCode.ToCharArray())}";
        _code.Visible = _countdown.Visible = true;
        _newCode.Text = "New code";
        _message.Text = string.Empty;
        _message.Visible = false;
        UpdateCountdown();
        _clock.Enabled = Visible;
        Reflow(Width);
    }

    public void OnRequested(PairingAttempt attempt)
    {
        // The code is used up by this request: hide it, so nobody else scans it meanwhile.
        Clear("The code was used. Decide the request above.");
        ShowRequest(attempt);
    }

    public void OnDecided(PairingAttempt attempt, PairingDecision decision)
    {
        ShowMessage(TrayPresenter.DescribeDecision(attempt, decision), decision == PairingDecision.Approved ? Theme.Good : Theme.Warning);
        if (ReferenceEquals(_request0, attempt))
        {
            ShowRequest(_host.PendingPairings.FirstOrDefault());
        }

        if (decision == PairingDecision.Approved)
        {
            Approved?.Invoke(attempt);
        }
    }

    public void ShowMessage(string text, Color? color = null)
    {
        _message.Text = text;
        _message.ForeColor = color ?? Theme.Warning;
        _message.Visible = text.Length > 0;
        Reflow(Width);
    }

    private void ShowRequest(PairingAttempt? attempt)
    {
        _request0 = attempt is { IsPending: true } ? attempt : null;
        _request.Visible = _request0 is not null;
        if (_request0 is { } request)
        {
            _requestTitle.Text = $"“{request.DeviceName}” wants to pair";
            _requestText.Text = $"From {request.RemoteAddress} · {(request.Method == PairingMethod.TypedCode ? "typed the code" : "scanned the QR code")}" +
                (request.Replaces is { } old ? $" · replaces its earlier entry “{old.Name}”" : string.Empty);
            _confirmCode.Text = $"{request.ConfirmationCode[..3]} {request.ConfirmationCode[3..]}";
            _approve.Enabled = _deny.Enabled = true;
        }

        Reflow(Width);
    }

    private void Decide(bool approve)
    {
        if (_request0 is not { } attempt)
        {
            return;
        }

        _approve.Enabled = _deny.Enabled = false;
        if (!_host.Decide(attempt, approve))
        {
            ShowMessage("That request was already decided (it timed out or the phone left).");
            ShowRequest(_host.PendingPairings.FirstOrDefault());
        }
    }

    private void Clear(string message)
    {
        _shown = null;
        _clock.Enabled = false;
        _qr.Image?.Dispose();
        _qr.Image = null;
        _qr.Visible = _how.Visible = false;
        _code.Text = string.Empty;
        _code.Visible = _countdown.Visible = false;
        _newCode.Text = "Show a code";
        ShowMessage(message, Theme.Muted);
    }

    private void UpdateCountdown()
    {
        if (_shown is not { } code)
        {
            return;
        }

        var left = code.ExpiresAt - DateTimeOffset.UtcNow;
        if (left <= TimeSpan.Zero)
        {
            Clear("The code expired. Choose New code.");
            return;
        }

        _countdown.Text = $"Works once · expires in {(int)left.TotalMinutes}:{left.Seconds:00}";
    }
}

/// <summary>
/// A page of the window: a title and a scrolling column of cards. Children are stacked top to bottom in the order
/// they are added; text wraps to the window's width.
/// </summary>
internal abstract class Page : Panel
{
    private readonly Panel _body = new() { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Background };
    private readonly Label _title;

    protected Page(string title)
    {
        BackColor = Theme.Background;
        Dock = DockStyle.Fill;
        _title = Ui.Text(title, Theme.Title);
        _title.Margin = new Padding(0);
        _body.Padding = new Padding(LogicalToDeviceUnits(28), LogicalToDeviceUnits(22), LogicalToDeviceUnits(28), LogicalToDeviceUnits(22));
        Controls.Add(_body);
        Theme.DarkScrollbars(_body);
        Add(_title, gap: 14);
        _body.Resize += (_, _) => ReflowAll();
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Title
    {
        get => _title.Text;
        set => _title.Text = value;
    }

    /// <summary>The page shows fresh data (called when it is shown and when the host changes).</summary>
    public abstract void Refresh(IDesktopHost host);

    /// <summary>The owner left the page (another page, or the window hidden): stop anything it offered (M1.9).</summary>
    public virtual void LeavePage()
    {
    }

    /// <summary>Adds a control below the previous ones, with a gap after it.</summary>
    protected T Add<T>(T control, int gap = 12)
        where T : Control
    {
        control.Dock = DockStyle.Top;
        _body.Controls.Add(control);
        control.BringToFront(); // Docked last, so it sits below everything added before.
        if (gap > 0)
        {
            var spacer = new Panel { Height = LogicalToDeviceUnits(gap), Dock = DockStyle.Top, BackColor = Color.Transparent };
            _body.Controls.Add(spacer);
            spacer.BringToFront();
        }

        return control;
    }

    /// <summary>A bar docked under the scrolling body (the setup's Back and Continue).</summary>
    protected void AddFooter(Control footer)
    {
        Controls.Add(footer);
        _body.BringToFront(); // The filling body is docked last, so the footer keeps its place.
    }

    /// <summary>Removes everything below the title (pages rebuilt from data, like Devices).</summary>
    protected void ClearBody()
    {
        foreach (var control in _body.Controls.Cast<Control>().Where(c => c != _title).ToList())
        {
            _body.Controls.Remove(control);
            control.Dispose();
        }
    }

    protected void ReflowAll()
    {
        var width = _body.ClientSize.Width - _body.Padding.Horizontal - (_body.VerticalScroll.Visible ? 0 : 0);
        _body.SuspendLayout();
        foreach (Control control in _body.Controls)
        {
            Layouts.Reflow(control, width);
        }

        _body.ResumeLayout(true);
    }
}

/// <summary>
/// M2.4: what the window shows while files are dragged over it: the whole window is the place to drop them, and they go to
/// the iPhone. Drawn, not laid out: it appears and goes with the drag.
/// </summary>
internal sealed class DropArea : Panel
{
    public const string Title = "Drop to send to your iPhone";

    public const string Detail = "Photos, videos and files wait here until Companion is open on it.";

    public DropArea()
    {
        BackColor = Theme.Background;
        DoubleBuffered = true;
        AccessibleName = Title;
        AccessibleRole = AccessibleRole.Grouping;
    }

    protected override void OnResize(EventArgs eventargs)
    {
        base.OnResize(eventargs);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var margin = LogicalToDeviceUnits(18);
        var frame = new Rectangle(margin, margin, Math.Max(0, Width - 2 * margin), Math.Max(0, Height - 2 * margin));
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using (var pen = new Pen(Theme.Accent, LogicalToDeviceUnits(2)) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash })
        {
            e.Graphics.DrawRectangle(pen, frame);
        }

        var middle = frame.Top + frame.Height / 2;
        var titleHeight = TextRenderer.MeasureText(Title, Theme.Heading).Height;
        TextRenderer.DrawText(e.Graphics, Title, Theme.Heading, new Rectangle(frame.Left, middle - titleHeight, frame.Width, titleHeight), Theme.Text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.Bottom | TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(e.Graphics, Detail, Theme.Body, new Rectangle(frame.Left + margin, middle + LogicalToDeviceUnits(6), Math.Max(0, frame.Width - 2 * margin), titleHeight * 2), Theme.Muted,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak);
    }
}
