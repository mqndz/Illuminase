namespace Illuminase.Core.Notch;

public enum NotchActivationState
{
    /// <summary>Collapsed. Note this is a resting state, not a hidden one - the capsule is on screen.</summary>
    Idle,

    /// <summary>The cursor is on the capsule but the dwell has not elapsed, so nothing has moved yet.</summary>
    Pending,

    /// <summary>Expanded.</summary>
    Open,

    /// <summary>The cursor has left an expanded panel; collapsing unless it comes straight back.</summary>
    Closing,
}

/// <summary>
/// The dwell/hysteresis state machine for the hover-reveal notch: a cursor merely sweeping across
/// the top of the screen must not expand it, and a cursor that leaves for an instant must not
/// collapse it.
///
/// <c>Idle -&gt; Pending -&gt; Open -&gt; Closing -&gt; Idle</c>. A pure state machine with no timers and
/// no WPF dependency of its own - the caller owns the actual <c>DispatcherTimer</c>s and calls
/// <see cref="OnDwellElapsed"/>/<see cref="OnCloseDebounceElapsed"/> when they fire. That is what
/// keeps it unit-testable, and it lives in Illuminase.Core rather than Illuminase.App because Illuminase.Tests
/// deliberately does not reference the WPF app project - the same reason NotchGeometry is here.
///
/// The caller drives this by polling the cursor, so every entry point must be safe to call
/// repeatedly in the same state. <see cref="CloseStarted"/> exists precisely because one of them
/// was not: see its remarks.
/// </summary>
public sealed class NotchActivationController
{
    private NotchActivationState _state = NotchActivationState.Idle;

    public NotchActivationState State
    {
        get => _state;
        private set
        {
            if (_state == value) return;
            Log.Debug($"Notch: {_state} -> {value}");
            _state = value;
        }
    }

    /// <summary>The cursor arrived; start the dwell timer that decides whether this becomes an expansion.</summary>
    public event Action? DwellStarted;

    /// <summary>The dwell elapsed while still hovering; expand.</summary>
    public event Action? Expand;

    /// <summary>
    /// The cursor just left an expanded panel: the <c>Open -&gt; Closing</c> transition, raised once
    /// per transition and never again while the state stays <c>Closing</c>.
    ///
    /// The caller must start its close-debounce timer from here rather than from its own poll.
    /// It used to do the latter, guarded only by "the state is Closing" - which is still true on
    /// every subsequent tick, so a 250ms timer was stopped and restarted every 60ms and could
    /// never elapse. The notch expanded once and then stayed expanded for good.
    /// </summary>
    public event Action? CloseStarted;

    /// <summary>The close debounce elapsed with the cursor still away; collapse.</summary>
    public event Action? Collapse;

    /// <summary>The cursor is on the capsule or the expanded panel.</summary>
    public void OnPointerEntered()
    {
        switch (State)
        {
            case NotchActivationState.Idle:
                State = NotchActivationState.Pending;
                DwellStarted?.Invoke();
                break;

            case NotchActivationState.Closing:
                // Came back before the debounce fired. Stays open - SetExpanded is idempotent, so
                // there is deliberately nothing to re-trigger and no animation to restart.
                State = NotchActivationState.Open;
                break;
        }
    }

    /// <summary>
    /// The cursor is away. Deliberately a no-op once the state is already <c>Closing</c> or
    /// <c>Idle</c>, so the caller's cursor watch can call this on every tick without effect.
    /// </summary>
    public void OnPointerExited()
    {
        switch (State)
        {
            case NotchActivationState.Pending:
                // A sweep straight through: the dwell never elapsed, so nothing ever moved and
                // there is nothing to collapse. Just disarm.
                State = NotchActivationState.Idle;
                break;

            case NotchActivationState.Open:
                State = NotchActivationState.Closing;
                CloseStarted?.Invoke();
                break;
        }
    }

    /// <summary>Call when the dwell timer fires. A no-op if the cursor already left.</summary>
    public void OnDwellElapsed()
    {
        if (State != NotchActivationState.Pending) return;
        State = NotchActivationState.Open;
        Expand?.Invoke();
    }

    /// <summary>Call when the close-debounce timer fires. A no-op if the cursor already came back.</summary>
    public void OnCloseDebounceElapsed()
    {
        if (State != NotchActivationState.Closing) return;
        State = NotchActivationState.Idle;
        Collapse?.Invoke();
    }

    /// <summary>
    /// Collapse immediately regardless of state - used when the notch is suppressed entirely
    /// (Illuminase takes the foreground, a fullscreen app appears, playback stops).
    /// </summary>
    public void ForceIdle()
    {
        if (State == NotchActivationState.Idle) return;

        var wasExpanded = State is NotchActivationState.Open or NotchActivationState.Closing;
        State = NotchActivationState.Idle;
        if (wasExpanded) Collapse?.Invoke();
    }
}
