using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using Companion.Core.Pairing;
using Companion.Host;
using QRCoder;

namespace Companion.Desktop;

/// <summary>What the window asks the app to do (it never starts or stops the host itself).</summary>
internal interface IWindowActions
{
    void Retry();

    void AllowNetwork();

    void Restart();

    void SetStartWithWindows(bool on);

    void ChooseCertificate();

    void OpenCertificateFolder();
}

/// <summary>
/// The small management window (M1.6), opened from the tray: the host's status, pairing (QR code, typed code,
/// requests to approve or deny), trusted devices, settings, and recent activity. Closing it hides it; the
/// host keeps running in the notification area. Pairing requests are decided only by a click here.
/// </summary>
internal sealed class MainWindow : Form
{
    private readonly HostController _controller;
    private readonly IWindowActions _actions;
    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill };
    private readonly TabPage _pairTab = new("Pair a device");
    private readonly TabPage _devicesTab = new("Devices");
    private readonly TabPage _settingsTab = new("Settings");
    private readonly TabPage _activityTab = new("Activity");

    private readonly Label _status = new() { AutoSize = true, Font = new Font("Segoe UI", 11f, FontStyle.Bold) };
    private readonly Label _statusDetail = new() { AutoSize = true, MaximumSize = new Size(480, 0) };
    private readonly Button _retry = new() { Text = "Try again", AutoSize = true, Visible = false };

    // Pairing
    private readonly PictureBox _qr = new() { Size = new Size(220, 220), SizeMode = PictureBoxSizeMode.Zoom, BorderStyle = BorderStyle.None };
    private readonly Label _code = new() { AutoSize = true, Font = new Font("Segoe UI", 22f, FontStyle.Bold) };
    private readonly Label _codeNote = new() { AutoSize = true, MaximumSize = new Size(460, 0) };
    private readonly Label _pairMessage = new() { AutoSize = true, MaximumSize = new Size(460, 0), ForeColor = Color.FromArgb(0x9A, 0x60, 0x00) };
    private readonly Button _newCode = new() { Text = "New code", AutoSize = true };
    private readonly GroupBox _request = new() { Text = "Pairing request", Visible = false, AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(10) };
    private readonly Label _requestText = new() { AutoSize = true, MaximumSize = new Size(440, 0) };
    private readonly Button _approve = new() { Text = "Approve", AutoSize = true };
    private readonly Button _deny = new() { Text = "Deny", AutoSize = true };
    private readonly System.Windows.Forms.Timer _clock = new() { Interval = 1000 };
    private PairingCode? _shownCode;
    private PairingAttempt? _shownRequest;

    // Devices
    private readonly ListView _devices = new() { View = View.Details, FullRowSelect = true, Dock = DockStyle.Fill, HideSelection = false, MultiSelect = false };
    private readonly Button _revoke = new() { Text = "Revoke…", AutoSize = true, Enabled = false };
    private readonly Button _revokeAll = new() { Text = "Revoke all…", AutoSize = true };
    private readonly Label _devicesNote = new() { AutoSize = true, MaximumSize = new Size(460, 0) };

    // Settings
    private readonly CheckBox _startWithWindows = new() { Text = "Start Companion when I sign in to Windows", AutoSize = true };
    private readonly Label _startNote = new() { AutoSize = true, MaximumSize = new Size(460, 0), ForeColor = SystemColors.GrayText };
    private readonly Label _certificate = new() { AutoSize = true, MaximumSize = new Size(460, 0) };
    private readonly Label _network = new() { AutoSize = true, MaximumSize = new Size(460, 0) };
    private readonly Button _allowNetwork = new() { Text = "Allow this network…", AutoSize = true, Visible = false };
    private readonly Button _forgetNetworks = new() { Text = "Forget allowed networks…", AutoSize = true };
    private bool _updatingStartup;

    // Activity
    private readonly ListBox _activity = new() { Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true };

    public MainWindow(HostController controller, IWindowActions actions, Icon icon)
    {
        _controller = controller;
        _actions = actions;
        Text = "Companion";
        Icon = icon;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9f);
        ClientSize = new Size(520, 600);
        MinimumSize = new Size(480, 520);
        StartPosition = FormStartPosition.CenterScreen;
        ShowInTaskbar = true;

        var header = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(12, 10, 12, 6) };
        header.Controls.AddRange([_status, _statusDetail, _retry]);
        _retry.Click += (_, _) => _actions.Retry();

        BuildPairTab();
        BuildDevicesTab();
        BuildSettingsTab();
        _activityTab.Controls.Add(_activity);
        _activityTab.Padding = new Padding(8);
        _tabs.TabPages.AddRange([_pairTab, _devicesTab, _settingsTab, _activityTab]);
        _tabs.SelectedIndexChanged += (_, _) =>
        {
            if (_tabs.SelectedTab == _devicesTab)
            {
                RefreshDevices();
            }
        };

        Controls.Add(_tabs);
        Controls.Add(header);
        _clock.Tick += (_, _) => UpdateCodeNote();
    }

    /// <summary>Set when the app quits: the window closes for real instead of hiding.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool Quitting { get; set; }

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

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        _clock.Enabled = Visible && _shownCode is not null; // No timer while hidden.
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

    // ---- Status

    public void ShowStatus(HostStatus status)
    {
        var view = TrayPresenter.Describe(status);
        _status.Text = view.StatusLine;
        var detail = new List<string>();
        if (status.Phase == HostPhase.Failed)
        {
            if (status.Problem is { } problem)
            {
                detail.Add(problem);
            }

            detail.Add(TrayPresenter.Recovery(status.Failure));
        }
        else if (status.Phase == HostPhase.Running)
        {
            detail.Add(view.PhoneLine);
            if (status.BaseUri is { } uri)
            {
                detail.Add($"Phones open {uri.GetLeftPart(UriPartial.Authority)}");
            }
        }

        _statusDetail.Text = string.Join(Environment.NewLine, detail);
        _retry.Visible = view.OfferRetry;
        _newCode.Enabled = status.Phase == HostPhase.Running;

        _certificate.Text = status.CertificateName is { } name
            ? $"HTTPS certificate for {name}, valid until {status.CertificateExpires!.Value.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.CurrentCulture)}."
            : status.Failure == HostStartFailure.Certificate ? $"HTTPS certificate: {status.Problem}" : "HTTPS certificate: not loaded.";
        _network.Text = status switch
        {
            { NetworkNeedsApproval: true } => "This PC's network isn't allowed yet, so phones can't connect. Allow it only if it is your own trusted network.",
            { NetworkName: { } network } => $"Phones may connect on \"{network}\". If the PC moves to another network, it waits until you allow that one.",
            { LoopbackOnly: true } => "Listening on this PC only.",
            _ => string.Empty,
        };
        _allowNetwork.Visible = view.OfferAllowNetwork;
        if (Visible && _tabs.SelectedTab == _devicesTab)
        {
            RefreshDevices();
        }
    }

    public void ShowStartup(StartupState state, string? registeredPath)
    {
        _updatingStartup = true;
        _startWithWindows.Checked = state == StartupState.On;
        _updatingStartup = false;
        _startNote.Text = state switch
        {
            StartupState.On => "Companion starts in the notification area after you sign in. No administrator rights or service involved.",
            StartupState.OtherLocation => $"Start with Windows is set for another copy ({registeredPath}), which may have moved. Tick the box to use this one.",
            _ => "Off: start Companion yourself when you need it.",
        };
    }

    public void AddActivity(string line)
    {
        var stamp = DateTime.Now.ToString("HH:mm:ss", CultureInfo.CurrentCulture);
        _activity.Items.Insert(0, $"{stamp}  {line}");
        while (_activity.Items.Count > 200)
        {
            _activity.Items.RemoveAt(_activity.Items.Count - 1);
        }
    }

    // ---- Pairing

    private void BuildPairTab()
    {
        var intro = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(460, 0),
            Text = "On the iPhone, open Companion and tap Scan QR code, or Enter code and type the 8 digits. Each code works once, for 5 minutes. You approve every request here.",
        };
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
        buttons.Controls.Add(_newCode);
        _newCode.Click += (_, _) => NewCode();

        var requestButtons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Dock = DockStyle.Bottom };
        requestButtons.Controls.AddRange([_approve, _deny]);
        var requestBody = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, Dock = DockStyle.Fill, WrapContents = false };
        requestBody.Controls.AddRange([_requestText, requestButtons]);
        _request.Controls.Add(requestBody);
        _approve.Click += (_, _) => Decide(approve: true);
        _deny.Click += (_, _) => Decide(approve: false);

        var body = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(12) };
        body.Controls.AddRange([_request, intro, _qr, _code, _codeNote, buttons, _pairMessage]);
        _pairTab.Controls.Add(body);
        ClearCode("Choose New code to show a pairing code.");
    }

    /// <summary>Shows a new single-use code (the previous one stops working).</summary>
    public void NewCode()
    {
        var runtime = _controller.Runtime;
        if (runtime is null)
        {
            ClearCode("Companion isn't running, so phones can't pair right now.");
            return;
        }

        switch (runtime.NewPairingCode(out var code))
        {
            case PairingCodeProblem.Paused:
                ClearCode("Pairing is paused: trusted devices couldn't be saved. Companion retries every few seconds (see Activity).");
                return;
            case PairingCodeProblem.DeviceLimit:
                ClearCode($"This PC already trusts {runtime.DeviceCapacity} devices, the most it allows. Revoke one under Devices, then choose New code.");
                return;
        }

        _shownCode = code!;
        _qr.Image?.Dispose();
        using (var qr = new QRCodeGenerator())
        using (var data = qr.CreateQrCode(code!.Link.AbsoluteUri, QRCodeGenerator.ECCLevel.M))
        {
            var png = new PngByteQRCode(data).GetGraphic(8, [0, 0, 0], [255, 255, 255], drawQuietZones: true);
            _qr.Image = Image.FromStream(new MemoryStream(png));
        }

        _qr.Visible = true;
        _code.Text = code.TypedCode;
        _code.Visible = true;
        _pairMessage.Text = string.Empty;
        UpdateCodeNote();
        _clock.Enabled = Visible;
    }

    public void ShowPairTab(bool newCode)
    {
        _tabs.SelectedTab = _pairTab;
        if (newCode && _shownRequest is null)
        {
            NewCode();
        }
    }

    public void OnPairingRequested(PairingAttempt attempt)
    {
        // The code is used up by this request: hide it, so nobody else scans it meanwhile.
        ClearCode("The code was used. Decide the request above.");
        ShowNextRequest(attempt);
        _tabs.SelectedTab = _pairTab;
    }

    public void OnPairingDecided(PairingAttempt attempt, PairingDecision decision)
    {
        _pairMessage.Text = TrayPresenter.DescribeDecision(attempt, decision);
        if (ReferenceEquals(_shownRequest, attempt))
        {
            ShowNextRequest(_controller.Runtime?.PendingPairings.FirstOrDefault());
        }

        RefreshDevices();
    }

    public void OnPairingMessage(string text) => _pairMessage.Text = text;

    private void ShowNextRequest(PairingAttempt? attempt)
    {
        _shownRequest = attempt is { IsPending: true } ? attempt : null;
        _request.Visible = _shownRequest is not null;
        if (_shownRequest is not null)
        {
            _requestText.Text = TrayPresenter.DescribeRequest(_shownRequest);
            _approve.Enabled = _deny.Enabled = true;
        }
    }

    private void Decide(bool approve)
    {
        if (_shownRequest is not { } attempt || _controller.Runtime is not { } runtime)
        {
            return;
        }

        _approve.Enabled = _deny.Enabled = false;
        var decided = approve ? runtime.Approve(attempt) : runtime.Deny(attempt);
        if (!decided)
        {
            _pairMessage.Text = "That request was already decided (it timed out or the phone left).";
            ShowNextRequest(runtime.PendingPairings.FirstOrDefault());
        }
    }

    private void ClearCode(string message)
    {
        _shownCode = null;
        _clock.Enabled = false;
        _qr.Image?.Dispose();
        _qr.Image = null;
        _qr.Visible = false;
        _code.Text = string.Empty;
        _code.Visible = false;
        _codeNote.Text = string.Empty;
        _pairMessage.Text = message;
    }

    private void UpdateCodeNote()
    {
        if (_shownCode is not { } code)
        {
            return;
        }

        var left = code.ExpiresAt - DateTimeOffset.UtcNow;
        if (left <= TimeSpan.Zero)
        {
            ClearCode("The code expired. Choose New code.");
            return;
        }

        _codeNote.Text = $"Single use · expires in {(int)left.TotalMinutes}:{left.Seconds:00}";
    }

    // ---- Devices

    private void BuildDevicesTab()
    {
        _devices.Columns.Add("Device", 170);
        _devices.Columns.Add("Paired", 90);
        _devices.Columns.Add("Last used", 90);
        _devices.Columns.Add("Expires", 90);
        _devices.SelectedIndexChanged += (_, _) => _revoke.Enabled = _devices.SelectedItems.Count == 1;
        _revoke.Click += (_, _) => RevokeSelected();
        _revokeAll.Click += (_, _) => RevokeAll();
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
        buttons.Controls.AddRange([_revoke, _revokeAll]);
        var note = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
        note.Controls.Add(_devicesNote);
        _devicesTab.Padding = new Padding(8);
        _devicesTab.Controls.AddRange([_devices, note, buttons]);
    }

    public void RefreshDevices()
    {
        var runtime = _controller.Runtime;
        var devices = runtime?.ListDevices() ?? [];
        var active = runtime?.ActiveDeviceId;
        _devices.BeginUpdate();
        _devices.Items.Clear();
        foreach (var device in devices)
        {
            var item = new ListViewItem(device.DeviceId == active ? $"● {device.Name} (connected)" : device.Name) { Tag = device };
            item.SubItems.Add(device.PairedAt.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.CurrentCulture));
            item.SubItems.Add(device.LastSeenAt.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.CurrentCulture));
            item.SubItems.Add(device.ExpiresAt.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.CurrentCulture));
            _devices.Items.Add(item);
        }

        _devices.EndUpdate();
        _revoke.Enabled = false;
        _revokeAll.Enabled = devices.Count > 0;
        _devicesNote.Text = runtime is null
            ? "Companion isn't running."
            : devices.Count == 0
                ? "No trusted devices. Pair a phone under Pair a device."
                : $"{devices.Count} of {runtime.DeviceCapacity} trusted. Kept encrypted for this Windows user in {runtime.DeviceStoreLocation ?? "memory only"}. Unused devices expire after 90 days.";
    }

    private void RevokeSelected()
    {
        if (_devices.SelectedItems.Count != 1 || _devices.SelectedItems[0].Tag is not TrustedDevice device || _controller.Runtime is not { } runtime)
        {
            return;
        }

        if (MessageBox.Show(this, $"Revoke \"{device.Name}\"? It is disconnected and must pair again to connect.", "Revoke device", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        {
            return;
        }

        Report(runtime.Revoke(device.DeviceId), $"\"{device.Name}\"", runtime);
    }

    private void RevokeAll()
    {
        if (_controller.Runtime is not { } runtime)
        {
            return;
        }

        if (MessageBox.Show(this, "Revoke every trusted device? All phones are disconnected and must pair again.", "Revoke all devices", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        {
            return;
        }

        Report(runtime.RevokeAll(), "all devices", runtime);
    }

    private void Report(RevocationResult result, string what, HostRuntime runtime)
    {
        var (text, serious) = TrayPresenter.DescribeRevocation(result, what, runtime.DeviceStoreLocation);
        AddActivity(text);
        if (serious)
        {
            MessageBox.Show(this, text, "Revocation", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        else
        {
            _devicesNote.Text = text;
        }

        RefreshDevices();
    }

    // ---- Settings

    private void BuildSettingsTab()
    {
        _startWithWindows.CheckedChanged += (_, _) =>
        {
            if (!_updatingStartup)
            {
                _actions.SetStartWithWindows(_startWithWindows.Checked);
            }
        };

        var choose = new Button { Text = "Choose certificate files…", AutoSize = true };
        choose.Click += (_, _) => _actions.ChooseCertificate();
        var openFolder = new Button { Text = "Open certificate folder", AutoSize = true };
        openFolder.Click += (_, _) => _actions.OpenCertificateFolder();
        var certificateButtons = new FlowLayoutPanel { AutoSize = true };
        certificateButtons.Controls.AddRange([choose, openFolder]);

        _allowNetwork.Click += (_, _) => _actions.AllowNetwork();
        _forgetNetworks.Click += (_, _) => ForgetNetworks();
        var networkButtons = new FlowLayoutPanel { AutoSize = true };
        networkButtons.Controls.AddRange([_allowNetwork, _forgetNetworks]);

        var restart = new Button { Text = "Restart the host", AutoSize = true };
        restart.Click += (_, _) => _actions.Restart();

        var body = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(12) };
        body.Controls.AddRange([
            Heading("Start with Windows"), _startWithWindows, _startNote,
            Heading("HTTPS"), _certificate, certificateButtons,
            Heading("Network"), _network, networkButtons,
            Heading("Host"), restart,
        ]);
        _settingsTab.Controls.Add(body);
    }

    private static Label Heading(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
        Margin = new Padding(0, 14, 0, 4),
    };

    private void ForgetNetworks()
    {
        if (_controller.Runtime is not { } runtime)
        {
            return;
        }

        if (MessageBox.Show(this, "Forget every network you allowed? Phones can't connect until you allow this network again.", "Forget networks", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        {
            return;
        }

        var count = runtime.ForgetNetworks(out var error);
        AddActivity(error is null ? $"Forgot {count} allowed network(s). Restart the host to allow this network again." : $"Allowed networks: {error}.");
    }

    /// <summary>Opens a folder in Explorer (the certificate folder); never a file.</summary>
    public static void OpenFolder(string folder)
    {
        if (Directory.Exists(folder))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true })?.Dispose();
        }
    }
}
