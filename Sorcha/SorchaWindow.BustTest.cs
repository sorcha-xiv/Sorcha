using System.Diagnostics;

namespace Sorcha;

// /sorcha test bust: shows bust sizes and heights past 100 on a female body long enough to record
// (tools\Record-Sorcha.ps1 -Test bust). It opens Character > Body, which shows the body without its outfit, makes the
// actor female if it is not (a preview, like the Gender row), then holds bust size 100, 185, the maximum (300), 100 and
// the maximum, then height 150, 100, 101 and the maximum (200), with the sliders on screen. Each size goes through the
// slider's path (PreviewNative), and at each stop both sliders must still show exactly their last size, and the skeleton
// must be drawn at that height's scale. The slider's number alone does not prove a bust's drawing (a Glamourer bust past
// 100 held its value but was drawn as 100); a recording (tools\Record-Sorcha.ps1 -Test bust) does. Both maximums must
// then hold through a change to another race, which starts from the creator's defaults (KeepBoostSizes). Exit puts
// everything back. The real character shares the studio's Glamourer state, so sync pairs may see the female preset for
// the test's 35 seconds, as with the presentation test.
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
    private static readonly (SizeBoost Boost, int Size)[] BustTestStops =
    [
        (SizeBoost.Bust, 100), (SizeBoost.Bust, 185), (SizeBoost.Bust, SizeBoost.Bust.Maximum), (SizeBoost.Bust, 100), (SizeBoost.Bust, SizeBoost.Bust.Maximum),
        (SizeBoost.Height, 150), (SizeBoost.Height, 100), (SizeBoost.Height, 101), (SizeBoost.Height, SizeBoost.Height.Maximum),
    ];

    private BustTestStep bustTestStep;
    private long bustTestStarted;
    private long bustTestStopStarted;
    private int bustTestStop;
    private bool bustTestRaceChanged;

    public void StartBustTest()
    {
        if (!CanStartTest("[Sorcha bust]", "bust"))
            return;
        Trace("test.bust.start", true, $"Opening the studio to show bust sizes 100, 185 and {SizeBoost.Bust.Maximum}, then heights 150, 100, 101 and {SizeBoost.Height.Maximum}, on a female body.");
        chatGui.Print("[Sorcha bust] Showing bust sizes and heights past 100 in GPose for about 35 seconds.");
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
                // The size mods are handed to Penumbra as the studio opens and arrive within about a second.
                if (!brio.IsActive || studioSettledFrame == 0 || pluginInterface.UiBuilder.FrameCount < studioSettledFrame + 30
                    || SizeBoost.All.Any(boost => BoostMod(boost) is null))
                    return;
                OpenBodyPage();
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
                foreach (var boost in SizeBoost.All)
                {
                    if (BustTestSize(boost) is { } held && !(SizeHeld(boost, held, out var problem) && (boost != SizeBoost.Height || HeightDrawn(held, out problem))))
                    {
                        FailBustTest(problem);
                        return;
                    }
                }
                var (stopBoost, size) = BustTestStops[bustTestStop];
                if (bustTestRaceChanged)
                    Trace("test.bust.race", true, $"Bust size {SizeBoost.Bust.Maximum} and height {SizeBoost.Height.Maximum} held for {BustTestHold.TotalSeconds:F0} s after a race change.");
                else
                    Trace($"test.bust.stop{bustTestStop + 1}-{stopBoost.Name}{size}", true, $"{stopBoost.GroupName} {size} held for {BustTestHold.TotalSeconds:F0} s on Character > Body.");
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
                FinishBustTest(true, $"Bust sizes 100, 185 and {SizeBoost.Bust.Maximum} and heights 150, 100, 101 and {SizeBoost.Height.Maximum} showed on the bare body under Character > Body, both maximums held through a race change, and the studio closed with everything restored.");
                break;
        }
    }

    private void NextBustTestStop()
    {
        bustTestStop++;
        var (boost, size) = BustTestStops[bustTestStop];
        if (glamourer.Control(boost.Field) is not { } control || !PreviewNative(control, size))
        {
            FailBustTest($"{boost.GroupName} {size} was not applied: {actionStatus}");
            return;
        }
        bustTestStopStarted = Stopwatch.GetTimestamp();
        bustTestStep = BustTestStep.Holding;
    }

    // The boost's size at the latest stop that set it, or null before its first stop.
    private int? BustTestSize(SizeBoost boost)
    {
        for (var stop = bustTestStop; stop >= 0; stop--)
            if (BustTestStops[stop].Boost == boost)
                return BustTestStops[stop].Size;
        return null;
    }

    // A size is on the actor: Glamourer's value for it (SizeBoost.Native), the boost's mod layer with the size's hundred
    // (none within 100), no older size layer, and the slider reading exactly the size. Shared with the presentation test.
    private bool SizeHeld(SizeBoost boost, int size, out string problem)
    {
        var native = glamourer.ActorValue(boost.Field);
        var block = preview.ActiveLayers.Select(boost.LayerBlock).FirstOrDefault(candidate => candidate is not null) ?? 0;
        var old = preview.ActiveLayers.Any(boost.IsOldLayer);
        var slider = glamourer.Control(boost.Field) is { } control ? NativeSliderValue(control) : (int?)null;
        problem = native == SizeBoost.Native(size) && block == SizeBoost.Block(size) && !old && slider == size ? string.Empty
            : $"{boost.GroupName} {size} did not hold (Glamourer reports {native}, size mod option {(block > 0 ? $"past {100 * block}" : "off")}{(old ? ", an older size layer on" : string.Empty)}, slider {slider?.ToString() ?? "missing"}).";
        return problem.Length == 0;
    }

    // The actor's skeleton is drawn at the scale its clan's height gives the size, whatever model scale it has.
    private bool HeightDrawn(int size, out string problem)
    {
        var wanted = ActorHeightRange()?.Scale(size);
        var drawn = brio.Actor is { } actor && CharacterHeight.Read(actor.Address) is { ModelScale: > 0 } height ? height.SkeletonScale / height.ModelScale : (float?)null;
        problem = wanted is { } expected && drawn is { } scale && MathF.Abs(expected - scale) < 0.002f ? string.Empty
            : $"Height {size} is drawn at scale {drawn?.ToString("F3") ?? "unknown"} instead of {wanted?.ToString("F3") ?? "unknown"}.";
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
