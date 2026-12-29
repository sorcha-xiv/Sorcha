using System.Diagnostics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using static Sorcha.StudioTheme;

namespace Sorcha;

// Fit to my body, when it happens (the fit itself is SorchaWindow.BodyFit.cs). A previewed clothing mod that needs a fit
// gets one on its own: once its card has stayed open BodyFitDwell, so trying several in a row starts one refit at a
// time, or, put on by its card's icon or left sooner, once no other fit runs (AdvanceWantedFits). A fit still refitting is
// cancelled only when its mod comes off or the open card's hides it (BodyFitLeft). One whose models the character does not
// draw yet waits for them (CanTryFit). The card shows one switch, "Fit to <body>": on
// while the fit shows or is on its way, off once the player switched it off (for the session) or the fit failed (until
// what it is made from changes, IsDeclined); switched
// on again, the fit starts at once. A missing source body is got first, behind the same switch
// (SorchaWindow.BodyFitSource.cs). Without the refit or a body mod Sorcha cannot get, the card says what the mod was
// made for and why it cannot be fitted; when Sorcha Refit is what stands in the way, one button clears it from the studio
// (SorchaWindow.RefitSetup.cs). Sorcha Refit is listed in Sorcha's own repository under its own internal name, so the
// installer offers it whatever Proteus the player has. A tattoo made for another skin gets the same switch, "Fit to Gen3
// skin" (SorchaWindow.SkinFit.cs), and a piercing mod is fitted like clothes. A mod that names no body gets a menu to pick it above the switch
// (SorchaWindow.BodyFitMadeFor.cs), and one that needs no fit a line saying why (DrawFitNote there). A flag beside the switch copies a problem report when a fit shows or failed
// (SorchaWindow.ProblemReport.cs), and a line under it warns when the fit that shows lets more skin through than the mod as made.
// Keep this look waits for the fits on their way (QueueKeepLook), so a kept look holds the fit the player saw. The stack shows a
// fit and its original as one row (SorchaWindow.CurrentLook.cs).
internal sealed partial class SorchaWindow
{
    private static readonly TimeSpan BodyFitDwell = TimeSpan.FromSeconds(1.5);
    // How often a wanted fit is looked at, and how often one whose models are still not drawn after UndrawnTries is: a
    // redraw takes a few seconds at most, so something else is in the way then, and each look walks the actor's files.
    private static readonly TimeSpan WantedFitPoll = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan UndrawnFitPoll = TimeSpan.FromSeconds(30);
    private const int UndrawnTries = 5;

    // An original whose fit the player switched off (Failure null), or whose fit failed: what to report of it, and what it
    // was made from (BodyFitPlan.Made).
    private sealed record DeclinedFit(string[]? Failure, string Made);

    // This session's, by mod directory.
    private readonly Dictionary<string, DeclinedFit> bodyFitDeclined = new(StringComparer.OrdinalIgnoreCase);
    // The card waiting out BodyFitDwell before its fit starts, and since when; the last frame a card with a fit was drawn.
    private (string Directory, long Since)? bodyFitWaiting;
    private ulong bodyFitCardFrame;
    // Mods previewed or open whose fit may be wanted, by directory, the latest last, until the fit shows or is not wanted.
    private readonly List<string> wantedFits = [];
    private long wantedFitsReadAt;
    // Those only Sorcha Refit's setup held back, wanted again once it runs, and whether it ran at the last look.
    private readonly List<string> heldFits = [];
    private bool refitRan;
    // Mods whose fit found none of their models drawn, by directory: the actor change it looked at (actorChangedFrame),
    // how often since then, and when last.
    private readonly Dictionary<string, (ulong Change, int Tries, long At)> undrawnFits = new(StringComparer.OrdinalIgnoreCase);
    // A Keep this look clicked while a fit was on its way, kept once none is (ResumeKeepAfterFit).
    private (AppearanceRecipe? Over, string? Name)? keepAfterFit;

