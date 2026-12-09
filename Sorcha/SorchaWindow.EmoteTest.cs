namespace Sorcha;

// /sorcha test emote: GPose must not keep looping the emote the character last used. tools\Invoke-SorchaHarness.ps1
// -Test emote sends /wave first (nearby players see it), so it runs only by name. The test checks that the player's
// character remembers that emote, opens the studio, redraws the actor the way every mod preview does, and requires the
// standing idle on every frame for two seconds after the redraw: an emote GPose loops would replace it within that time.
//
// The studio locks idle the way Brio's animation control does (AnimLock mode with idle as the base override,
// BrioPreview.NormalizeActorStance). These do not stop the loop after /wave (emote row 16, timeline 706): clearing the
// GPose actor's EmoteController.EmoteId when it connects (it is 0 then); clearing it and replaying idle every frame
// (the game hands the actor row 16 and 706 on the base slot 0.57 s after it connects, and again about every 1.06 s,
// the wave's length, even with the emote cleared in between); clearing the character's own EmoteId and playing idle on
// its base slot just before entering GPose (entering GPose itself sets them to 0 and 3 about 0.15 s in, yet the actor
// still gets row 16). So the emote GPose replays is kept somewhere else.
internal sealed partial class SorchaWindow
{
    private enum EmoteTestStep
    {
        Idle,
        WaitingForStudio,
        WaitingForRedraw,
        Watching,
        WaitingForClose,
    }

    // Two seconds of frames after the redraw settles; /wave lasts about 1.5 s, so a loop shows within it.
    private const ulong EmoteTestWatchFrames = 120;

    private EmoteTestStep emoteTestStep;
    private ulong emoteTestDeadline;
    private ulong emoteTestNextFrame;
    private ushort emoteTestPlayerEmote;

    public void StartEmoteTest()
    {
        if (!CanStartTest("[Sorcha emote]", "emote"))
            return;
        if (brio.LocalPlayerEmote() is not { } emote || emote == 0)
        {
            Trace("test.emote.finish", false, "The character remembers no emote, so there is nothing to loop. Use an emote such as /wave first.");
            chatGui.Print("[Sorcha emote] FAIL - Use an emote such as /wave first.");
            return;
        }
        emoteTestPlayerEmote = emote;
        emoteTestStep = EmoteTestStep.WaitingForStudio;
        emoteTestDeadline = pluginInterface.UiBuilder.FrameCount + PresentationTestTimeoutFrames;
        emoteTestNextFrame = 0;
        Trace("test.emote.start", true, $"The character remembers emote row {emote}; opening the studio.");
        Open();
    }

    private void AdvanceEmoteTest()
    {
        if (emoteTestStep == EmoteTestStep.Idle)
            return;

        var frame = pluginInterface.UiBuilder.FrameCount;
        if (frame > emoteTestDeadline)
        {
            FailEmoteTest($"Timed out ({emoteTestStep}).");
            return;
        }

        switch (emoteTestStep)
        {
            case EmoteTestStep.WaitingForStudio:
                if (!brio.IsActive || studioSettledFrame == 0 || frame < studioSettledFrame)
                    return;
                if (emoteTestNextFrame == 0)
                    emoteTestNextFrame = studioSettledFrame + 90;
                if (frame < emoteTestNextFrame)
                    return;
                if (!brio.IsActorStanding)
                {
                    FailEmoteTest($"The studio opened on something other than the standing idle ({DescribeStance(brio.ReadLocalActorStance())}).");
                    return;
                }
                if (brio.Actor is not { } actor)
                {
                    FailEmoteTest("The studio lost its actor.");
                    return;
                }
                Trace("test.emote.open", true, $"The studio opened on the standing idle ({DescribeStance(brio.ReadLocalActorStance())}).");
                preview.Redraw(actor);
                emoteTestStep = EmoteTestStep.WaitingForRedraw;
                emoteTestNextFrame = frame + StudioTransitionFrames;
                break;

            case EmoteTestStep.WaitingForRedraw:
                if (frame < emoteTestNextFrame || brio.IsCatchingUpAfterRedraw || brio.IsLocalActorModelShown() != true)
                    return;
                emoteTestStep = EmoteTestStep.Watching;
                emoteTestNextFrame = frame + EmoteTestWatchFrames;
                break;

            case EmoteTestStep.Watching:
                if (!brio.IsActorStanding)
                {
                    FailEmoteTest($"After a redraw the actor left its standing idle, {EmoteTestWatchFrames - (emoteTestNextFrame - frame)} frame(s) into the watch ({DescribeStance(brio.ReadLocalActorStance())}; the character's emote is row {emoteTestPlayerEmote}).");
                    return;
                }
                if (frame < emoteTestNextFrame)
                    return;
                Trace("test.emote.redraw", true, $"The actor stayed on its standing idle for {EmoteTestWatchFrames} frames after a redraw ({DescribeStance(brio.ReadLocalActorStance())}).");
                Close();
                emoteTestStep = EmoteTestStep.WaitingForClose;
                break;

            case EmoteTestStep.WaitingForClose:
                if (isOpen || ExitFadeOpacity > 0f)
                    return;
                FinishEmoteTest(true, $"With emote row {emoteTestPlayerEmote} remembered, the studio stood idle after opening and after a redraw, and closed.");
                break;
        }
    }

    private void FailEmoteTest(string detail)
    {
        var cleaned = RestoreAndStop();
        if (cleaned)
            isOpen = false;
        FinishEmoteTest(false, cleaned ? detail : $"{detail} Automatic cleanup also failed.");
    }

    private void FinishEmoteTest(bool passed, string detail)
    {
        Trace("test.emote.finish", passed, detail);
        chatGui.Print($"[Sorcha emote] {(passed ? "PASS" : "FAIL")} - {detail} See dalamud.log for the sanitized trace.");
        emoteTestStep = EmoteTestStep.Idle;
    }
}
