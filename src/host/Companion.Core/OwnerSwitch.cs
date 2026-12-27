namespace Companion.Core;

/// <summary>
/// An on/off choice that only the owner changes, on the PC (M2.5: Now Playing, power from the phone). No message from a
/// phone can change it; the host reads it for every request.
/// </summary>
public sealed class OwnerSwitch(bool enabled)
{
    private volatile bool _enabled = enabled;

    /// <summary>Raised after <see cref="Enabled"/> changes (on the thread that changed it).</summary>
    public event Action? Changed;

    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value)
            {
                return;
            }

            _enabled = value;
            Changed?.Invoke();
        }
    }
}
