using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using Companion.Core.Pairing;
using Companion.Host;

namespace Companion.Desktop;

/// <summary>
/// Companion's window (M1.7): a navigation rail (Overview, Pair a phone, Devices, Settings, Activity) and one page
/// at a time; the first-run setup takes the whole window until it is finished. Closing it hides it: Companion keeps
/// running in the notification area. Pairing requests are decided only by a click here. M2.4: files dropped anywhere on
/// the window go to the iPhone (a drop area covers the window while they are dragged over it).
/// </summary>
internal sealed class MainWindow : Form, INavigator, IDialogs
{
    private readonly IDesktopHost _host;
    private readonly Panel _rail = new() { Dock = DockStyle.Left, BackColor = Theme.Rail };
    private readonly Panel _content = new() { Dock = DockStyle.Fill, BackColor = Theme.Background };
    private readonly Dictionary<PageKind, NavItem> _nav = [];
    private readonly Dictionary<PageKind, Page> _pages = [];
    private readonly Label _railStatus = Ui.Muted();
    private readonly DropArea _dropArea = new() { Dock = DockStyle.Fill, Visible = false };
    private bool _dropsAccepted;
    private SetupPage? _setup;
    private PageKind _current = PageKind.Overview;

    public MainWindow(IDesktopHost host, Icon icon)
    {
        _host = host;
        Text = "Companion";
        Icon = icon;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = Theme.Body;
        BackColor = Theme.Background;
        ForeColor = Theme.Text;
        ClientSize = new Size(820, 580);
        MinimumSize = new Size(660, 480);
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = true;
        KeyPreview = true;

        _rail.Width = LogicalToDeviceUnits(200);
        _rail.Padding = new Padding(0, LogicalToDeviceUnits(14), 1, LogicalToDeviceUnits(12)); // 1 px right: the border line stays visible.
        var markSize = LogicalToDeviceUnits(24);
        var mark = new Bitmap(icon.ToBitmap(), markSize, markSize);
        var brand = new Panel { Height = LogicalToDeviceUnits(50), Dock = DockStyle.Top, BackColor = Theme.Rail, AccessibleName = "Companion", AccessibleRole = AccessibleRole.StaticText };
        brand.Paint += (_, e) =>
        {
            var x = LogicalToDeviceUnits(20);
            e.Graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            e.Graphics.DrawImage(mark, x, (brand.Height - markSize) / 2);
            TextRenderer.DrawText(e.Graphics, "Companion", Theme.Heading, new Rectangle(x + markSize + LogicalToDeviceUnits(10), 0, brand.Width, brand.Height), Theme.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
        };
        Disposed += (_, _) => mark.Dispose();

        var items = new (PageKind Kind, string Text)[]
        {
            (PageKind.Overview, "Overview"),
            (PageKind.Pair, "Pair a phone"),
            (PageKind.Devices, "Devices"),
            (PageKind.Buttons, "Buttons"),
            (PageKind.Settings, "Settings"),
            (PageKind.Activity, "Activity"),
        };
        foreach (var (kind, text) in items.Reverse())
        {
            var item = new NavItem(text);
            item.Click += (_, _) => Navigate(kind);
            _nav[kind] = item;
            _rail.Controls.Add(item);
        }

        _rail.Controls.Add(brand);
        _railStatus.Dock = DockStyle.Bottom;
        _railStatus.Padding = new Padding(LogicalToDeviceUnits(22), 0, LogicalToDeviceUnits(12), 0);
        _railStatus.AutoSize = false;
        _railStatus.Height = LogicalToDeviceUnits(40);
        _railStatus.TextAlign = ContentAlignment.BottomLeft;
        _rail.Controls.Add(_railStatus);
        _rail.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawLine(pen, _rail.Width - 1, 0, _rail.Width - 1, _rail.Height);
        };

        Controls.Add(_content);
        Controls.Add(_rail);

        // M2.4: dragging files over any part of the window shows the drop area over all of it; it takes the drop.
        _dropArea.DragEnter += (_, e) => e.Effect = Files(e) is not null ? DragDropEffects.Copy : DragDropEffects.None;
        _dropArea.DragOver += (_, e) => e.Effect = Files(e) is not null ? DragDropEffects.Copy : DragDropEffects.None;
        _dropArea.DragLeave += (_, _) => _dropArea.Visible = false;
        _dropArea.DragDrop += (_, e) =>
        {
            _dropArea.Visible = false;
            if (Files(e) is { } paths)
            {
                // After the drop returns: Explorer waits for this handler, so nothing slow happens inside it.
                BeginInvoke(() => SendDropped(paths));
            }
        };
        Controls.Add(_dropArea);
    }

    /// <summary>The files a drag carries; null when it carries none, or while the setup shows (nothing to send to yet).</summary>
    private string[]? Files(DragEventArgs e) =>
        !InSetup && e.Data?.GetDataPresent(DataFormats.FileDrop) == true && e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths ? paths : null;

