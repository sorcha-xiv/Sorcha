using Dalamud.Bindings.ImGui;

namespace Sorcha;

// Whether Chat 2 disappears when the studio hides the game's HUD. Chat 2's "Hide when game UI is hidden" (on by default)
// sets its UiBuilder.DisableUserUiHide to false, and Dalamud then skips Chat 2's whole Draw while the HUD is hidden (when
// Dalamud's own "hide plugin UI with the game UI" option is on). Chat 2's IPC keeps reporting the chat visible and its
// settings window cannot draw either, so the player would get a studio without chat and no reason why.
//
// The check runs once per session, before the actor connects, behind the black loading screen. Once Chat 2's window is
// drawn with the HUD visible, it hides the HUD for HiddenFrames and watches the window, then shows the HUD again (the
// studio hides it for good when the actor connects). Comparing before and after keeps Chat 2's "Hide when inactive",
// which also stops the window, from being blamed. The result is HidesWithHud only when the hide alone stopped the window:
// it must also draw again once the HUD is back, since GPose may still be settling in while the HUD is hidden and a wrong
// HidesWithHud keeps the studio closed.
// Sorcha never changes Chat 2's settings; the onboarding card tells the player which one to turn off.
internal sealed class ChatTwoHudCheck(BrioPreview brio)
{
    internal enum Result
    {
        Pending,
        // Chat 2 kept drawing with the HUD hidden.
        Stays,
        HidesWithHud,
        // No answer (the window never drew with the HUD visible); the studio opens as it did before this check.
        Unknown,
    }

    private enum Phase
    {
        WaitingForWindow,
        HudHidden,
        // The window stopped with the HUD hidden; the HUD is back and the window must draw again.
        HudShownAgain,
    }

    // About a second for Chat 2's window to draw (it may still be coming back from GPose's own hiding).
    private const int WindowWaitFrames = 60;
    // Dalamud skips Chat 2 from the frame after the hide; a few frames leave no doubt.
    private const int HiddenFrames = 4;

    private Phase phase;
    private int windowWaitLeft;
    private int hiddenAtFrame;

    public Result Outcome { get; private set; }

    // Set only by /sorcha test open: the check runs for real (the HUD is hidden and shown again) but reports
    // HidesWithHud, so the test can reach the onboarding card without changing the player's Chat 2 settings.
    public bool SimulateHidesWithHud { get; set; }

    // Starts the check over: at the start of a session, and from the card's Retry.
    public void Reset()
    {
        if (phase == Phase.HudHidden && Outcome == Result.Pending)
            brio.ShowHudAfterChatCheck();
        phase = Phase.WaitingForWindow;
        windowWaitLeft = WindowWaitFrames;
        Outcome = Result.Pending;
    }

    // Called every update while the studio waits to connect its actor, with Chat 2 reported visible.
    public Result Advance()
    {
        if (Outcome != Result.Pending)
            return Outcome;
        var drawn = ChatTwoBridge.FramesSinceWindowDrawn() is <= 1;
        if (phase == Phase.WaitingForWindow)
        {
            if (!drawn)
                return --windowWaitLeft > 0 ? Result.Pending : Finish(Result.Unknown);
            // The player hid the HUD before opening the studio, and Chat 2 still draws.
            if (brio.NativeUiHidden)
                return Finish(SimulateHidesWithHud ? Result.HidesWithHud : Result.Stays);
            brio.HideHudForChatCheck();
            hiddenAtFrame = ImGui.GetFrameCount();
            phase = Phase.HudHidden;
            return Result.Pending;
        }
        if (phase == Phase.HudShownAgain)
            return drawn ? Finish(Result.HidesWithHud) : --windowWaitLeft > 0 ? Result.Pending : Finish(Result.Unknown);
        if (ImGui.GetFrameCount() < hiddenAtFrame + HiddenFrames)
            return Result.Pending;
        brio.ShowHudAfterChatCheck();
        if (SimulateHidesWithHud || drawn)
            return Finish(SimulateHidesWithHud ? Result.HidesWithHud : Result.Stays);
        phase = Phase.HudShownAgain;
        windowWaitLeft = WindowWaitFrames;
        return Result.Pending;
    }

    private Result Finish(Result result)
    {
        Outcome = result;
        return result;
    }
}
