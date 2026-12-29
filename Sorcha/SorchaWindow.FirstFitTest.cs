using System.Diagnostics;

namespace Sorcha;

// /sorcha test firstfit: whether clothes get their fit on their own, as a player's first click must (SorchaWindow.BodyFitAuto.cs).
// The fit test starts its fit itself, so it cannot tell. This one only clicks: it puts on each installed clothing mod by
// its card's icon, without opening the card, and requires within FirstFitStartLimit that its fit starts, or that its card says
// why it needs none; a card that asks for an option, or a fit that never starts, fails its line. Cards that ask for the body,
// since nothing in the mod tells it, are counted. The refit is
// cancelled by taking the mod off, so the whole library takes minutes. A source body that would be downloaded is only named.
// /sorcha test firstfit <words> does so for the mods whose name holds the words only.
// /sorcha test firstfit <name> then <name> puts on two mods one right after the other, sooner than the first one's fit
// starts, and requires both fits on the actor, so they must be different pieces. Fits it installed are deleted at the end.
internal sealed partial class SorchaWindow
{
    private enum FirstFitTestStep
    {
        Idle,
        WaitingForStudio,
        PuttingOn,
        WaitingForStart,
        TakingOff,
        PuttingOnBoth,
        WaitingForBoth,
        WaitingForExit,
    }

    private const string FirstFitThen = " then ";
    private static readonly TimeSpan FirstFitStartLimit = TimeSpan.FromSeconds(15);
    // Until a card that starts no fit is believed: the pages Sorcha keeps are read in the background after a load (ReadFitPage).
    private static readonly TimeSpan FirstFitReadLimit = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan FirstFitBothLimit = TimeSpan.FromMinutes(11);
    private static readonly TimeSpan FirstFitSurveyLimit = TimeSpan.FromMinutes(30);
    // Between two clicks, well within BodyFitDwell.
    private const ulong FirstFitClickFrames = 20;

    private FirstFitTestStep firstFitTestStep;
    private long firstFitTestStarted;
    private long firstFitTestPutOn;
    private ulong firstFitTestDueFrame;
    private string firstFitTestNames = string.Empty;
    private bool FirstFitTestsBoth => firstFitTestNames.Contains(FirstFitThen, StringComparison.OrdinalIgnoreCase);
    private ModChoice[] firstFitTestMods = [];
    private int firstFitTestAt;
    private int firstFitTestFitted;
    private int firstFitTestAsked;
    private int firstFitTestFailures;
    private HashSet<string> firstFitTestInstalledBefore = new(StringComparer.OrdinalIgnoreCase);

    // Whether previewed mods get their fits on their own: a live test starts the one it needs, unless this is what it tests.
    private bool FitsByItself => !IsTestRunning || firstFitTestStep != FirstFitTestStep.Idle;

    public void StartFirstFitTest() => StartFirstFitTest(string.Empty);

    public void StartFirstFitTest(string names)
    {
        if (!CanStartTest("[Sorcha firstfit]", "firstfit"))
            return;
        firstFitTestNames = names;
        firstFitTestMods = [];
        firstFitTestAt = firstFitTestFitted = firstFitTestAsked = firstFitTestFailures = 0;
        firstFitTestInstalledBefore = InstalledNow();
        firstFitTestStarted = Stopwatch.GetTimestamp();
        firstFitTestStep = FirstFitTestStep.WaitingForStudio;
        Open();
    }

