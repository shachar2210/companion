using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;
using Companion.Core.Buttons;
using Companion.Core.Keyboard;
using DeckKind = Companion.Core.Buttons.ButtonKind;

namespace Companion.Desktop;

/// <summary>The colors a button can have, as the iPhone draws them (a gradient from light to deep).</summary>
internal static class DeckColors
{
    public static (Color Light, Color Deep) Of(string color) => color switch
    {
        ButtonsProtocol.Colors.Blue => (Color.FromArgb(0x5B, 0x8C, 0xFF), Color.FromArgb(0x33, 0x5B, 0xE6)),
        ButtonsProtocol.Colors.Purple => (Color.FromArgb(0xA6, 0x7C, 0xFF), Color.FromArgb(0x6D, 0x47, 0xE8)),
        ButtonsProtocol.Colors.Pink => (Color.FromArgb(0xFF, 0x7E, 0xB6), Color.FromArgb(0xE0, 0x44, 0x8A)),
        ButtonsProtocol.Colors.Red => (Color.FromArgb(0xFF, 0x7A, 0x6B), Color.FromArgb(0xE0, 0x44, 0x3A)),
        ButtonsProtocol.Colors.Orange => (Color.FromArgb(0xFF, 0xA2, 0x4D), Color.FromArgb(0xEF, 0x6D, 0x1F)),
        ButtonsProtocol.Colors.Yellow => (Color.FromArgb(0xFF, 0xD2, 0x4D), Color.FromArgb(0xF0, 0xA7, 0x1A)),
        ButtonsProtocol.Colors.Green => (Color.FromArgb(0x4F, 0xD6, 0x8B), Color.FromArgb(0x1F, 0xA3, 0x5C)),
        ButtonsProtocol.Colors.Teal => (Color.FromArgb(0x45, 0xD1, 0xD1), Color.FromArgb(0x15, 0x97, 0xA8)),
        _ => (Color.FromArgb(0x8A, 0x93, 0xA6), Color.FromArgb(0x5D, 0x65, 0x77)),
    };

    public static string Name(string color) => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(color);
}

/// <summary>Words for the Buttons page and its editor.</summary>
internal static class DeckWords
{
    public static string Kind(DeckKind kind) => kind switch
    {
        DeckKind.App => "Open an app or file",
        DeckKind.Folder => "Open a folder",
        DeckKind.Website => "Open a website",
        DeckKind.Text => "Type text",
        _ => "Press keys",
    };

    public static string Short(DeckKind kind) => kind switch
    {
        DeckKind.App => "App or file",
        DeckKind.Folder => "Folder",
        DeckKind.Website => "Website",
        DeckKind.Text => "Text",
        _ => "Keys",
    };

    /// <summary>What a button does, in a few words (its tooltip on the page; never shown on the iPhone).</summary>
    public static string Describe(ButtonDefinition button) => button.Kind switch
    {
        DeckKind.App => $"Opens {Path.GetFileName(button.Path)}",
        DeckKind.Folder => $"Opens the folder {Path.GetFileName(Path.TrimEndingDirectorySeparator(button.Path ?? string.Empty))}",
        DeckKind.Website => $"Opens {(Uri.TryCreate(button.Url, UriKind.Absolute, out var uri) ? uri.Host : button.Url)}",
        DeckKind.Text => $"Types {button.Text?.Length ?? 0} characters",
        _ => $"Presses {KeyNames.Of(button.Chords ?? [])}",
    };

    /// <summary>A name for a new button from what it does: the app's or folder's name, the site's, or the keys.</summary>
    public static string SuggestLabel(DeckKind kind, string? path, string? url, IReadOnlyList<KeyChord> chords, string? text)
    {
        var name = kind switch
        {
            DeckKind.App => Path.GetFileNameWithoutExtension(path ?? string.Empty),
            DeckKind.Folder => Path.GetFileName(Path.TrimEndingDirectorySeparator(path ?? string.Empty)) is { Length: > 0 } folder ? folder : path,
            DeckKind.Website => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? SiteName(uri.Host) : null,
            DeckKind.Text => text?.Split('\n', 2)[0].Trim(),
            _ => chords.Count > 0 ? KeyNames.Of(chords) : null,
        };
        name = (name ?? string.Empty).Trim();
        return name.Length <= ButtonsProtocol.MaxLabelLength ? name : name[..(ButtonsProtocol.MaxLabelLength - 1)].TrimEnd() + "…";
    }

    private static string SiteName(string host)
    {
        var parts = host.Split('.', StringSplitOptions.RemoveEmptyEntries).Where(p => p is not ("www" or "m")).ToArray();
        var main = parts.Length >= 2 ? parts[^2] : parts.FirstOrDefault() ?? host;
        return main.Length == 0 ? host : char.ToUpperInvariant(main[0]) + main[1..];
    }

