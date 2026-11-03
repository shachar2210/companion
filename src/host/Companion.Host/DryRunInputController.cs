using Companion.Core.Input;

namespace Companion.Host;

/// <summary>
/// Accepts input without injecting it, for testing the host safely. Prints button transitions, paste
/// shortcuts, the number of typed characters and a periodic count of motion/scroll events (never
/// pointer trajectories or typed text).
/// </summary>
internal sealed class DryRunInputController : IInputController, IDisposable
{
    private readonly ConsoleUi _ui;
    private readonly Timer _summary;
    private int _moves;
    private int _scrolls;

    public DryRunInputController(ConsoleUi ui)
    {
        _ui = ui;
        _summary = new Timer(_ => PrintSummary(), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
    }

    public bool MoveBy(int dx, int dy)
    {
        Interlocked.Increment(ref _moves);
        return true;
    }

    public bool Scroll(int horizontal, int vertical)
    {
        Interlocked.Increment(ref _scrolls);
        return true;
    }

    public bool Zoom(int steps)
    {
        _ui.Info($"[dry-run] zoom {steps:+0;-0}");
        return true;
    }

    public bool StartDrag(MouseButton button, double directionX, double directionY)
    {
        _ui.Info($"[dry-run] {button.ToString().ToLowerInvariant()} down (drag start)");
        return true;
    }

    public bool SetButton(MouseButton button, ButtonState state)
    {
        _ui.Info($"[dry-run] {button.ToString().ToLowerInvariant()} {state.ToString().ToLowerInvariant()}");
        return true;
    }

    public TextInputOutcome Paste()
    {
        _ui.Info("[dry-run] paste (Ctrl+V)");
        return TextInputOutcome.Sent;
    }

    /// <summary>Counts only: typed text is never printed.</summary>
    public TextInputOutcome TypeText(string chunk)
    {
        _ui.Info($"[dry-run] typed {chunk.Length} character(s)");
        return TextInputOutcome.Sent;
    }

    public void Dispose()
    {
        _summary.Dispose();
        PrintSummary();
    }

    private void PrintSummary()
    {
        var moves = Interlocked.Exchange(ref _moves, 0);
        var scrolls = Interlocked.Exchange(ref _scrolls, 0);
        if (moves > 0 || scrolls > 0)
        {
            _ui.Info($"[dry-run] {moves} move(s), {scrolls} scroll(s)");
        }
    }
}
