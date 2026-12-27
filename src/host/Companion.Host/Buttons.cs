using System.Security.Cryptography;
using Companion.Core.Buttons;
using Companion.Core.Input;
using Companion.Core.Keyboard;
using Companion.Core.Protocol;
using Companion.Core.Transfers;

namespace Companion.Host;

/// <summary>
/// The owner's buttons for the app's lifetime (M2.5): read from the store once, changed only by the owner on the PC. The
/// phone sees them through <see cref="ButtonsService"/> and presses one by its id; nothing it sends can add or change one.
/// </summary>
public sealed class ButtonBoard
{
    private readonly IButtonStore _store;
    private readonly Lock _gate = new();
    private IReadOnlyList<ButtonDefinition> _buttons;

    public ButtonBoard(IButtonStore store)
    {
        _store = store;
        var read = store.Load();
        _buttons = read.Buttons;
        LoadProblem = read.Problem;
    }

    /// <summary>Raised after the owner saved a change (on the thread that saved it).</summary>
    public event Action? Changed;

    /// <summary>Why some buttons in the store couldn't be used when Companion started; null when all were fine.</summary>
    public string? LoadProblem { get; }

    public IReadOnlyList<ButtonDefinition> Buttons
    {
        get
        {
            lock (_gate)
            {
                return _buttons;
            }
        }
    }

    public ButtonDefinition? Find(string id) => Buttons.FirstOrDefault(b => string.Equals(b.Id, id, StringComparison.Ordinal));

    /// <summary>
    /// Keeps <paramref name="buttons"/> as the owner's list, in this order: checked against <see cref="ButtonRules"/>, saved,
    /// then shown on the phone. Returns why it couldn't, in the owner's words, or null.
    /// </summary>
    public string? Save(IReadOnlyList<ButtonDefinition> buttons)
    {
        if (buttons.Count > ButtonsProtocol.MaxButtons)
        {
            return $"Companion keeps up to {ButtonsProtocol.MaxButtons} buttons.";
        }

        foreach (var button in buttons)
        {
            if (ButtonRules.Problem(button) is { } problem)
            {
                return problem;
            }
        }

        if (buttons.Select(b => b.Id).Distinct(StringComparer.Ordinal).Count() != buttons.Count)
        {
            return "Two buttons have the same id.";
        }

        try
        {
            _store.Save(buttons);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            return $"Companion couldn't save your buttons: {ex.Message}";
        }

        lock (_gate)
        {
            _buttons = [.. buttons];
        }

        Changed?.Invoke();
        return null;
    }
}

/// <summary>What the owner sees in Activity after a press: who, which kind, and what happened (never the label or target).</summary>
public sealed record ButtonPressReport(string DeviceName, ButtonKind Kind, string? Error);

/// <summary>
/// The owner's buttons as phones see and press them (M2.5). A press is looked up by id in the owner's list; keys go through
/// the session's input lease on the receive loop, in order with the rest of the input; text is typed in chunks on a task of
/// its own (one at a time); files, apps, folders and sites open through <see cref="IShellLauncher"/> off the receive loop.
/// </summary>
public sealed class ButtonsService(ButtonBoard board, IShellLauncher shell, IButtonIcons icons, TimeProvider time)
{
    public ButtonBoard Board { get; } = board;

    internal IShellLauncher Shell { get; } = shell;

    internal TimeProvider Time { get; } = time;

    /// <summary>Raised after every press (on a worker): for Activity and the dry run's console line.</summary>
    public event Action<ButtonPressReport>? Pressed;

    internal void Report(ButtonPressReport report) => Pressed?.Invoke(report);

