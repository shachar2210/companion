using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using Companion.Host.LocalHttps;
using QRCoder;

namespace Companion.Desktop;

/// <summary>
/// Local HTTPS (M1.9, experimental): the owner's steps to trust this PC's certificate on an iPhone, shared by the
/// setup and Settings. Companion never installs anything on the iPhone; it offers the certificate (a QR code to a
/// plain-HTTP link that serves only that public file, for 10 minutes) and shows the fingerprint to compare, so the
/// owner can tell it is really this PC's before trusting it. It never suggests clicking through a certificate warning.
/// </summary>
internal sealed class TrustPanel : Panel, IReflow
{
    private readonly IDesktopHost _host;
    private readonly IWin32Window _owner;
    private readonly IDialogs _dialogs;
    private readonly PictureBox _qr = new() { SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.White, Visible = false };
    private readonly Label _getText = Ui.Text("Scan this code with the iPhone's Camera and open the link. Safari asks whether to allow a configuration profile: choose Allow.");
    private readonly Label _linkState = Ui.Muted();
    private readonly Label _downloaded = Ui.Text(string.Empty, Theme.Strong, Theme.Good);
    private readonly FlatButton _newLink = new("New link");
    private readonly FlatButton _saveFile = new("Save as a file…", ButtonKind.Quiet);
    private readonly QrArea _qrArea;
    private readonly FlowLayoutPanel _qrText;
    private readonly Label _rootName = Ui.Text(string.Empty, Theme.Strong);
    private readonly Label _fingerprint = Ui.Text(string.Empty, Theme.Mono);
    private readonly Label _meaning;
    private readonly FlatButton _meaningToggle = new("What does full trust mean?", ButtonKind.Quiet);
    private readonly FlowLayoutPanel _stack;
    private CertificateDownloadLink? _link;
    private int _opening;

    public TrustPanel(IDesktopHost host, IWin32Window owner, IDialogs dialogs)
    {
        _host = host;
        _owner = owner;
        _dialogs = dialogs;
        BackColor = Theme.Background;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Dock = DockStyle.Top;

        _downloaded.Visible = false;
        _newLink.Click += async (_, _) => await OpenAsync();
        _saveFile.Click += (_, _) =>
        {
            if (_host.SaveCertificateFile(_owner) is { Length: > 0 } problem)
            {
                _dialogs.Inform("Certificate file", problem);
            }
        };
        _qrText = Ui.Stack(_getText, _linkState, _downloaded, Ui.Row(_newLink, _saveFile));
        _qrArea = new QrArea(_qr, _qrText);

        _fingerprint.Tag = "nowrap";
        _fingerprint.Margin = new Padding(0, 4, 0, 8);
        _meaning = Ui.Text(
            "Full trust lets a certificate vouch for websites on this iPhone. Companion's can vouch for one name only, this PC's: the key that made it was destroyed right after, so nothing else can ever be signed with it. Companion never installs or changes anything on your iPhone by itself.\n\n" +
            "To undo it: turn it off in Certificate Trust Settings, or remove the profile in Settings › General › VPN & Device Management. Companion then stops working on that iPhone until you trust it again.",
            color: Theme.Muted);
        _meaning.Visible = false;
        _meaningToggle.Margin = Padding.Empty;
        _meaningToggle.Click += (_, _) =>
        {
            _meaning.Visible = !_meaning.Visible;
            _meaningToggle.Text = _meaning.Visible ? "Hide the explanation" : "What does full trust mean?";
            Reflow(Width);
        };

        _stack = Ui.Stack(
            Step("1  Get the certificate on your iPhone", _qrArea),
            Step("2  Check it, then install it",
                Ui.Text("On the iPhone, open Settings and tap Profile Downloaded near the top. The profile is:"),
                _rootName,
                Ui.Text("Tap More Details, then the certificate. Install it only if its SHA-256 fingerprint matches this one:"),
                _fingerprint),
            Step("3  Turn on full trust",
                Ui.Text("Settings › General › About › Certificate Trust Settings: turn it on, and confirm."),
                _meaningToggle,
                _meaning),
            Note("If Safari ever says “This Connection Is Not Private” for Companion, don't continue: this iPhone doesn't trust this PC's certificate yet, or the certificate was replaced. Repeat these steps."));
        _stack.Dock = DockStyle.Top;
        Controls.Add(_stack);
        Describe();
    }