    private void AdvanceFirstFitTest()
    {
        if (firstFitTestStep == FirstFitTestStep.Idle)
            return;
        if (Stopwatch.GetElapsedTime(firstFitTestStarted) > (FirstFitTestsBoth ? FirstFitBothLimit : FirstFitSurveyLimit))
        {
            FailFirstFitTest($"Timed out at {firstFitTestStep}.");
            return;
        }

        var frame = pluginInterface.UiBuilder.FrameCount;
        switch (firstFitTestStep)
        {
            case FirstFitTestStep.WaitingForStudio:
                if (!EditTestStudioReady(frame))
                    return;
                if (CharacterBodyMod.Length == 0 || !ProteusRefit.Offers(proteusRefit.Version()))
                {
                    FailFirstFitTest(CharacterBodyMod.Length == 0 ? "Sorcha does not know the character's body mod." : "Load Sorcha Refit.");
                    return;
                }
                if (FirstFitTestsBoth)
                {
                    ModChoice?[] named = [.. firstFitTestNames.Split(FirstFitThen, 2, StringSplitOptions.TrimEntries).Select(FitTestMod)];
                    if (named is not [{ } first, { } second] || first == second || IsPreviewed(first) || IsPreviewed(second))
                    {
                        FailFirstFitTest("Name two installed clothing mods the look does not wear, as \"<name> then <name>\".");
                        return;
                    }
                    if ((GearSlotsOf(first) & GearSlotsOf(second)) != 0)
                    {
                        FailFirstFitTest($"{second.Name} covers {first.Name}, which then needs no fit. Name two different pieces, such as a top and a skirt.");
                        return;
                    }
                    firstFitTestMods = [first, second];
                    firstFitTestStep = FirstFitTestStep.PuttingOnBoth;
                    return;
                }
                firstFitTestMods = [.. preview.Mods.Where(mod => (mod.Categories & ClothingParts) != 0 && !IsBodyMod(mod) && mod.EquipmentItemIds.Length > 0
                        && mod.Name.Contains(firstFitTestNames, StringComparison.OrdinalIgnoreCase) && !IsPreviewed(mod) && !preview.Mods.Any(source => BodyFit.FittedTo(mod.Name, source.Name) is not null))
                    .OrderBy(mod => mod.Name, StringComparer.OrdinalIgnoreCase)];
                Trace("test.firstfit.start", true, $"Putting on {firstFitTestMods.Length} clothing mods, one at a time, on {CharacterBodyMod}.");
                firstFitTestStep = FirstFitTestStep.PuttingOn;
                break;

            case FirstFitTestStep.PuttingOn:
                if (frame < firstFitTestDueFrame || !EditTestStudioReady(frame) || bodyFit is not null)
                    return;
                if (firstFitTestAt == firstFitTestMods.Length)
                {
                    Close();
                    firstFitTestStep = FirstFitTestStep.WaitingForExit;
                    return;
                }
                if (ClickFirstFitTestIcon(firstFitTestMods[firstFitTestAt]))
                {
                    firstFitTestStep = FirstFitTestStep.WaitingForStart;
                    return;
                }
                FirstFitTestLine(false, $"did not go on: {actionStatus}");
                break;

            case FirstFitTestStep.WaitingForStart:
                var mod = firstFitTestMods[firstFitTestAt];
                if (FirstFitOutcome(mod) is not { } outcome)
                    return;
                FirstFitTestLine(outcome.Passed, outcome.Detail);
                firstFitTestStep = FirstFitTestStep.TakingOff;
                break;

            case FirstFitTestStep.TakingOff:
                if (!EditTestStudioReady(frame))
                    return;
                if (!RemoveMod(firstFitTestMods[firstFitTestAt - 1].Directory))
                {
                    FailFirstFitTest($"{firstFitTestMods[firstFitTestAt - 1].Name} did not come off: {actionStatus}");
                    return;
                }
                firstFitTestDueFrame = frame + FirstFitClickFrames;
                firstFitTestStep = FirstFitTestStep.PuttingOn;
                break;

            case FirstFitTestStep.PuttingOnBoth:
                if (frame < firstFitTestDueFrame || !EditTestStudioReady(frame))
                    return;
                if (!ClickFirstFitTestIcon(firstFitTestMods[firstFitTestAt]))
                {
                    FailFirstFitTest($"{firstFitTestMods[firstFitTestAt].Name} did not go on: {actionStatus}");
                    return;
                }
                firstFitTestDueFrame = frame + FirstFitClickFrames;
                if (++firstFitTestAt == firstFitTestMods.Length)
                    firstFitTestStep = FirstFitTestStep.WaitingForBoth;
                break;

            case FirstFitTestStep.WaitingForBoth:
                if (Array.Find(firstFitTestMods, source => bodyFitDeclined.ContainsKey(source.Directory)) is { } failed)
                {
                    FailFirstFitTest($"{failed.Name}'s fit failed: {string.Join(" ", bodyFitDeclined[failed.Directory].Failure ?? [])}");
                    return;
                }
                if (bodyFit is not null || !Array.TrueForAll(firstFitTestMods, source => FitShownOver(source) is not null) || preview.NeedsVisibleFiles)
                    return;
                foreach (var source in firstFitTestMods)
                {
                    var fit = FitShownOver(source)!;
                    var files = preview.VisibleFiles is { } visible && visible.TryGetValue(fit.Directory, out var count) ? count : -1;
                    FirstFitTestLine(files > 0, $"{fit.Name} shows {files} file(s) on the actor (-1 = unmeasured)", source);
                }
                Close();
                firstFitTestStep = FirstFitTestStep.WaitingForExit;
                break;

            case FirstFitTestStep.WaitingForExit:
                if (!EditTestStudioClosed)
                    return;
                FinishFirstFitTest(firstFitTestFailures == 0, FirstFitTestsBoth
                    ? $"{firstFitTestMods.Length - firstFitTestFailures} of 2 mods put on one after the other got their fits."
                    : $"{firstFitTestFitted} fits started on their own, {firstFitTestMods.Length - firstFitTestFitted - firstFitTestAsked - firstFitTestFailures} mods needed none, cannot show or need a body to be got, "
                        + $"{firstFitTestAsked} ask for the body, {firstFitTestFailures} failed.");
                break;
        }
    }

