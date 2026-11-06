using Companion.Core.Input;
using Companion.Core.Transfers;

namespace Companion.Core.Keyboard;

/// <summary>The codes of <c>input.refused</c> (protocol fixtures: <c>keyboard.errors</c>). Never the text or key.</summary>
public static class KeyboardErrors
{
    /// <summary>
    /// The edit's context was closed (by a click, key, shortcut, hold, release, Paste in PC app or Type it),
    /// a refused edit closed it, the PC's focused window or control changed, or a new context did not
    /// start empty. The phone starts over in a new context.
    /// </summary>
    public const string ContextChanged = "context_changed";

    /// <summary>An action meant for one app (M1.5) while another app is in front on the PC; nothing was pressed.</summary>
    public const string WrongApp = "wrong_app";

    public static IReadOnlyList<string> All { get; } =
        [TransferErrors.ModifierHeld, TransferErrors.ElevatedTarget, TransferErrors.NoTarget, TransferErrors.InputFailed, ContextChanged, WrongApp];

    /// <summary>The code for an outcome, or null when the input was applied.</summary>
    public static string? Code(TextInputOutcome outcome) => outcome switch
    {
        TextInputOutcome.Sent => null,
        TextInputOutcome.ModifierHeld => TransferErrors.ModifierHeld,
        TextInputOutcome.ElevatedTarget => TransferErrors.ElevatedTarget,
        TextInputOutcome.NoTarget => TransferErrors.NoTarget,
        TextInputOutcome.ContextChanged => ContextChanged,
        TextInputOutcome.WrongApp => WrongApp,
        _ => TransferErrors.InputFailed,
    };
}
