using Illuminase.Core.Notch;
using Xunit;

namespace Illuminase.Tests;

/// <summary>
/// The notch's dwell/hysteresis state machine, and specifically its close path.
///
/// This is here because of a bug that shipped: the caller polls the cursor every 60ms and called
/// <see cref="NotchActivationController.OnPointerExited"/> on every tick while it stayed outside,
/// then started its 250ms close-debounce timer whenever it saw the state was Closing. That is true
/// on every subsequent tick too, so the timer was restarted every 60ms and could never elapse -
/// the notch opened and then stayed open for good. The fix made the close a one-shot
/// <see cref="NotchActivationController.CloseStarted"/> event, and these tests pin that down: the
/// transition fires exactly once no matter how many times a level-triggered caller repeats itself.
/// </summary>
public class NotchActivationControllerTests
{
    /// <summary>Drives the controller to Open the way the real caller does: enter, dwell, done.</summary>
    private static NotchActivationController Opened()
    {
        var controller = new NotchActivationController();
        controller.OnPointerEntered();
        controller.OnDwellElapsed();
        Assert.Equal(NotchActivationState.Open, controller.State);
        return controller;
    }

    [Fact]
    public void PointerExitedFromOpen_RaisesCloseStartedOnce()
    {
        var controller = Opened();
        var closeStarted = 0;
        controller.CloseStarted += () => closeStarted++;

        controller.OnPointerExited();

        Assert.Equal(NotchActivationState.Closing, controller.State);
        Assert.Equal(1, closeStarted);
    }

    [Fact]
    public void RepeatedPointerExitedWhileClosing_DoesNotRaiseCloseStartedAgain()
    {
        var controller = Opened();
        var closeStarted = 0;
        controller.CloseStarted += () => closeStarted++;

        // Exactly what the 60ms cursor watch does while the cursor stays away.
        for (var tick = 0; tick < 20; tick++) controller.OnPointerExited();

        Assert.Equal(NotchActivationState.Closing, controller.State);
        Assert.Equal(1, closeStarted);
    }

    [Fact]
    public void CloseDebounceElapsedWhileClosing_CollapsesToIdle()
    {
        var controller = Opened();
        var collapsed = 0;
        controller.Collapse += () => collapsed++;

        controller.OnPointerExited();
        for (var tick = 0; tick < 5; tick++) controller.OnPointerExited();
        controller.OnCloseDebounceElapsed();

        Assert.Equal(NotchActivationState.Idle, controller.State);
        Assert.Equal(1, collapsed);
    }

    [Fact]
    public void PointerReturningBeforeDebounceElapses_StaysOpenAndSuppressesTheCollapse()
    {
        var controller = Opened();
        var collapsed = 0;
        controller.Collapse += () => collapsed++;

        controller.OnPointerExited();
        controller.OnPointerEntered();

        Assert.Equal(NotchActivationState.Open, controller.State);

        // The debounce timer the caller started is not cancellable in this class - it fires anyway
        // and must recognise that the cursor came back.
        controller.OnCloseDebounceElapsed();

        Assert.Equal(NotchActivationState.Open, controller.State);
        Assert.Equal(0, collapsed);
    }

    /// <summary>
    /// A cursor sweeping across the top of the screen on its way somewhere else. Nothing may
    /// move: not an expansion, and not a collapse either, because with the anticipation nudge
    /// gone there is no longer anything visible to ease back down.
    /// </summary>
    [Fact]
    public void LeavingBeforeTheDwellElapses_NeverMovesTheNotchAtAll()
    {
        var controller = new NotchActivationController();
        var expanded = 0;
        var collapsed = 0;
        controller.Expand += () => expanded++;
        controller.Collapse += () => collapsed++;

        controller.OnPointerEntered();
        controller.OnPointerExited();
        controller.OnDwellElapsed();

        Assert.Equal(NotchActivationState.Idle, controller.State);
        Assert.Equal(0, expanded);
        Assert.Equal(0, collapsed);
    }

    [Fact]
    public void ForceIdleFromClosing_CollapsesOnce()
    {
        var controller = Opened();
        var collapsed = 0;
        controller.Collapse += () => collapsed++;

        controller.OnPointerExited();
        controller.ForceIdle();
        controller.ForceIdle();

        Assert.Equal(NotchActivationState.Idle, controller.State);
        Assert.Equal(1, collapsed);
    }
}
