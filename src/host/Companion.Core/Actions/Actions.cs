using Companion.Core.Keyboard;

namespace Companion.Core.Actions;

/// <summary>
/// How much an action could do beyond what a paired phone can already do (docs/reports/m1-plan.md §6.2).
/// A paired phone with the keyboard already controls the PC, so tiers guard against configuration
/// accidents and imported layouts, not against a malicious phone.
/// </summary>
public enum ActionTier
{
    /// <summary>Same as typing it: <c>keys</c>. Any session with the keyboard feature.</summary>
    InputEquivalent,
}

/// <summary>
/// A typed action from the closed set the host understands. Nothing here can name a program, a path,
/// a command or a URL: those kinds don't exist, so the schema can't express them. Each definition is
/// validated when it is parsed (<c>action.run</c>) and executed by the input dispatcher.
/// </summary>
public abstract record ActionDefinition
{
    /// <summary>The wire name of the kind (<c>keys</c>).</summary>
    public abstract string Kind { get; }

    public abstract ActionTier Tier { get; }
}

/// <summary>
/// <c>{"kind":"keys","chords":[["ctrl","KeyC"]]}</c>: 1 to <see cref="MaxChords"/> chords, pressed in
/// order as one atomic batch, so nothing stays held afterwards. Each chord is up to four distinct
/// modifiers followed by at most one key (a chord of modifiers alone taps them, e.g. Win for Start).
/// </summary>
public sealed record KeysAction(IReadOnlyList<KeyChord> Chords) : ActionDefinition
{
    public const int MaxChords = 4;

    public override string Kind => "keys";

    public override ActionTier Tier => ActionTier.InputEquivalent;

    public bool Equals(KeysAction? other) => other is not null && Chords.SequenceEqual(other.Chords);

    public override int GetHashCode() => Chords.Aggregate(0, (hash, chord) => HashCode.Combine(hash, chord));

    public override string ToString() => $"KeysAction {{ {Chords.Count} chord(s) }}"; // Key names stay out of logs.
}
