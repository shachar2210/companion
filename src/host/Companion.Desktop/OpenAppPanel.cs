using System.Drawing;
using System.Windows.Forms;
using QRCoder;

namespace Companion.Desktop;

/// <summary>
/// "Put Companion on your iPhone" (M1.9): a QR code that only opens Companion's page (no pairing token in it), and the
/// steps to add it to the Home Screen. Pairing comes after, from inside the Home Screen app, which keeps its own pairing
/// and settings (separate from Safari's). Distinct from the pairing code and from the Local HTTPS certificate code.
/// </summary>
internal sealed class OpenAppPanel : Panel, IReflow
{
    /// <summary>Steps in the iPhone's words (since iOS 26, Share sits behind ⋯ in Safari's compact layout).</summary>
    public static readonly IReadOnlyList<string> Steps =
    [
        "Scan this code with the iPhone's Camera, then open the link in Safari.",
        "In Safari, tap Share (if you don't see it, tap ⋯ first), then Add to Home Screen, then Add.",
        "Open Companion from your Home Screen. It asks you to pair: you'll do that next.",
    ];

    private readonly PictureBox _qr = new() { SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.White, Visible = false };
    private readonly Label _address = Ui.Muted();
    private readonly FlowLayoutPanel _stack;
    private string? _shown;

    public OpenAppPanel()
    {
        BackColor = Theme.Background;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Dock = DockStyle.Top;
        var title = Ui.Text("This code opens Companion. It doesn't pair anything.", Theme.Strong);
        List<Control> text = [title, .. Steps.Select((step, i) => (Control)Ui.Text($"{i + 1}  {step}")), _address];
        var area = new TrustPanel.QrArea(_qr, Ui.Stack([.. text]));
        var card = Ui.CardOf(area);
        card.Dock = DockStyle.None;
        _stack = Ui.Stack(card);
        _stack.Dock = DockStyle.Top;
        Controls.Add(_stack);
    }

    /// <summary>The address the code opens (the page, never a pairing link); null hides the code.</summary>
    public Uri? Address { get; private set; }

    public void Show(Uri? address)
    {
        // Only the page itself: whatever came in, nothing after the path (no #pair= token, no query).
        Address = address is null ? null : new Uri(address.GetLeftPart(UriPartial.Authority) + "/");
        if (Address?.AbsoluteUri == _shown)
        {
            return;
        }

        _shown = Address?.AbsoluteUri;
        _qr.Image?.Dispose();
        _qr.Image = null;
        if (Address is { } open)
        {
            using var generator = new QRCodeGenerator();
            using var data = generator.CreateQrCode(open.AbsoluteUri, QRCodeGenerator.ECCLevel.M);
            var png = new PngByteQRCode(data).GetGraphic(8, [0, 0, 0], [255, 255, 255], drawQuietZones: true);
            _qr.Image = Image.FromStream(new MemoryStream(png));
            _address.Text = open.GetLeftPart(UriPartial.Authority);
        }
        else
        {
            _address.Text = "Companion isn't running, so there's nothing to open yet.";
        }

        _qr.Visible = Address is not null;
        Reflow(Width);
    }

    public void Reflow(int width)
    {
        Width = width;
        Layouts.Reflow(_stack, width);
        _stack.PerformLayout();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _qr.Image?.Dispose();
        }

        base.Dispose(disposing);
    }
}