    // Each session starts with every fit wanted.
    private void ResetBodyFit()
    {
        bodyFitDeclined.Clear();
        bodyFitSourceTried.Clear();
        bodyFitWaiting = null;
        wantedFits.Clear();
        heldFits.Clear();
        undrawnFits.Clear();
        unneededFits.Clear();
        fitBodySizes.Clear();
        garmentSkins.Clear();
        keepAfterFit = null;
        ResetRefitSetup();
    }

    // Under a previewed mod's gear rows, after Wear it alone.
    private void DrawBodyFit(ModChoice mod)
    {
        if (!IsPreviewed(mod))
            return;
        var planned = BodyFitPlanFor(mod);
        DrawMadeFor(mod);
        if (planned is not { } plan)
        {
            DrawFitNote(mod);
            return;
        }
        var running = bodyFit is { } job && IsSelectedMod(job.Source.Directory, mod.Directory) ? job : null;
        var declined = IsDeclined(mod, plan, out var failure);
        var getting = !plan.CanFit && GettingSourceBody(plan.SourceBody);
        if (!plan.CanFit && plan.Fit is null && !plan.GetsSource && !getting)
        {
            ImGui.Spacing();
            WrappedText(Warning, $"Made for {plan.SourceBody}, with no {plan.Body} version.");
            WrappedText(Muted, $"Cannot fit it: {plan.Blocker}");
            if (plan.Proteus != ProteusRefit.Status.Ready)
                DrawProteusStep(plan.Proteus);
            else if (WhySourceMissing(plan.SourceBody) is not null)
                DrawSourceRetry(mod, plan.SourceBody);
            return;
        }
        WaitToFit(mod, plan, declined);

        ImGui.Spacing();
        var on = plan.Fit is not null || running is not null || getting || !declined;
        // Switching on refits, which needs Proteus and both body mods (or getting the source body); another mod's fit, or a
        // body being got for one, blocks it too.
        ImGui.BeginDisabled(!CanEdit || !on && (!plan.CanFit && !plan.GetsSource || bodyFit is not null || bodyFitSource is not null));
        if (ImGui.Checkbox($"Fit to {plan.Body}##BodyFit", ref on))
        {
            var fit = plan.Fit;
            requestedAction = on ? () => SwitchBodyFitOn(mod) : () => SwitchBodyFitOff(mod, fit, getting);
        }
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(plan.Fit is { } shown
                ? BodyFit.FittedTo(shown.ModName, mod.Name) is { } onto && SkinFit.IsOnto(onto) ? $"Fitted to your {onto}" : $"Refitted to {BodyFit.FittedTo(shown.ModName, mod.Name)} with {ProteusRefit.Name}"
                : plan.Skin is { } skin ? skin.Converts ? $"Moves its skin onto your body's layout with {ProteusRefit.Name}" : "Gives its skin the textures your body mod keeps elsewhere"
                : !plan.CanFit ? $"Gets {plan.SourceBody}, left off, for {ProteusRefit.Name} to refit from"
                : $"Refits its {plan.From} model to your body with {ProteusRefit.Name}");
        }
        if (running is not null || getting)
        {
            ImGui.SameLine();
            WorkingText(getting ? $"Getting {plan.SourceBody}" : running!.Installing is null ? "Fitting" : "Installing");
        }
        // Another mod is being fitted first, or this one's models are still loading.
        else if (!declined && plan.Fit is null && (bodyFit is not null || undrawnFits.ContainsKey(mod.Directory) && !IsHiddenFromFit(mod)))
        {
            ImGui.SameLine();
            WorkingText("Waiting to fit");
        }
        // An outdated fit is about to be made again.
        else if (plan.Fit is not null ? !plan.FitOutdated : failure is not null)
        {
            ImGui.SameLine();
            DrawReportButton(FontAwesomeIcon.Flag, "Copy a report of this fit");
        }
        if (plan is { FitShowsSkin: true, FitOutdated: false } && running is null)
            WrappedText(Warning, "Shows more skin than as made.");
        else if (!declined && plan is { WantsFit: true, CanFit: true } && bodyFit is null && IsHiddenFromFit(mod) && PreviewProblemOf(mod) is not { Kind: PreviewProblemKind.OtherBody })
            WrappedText(Muted, "Fits once it shows on your character");
    }

    // Starts the card's fit once the card has stayed open BodyFitDwell with the fit wanted and none shown, or an outdated
    // one shown, which comes off first (TakeOffOutdatedFit).
    private void WaitToFit(ModChoice mod, BodyFitPlan plan, bool declined)
    {
        bodyFitCardFrame = pluginInterface.UiBuilder.FrameCount;
        var wanted = plan.WantsFit && !declined;
        if (wanted ? wantedFits.Count == 0 || !IsSelectedMod(wantedFits[^1], mod.Directory) : wantedFits.Count > 0)
        {
            wantedFits.RemoveAll(directory => IsSelectedMod(directory, mod.Directory));
            if (wanted)
                wantedFits.Add(mod.Directory);
        }
        if (!wanted || bodyFit is not null || bodyFitSource is not null || !CanEdit || !CanTryFit(mod))
        {
            bodyFitWaiting = null;
            return;
        }
        var now = Stopwatch.GetTimestamp();
        // One that waited already and only found its models still loading starts as soon as they may show.
        if (!undrawnFits.ContainsKey(mod.Directory))
        {
            if (bodyFitWaiting is not { } waiting || !IsSelectedMod(waiting.Directory, mod.Directory))
            {
                bodyFitWaiting = (mod.Directory, now);
                return;
            }
            if (Stopwatch.GetElapsedTime(waiting.Since, now) < BodyFitDwell)
                return;
        }
        bodyFitWaiting = null;
        requestedAction = FitStep(mod, plan);
    }

    // What a wanted fit does next. Deferred like the switch: a start reads the actor's models, and the fit changes the stack.
    private Action FitStep(ModChoice mod, BodyFitPlan plan)
        => plan.Fit is { } outdated ? () => TakeOffOutdatedFit(outdated)
            : !plan.CanFit ? () => StartBodyFitSource(mod, plan.SourceBody) : () => StartBodyFit(mod);

    // After a mod's preview, which its card's icon does without opening the card.
    private void WantFit(ModChoice mod)
    {
        if (IsBodyMod(mod) || !IsRefittable(mod) && (mod.Categories & ModCategory.Tattoos) == 0)
            return;
        wantedFits.RemoveAll(directory => IsSelectedMod(directory, mod.Directory));
        wantedFits.Add(mod.Directory);
        // The first look is a poll away, so flipping through cards starts no refit.
        wantedFitsReadAt = Stopwatch.GetTimestamp();
    }

    // Whether what a mod's fit is planned from is there: the mod on, its outfit shown, and its skin read, for a tattoo as
    // the actor draws it now (AdvanceTattooFit).
    private bool CanPlanFit(ModChoice mod)
        => IsPreviewed(mod) && !IsOutfitHidden(mod) && ReadGarmentSkin(mod) is not null
            && ((mod.Categories & ModCategory.Tattoos) == 0 || tattooFitReadFor == actorChangedFrame);

    private bool IsFitCardDrawn => pluginInterface.UiBuilder.FrameCount <= bodyFitCardFrame + 2;

    // Every frame with the downloads: while no fit runs and the open card starts none, the latest wanted fit takes the next
    // step, as when the player puts a top on over a skirt before the skirt's fit began.
    private void AdvanceWantedFits()
    {
        if (wantedFits.Count == 0 && heldFits.Count == 0)
            return;
        var refitRuns = proteusRefit.Check(pluginInterface.UiBuilder.FrameCount) == ProteusRefit.Status.Ready;
        if (refitRuns && !refitRan)
        {
            wantedFits.InsertRange(0, heldFits.Except(wantedFits, StringComparer.OrdinalIgnoreCase));
            heldFits.Clear();
        }
        refitRan = refitRuns;
        if (wantedFits.Count == 0 || !FitsByItself || bodyFit is not null || bodyFitSource is not null || !CanEdit || IsFitCardDrawn && bodyFitWaiting is not null
            || Stopwatch.GetElapsedTime(wantedFitsReadAt) < WantedFitPoll)
            return;
        wantedFitsReadAt = Stopwatch.GetTimestamp();
        for (var index = wantedFits.Count - 1; index >= 0; index--)
        {
            // The open card starts its own, and a mod that is off can come back with an undo.
            if (FindInstalled(wantedFits[index]) is not { } mod || !CanPlanFit(mod) || IsFitCardDrawn && IsSelectedMod(selectedModDirectory, mod.Directory) || !CanTryFit(mod) || BodyFitLeft(mod))
                continue;
            if (BodyFitPlanFor(mod) is not { } plan || !plan.WantsFit || IsDeclined(mod, plan, out _))
            {
                if (bodyFitPlan is { Fit: null, Proteus: not ProteusRefit.Status.Ready } && !heldFits.Contains(mod.Directory, StringComparer.OrdinalIgnoreCase))
                    heldFits.Add(mod.Directory);
                wantedFits.RemoveAt(index);
                continue;
            }
            requestedAction = FitStep(mod, plan);
            return;
        }
    }

    // Whether the actor may draw the mod's models now, as a fit needs: not with the outfit hidden, not while the actor still
    // loads its last change (a fit of the pieces loaded so far would be kept for the whole mod), and not again at once when a
    // try since then found none.
    private bool CanTryFit(ModChoice mod)
        => ActorSettled && !IsOutfitHidden(mod) && (!undrawnFits.TryGetValue(mod.Directory, out var tried) || tried.Change != actorChangedFrame
            || Stopwatch.GetElapsedTime(tried.At) >= (tried.Tries < UndrawnTries ? WantedFitPoll : UndrawnFitPoll));

    private bool IsOutfitHidden(ModChoice mod) => glamourer.IsBare && (mod.Categories & ClothingParts) != 0;

    // Whether the mod's fit waits for something the player hid or covered it with, rather than for its models to load.
    private bool IsHiddenFromFit(ModChoice mod)
        => IsOutfitHidden(mod) || undrawnFits.TryGetValue(mod.Directory, out var tried) && tried.Change == actorChangedFrame && tried.Tries >= UndrawnTries;

    private void NoteUndrawn(ModChoice mod)
    {
        var tries = undrawnFits.TryGetValue(mod.Directory, out var tried) && tried.Change == actorChangedFrame ? tried.Tries + 1 : 1;
        undrawnFits[mod.Directory] = (actorChangedFrame, tries, Stopwatch.GetTimestamp());
        if (tries is 1 or UndrawnTries)
            Trace("fit.start", false, $"The actor draws no gear model from the mod ({tries}).");
    }

    // Whether the mod's fit was switched off, or failed as it would be made now: another option, body or size can go well.
    private bool IsDeclined(ModChoice mod, BodyFitPlan plan, out string[]? failure)
    {
        failure = null;
        if (!bodyFitDeclined.TryGetValue(mod.Directory, out var declined))
            return false;
        if (declined.Failure is not null && declined.Made.Length > 0 && declined.Made != plan.Made)
        {
            bodyFitDeclined.Remove(mod.Directory);
            return false;
        }
        failure = declined.Failure;
        return true;
    }

    private void SwitchBodyFitOn(ModChoice mod)
    {
        bodyFitDeclined.Remove(mod.Directory);
        undrawnFits.Remove(mod.Directory);
        if (BodyFitPlanFor(mod) is { Bodies: null, GetsSource: true } plan)
            StartBodyFitSource(mod, plan.SourceBody);
        else
            StartBodyFit(mod);
    }

    // Takes the fit off the original, or stops it on its way, including the source body it waits for (getting).
    private void SwitchBodyFitOff(ModChoice mod, RecipeLayer? fit, bool getting)
    {
        DeclineBodyFit(mod.Directory);
        if (bodyFit is { } running && IsSelectedMod(running.Source.Directory, mod.Directory))
            CancelBodyFit();
        if (getting)
            StopBodyFitSource();
        if (fit is not null)
            RemoveMod(fit.ModDirectory);
    }

    // failure and made: what to report of a fit that failed, and what it was made from; null when the player switched it off.
    private void DeclineBodyFit(string sourceDirectory, string[]? failure = null, string made = "")
    {
        bodyFitDeclined[sourceDirectory] = new(failure, made);
        bodyFitWaiting = null;
    }

    // Whether a fit is not worth making first: its original came off, or the selected mod is on in its place and still wants
    // its own fit, while no Keep this look waits for them. It stays wanted, so it is made after that one.
    private bool BodyFitLeft(ModChoice source)
        => LeavesFit(IsPreviewed(source), keepAfterFit is not null, () => !IsSelectedMod(selectedModDirectory, source.Directory)
            && wantedFits.Exists(directory => IsSelectedMod(directory, selectedModDirectory)) && FindInstalled(selectedModDirectory) is { } open
            && IsPreviewed(open) && !IsHiddenFromFit(open) ? GearSlotsOf(open) : 0, () => GearSlotsOf(source));

    private static bool LeavesFit(bool previewed, bool keepWaits, Func<int> openSlots, Func<int> slots)
        => !previewed || !keepWaits && openSlots() is not 0 and var open && BodyFit.Hides(open, slots());

    // The slots a mod has models for (BodyFit.SlotBit).
    private int GearSlotsOf(ModChoice mod)
    {
        var slots = 0;
        foreach (var path in preview.GearModelsOf(mod))
            slots |= BodyFit.SlotBit(path);
        return slots;
    }