    /// <summary>Files dropped on the window (internal: tests drop without a real drag).</summary>
    internal void SendDropped(IReadOnlyList<string> paths)
    {
        var words = _host.SendToPhone(paths);
        Navigate(PageKind.Overview);
        if (_pages.TryGetValue(PageKind.Overview, out var page) && page is OverviewPage overview)
        {
            overview.ShowSendNote(words);
        }
    }

    /// <summary>
    /// Every control of the window accepts a file drag: the first to see one shows the drop area, which then takes it. Only
    /// on an STA thread (OLE needs one; the app's and the UI tests' are), never for an off-screen render.
    /// </summary>
    private void AcceptDrops(Control control)
    {
        if (control == _dropArea || RenderOnly || Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
        {
            return;
        }

        control.AllowDrop = true;
        control.DragEnter += (_, e) =>
        {
            if (Files(e) is null)
            {
                e.Effect = DragDropEffects.None;
                return;
            }

            e.Effect = DragDropEffects.Copy;
            _dropArea.Visible = true;
            _dropArea.BringToFront();
        };
        control.ControlAdded += (_, e) =>
        {
            if (e.Control is { } added)
            {
                AcceptDrops(added);
            }
        };
        foreach (Control child in control.Controls)
        {
            AcceptDrops(child);
        }
    }

    /// <summary>M2.4: what the owner sends to the iPhone changed: the Overview's card shows it.</summary>
    public void OnOutboxChanged()
    {
        if (_pages.TryGetValue(PageKind.Overview, out var page) && page is OverviewPage overview && page.Visible)
        {
            overview.RefreshSend(_host);
        }
    }

    /// <summary>Set when the app quits: the window closes for real instead of hiding.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Quitting { get; set; }

    public bool InSetup { get; private set; }

    /// <summary>
    /// Tests that render the pages to images: shown off-screen as a tool window that never takes the focus or appears
    /// in the taskbar. Set before the window's handle exists.
    /// </summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool RenderOnly { get; set; }

    protected override bool ShowWithoutActivation => RenderOnly;

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            if (RenderOnly)
            {
                parameters.ExStyle |= 0x00000080 /* WS_EX_TOOLWINDOW */ | 0x08000000 /* WS_EX_NOACTIVATE */;
            }

            return parameters;
        }
    }

    public PageKind CurrentPage => _current;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyTitleBar(this);
        if (!_dropsAccepted)
        {
            _dropsAccepted = true;
            _dropArea.AllowDrop = !RenderOnly && Thread.CurrentThread.GetApartmentState() == ApartmentState.STA;
            AcceptDrops(this);
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!Quitting && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true; // Back to the notification area; the host keeps running.
            Hide();
            return;
        }

        base.OnFormClosing(e);
    }

    // ---- Navigation

    public void Navigate(PageKind kind)
    {
        if (InSetup)
        {
            return;
        }

        if (kind != _current && _pages.TryGetValue(_current, out var previous))
        {
            previous.LeavePage();
        }

        _current = kind;
        var page = PageFor(kind);
        var railItem = kind is PageKind.Connection or PageKind.InstallCertificate ? PageKind.Settings : kind; // Settings' own pages.
        foreach (var (k, item) in _nav)
        {
            item.Selected = k == railItem;
        }

        foreach (Control other in _content.Controls)
        {
            other.Visible = other == page;
        }

        page.Visible = true;
        page.Refresh(_host);
        if (kind == PageKind.Pair && page is PairPage pair && !pair.Panel.HasRequest && _host.Status.Phase == HostPhase.Running)
        {
            pair.Panel.NewCode();
        }

        if (page is InstallCertificatePage install)
        {
            install.Opened(); // The certificate is offered only while this page is open.
        }
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (RenderOnly)
        {
            return;
        }

        // Hidden to the notification area: nothing stays offered on the network. Shown again: offered again.
        if (InSetup)
        {
            _setup?.WindowVisible(Visible);
        }
        else if (_pages.TryGetValue(_current, out var page))
        {
            if (!Visible)
            {
                page.LeavePage();
            }
            else if (page is InstallCertificatePage install)
            {
                install.Opened();
            }
        }
    }

    private Page PageFor(PageKind kind)
    {
        if (_pages.TryGetValue(kind, out var page))
        {
            return page;
        }

        page = kind switch
        {
            PageKind.Overview => new OverviewPage(_host, this),
            PageKind.Pair => new PairPage(_host),
            PageKind.Devices => new DevicesPage(_host, this),
            PageKind.Buttons => new ButtonsPage(_host, this, this),
            PageKind.Settings => new SettingsPage(_host, this, this, this),
            PageKind.Connection => new ConnectionPage(_host, this, this),
            PageKind.InstallCertificate => new InstallCertificatePage(_host, this, this, this),
            _ => new ActivityPage(),
        };
        _pages[kind] = page;
        page.Visible = false;
        _content.Controls.Add(page);
        return page;
    }

    /// <summary>The first-run setup takes the whole window (no rail) until the owner finishes it.</summary>
    public void ShowSetup(SetupStep step)
    {
        EnterSetup();
        _setup!.ShowFirstRun(step);
    }

    /// <summary>
    /// The Trusted HTTPS part of the setup, started from Manage connection (M1.9) after the owner confirmed it. It ends
    /// back on Manage connection, finished or cancelled.
    /// </summary>
    public void ShowTrustedSetup()
    {
        if (_pages.TryGetValue(_current, out var page))
        {
            page.LeavePage();
        }

        EnterSetup();
        _setup!.ShowTrustedSetup();
    }

    private void EnterSetup()
    {
        if (_setup is null)
        {
            _setup = new SetupPage(_host, this, this);
            _setup.Finished += () =>
            {
                var back = _setup.AddingTrusted ? PageKind.Connection : PageKind.Overview;
                InSetup = false;
                _setup.Visible = false;
                _rail.Visible = true;
                Navigate(back);
            };
            _content.Controls.Add(_setup);
        }

        InSetup = true;
        _rail.Visible = false;
        foreach (Control other in _content.Controls)
        {
            other.Visible = other == _setup;
        }
    }

    // ---- Updates from the host (on the UI thread)

    public void ShowStatus()
    {
        var status = _host.Status;
        var overview = OverviewPresenter.Describe(status, _host.Startup, DateTimeOffset.UtcNow);
        _nav[PageKind.Overview].Badge = overview.Attention.Count > 0 && overview.Tone != Tone.Good ? Theme.ToneColor(overview.Tone == Tone.Bad ? Tone.Bad : Tone.Warning) : null;
        _nav[PageKind.Pair].Badge = _host.PendingPairings.Count > 0 ? Theme.Accent : null;
        _railStatus.Text = TrayPresenter.Describe(status).StatusLine;
        if (InSetup)
        {
            _setup!.Refresh(_host);
        }
        else if (Visible && _pages.TryGetValue(_current, out var page) && _current is not PageKind.Pair and not PageKind.Activity)
        {
            page.Refresh(_host);
        }
    }

    public void AddActivity(ActivityEntry entry)
    {
        if (_pages.TryGetValue(PageKind.Activity, out var page) && page is ActivityPage activity)
        {
            activity.Append(entry);
        }
    }

    public void OnPairingRequested(PairingAttempt attempt)
    {
        if (InSetup)
        {
            _setup!.OnPairingRequested(attempt);
        }
        else
        {
            Navigate(PageKind.Pair);
            ((PairPage)PageFor(PageKind.Pair)).Panel.OnRequested(attempt);
        }

        ShowStatus();
    }

    public void OnPairingDecided(PairingAttempt attempt, PairingDecision decision)
    {
        _setup?.OnPairingDecided(attempt, decision);
        if (_pages.TryGetValue(PageKind.Pair, out var page))
        {
            ((PairPage)page).Panel.OnDecided(attempt, decision);
        }

        ShowStatus();
    }

    public void OnPairingMessage(string text)
    {
        _setup?.OnPairingMessage(text);
        if (_pages.TryGetValue(PageKind.Pair, out var page))
        {
            ((PairPage)page).Panel.ShowMessage(text);
        }
    }

    public void OnSessionStarted() => _setup?.OnSessionStarted();

    /// <summary>An iPhone downloaded the local certificate (Local HTTPS, M1.9): the panel on screen says so.</summary>
    public void OnCertificateDownloaded()
    {
        _setup?.OnCertificateDownloaded();
        if (_pages.TryGetValue(PageKind.InstallCertificate, out var page))
        {
            ((InstallCertificatePage)page).Panel.OnDownloaded();
        }
    }

    /// <summary>
    /// Tests answer the window's questions here instead of in a modal dialog (a test never shows one). Null: the
    /// owner answers in a themed dialog over this window.
    /// </summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal IDialogs? DialogsOverride { get; set; }

    public bool Confirm(string title, string message, string confirm, bool danger = true) =>
        DialogsOverride?.Confirm(title, message, confirm, danger) ?? ThemedDialog.Confirm(this, title, message, confirm, danger);

    public void Inform(string title, string message)
    {
        if (DialogsOverride is { } dialogs)
        {
            dialogs.Inform(title, message);
        }
        else
        {
            ThemedDialog.Inform(this, title, message);
        }
    }

    /// <summary>Opens a folder in Explorer (the certificate or data folder); never a file.</summary>
    public static void OpenFolder(string folder)
    {
        if (Directory.Exists(folder))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true })?.Dispose();
        }
    }
}
