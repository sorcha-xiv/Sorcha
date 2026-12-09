using System.Diagnostics;

namespace Sorcha;

// /sorcha test ears: an installed ear mod's preview switches the actor to the ears it reshapes, and taking it off puts
// the actor's own ears back (RequiredEarShape, SorchaWindow.PreviewSwitches.cs), since an ear mod changes nothing on a
// character whose ears it does not reshape. It uses the first installed mod
// that reshapes ears of the actor's race and gender, preferring one that does not reshape the actor's own, so the
// switch shows. Nothing is installed or deleted; Exit puts everything back.
internal sealed partial class SorchaWindow
{
    private enum EarsTestStep
    {
        Idle,
        WaitingForStudio,
        Holding,
        WaitingForExit,
    }

    private static readonly TimeSpan EarsTestHold = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan EarsTestLimit = TimeSpan.FromSeconds(90);

    private EarsTestStep earsTestStep;
    private long earsTestStarted;
    private long earsTestShown;
    private string earsTestMod = string.Empty;
    private int? earsTestOwn;
    private int earsTestExpected;
    private string earsTestDetail = string.Empty;

    public void StartEarsTest()
    {
        if (!CanStartTest("[Sorcha ears]", "ears"))
            return;
        Trace("test.ears.start", true, "Opening the studio to preview an installed ear mod.");
        chatGui.Print("[Sorcha ears] Previewing an installed ear mod in GPose for a few seconds.");
        Open();
        earsTestStep = EarsTestStep.WaitingForStudio;
        earsTestStarted = Stopwatch.GetTimestamp();
    }

    private void AdvanceEarsTest()
    {
        if (earsTestStep == EarsTestStep.Idle)
            return;
        if (Stopwatch.GetElapsedTime(earsTestStarted) > EarsTestLimit)
        {
            FailEarsTest($"Timed out ({earsTestStep}). {actionStatus}");
            return;
        }

        switch (earsTestStep)
        {
            case EarsTestStep.WaitingForStudio:
                if (!brio.IsActive || studioSettledFrame == 0 || pluginInterface.UiBuilder.FrameCount < studioSettledFrame + 30)
                    return;
                if (brio.ActorRaceSexId() is not { } raceSex)
                {
                    FailEarsTest("The actor's model race is not known.");
                    return;
                }
                earsTestOwn = glamourer.ActorValue("TailShape");
                var candidates = preview.Mods
                    .Where(mod => (mod.Categories & ModCategory.Ears) != 0 && !IsPreviewed(mod))
                    .Select(mod => (Mod: mod, Shapes: ReshapedModels.EarShapes(preview.ReshapedBy(mod), raceSex)))
                    .Where(candidate => candidate.Shapes.Length > 0)
                    .OrderBy(candidate => earsTestOwn is { } own && candidate.Shapes.Contains(own))
                    .ToArray();
                if (candidates.Length == 0)
                {
                    FailEarsTest($"No installed ear mod reshapes the ears of model c{raceSex:D4}.");
                    return;
                }
                var (chosen, shapes) = candidates[0];
                if (RequiredEarShape(chosen) is not { } expected || !shapes.Contains(expected))
                {
                    FailEarsTest("The ear mod's preview would not switch to an ear shape it reshapes.");
                    return;
                }
                earsTestMod = chosen.Directory;
                earsTestExpected = expected;
                // Counts only: mod names stay out of the trace.
                earsTestDetail = $"{candidates.Length} installed ear mod(s) reshape model c{raceSex:D4}'s ears; one reshaping ear shape(s) {string.Join(", ", shapes)}"
                    + $" on ear shape {earsTestOwn?.ToString() ?? "unknown"}";
                if (!PreviewMod(chosen))
                {
                    FailEarsTest($"The ear mod's preview failed: {actionStatus}");
                    return;
                }
                earsTestShown = Stopwatch.GetTimestamp();
                earsTestStep = EarsTestStep.Holding;
                break;

            case EarsTestStep.Holding:
                if (Stopwatch.GetElapsedTime(earsTestShown) < EarsTestHold)
                    return;
                if (FindInstalled(earsTestMod) is not { } mod || !IsPreviewed(mod) || glamourer.ActorValue("TailShape") != earsTestExpected)
                {
                    FailEarsTest($"With the ear mod on, the actor showed ear shape {glamourer.ActorValue("TailShape")} instead of {earsTestExpected}.");
                    return;
                }
                Trace("test.ears.on", true, $"{earsTestDetail}: its preview switched the actor to ear shape {earsTestExpected}.");
                if (!ToggleMod(mod) || IsPreviewed(mod) || glamourer.ActorValue("TailShape") != earsTestOwn)
                {
                    FailEarsTest($"Taking the ear mod off left ear shape {glamourer.ActorValue("TailShape")} instead of the actor's own {earsTestOwn}.");
                    return;
                }
                Trace("test.ears.off", true, $"Taking it off put back the actor's own ear shape {earsTestOwn}.");
                Close();
                earsTestStep = EarsTestStep.WaitingForExit;
                break;

            case EarsTestStep.WaitingForExit:
                if (isOpen || !IsSessionRestored || brio.IsGPosing)
                    return;
                FinishEarsTest(true, $"{earsTestDetail}: its preview switched to ear shape {earsTestExpected}, taking it off put back {earsTestOwn}, and the studio closed with everything restored.");
                break;
        }
    }

    private void FailEarsTest(string detail)
    {
        var cleaned = !isOpen || RestoreAndStop();
        if (cleaned)
            isOpen = false;
        FinishEarsTest(false, cleaned ? detail : $"{detail} Cleanup also failed; use Exit.");
    }

    private void FinishEarsTest(bool passed, string detail)
    {
        Trace("test.ears.finish", passed, detail);
        chatGui.Print($"[Sorcha ears] {(passed ? "PASS" : "FAIL")} - {detail} See dalamud.log for the sanitized trace.");
        earsTestStep = EarsTestStep.Idle;
    }
}
