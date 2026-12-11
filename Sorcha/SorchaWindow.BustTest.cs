using System.Diagnostics;

namespace Sorcha;

// /sorcha test bust: shows bust sizes past 100 on a female body long enough to record (tools\Record-Sorcha.ps1 -Test
// bust). It opens Character > Body, which shows the body without its outfit, makes the actor female if it is not (a
// preview, like the Gender row), then holds bust size 100, the maximum (300), 100 and the maximum there with the slider on screen. Each size
// goes through the slider's path (PreviewNative) and must hold to the end of its stop. The maximum must then hold through
// a change to another race, which starts from the creator's defaults (KeepBustBoostBase). Exit puts
// everything back. The real character shares the studio's Glamourer state, so sync pairs may see the female preset
// for the test's 20 seconds, as with the presentation test.
internal sealed partial class SorchaWindow
{
    private enum BustTestStep
    {
        Idle,
        WaitingForStudio,
        Holding,
        WaitingForExit,
    }

    // Glamourer's Gender value for a female character.
    private const int FemaleGender = 1;
    private static readonly TimeSpan BustTestHold = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan BustTestLimit = TimeSpan.FromSeconds(90);
    private static readonly int[] BustTestStops = [100, BustBoost.Maximum, 100, BustBoost.Maximum];

    private BustTestStep bustTestStep;
    private long bustTestStarted;
    private long bustTestStopStarted;
    private int bustTestStop;
    private bool bustTestRaceChanged;

    public void StartBustTest()
    {
        if (!CanStartTest("[Sorcha bust]", "bust"))
            return;
        Trace("test.bust.start", true, $"Opening the studio to show bust sizes 100 and {BustBoost.Maximum} on a female body.");
        chatGui.Print($"[Sorcha bust] Showing bust sizes 100 and {BustBoost.Maximum} in GPose for about 20 seconds.");
        Open();
        bustTestStep = BustTestStep.WaitingForStudio;
        bustTestRaceChanged = false;
        bustTestStarted = Stopwatch.GetTimestamp();
    }

    private void AdvanceBustTest()
    {
        if (bustTestStep == BustTestStep.Idle)
            return;
        if (Stopwatch.GetElapsedTime(bustTestStarted) > BustTestLimit)
        {
            FailBustTest($"Timed out ({bustTestStep}, stop {bustTestStop}).");
            return;
        }

        switch (bustTestStep)
        {
            case BustTestStep.WaitingForStudio:
                // The bust size mod is handed to Penumbra as the studio opens and arrives within about a second.
                if (!brio.IsActive || studioSettledFrame == 0 || pluginInterface.UiBuilder.FrameCount < studioSettledFrame + 30 || BustMod is null)
                    return;
                OpenBustPage();
                if (glamourer.ActorValue("Gender") != FemaleGender
                    && (glamourer.ControlsFor(ModCategory.Body).FirstOrDefault(control => control.Field == "Gender") is not { } gender
                        || !PreviewNative(gender, FemaleGender)))
                {
                    FailBustTest($"The actor could not be made female: {actionStatus}");
                    return;
                }
                bustTestStop = -1;
                NextBustTestStop();
                break;

            case BustTestStep.Holding:
                if (Stopwatch.GetElapsedTime(bustTestStopStarted) < BustTestHold)
                    return;
                var size = BustTestStops[bustTestStop];
                if (BustControl() is not { } bust)
                {
                    FailBustTest("The female actor has no bust size control.");
                    return;
                }
                if (!BustSizeHeld(bust, size, out var problem))
                {
                    FailBustTest(problem);
                    return;
                }
                if (bustTestRaceChanged)
                    Trace("test.bust.race", true, $"Bust size {size} held for {BustTestHold.TotalSeconds:F0} s after a race change.");
                else
                    Trace($"test.bust.stop{bustTestStop + 1}-{size}", true, $"Bust size {size} held for {BustTestHold.TotalSeconds:F0} s on Character > Body.");
                if (bustTestStop + 1 < BustTestStops.Length)
                {
                    NextBustTestStop();
                    return;
                }
                if (!bustTestRaceChanged)
                {
                    if (glamourer.Control("Race") is not { } race
                        || race.Choices.FirstOrDefault(choice => choice.Value != glamourer.GetValue(race)) is not { } other
                        || !PreviewNative(race, other.Value))
                    {
                        FailBustTest($"The race could not be changed: {actionStatus}");
                        return;
                    }
                    bustTestRaceChanged = true;
                    bustTestStopStarted = Stopwatch.GetTimestamp();
                    return;
                }
                Close();
                bustTestStep = BustTestStep.WaitingForExit;
                break;

            case BustTestStep.WaitingForExit:
                if (isOpen || !IsSessionRestored || brio.IsGPosing)
                    return;
                FinishBustTest(true, $"Bust sizes 100 and {BustBoost.Maximum} showed on the bare body under Character > Body, {BustBoost.Maximum} held through a race change, and the studio closed with everything restored.");
                break;
        }
    }

    private void NextBustTestStop()
    {
        bustTestStop++;
        var size = BustTestStops[bustTestStop];
        if (BustControl() is not { } bust || !PreviewNative(bust, size))
        {
            FailBustTest($"Bust size {size} was not applied: {actionStatus}");
            return;
        }
        bustTestStopStarted = Stopwatch.GetTimestamp();
        bustTestStep = BustTestStep.Holding;
    }

    private NativeControl? BustControl() => glamourer.ControlsFor(ModCategory.Body).FirstOrDefault(IsBustSize);

    // A bust size is on the actor: within the creator's range as Glamourer's value with no bust size mod, past it as
    // Glamourer's 100 with the mod's option for that size in the stack. Shared with the presentation test.
    private bool BustSizeHeld(NativeControl bust, int size, out string problem)
    {
        var native = glamourer.ActorValue("BustSize");
        var boost = preview.ActiveLayers.Select(BustBoost.Percent).FirstOrDefault(percent => percent is not null);
        var expectedNative = Math.Min(size, BustBoost.CreatorMaximum);
        var expectedBoost = size > BustBoost.CreatorMaximum ? size : (int?)null;
        problem = native == expectedNative && boost == expectedBoost && NativeSliderValue(bust) == size ? string.Empty
            : $"Bust size {size} did not hold (Glamourer reports {native}, bust size mod {boost?.ToString() ?? "off"}, slider {NativeSliderValue(bust)}).";
        return problem.Length == 0;
    }

    private void FailBustTest(string detail)
    {
        var cleaned = !isOpen || RestoreAndStop();
        if (cleaned)
            isOpen = false;
        FinishBustTest(false, cleaned ? detail : $"{detail} Cleanup also failed; use Exit.");
    }

    private void FinishBustTest(bool passed, string detail)
    {
        Trace("test.bust.finish", passed, detail);
        chatGui.Print($"[Sorcha bust] {(passed ? "PASS" : "FAIL")} - {detail} See dalamud.log for the sanitized trace.");
        bustTestStep = BustTestStep.Idle;
    }
}