    /// <summary>Emoji that suit buttons, offered in the editor (any other can be typed or pasted, Win+.).</summary>
    public static IReadOnlyList<string> Suggestions { get; } =
        ["🚀", "💻", "📁", "🌐", "🎵", "🎧", "🎮", "📧", "💬", "📅", "📝", "✍️", "🎙️", "📷", "✂️", "📊", "🔒", "⚡", "⭐", "🏠"];

    /// <summary>Buttons to start with: a folder, the snipping tool, Task Manager, and a website.</summary>
    public static IReadOnlyList<ButtonDefinition> Examples()
    {
        var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        return
        [
            new(ButtonRules.NewId(), "Downloads", DeckKind.Folder, ButtonsProtocol.Colors.Yellow, Path: downloads, Emoji: "📁"),
            new(ButtonRules.NewId(), "Screenshot", DeckKind.Keys, ButtonsProtocol.Colors.Pink, Chords: [new KeyChord(Modifiers.Win | Modifiers.Shift, Key.KeyS)], Emoji: "✂️"),
            new(ButtonRules.NewId(), "Task Manager", DeckKind.Keys, ButtonsProtocol.Colors.Orange, Chords: [new KeyChord(Modifiers.Ctrl | Modifiers.Shift, Key.Escape)], Emoji: "📊"),
            new(ButtonRules.NewId(), "Emoji", DeckKind.Keys, ButtonsProtocol.Colors.Purple, Chords: [new KeyChord(Modifiers.Win, Key.Period)], Emoji: "😀"),
        ];
    }
}

/// <summary>
/// One of the owner's buttons, drawn as the iPhone shows it (a colored tile, its emoji or the app's icon, its name). Still a
/// real <see cref="Button"/>: Tab, Enter, Space and screen readers work. A click opens the editor.
/// </summary>
internal sealed class ButtonTile : Button
{
    private readonly Image? _icon;
    private bool _hover;

    public ButtonTile(ButtonDefinition? button, Image? icon)
    {
        Definition = button;
        _icon = icon;
        Size = new Size(LogicalToDeviceUnits(116), LogicalToDeviceUnits(104));
        Margin = new Padding(0, 0, LogicalToDeviceUnits(10), LogicalToDeviceUnits(10));
        Cursor = Cursors.Hand;
        Text = button?.Label ?? "Add a button";
        AccessibleName = button is null ? "Add a button" : $"{button.Label}: {DeckWords.Describe(button)}. Click to change it.";
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
    }

