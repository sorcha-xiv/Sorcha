using System.Diagnostics;

namespace Sorcha;

// /sorcha test covered: a piercing under the look's clothes is hidden, shows while Tattoos hides the outfit, is hidden
// again with the outfit back, and stays hidden on the character after the studio closes (CoveredPieces). It needs a worn
// look whose clothes cover a mod's piercing. It reads the attributes of the drawn models, and changes nothing in the look.
internal sealed partial class SorchaWindow
{
    private enum CoveredTestStep
    {
        Idle,
        WaitingForStudio,
        WaitingForHidden,
        WaitingForShown,
        WaitingForHiddenAgain,
        WaitingForExit,
    }

    private static readonly TimeSpan CoveredTestLimit = TimeSpan.FromSeconds(90);

    private CoveredTestStep coveredTestStep;
    private long coveredTestStarted;
    // A model still loading draws nothing for a moment, so each state must last this long.
    private static readonly TimeSpan CoveredTestHold = TimeSpan.FromSeconds(1);
    private long coveredTestHeld;
    private CoveredPieces.Hidden? coveredTestPiercing;

    public void StartCoveredTest()
    {
        if (!CanStartTest("[Sorcha covered]", "covered"))
            return;
        Trace("test.covered.start", true, "Opening the studio to hide and show a covered piercing.");
        chatGui.Print("[Sorcha covered] Taking the outfit off and on in GPose for a few seconds.");
        coveredTestPiercing = null;
        coveredTestHeld = 0;
        Open();
        coveredTestStep = CoveredTestStep.WaitingForStudio;
        coveredTestStarted = Stopwatch.GetTimestamp();
    }

    private void AdvanceCoveredTest()
    {
        if (coveredTestStep == CoveredTestStep.Idle)
            return;
        if (Stopwatch.GetElapsedTime(coveredTestStarted) > CoveredTestLimit)
        {
            FailCoveredTest(coveredTestStep == CoveredTestStep.WaitingForHidden && coveredTestPiercing is null
                ? "No piercing was hidden. Wear a look whose solid clothes cover a mod's piercing."
                : $"Timed out ({coveredTestStep}). {actionStatus}");
            return;
        }

        switch (coveredTestStep)
        {
            case CoveredTestStep.WaitingForStudio:
                if (!brio.IsActive || studioSettledFrame == 0 || pluginInterface.UiBuilder.FrameCount < studioSettledFrame + 30 || !glamourer.CanBare)
                    return;
                ShowPartForCoveredTest(ModCategory.Chest);
                coveredTestStep = CoveredTestStep.WaitingForHidden;
                break;

            case CoveredTestStep.WaitingForHidden:
                if (!HeldForCoveredTest(!glamourer.IsBare && coveredPieces.FirstHidden is { } found && brio.Actor is { } clothed && CoveredPieces.Draws(clothed, found) == false)
                    || coveredPieces.FirstHidden is not { } piercing)
                    return;
                coveredTestPiercing = piercing;
                Trace("test.covered.hidden", true, "The clothes hid the piercing.");
                ShowPartForCoveredTest(ModCategory.Tattoos);
                coveredTestStep = CoveredTestStep.WaitingForShown;
                break;

            case CoveredTestStep.WaitingForShown:
                if (!HeldForCoveredTest(glamourer.IsBare && coveredPieces.FirstHidden is null && brio.Actor is { } bare && CoveredPieces.Draws(bare, coveredTestPiercing!) == true))
                    return;
                Trace("test.covered.shown", true, "Without the outfit the piercing showed.");
                ShowPartForCoveredTest(ModCategory.Chest);
                coveredTestStep = CoveredTestStep.WaitingForHiddenAgain;
                break;

            case CoveredTestStep.WaitingForHiddenAgain:
                if (!HeldForCoveredTest(!glamourer.IsBare && coveredPieces.FirstHidden is not null && brio.Actor is { } dressed && CoveredPieces.Draws(dressed, coveredTestPiercing!) == false))
                    return;
                Trace("test.covered.again", true, "With the outfit back the piercing was hidden again.");
                Close();
                coveredTestStep = CoveredTestStep.WaitingForExit;
                break;

            case CoveredTestStep.WaitingForExit:
                if (!HeldForCoveredTest(!isOpen && IsSessionRestored && !brio.IsGPosing && coveredPieces.FirstHidden is not null
                    && objectTable.LocalPlayer is { } player && CoveredPieces.Draws(player, coveredTestPiercing!) == false))
                    return;
                FinishCoveredTest(true, "The piercing was hidden under the clothes, showed without them, and stayed hidden on the character after the studio closed.");
                break;
        }
    }

    // True once a state has been read on every frame for CoveredTestHold.
    private bool HeldForCoveredTest(bool now)
    {
        if (!now)
            coveredTestHeld = 0;
        else if (coveredTestHeld == 0)
            coveredTestHeld = Stopwatch.GetTimestamp();
        if (coveredTestHeld == 0 || Stopwatch.GetElapsedTime(coveredTestHeld) < CoveredTestHold)
            return false;
        coveredTestHeld = 0;
        return true;
    }

    // Tattoos hides the outfit by default and Chest shows it.
    private void ShowPartForCoveredTest(ModCategory part)
    {
        (selectedSection, selectedCategory) = AppearanceNavigation.Locate(part);
        SelectCategory();
    }

    private void FailCoveredTest(string detail)
    {
        var cleaned = !isOpen || RestoreAndStop();
        if (cleaned)
            isOpen = false;
        FinishCoveredTest(false, cleaned ? detail : $"{detail} Cleanup also failed; use Exit.");
    }

    private void FinishCoveredTest(bool passed, string detail)
    {
        Trace("test.covered.finish", passed, detail);
        chatGui.Print($"[Sorcha covered] {(passed ? "PASS" : "FAIL")} - {detail} See dalamud.log for the sanitized trace.");
        coveredTestStep = CoveredTestStep.Idle;
    }
}