#if DEBUG
    private static void FitLeftSelfCheck()
    {
        // Oh My Denim (XMA 174768) ships its skirt and its top as two modpacks of one page, worn together.
        const string model = "chara/equipment/e6100/model/c0201e6100";
        int skirt = BodyFit.SlotBit($"{model}_dwn.mdl"), top = BodyFit.SlotBit($"{model}_top.mdl");
        static bool Leaves(bool previewed, bool keepWaits, int open, int slots) => LeavesFit(previewed, keepWaits, () => open, () => slots);
        if (Leaves(true, false, top, skirt) || Leaves(true, false, 0, skirt))
            throw new InvalidOperationException("A fit must go on while the player adds another piece or looks at other cards.");
        if (!Leaves(false, false, top, skirt) || !Leaves(false, true, 0, skirt) || !Leaves(true, false, top | skirt, skirt) || Leaves(true, true, top | skirt, skirt))
            throw new InvalidOperationException("A fit must stop once its mod is taken off or another takes its place, unless Keep this look waits for it.");
    }
#endif

    // Whether a fit runs or is about to start on the look, for Keep this look: one still finding no model to fit is not
    // waited for, since nothing says when it will.
    private bool IsFitDue
        => bodyFit is not null || FitsByItself && bodyFitSource is null
            && wantedFits.Any(directory => (!undrawnFits.TryGetValue(directory, out var tried) || tried.Change != actorChangedFrame) && FindInstalled(directory) is { } mod && CanPlanFit(mod));

    // A Keep this look clicked while a fit was on its way goes on once every fit is shown, failed or was cancelled.
    private void ResumeKeepAfterFit()
    {
        if (keepAfterFit is not { } keep || IsFitDue)
            return;
        keepAfterFit = null;
        QueueKeepLook(keep.Over, keep.Name);
    }
}