    /// <summary>The button it shows; null for the tile that adds one.</summary>
    public ButtonDefinition? Definition { get; }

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
        var g = pevent.Graphics;
        g.Clear(Theme.BackOf(Parent));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        DrawTile(g, new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Definition, _icon, _hover, this);
        if (Focused && ShowFocusCues)
        {
            using var path = Theme.RoundedRectangle(RectangleF.Inflate(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), -3, -3), LogicalToDeviceUnits(14));
            using var pen = new Pen(Color.White, LogicalToDeviceUnits(2));
            g.DrawPath(pen, path);
        }
    }

    /// <summary>Draws a tile (also the editor's preview); a null button draws the "add" tile.</summary>
    public static void DrawTile(Graphics g, RectangleF bounds, ButtonDefinition? button, Image? icon, bool hover, Control scale)
    {
        var radius = scale.LogicalToDeviceUnits(18);
        using var shape = Theme.RoundedRectangle(bounds, radius);
        if (button is null)
        {
            using (var fill = new SolidBrush(hover ? Theme.SurfaceRaised : Theme.Surface))
            {
                g.FillPath(fill, shape);
            }

            using (var dashed = new Pen(Theme.Border, scale.LogicalToDeviceUnits(2)) { DashStyle = DashStyle.Dash })
            {
                g.DrawPath(dashed, shape);
            }

            var plus = new RectangleF(bounds.X, bounds.Y + (bounds.Height * 0.16f), bounds.Width, bounds.Height * 0.4f);
            using var plusFont = new Font(Theme.Body.FontFamily, scale.LogicalToDeviceUnits(20), FontStyle.Regular, GraphicsUnit.Pixel);
            TextRenderer.DrawText(g, "+", plusFont, Rectangle.Round(plus), Theme.Accent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            var label = new RectangleF(bounds.X + 6, bounds.Y + (bounds.Height * 0.58f), bounds.Width - 12, bounds.Height * 0.3f);
            TextRenderer.DrawText(g, "Add a button", Theme.Small, Rectangle.Round(label), Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak);
            return;
        }

        var (light, deep) = DeckColors.Of(button.Color);
        if (hover)
        {
            (light, deep) = (ControlPaint.Light(light, 0.15f), ControlPaint.Light(deep, 0.1f));
        }

        using (var gradient = new LinearGradientBrush(bounds, light, deep, 60f))
        {
            g.FillPath(gradient, shape);
        }

        var iconSize = scale.LogicalToDeviceUnits(38);
        var hasHint = button.Kind == DeckKind.Keys && button.Chords is { Count: > 0 };
        var top = bounds.Y + scale.LogicalToDeviceUnits(hasHint ? 12 : 16);
        var iconBox = new RectangleF(bounds.X + ((bounds.Width - iconSize) / 2), top, iconSize, iconSize);
        if (button.Emoji is null && icon is not null)
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(icon, iconBox);
        }
        else
        {
            // Windows draws emoji in one color here; the iPhone shows them in full color.
            using var emojiFont = new Font("Segoe UI Emoji", scale.LogicalToDeviceUnits(22), FontStyle.Regular, GraphicsUnit.Pixel);
            TextRenderer.DrawText(g, button.Emoji ?? ButtonRules.DefaultEmoji(button.Kind), emojiFont, Rectangle.Round(RectangleF.Inflate(iconBox, 8, 4)), Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        var text = new Rectangle((int)bounds.X + 6, (int)(iconBox.Bottom + scale.LogicalToDeviceUnits(6)), (int)bounds.Width - 12, scale.LogicalToDeviceUnits(hasHint ? 20 : 36));
        using var strong = new Font(Theme.Strong.FontFamily, Theme.Small.Size, FontStyle.Bold);
        TextRenderer.DrawText(g, button.Label, strong, text, Color.White,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        if (hasHint)
        {
            var hint = new Rectangle(text.X, text.Bottom, text.Width, scale.LogicalToDeviceUnits(16));
            using var small = new Font(Theme.Small.FontFamily, Theme.Small.Size * 0.88f);
            TextRenderer.DrawText(g, KeyNames.Of(button.Chords!), small, hint, Color.FromArgb(225, Color.White),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }
    }
}

/// <summary>
/// Buttons (M2.5): the owner's own buttons for the iPhone, made here and nowhere else. The page shows them as the iPhone does;
/// a click opens the editor (change, move, remove); the last tile adds one. Up to <see cref="ButtonsProtocol.MaxButtons"/>.
/// </summary>
internal sealed class ButtonsPage : Page
{
    private readonly IDesktopHost _host;
    private readonly IWin32Window _owner;
    private readonly IDialogs _dialogs;
    private string _note = string.Empty;
    private Tone _noteTone;

    public ButtonsPage(IDesktopHost host, IWin32Window owner, IDialogs dialogs)
        : base("Buttons")
    {
        _host = host;
        _owner = owner;
        _dialogs = dialogs;
    }

    /// <summary>Tests: the editor a click opens, instead of showing a dialog (null: the real one).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<ButtonEditor, DialogResult>? ShowEditor { get; set; }

    public override void Refresh(IDesktopHost host)
    {
        SuspendLayout();
        ClearBody();
        var buttons = host.Buttons;
        Add(Ui.Text("Big buttons for your iPhone, in Actions › Buttons: open an app, a folder or a website, type text you use often, or press a shortcut.", color: Theme.Muted), gap: 12);
        if (_note.Length > 0)
        {
            var note = Ui.CardOf(Ui.Text(_note));
            note.Edge = Theme.ToneColor(_noteTone);
            Add(note, gap: 10);
        }

        if (buttons.Count == 0)
        {
            var add = new FlatButton("Add a button", ButtonKind.Primary);
            add.Click += (_, _) => Edit(null);
            var examples = new FlatButton("Add some examples");
            examples.Click += (_, _) => Save([.. DeckWords.Examples()], "Added four examples: change or remove them as you like.");
            Add(Ui.CardOf(
                Ui.Text("No buttons yet", Theme.Heading),
                Ui.Text("Each one shows on your iPhone as a big tile. Pressing it there does it here, on the app in front.", color: Theme.Muted),
                Ui.Row(add, examples)));
        }
        else
        {
            var grid = Ui.Row();
            grid.Margin = Padding.Empty;
            foreach (var button in buttons)
            {
                var icon = button.Emoji is null && button.Kind is DeckKind.App or DeckKind.Folder && button.Path is { } path ? host.ButtonIcon(button.Kind, path) : null;
                var tile = new ButtonTile(button, icon);
                var target = button;
                tile.Click += (_, _) => Edit(target);
                grid.Controls.Add(tile);
            }

            if (buttons.Count < ButtonsProtocol.MaxButtons)
            {
                var add = new ButtonTile(null, null);
                add.Click += (_, _) => Edit(null);
                grid.Controls.Add(add);
            }

            Add(grid, gap: 6);
            Add(Ui.Muted($"{buttons.Count} of {ButtonsProtocol.MaxButtons}. Click a button to change, move or remove it. They work while Companion on the iPhone is connected."));
        }

        ResumeLayout(true);
        ReflowAll();
    }

    private void Edit(ButtonDefinition? button)
    {
        var buttons = _host.Buttons;
        var index = button is null ? -1 : buttons.ToList().FindIndex(b => b.Id == button.Id);
        using var editor = new ButtonEditor(_host, button, index, buttons.Count);
        var result = ShowEditor?.Invoke(editor) ?? editor.ShowDialog(_owner);
        var list = buttons.ToList();
        switch (result)
        {
            case DialogResult.OK when editor.Result is { } saved:
                if (index >= 0)
                {
                    list[index] = saved;
                }
                else
                {
                    list.Add(saved);
                }

                if (editor.MoveBy is { } move && index >= 0)
                {
                    var to = Math.Clamp(index + move, 0, list.Count - 1);
                    list.RemoveAt(index);
                    list.Insert(to, saved);
                }

                Save(list, null);
                break;
            case DialogResult.Abort when index >= 0:
                if (_dialogs.Confirm("Remove this button?", $"“{buttons[index].Label}” goes from your iPhone too.", "Remove"))
                {
                    list.RemoveAt(index);
                    Save(list, $"Removed “{buttons[index].Label}”.");
                }

                break;
        }
    }

    private void Save(IReadOnlyList<ButtonDefinition> buttons, string? done)
    {
        var problem = _host.SaveButtons(buttons);
        (_note, _noteTone) = problem is null ? (done ?? string.Empty, Tone.Good) : (problem, Tone.Bad);
        Refresh(_host);
    }
}

/// <summary>
/// Makes or changes one button: what it does (and the app, folder, site, text or keys), its name, icon and color, with a live
/// preview of the tile. Everything is checked against <see cref="ButtonRules"/> before Save is allowed to close it.
/// </summary>
internal sealed class ButtonEditor : Form
{
    private readonly IDesktopHost _host;
    private readonly ButtonDefinition? _original;
    private readonly Panel _preview = new() { BackColor = Theme.Background };
    private readonly TextBox _label = Field(ButtonsProtocol.MaxLabelLength);
    private readonly TextBox _emoji = Field(ButtonsProtocol.MaxEmojiLength);
    private readonly CheckBox _ownIcon = new() { Text = "Use the app's own icon", AutoSize = true, Font = Theme.Body, ForeColor = Theme.Text, Margin = new Padding(0, 4, 0, 0) };
    private readonly TextBox _url = Field(ButtonsProtocol.MaxTargetLength);
    private readonly TextBox _text = Field(ButtonsProtocol.MaxTextLength);
    private readonly Label _path = Ui.Text(string.Empty, color: Theme.Muted);
    private readonly Label _keys = Ui.Text(string.Empty, Theme.Strong);
    private readonly Label _problem = Ui.Text(string.Empty, color: Theme.Bad);
    private readonly Dictionary<DeckKind, RadioButton> _kinds = [];
    private readonly Dictionary<string, RadioButton> _colors = [];
    private readonly Dictionary<Modifiers, CheckBox> _modifiers = [];
    private readonly ComboBox _key = new() { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, BackColor = Theme.SurfacePressed, ForeColor = Theme.Text, Font = Theme.Body, Width = 160 };
    private readonly FlowLayoutPanel _kindPanel = Ui.Stack();
    private readonly List<KeyChord> _chords = [];
    private DeckKind _kind;
    private string? _target;
    private bool _labelEdited;
    private bool _updating;

    public ButtonEditor(IDesktopHost host, ButtonDefinition? button, int index, int count)
    {
        _host = host;
        _original = button;
        Text = button is null ? "New button" : "Change button";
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
        Padding = new Padding(20, 16, 20, 14);

        _kind = button?.Kind ?? DeckKind.App;
        _target = button?.Kind == DeckKind.Website ? button.Url : button?.Path;
        _chords.AddRange(button?.Chords ?? []);
        _labelEdited = button is not null;

        // What it does.
        var kinds = Ui.Row();
        foreach (var kind in Enum.GetValues<DeckKind>())
        {
            var choice = Chip(DeckWords.Short(kind));
            choice.Checked = kind == _kind;
            choice.CheckedChanged += (_, _) =>
            {
                if (choice.Checked && !_updating)
                {
                    _kind = kind;
                    _target = null;
                    ShowKind();
                    Changed();
                }
            };
            _kinds[kind] = choice;
            kinds.Controls.Add(choice);
        }

        // Name, icon, color.
        _label.Text = button?.Label ?? string.Empty;
        _label.TextChanged += (_, _) =>
        {
            if (!_updating)
            {
                _labelEdited = _label.Text.Length > 0; // Cleared: the name follows what the button does again.
            }

            Changed();
        };
        _emoji.Text = button?.Emoji ?? string.Empty;
        _emoji.Width = LogicalToDeviceUnits(80);
        _emoji.Font = new Font("Segoe UI Emoji", Theme.Body.Size * 1.2f);
        _emoji.TextChanged += (_, _) =>
        {
            if (!_updating && _emoji.Text.Length > 0)
            {
                _ownIcon.Checked = false;
            }

            Changed();
        };
        _ownIcon.Checked = button is { Emoji: null, Kind: DeckKind.App or DeckKind.Folder };
        _ownIcon.CheckedChanged += (_, _) =>
        {
            if (_ownIcon.Checked)
            {
                _emoji.Text = string.Empty;
            }

            Changed();
        };
        var suggestions = Ui.Row();
        suggestions.Margin = new Padding(0, 4, 0, 0);
        suggestions.MaximumSize = new Size(LogicalToDeviceUnits(330), 0); // Two rows of ten.
        foreach (var emoji in DeckWords.Suggestions)
        {
            var pick = new EmojiPick(emoji);
            pick.Click += (_, _) => _emoji.Text = emoji;
            suggestions.Controls.Add(pick);
        }

        var colors = Ui.Row();
        foreach (var color in ButtonsProtocol.Colors.All)
        {
            var swatch = new Swatch(color) { Checked = color == (button?.Color ?? ButtonRules.DefaultColor(_kind)) };
            swatch.CheckedChanged += (_, _) => Changed();
            _colors[color] = swatch;
            colors.Controls.Add(swatch);
        }

        _preview.Size = new Size(LogicalToDeviceUnits(116), LogicalToDeviceUnits(104));
        _preview.Margin = new Padding(0, 0, LogicalToDeviceUnits(18), 0);
        _preview.Paint += (_, e) =>
        {
            e.Graphics.Clear(Theme.Background);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            ButtonTile.DrawTile(e.Graphics, new RectangleF(0.5f, 0.5f, _preview.Width - 1.5f, _preview.Height - 1.5f), Draft(), PreviewIcon(), hover: false, this);
        };

        // The kind's own fields.
        _url.Width = _text.Width = LogicalToDeviceUnits(380);
        _url.PlaceholderText = "https://";
        _url.TextChanged += (_, _) =>
        {
            _target = _url.Text.Trim();
            Changed();
        };
        _text.Multiline = true;
        _text.AcceptsReturn = true;
        _text.ScrollBars = ScrollBars.Vertical;
        _text.Height = LogicalToDeviceUnits(84);
        _text.Text = button?.Kind == DeckKind.Text ? button.Text?.Replace("\n", "\r\n", StringComparison.Ordinal) : string.Empty;
        _text.TextChanged += (_, _) => Changed();
        foreach (var modifier in (Modifiers[])[Modifiers.Win, Modifiers.Ctrl, Modifiers.Alt, Modifiers.Shift])
        {
            var toggle = new CheckBox { Text = modifier.ToString(), Appearance = Appearance.Button, AutoSize = false, Size = new Size(LogicalToDeviceUnits(56), LogicalToDeviceUnits(30)), TextAlign = ContentAlignment.MiddleCenter, FlatStyle = FlatStyle.Flat, Font = Theme.Strong, ForeColor = Theme.Text, BackColor = Theme.Surface, Margin = new Padding(0, 0, 6, 0), Cursor = Cursors.Hand };
            toggle.FlatAppearance.BorderColor = Theme.Border;
            toggle.FlatAppearance.CheckedBackColor = Theme.Accent;
            toggle.CheckedChanged += (_, _) => toggle.ForeColor = toggle.Checked ? Theme.AccentText : Theme.Text;
            _modifiers[modifier] = toggle;
        }

        _key.Items.Add(new KeyChoice(null));
        foreach (var key in Enum.GetValues<Key>())
        {
            _key.Items.Add(new KeyChoice(key));
        }

        _key.SelectedIndex = 0;
        _key.KeyDown += (_, e) =>
        {
            // Pressing a key picks it (and the modifiers held with it), like recording a shortcut.
            if (FromWinForms(e.KeyCode) is { } pressed)
            {
                _key.SelectedItem = _key.Items.Cast<KeyChoice>().First(c => c.Key == pressed);
                _modifiers[Modifiers.Ctrl].Checked = e.Control;
                _modifiers[Modifiers.Alt].Checked = e.Alt;
                _modifiers[Modifiers.Shift].Checked = e.Shift;
                e.SuppressKeyPress = e.Handled = true;
            }
        };

        var heading = Ui.Text(button is null ? "New button" : "Change button", Theme.Heading);
        var header = Ui.Row(_preview, Ui.Stack(
            Ui.Text("Name", Theme.Strong), _label,
            Ui.Text("Icon", Theme.Strong), Ui.Row(_emoji, _ownIcon), suggestions));
        header.Margin = new Padding(0, 8, 0, 10);
        _label.Width = LogicalToDeviceUnits(300);

        var save = new FlatButton("Save", ButtonKind.Primary);
        save.Click += (_, _) => TrySave();
        var cancel = new FlatButton("Cancel") { DialogResult = DialogResult.Cancel };
        var footer = Ui.Row(save, cancel);
        if (button is not null)
        {
            var remove = new FlatButton("Remove…", ButtonKind.Danger) { DialogResult = DialogResult.Abort };
            var left = new FlatButton("Move left") { Enabled = index > 0 };
            left.Click += (_, _) => MoveAndSave(-1);
            var right = new FlatButton("Move right") { Enabled = index >= 0 && index < count - 1 };
            right.Click += (_, _) => MoveAndSave(1);
            footer.Controls.AddRange([left, right, remove]);
        }

        CancelButton = cancel;
        var content = Ui.Stack(
            heading,
            header,
            Ui.Text("What it does", Theme.Strong), kinds,
            _kindPanel,
            Ui.Text("Color", Theme.Strong), colors,
            _problem,
            footer);
        content.Location = new Point(LogicalToDeviceUnits(22), LogicalToDeviceUnits(14)); // An auto-sized form doesn't place its child by its padding.
        Controls.Add(content);
        ShowKind();
        _updating = false;
        Changed();
    }

    /// <summary>The button the owner saved (null until Save worked).</summary>
    public ButtonDefinition? Result { get; private set; }

    /// <summary>Moved one place left (-1) or right (+1) on Save.</summary>
    public int? MoveBy { get; private set; }

    /// <summary>Tests: fills and saves without showing the dialog.</summary>
    internal void Set(DeckKind kind, string? target = null, string? text = null, IReadOnlyList<KeyChord>? chords = null, string? label = null, string? emoji = null, string? color = null)
    {
        _kinds[kind].Checked = true;
        _kind = kind;
        ShowKind();
        _target = target;
        if (kind == DeckKind.Website)
        {
            _url.Text = target ?? string.Empty;
        }

        _text.Text = text ?? string.Empty;
        _chords.Clear();
        _chords.AddRange(chords ?? []);
        if (label is not null)
        {
            _label.Text = label;
            _labelEdited = true;
        }

        _emoji.Text = emoji ?? string.Empty;
        if (color is not null)
        {
            _colors[color].Checked = true;
        }

        ShowKind();
        Changed();
    }

    internal string Problem => _problem.Text;

    internal bool TrySave()
    {
        var draft = Draft();
        if (ButtonRules.Problem(draft) is { } problem)
        {
            _problem.Text = problem;
            return false;
        }

        Result = draft;
        DialogResult = DialogResult.OK;
        return true;
    }

    private void MoveAndSave(int by)
    {
        MoveBy = by;
        TrySave();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyTitleBar(this);
    }

    /// <summary>The button as the fields describe it now.</summary>
    private ButtonDefinition Draft()
    {
        var label = _label.Text.Trim();
        if (label.Length == 0)
        {
            label = DeckWords.SuggestLabel(_kind, _target, _target, _chords, _text.Text);
        }

        var emoji = _emoji.Text.Trim() is { Length: > 0 } chosen ? chosen : (_ownIcon.Checked && _kind is DeckKind.App or DeckKind.Folder ? null : ButtonRules.DefaultEmoji(_kind));
        var color = _colors.FirstOrDefault(c => c.Value.Checked).Key ?? ButtonRules.DefaultColor(_kind);
        return new ButtonDefinition(
            _original?.Id ?? _newId,
            label,
            _kind,
            color,
            Path: _kind is DeckKind.App or DeckKind.Folder ? _target : null,
            Url: _kind == DeckKind.Website ? _target : null,
            Text: _kind == DeckKind.Text ? _text.Text.Replace("\r\n", "\n", StringComparison.Ordinal) : null,
            Chords: _kind == DeckKind.Keys ? [.. _chords] : null,
            Emoji: emoji);
    }

    private readonly string _newId = ButtonRules.NewId();

    private Image? _iconFor;
    private string? _iconPath;

    private Image? PreviewIcon()
    {
        if (_kind is not (DeckKind.App or DeckKind.Folder) || _target is not { } path || !ButtonRules.IsPath(path))
        {
            return null;
        }

        if (_iconPath != path)
        {
            _iconFor?.Dispose();
            _iconFor = _host.ButtonIcon(_kind, path);
            _iconPath = path;
        }

        return _iconFor;
    }

    private void ShowKind()
    {
        _updating = true;
        _kindPanel.SuspendLayout();
        _kindPanel.Controls.Clear();
        _kindPanel.Margin = new Padding(0, 6, 0, 10);
        switch (_kind)
        {
            case DeckKind.App or DeckKind.Folder:
                var choose = new FlatButton(_kind == DeckKind.Folder ? "Choose a folder…" : "Choose an app or file…");
                choose.Click += (_, _) =>
                {
                    if (_host.ChooseButtonTarget(this, _kind) is { } picked)
                    {
                        _target = picked;
                        ShowKind();
                        Changed();
                    }
                };
                _path.Text = _target ?? (_kind == DeckKind.Folder ? "No folder chosen yet." : "No app or file chosen yet. Shortcuts (.lnk) from the Start menu work too.");
                _path.MaximumSize = new Size(LogicalToDeviceUnits(430), 0);
                _kindPanel.Controls.AddRange([choose, _path]);
                _ownIcon.Visible = true;
                break;
            case DeckKind.Website:
                _url.Text = _target ?? string.Empty;
                _kindPanel.Controls.AddRange([_url, Ui.Muted("Opens in your default browser on the PC.")]);
                _ownIcon.Visible = false;
                break;
            case DeckKind.Text:
                _kindPanel.Controls.AddRange([_text, Ui.Muted("Typed into the app in front on the PC, like Type it. Don't keep passwords here.")]);
                _ownIcon.Visible = false;
                break;
            default:
                var add = new FlatButton("Add") { AccessibleName = "Add this shortcut" };
                add.Click += (_, _) => AddChord();
                var clear = new FlatButton("Clear", ButtonKind.Quiet);
                clear.Click += (_, _) =>
                {
                    _chords.Clear();
                    ShowKeys();
                    Changed();
                };
                var row = Ui.Row([.. _modifiers.Values, _key, add, clear]);
                ShowKeys();
                _kindPanel.Controls.AddRange([row, _keys, Ui.Muted($"Pick Win, Ctrl, Alt or Shift and a key (or click the key box and press it), then Add. Up to {Companion.Core.Actions.KeysAction.MaxChords} shortcuts, pressed one after another.")]);
                _ownIcon.Visible = false;
                break;
        }

        _kindPanel.ResumeLayout(true);
        _updating = false;
    }

    private void AddChord()
    {
        var modifiers = _modifiers.Where(m => m.Value.Checked).Aggregate(Modifiers.None, (all, m) => all | m.Key);
        var key = (_key.SelectedItem as KeyChoice)?.Key;
        if ((key is null && modifiers == Modifiers.None) || _chords.Count >= Companion.Core.Actions.KeysAction.MaxChords)
        {
            return;
        }

        _chords.Add(new KeyChord(modifiers, key));
        foreach (var toggle in _modifiers.Values)
        {
            toggle.Checked = false;
        }

        _key.SelectedIndex = 0;
        ShowKeys();
        Changed();
    }

    private void ShowKeys() => _keys.Text = _chords.Count == 0 ? "No keys yet." : KeyNames.Of(_chords);

    private void Changed()
    {
        if (!_labelEdited && !_updating)
        {
            _updating = true;
            _label.Text = DeckWords.SuggestLabel(_kind, _target, _target, _chords, _text.Text);
            _labelEdited = false;
            _updating = false;
        }

        _problem.Text = string.Empty;
        _preview.Invalidate();
    }

    private static TextBox Field(int maxLength) => new()
    {
        Font = Theme.Body,
        BackColor = Theme.SurfacePressed,
        ForeColor = Theme.Text,
        BorderStyle = BorderStyle.FixedSingle,
        MaxLength = maxLength,
        Margin = new Padding(0, 2, 0, 6),
    };

    private static RadioButton Chip(string text)
    {
        var chip = new RadioButton { Text = text, Appearance = Appearance.Button, AutoSize = true, FlatStyle = FlatStyle.Flat, Font = Theme.Body, ForeColor = Theme.Text, BackColor = Theme.Surface, Margin = new Padding(0, 0, 6, 6), Padding = new Padding(8, 3, 8, 3), Cursor = Cursors.Hand };
        chip.FlatAppearance.BorderColor = Theme.Border;
        chip.FlatAppearance.CheckedBackColor = Theme.Accent;
        chip.CheckedChanged += (_, _) => chip.ForeColor = chip.Checked ? Theme.AccentText : Theme.Text;
        return chip;
    }

    /// <summary>A Core key from the one WinForms reports for a press; null for modifiers and keys Companion doesn't press.</summary>
    internal static Key? FromWinForms(Keys code) => code switch
    {
        >= Keys.A and <= Keys.Z => Key.KeyA + (code - Keys.A),
        >= Keys.D0 and <= Keys.D9 => Key.Digit0 + (code - Keys.D0),
        >= Keys.F1 and <= Keys.F24 => Key.F1 + (code - Keys.F1),
        Keys.Return => Key.Enter,
        Keys.Tab => Key.Tab,
        Keys.Space => Key.Space,
        Keys.Back => Key.Backspace,
        Keys.Delete => Key.Delete,
        Keys.Escape => Key.Escape,
        Keys.Insert => Key.Insert,
        Keys.Left => Key.ArrowLeft,
        Keys.Right => Key.ArrowRight,
        Keys.Up => Key.ArrowUp,
        Keys.Down => Key.ArrowDown,
        Keys.Home => Key.Home,
        Keys.End => Key.End,
        Keys.PageUp => Key.PageUp,
        Keys.PageDown => Key.PageDown,
        Keys.PrintScreen => Key.PrintScreen,
        Keys.Apps => Key.ContextMenu,
        Keys.OemMinus => Key.Minus,
        Keys.Oemplus => Key.Equal,
        Keys.OemOpenBrackets => Key.BracketLeft,
        Keys.OemCloseBrackets => Key.BracketRight,
        Keys.OemPipe => Key.Backslash,
        Keys.OemSemicolon => Key.Semicolon,
        Keys.OemQuotes => Key.Quote,
        Keys.Oemtilde => Key.Backquote,
        Keys.Oemcomma => Key.Comma,
        Keys.OemPeriod => Key.Period,
        Keys.OemQuestion => Key.Slash,
        Keys.MediaPlayPause => Key.MediaPlayPause,
        Keys.MediaNextTrack => Key.MediaTrackNext,
        Keys.MediaPreviousTrack => Key.MediaTrackPrevious,
        Keys.MediaStop => Key.MediaStop,
        Keys.VolumeUp => Key.AudioVolumeUp,
        Keys.VolumeDown => Key.AudioVolumeDown,
        Keys.VolumeMute => Key.AudioVolumeMute,
        _ => null,
    };

    /// <summary>One of the suggested emoji: drawn in the text color (Windows shows emoji in one color here), lit on hover.</summary>
    private sealed class EmojiPick : Button
    {
        private static readonly Font EmojiFont = new("Segoe UI Emoji", Theme.Body.Size * 1.15f);
        private bool _hover;

        public EmojiPick(string emoji)
        {
            Text = emoji;
            AccessibleName = $"Use {emoji}";
            Size = new Size(LogicalToDeviceUnits(32), LogicalToDeviceUnits(30));
            Margin = new Padding(0, 0, 1, 1);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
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
            var g = pevent.Graphics;
            g.Clear(Theme.BackOf(Parent));
            if (_hover || Focused)
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using var path = Theme.RoundedRectangle(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), LogicalToDeviceUnits(7));
                using var fill = new SolidBrush(Theme.SurfaceRaised);
                g.FillPath(fill, path);
            }

            TextRenderer.DrawText(g, Text, EmojiFont, ClientRectangle, Theme.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    private sealed record KeyChoice(Key? Key)
    {
        public override string ToString() => Key is { } key ? KeyNames.Of(key) : "(no key)";
    }

    /// <summary>A color to choose: a round swatch, ringed when chosen.</summary>
    private sealed class Swatch : RadioButton
    {
        private readonly string _color;

        public Swatch(string color)
        {
            _color = color;
            Text = string.Empty;
            AccessibleName = DeckColors.Name(color);
            Size = new Size(LogicalToDeviceUnits(30), LogicalToDeviceUnits(30));
            Margin = new Padding(0, 0, 6, 0);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.BackOf(Parent));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var (light, deep) = DeckColors.Of(_color);
            var inset = LogicalToDeviceUnits(4);
            var dot = new RectangleF(inset, inset, Width - (2 * inset) - 1, Height - (2 * inset) - 1);
            using (var fill = new LinearGradientBrush(dot, light, deep, 60f))
            {
                g.FillEllipse(fill, dot);
            }

            if (Checked || Focused)
            {
                using var ring = new Pen(Checked ? Theme.Text : Theme.Accent, LogicalToDeviceUnits(2));
                g.DrawEllipse(ring, 1, 1, Width - 3, Height - 3);
            }
        }

        protected override void OnCheckedChanged(EventArgs e)
        {
            Invalidate();
            base.OnCheckedChanged(e);
        }
    }
}
