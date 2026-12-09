namespace Sorcha;

// /sorcha test guided: a manual check that prompts in chat for each step (navigation, Saved looks, Escape) and waits
// for it to be done in the UI, then verifies that Escape restores the session.
internal sealed partial class SorchaWindow
{
    private enum GuidedTestStep
    {
        Idle,
        WaitingForStudio,
        WaitingForBody,
        WaitingForFace,
        WaitingForLooksOpen,
        WaitingForLooksClosed,
        WaitingForEscape,
        WaitingForExit,
    }

    private static readonly int GuidedBodySection = AppearanceNavigation.Locate(ModCatalog.BodyParts).Section;

    private GuidedTestStep guidedTestStep;
    private ulong guidedTestDeadline;

    public void StartGuidedTest()
    {
        if (!CanStartTest("[Sorcha guided]", "guided"))
            return;

        guidedTestStep = GuidedTestStep.WaitingForStudio;
        guidedTestDeadline = pluginInterface.UiBuilder.FrameCount + LongTestTimeoutFrames;
        Trace("test.guided.start", true, "Guided test started.");
        chatGui.Print("[Sorcha guided] Starting the guided navigation, Saved looks, Escape, and restoration checks.");
        Open();
    }

    private void AdvanceGuidedTest()
    {
        if (guidedTestStep == GuidedTestStep.Idle)
            return;

        var frame = pluginInterface.UiBuilder.FrameCount;
        if (frame > guidedTestDeadline)
        {
            FailGuidedTest("Timed out while waiting for the requested action.");
            return;
        }

        switch (guidedTestStep)
        {
            case GuidedTestStep.WaitingForStudio:
                if (!brio.IsActive)
                    return;

                if (frame < studioSettledFrame)
                    return;

                if (!brio.IsActorInView)
                {
                    FailGuidedTest(brio.ActorViewStatus);
                    return;
                }

                if (selectedSection != 0 || selectedCategory != 0)
                {
                    FailGuidedTest("Sorcha did not open on Face.");
                    return;
                }

                Trace("test.guided.default", true, "Face selected.");
                guidedTestStep = GuidedTestStep.WaitingForBody;
                guidedTestDeadline = frame + LongTestTimeoutFrames;
                chatGui.Print("[Sorcha guided] 1/5 PASS - Face is the default. Select Body.");
                break;

            case GuidedTestStep.WaitingForBody:
                if (selectedSection != GuidedBodySection)
                    return;
                if (selectedCategory != 0)
                {
                    FailGuidedTest("Body did not select its list.");
                    return;
                }

                Trace("test.guided.body", true, "Body selected.");
                guidedTestStep = GuidedTestStep.WaitingForFace;
                guidedTestDeadline = frame + LongTestTimeoutFrames;
                chatGui.Print("[Sorcha guided] 2/5 PASS - Body selected. Select Face.");
                break;

            case GuidedTestStep.WaitingForFace:
                if (selectedSection != 0)
                    return;
                if (selectedCategory != 0)
                {
                    FailGuidedTest("Face did not select its list.");
                    return;
                }

                Trace("test.guided.face", true, "Face selected again.");
                guidedTestStep = GuidedTestStep.WaitingForLooksOpen;
                guidedTestDeadline = frame + LongTestTimeoutFrames;
                chatGui.Print("[Sorcha guided] 3/5 PASS - Face selected again. Open Saved looks.");
                break;

            case GuidedTestStep.WaitingForLooksOpen:
                if (selectedSection != LooksSection)
                    return;

                Trace("test.guided.looks-open", true, "Saved looks opened.");
                guidedTestStep = GuidedTestStep.WaitingForLooksClosed;
                guidedTestDeadline = frame + LongTestTimeoutFrames;
                chatGui.Print("[Sorcha guided] 4/5 PASS - Saved looks opened in the inspector. Select Face.");
                break;

            case GuidedTestStep.WaitingForLooksClosed:
                if (selectedSection != 0)
                    return;

                Trace("test.guided.looks-close", true, "Saved looks returned to Face.");
                guidedTestStep = GuidedTestStep.WaitingForEscape;
                guidedTestDeadline = frame + LongTestTimeoutFrames;
                chatGui.Print("[Sorcha guided] Saved looks closed. Press Escape to verify cleanup.");
                break;

            case GuidedTestStep.WaitingForEscape:
                if (!isOpen)
                    FailGuidedTest("Sorcha closed without the expected Escape input.");
                break;

            case GuidedTestStep.WaitingForExit:
                if (brio.IsGPosing || !IsSessionRestored)
                    return;

                FinishGuidedTest(
                    !isOpen,
                    !isOpen
                        ? "Navigation, Saved looks, Escape, and restoration checks passed."
                        : "Escape cleanup restored the session but did not close Sorcha.");
                break;
        }
    }

    private void CompleteGuidedEscape(bool expected)
    {
        if (!expected)
        {
            FailGuidedTest("Escape was pressed before the guided steps completed.");
            return;
        }

        Trace("test.guided.escape", true, "Escape closed Sorcha and requested cleanup.");
        guidedTestStep = GuidedTestStep.WaitingForExit;
        guidedTestDeadline = pluginInterface.UiBuilder.FrameCount + 600;
    }

    private void FailGuidedTest(string detail)
    {
        var cleaned = RestoreAndStop();
        if (cleaned)
            isOpen = false;
        FinishGuidedTest(false, cleaned ? detail : $"{detail} Automatic cleanup also failed.");
    }

    private void FinishGuidedTest(bool passed, string detail)
    {
        Trace("test.guided.finish", passed, detail);
        chatGui.Print($"[Sorcha guided] {(passed ? "PASS" : "FAIL")} - {detail} See dalamud.log for the sanitized trace.");
        guidedTestStep = GuidedTestStep.Idle;
    }
}