    /// <summary>
    /// The buttons as the phone shows them: the icon the owner chose, or an app's own icon (an app button with none chosen),
    /// or the kind's icon. Exactly one of icon and image.
    /// </summary>
    internal IReadOnlyList<ButtonInfo> Describe() =>
        [.. Board.Buttons.Select(button =>
        {
            string? image = null;
            if (button.Icon is null && button.Kind == ButtonKind.App && button.Path is { } path)
            {
                image = SafeIcon(button.Kind, path);
            }

            var icon = image is null ? button.Icon ?? ButtonIconSet.DefaultFor(button.Kind) : null;
            var hint = button.Kind == ButtonKind.Keys && button.Chords is { Count: > 0 } chords ? KeyNames.Of(chords) : null;
            return new ButtonInfo(button.Id, button.Label, ButtonRules.WireKind(button.Kind), button.Color, icon, image, hint);
        })];

    private string? SafeIcon(ButtonKind kind, string path)
    {
        try
        {
            var png = icons.PngBase64(kind, path);
            return png is { Length: > 0 and <= ButtonsProtocol.MaxImageChars } ? png : null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null; // An app's own icon is a nicety: the button shows the kind's icon instead.
        }
    }
}

/// <summary>What a session's buttons need from its connection.</summary>
internal interface IButtonsChannel
{
    /// <summary>The session's input lease while it is active; null once it ends.</summary>
    InputLease? Lease { get; }

    Task SendButtonsStateAsync(ButtonsStateMessage state);

    Task SendButtonsResultAsync(ButtonsResultMessage result);

    /// <summary>Keys or text are about to be injected (the desktop app pauses what would be in the way).</summary>
    void Injecting();
}

/// <summary>One session's side of the owner's buttons: the list when it starts and whenever the owner changes it, and the presses.</summary>
internal sealed class ButtonsSession(ButtonsService service, IButtonsChannel channel, Func<string?> deviceName)
{
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _ended = new();
    private readonly SemaphoreSlim _stateLock = new(1, 1);
    private bool _started;
    private bool _typing;

    /// <summary>Sends the owner's buttons now (from a worker: an app's icon may take the shell a moment) and on every change.</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_started || _ended.IsCancellationRequested)
            {
                return;
            }