    /// <summary>Asks for a fresh link (10 minutes) and shows it; anything in the way is said instead.</summary>
    public async Task OpenAsync()
    {
        if (Interlocked.Exchange(ref _opening, 1) != 0)
        {
            return;
        }

        try
        {
            _newLink.Enabled = false;
            CertificateDownloadResult offered;
            try
            {
                offered = await _host.OpenCertificateDownloadAsync();
            }
            catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException or IOException)
            {
                offered = new CertificateDownloadResult(null, "The certificate can't be offered right now. Choose Try again.");
            }

            if (IsDisposed)
            {
                return;
            }

            _link = offered.Download;
            _qr.Image?.Dispose();
            _qr.Image = null;
            if (_link is { } link)
            {
                using var generator = new QRCodeGenerator();
                using var data = generator.CreateQrCode(link.Link.AbsoluteUri, QRCodeGenerator.ECCLevel.M);
                var png = new PngByteQRCode(data).GetGraphic(8, [0, 0, 0], [255, 255, 255], drawQuietZones: true);
                _qr.Image = Image.FromStream(new MemoryStream(png));
                _qr.Visible = true;
                _linkState.Text = $"The link works until {link.ExpiresAt.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture)}, on this Wi-Fi only. Your iPhone must be on the same Wi-Fi as this PC.";
                _linkState.ForeColor = Theme.Muted;
                _newLink.Text = "New link";
            }
            else
            {
                _qr.Visible = false;
                _linkState.Text = offered.Problem ?? "The certificate can't be offered right now.";
                _linkState.ForeColor = Theme.Warning;
                _newLink.Text = "Try again";
            }

            _downloaded.Visible = false;
            Describe();
        }
        finally
        {
            Interlocked.Exchange(ref _opening, 0);
            if (!IsDisposed)
            {
                _newLink.Enabled = true;
                Reflow(Width);
            }
        }
    }

    /// <summary>Stops offering the certificate (the owner moved on).</summary>
    public Task CloseAsync()
    {
        _link = null;
        return _host.CloseCertificateDownloadAsync();
    }

    /// <summary>An iPhone downloaded it: the owner can go on to step 2.</summary>
    public void OnDownloaded()
    {
        _downloaded.Text = "Your iPhone downloaded it. Now check and install it (step 2).";
        _downloaded.Visible = true;
        Reflow(Width);
    }

    /// <summary>The certificate's name and fingerprint as the iPhone shows them.</summary>
    public void Describe()
    {
        _rootName.Visible = _host.Connection.Local is not null;
        if (_host.Connection.Local is { } local)
        {
            _rootName.Text = $"“{local.RootName}”";
            _fingerprint.Text = ConnectionPresenter.TwoLines(local.Fingerprint);
            _fingerprint.AccessibleName = $"Fingerprint {local.Fingerprint}";
        }
        else
        {
            _rootName.Text = string.Empty;
            _fingerprint.Text = "This PC has no local certificate yet.";
        }
    }

    public void Reflow(int width)
    {
        Width = width;
        Layouts.Reflow(_stack, width);
        _stack.PerformLayout();
    }

    /// <summary>
    /// The QR code with the text beside it, wrapping in what the code leaves; on a narrow window, the text under the code
    /// (beside it, words and buttons were cut off: the owner's window, 2026-12-27).
    /// </summary>
    internal sealed class QrArea : Panel, IReflow
    {
        private readonly PictureBox _qr;
        private readonly FlowLayoutPanel _text;

        public QrArea(PictureBox qr, FlowLayoutPanel text)
        {
            _qr = qr;
            _text = text;
            BackColor = Color.Transparent;
            Margin = Padding.Empty;
            Controls.Add(qr);
            Controls.Add(text);
        }

        public void Reflow(int width)
        {
            var qrSize = Math.Min(LogicalToDeviceUnits(170), Math.Max(width / 3, LogicalToDeviceUnits(120)));
            _qr.Size = new Size(qrSize, qrSize);
            _qr.Location = Point.Empty;
            var under = _qr.Visible && width - qrSize - LogicalToDeviceUnits(18) < LogicalToDeviceUnits(230);
            var textX = _qr.Visible && !under ? qrSize + LogicalToDeviceUnits(18) : 0;
            var textY = under ? qrSize + LogicalToDeviceUnits(14) : 0;
            _text.Location = new Point(textX, textY);
            Layouts.Reflow(_text, width - textX);
            var height = under ? textY + _text.PreferredSize.Height : Math.Max(_qr.Visible ? qrSize : 0, _text.PreferredSize.Height);
            Size = new Size(width, height + LogicalToDeviceUnits(4));
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _qr.Image?.Dispose();
        }

        base.Dispose(disposing);
    }

    private static Card Step(string title, params Control[] body)
    {
        var heading = Ui.Text(title, Theme.Heading);
        heading.Margin = new Padding(0, 0, 0, 8);
        var card = Ui.CardOf([heading, .. body]);
        card.Dock = DockStyle.None;
        card.Margin = new Padding(0, 0, 0, 10);
        return card;
    }

    private static Card Note(string text)
    {
        var card = Ui.CardOf(Ui.Text(text, color: Theme.Muted));
        card.Dock = DockStyle.None;
        card.Edge = Theme.Warning;
        card.Margin = new Padding(0, 0, 0, 4);
        return card;
    }
}