    // The mod's part in the Installed list, then its card's icon.
    private bool ClickFirstFitTestIcon(ModChoice mod)
    {
        var place = AppearanceNavigation.Locate(mod.Categories);
        if (selectedSection != place.Section || selectedCategory != place.Category)
        {
            (selectedSection, selectedCategory) = place;
            SelectCategory();
        }
        selectedOnlineKey = string.Empty;
        firstFitTestPutOn = Stopwatch.GetTimestamp();
        return ToggleMod(mod) && IsPreviewed(mod);
    }

    // What came of the click, or null while it is too soon to tell.
    private (bool Passed, string Detail)? FirstFitOutcome(ModChoice mod)
    {
        var seconds = Stopwatch.GetElapsedTime(firstFitTestPutOn).TotalSeconds;
        var late = seconds > FirstFitStartLimit.TotalSeconds;
        if (bodyFit is { } job && IsSelectedMod(job.Source.Directory, mod.Directory) || FitShownOver(mod) is not null)
        {
            firstFitTestFitted++;
            var likely = bodyFitLikely.Length > 0 && settings.MadeFor(mod.Directory).Length == 0 ? ", the likely body" : string.Empty;
            return (true, $"{(FitShownOver(mod) is not null ? "fit shown" : "fit started")} after {seconds:0.0} s ({bodyFit?.Made ?? "installed before"}{likely})");
        }
        if (bodyFitDeclined.TryGetValue(mod.Directory, out var declined))
            return (false, $"fit failed: {string.Join(" ", declined.Failure ?? [])}");
        if (!CanPlanFit(mod))
            return late ? (false, "its fit could not be planned: the outfit is hidden or its models were not read") : null;
        if (BodyFitPlanFor(mod) is { } plan)
        {
            if (plan.GetsSource)
                return (true, $"would get {plan.SourceBody}, then fit");
            if (!plan.CanFit)
                return (false, $"cannot be fitted from {plan.SourceBody}: {plan.Blocker}");
            // The card says the mod has no model for the character's race, or needs one that is not installed.
            if (IsHiddenFromFit(mod) && PreviewProblemOf(mod) is { Kind: PreviewProblemKind.OtherBody or PreviewProblemKind.NeedsOtherMod } other)
                return (true, $"card says \"{other.Text}\"");
            return late ? (false, $"no fit started from {plan.SourceBody}{(undrawnFits.TryGetValue(mod.Directory, out var undrawn) ? $"; none of its models drawn, looked {undrawn.Tries} time(s); {PreviewProblemOf(mod)?.Text ?? "no reason shown"}{ClothesTestLoaded(mod)}" : string.Empty)}") : null;
        }
        if (seconds < FirstFitReadLimit.TotalSeconds)
            return null;
        if (AsksMadeFor(mod))
        {
            firstFitTestAsked++;
            return (true, "asks which body it was made for");
        }
        return FitNote(mod) is { Length: > 0 } note ? (!note.StartsWith("Pick ", StringComparison.Ordinal), $"card says \"{note}\"")
            : (true, IsMadePerBody(mod) ? "needs no fit, without a note" : "is no clothing made per body");
    }

    private void FirstFitTestLine(bool passed, string detail, ModChoice? mod = null)
    {
        mod ??= firstFitTestMods[firstFitTestAt++];
        if (!passed)
            firstFitTestFailures++;
        Trace("test.firstfit.mod", passed, $"{mod.Name}: {detail}.");
    }

    private void FailFirstFitTest(string detail)
    {
        CancelBodyFit();
        var cleaned = !isOpen || RestoreAndStop();
        if (cleaned)
            isOpen = false;
        FinishFirstFitTest(false, cleaned ? detail : $"{detail} Automatic cleanup also failed.");
    }

    private void FinishFirstFitTest(bool passed, string detail)
    {
        foreach (var made in preview.Mods.Where(mod => !firstFitTestInstalledBefore.Contains(mod.Directory)
            && firstFitTestMods.Any(source => BodyFit.FittedTo(mod.Name, source.Name) is not null)).ToArray())
        {
            if (RemoveTryout(made.Directory))
                continue;
            passed = false;
            detail = $"{detail} {made.Name}, which it installed, was not deleted; remove it from Penumbra.";
        }
        Trace("test.firstfit.finish", passed, detail);
        chatGui.Print($"[Sorcha firstfit] {(passed ? "PASS" : "FAIL")} - {detail} See dalamud.log for the sanitized trace.");
        firstFitTestStep = FirstFitTestStep.Idle;
    }
}