            _started = true;
        }

        service.Board.Changed += OnChanged;
        _ = Task.Run(SendStateAsync);
    }

    private void OnChanged() => _ = Task.Run(SendStateAsync);

    private async Task SendStateAsync()
    {
        if (_ended.IsCancellationRequested)
        {
            return;
        }

        await _stateLock.WaitAsync();
        try
        {
            if (!_ended.IsCancellationRequested)
            {
                await channel.SendButtonsStateAsync(new ButtonsStateMessage(service.Describe())); // Always the latest list.
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The connection is going away; the next session gets the list.
        }
        finally
        {
            _stateLock.Release();
        }
    }

    public async Task OnRunAsync(ButtonsRunMessage press)
    {
        if (service.Board.Find(press.Id) is not { } button)
        {
            await AnswerAsync(press, null, ButtonsProtocol.Errors.Unknown);
            return;
        }

        switch (button.Kind)
        {
            case ButtonKind.Keys:
                // Like action.run: one atomic batch on the receive loop, in order with the touchpad and the keyboard.
                channel.Injecting();
                var outcome = channel.Lease?.SendChords(button.Chords!) ?? TextInputOutcome.Failed;
                await AnswerAsync(press, button, TransferSession.Code(outcome));
                return;
            case ButtonKind.Text:
                lock (_gate)
                {
                    if (_typing)
                    {
                        _ = AnswerAsync(press, button, ButtonsProtocol.Errors.Busy);
                        return;
                    }

                    _typing = true;
                }

                _ = Task.Run(() => TypeAsync(press, button));
                return;
            default:
                _ = Task.Run(() => OpenAsync(press, button));
                return;
        }
    }

    private async Task TypeAsync(ButtonsRunMessage press, ButtonDefinition button)
    {
        string? error = null;
        try
        {
            channel.Injecting();
            foreach (var chunk in TypingPlan.Chunks(TransferText.ToLf(button.Text!)))
            {
                _ended.Token.ThrowIfCancellationRequested();
                var lease = channel.Lease ?? throw new OperationCanceledException();
                if (TransferSession.Code(lease.TypeText(chunk)) is { } failure)
                {
                    error = failure;
                    break;
                }

                await Task.Delay(TransferSession.TypingPause, service.Time, _ended.Token);
            }
        }
        catch (OperationCanceledException)
        {
            return; // The session ended: nobody to answer.
        }
        finally
        {
            lock (_gate)
            {
                _typing = false;
            }
        }

        await AnswerAsync(press, button, error);
    }

    private async Task OpenAsync(ButtonsRunMessage press, ButtonDefinition button)
    {
        var target = button.Kind == ButtonKind.Website ? button.Url! : button.Path!;
        LaunchOutcome outcome;
        try
        {
            outcome = await service.Shell.OpenAsync(button.Kind, target, _ended.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            outcome = LaunchOutcome.Failed;
        }

        await AnswerAsync(press, button, outcome switch
        {
            LaunchOutcome.Opened => null,
            LaunchOutcome.Missing => ButtonsProtocol.Errors.Missing,
            _ => ButtonsProtocol.Errors.Failed,
        });
    }

    private async Task AnswerAsync(ButtonsRunMessage press, ButtonDefinition? button, string? error)
    {
        if (button is not null)
        {
            service.Report(new ButtonPressReport(deviceName() ?? "A phone", button.Kind, error));
        }

        try
        {
            await channel.SendButtonsResultAsync(new ButtonsResultMessage(press.Req, press.Id, error is null, error));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The connection is going away.
        }
    }

    /// <summary>Every session end path: no more lists, and typing stops between chunks.</summary>
    public void Abort()
    {
        lock (_gate)
        {
            if (_ended.IsCancellationRequested)
            {
                return;
            }

            _ended.Cancel();
        }

        service.Board.Changed -= OnChanged;
    }
}

/// <summary>The dry run's launcher: says what it would open (the kind only), opens nothing.</summary>
internal sealed class DryRunShellLauncher(Action<string> say) : IShellLauncher
{
    public Task<LaunchOutcome> OpenAsync(ButtonKind kind, string target, CancellationToken token)
    {
        say($"[dry-run] would open {kind switch { ButtonKind.Folder => "a folder", ButtonKind.Website => "a website", _ => "an app or file" }}");
        return Task.FromResult(LaunchOutcome.Opened);
    }
}

/// <summary>The Activity line for a press: who and what kind, never the label, path, address or text.</summary>
internal static class ButtonWords
{
    public static string Describe(ButtonPressReport report)
    {
        var device = report.DeviceName is { Length: > 0 } name ? $"“{name}”" : "your phone";
        var what = report.Kind switch
        {
            ButtonKind.App => "an app or file",
            ButtonKind.Folder => "a folder",
            ButtonKind.Website => "a website",
            ButtonKind.Text => "a text",
            _ => "keys",
        };
        var done = report.Kind switch
        {
            ButtonKind.Text => "typed a text",
            ButtonKind.Keys => "pressed keys",
            _ => $"opened {what}",
        };
        return report.Error switch
        {
            null => $"Buttons: {device} {done}.",
            ButtonsProtocol.Errors.Missing => $"Buttons: {device} pressed a button for {what} that isn't there any more. Edit it in Buttons.",
            ButtonsProtocol.Errors.Failed => $"Buttons: {device} pressed a button, but Windows couldn't open {what}.",
            ButtonsProtocol.Errors.Busy => $"Buttons: {device} pressed a text button while another was still typing.",
            ButtonsProtocol.Errors.Unknown => $"Buttons: {device} pressed a button that no longer exists.",
            TransferErrors.ElevatedTarget => $"Buttons: {device} pressed a button, but the app in front runs as administrator, so Windows blocked it.",
            TransferErrors.ModifierHeld => $"Buttons: {device} pressed a button while a key was held down on the PC.",
            TransferErrors.NoTarget => $"Buttons: {device} pressed a button, but nothing on the PC was ready for typing.",
            _ => $"Buttons: {device} pressed a button, but it didn't work.",
        };
    }
}
