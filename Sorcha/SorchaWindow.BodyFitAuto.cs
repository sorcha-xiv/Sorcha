using System.Diagnostics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Utility;
using static Sorcha.StudioTheme;

namespace Sorcha;

// Fit to my body, when it happens (the fit itself is SorchaWindow.BodyFit.cs). A previewed clothing mod that needs a fit
// gets one on its own once its card has stayed open BodyFitDwell, so browsing past cards starts no refit; opening another
// card or taking the mod off cancels a fit still refitting (BodyFitLeft). The card shows one switch, "Fit to <body>": on
// while the fit shows or is on its way, off once the player switched it off or the fit failed (for the session); switched
// on again, the fit starts at once. A missing source body is got first, behind the same switch
// (SorchaWindow.BodyFitSource.cs). Without the refit or a body mod Sorcha cannot get, the card says what the mod was
// made for and why it cannot be fitted; when Sorcha Refit is what stands in the way, one button clears it from the studio
// (SorchaWindow.RefitSetup.cs). Sorcha Refit is listed in Sorcha's own repository under its own internal name, so the
// installer offers it whatever Proteus the player has. A tattoo made for another skin gets the same switch, "Fit to Gen3
// skin" (SorchaWindow.SkinFit.cs), and a piercing mod is fitted like clothes. Clothes that name no body get a menu to pick it above the switch
// (SorchaWindow.BodyFitMadeFor.cs). A flag beside the switch reports a fit that shows or failed (FitReport), and a line
// under it warns when the fit that shows lets more skin through than the mod as made.
// Keep this look waits for a running fit (QueueKeepLook), so a kept look holds the fit the player saw. The stack shows a
// fit and its original as one row (SorchaWindow.CurrentLook.cs).
internal sealed partial class SorchaWindow
{
    private static readonly TimeSpan BodyFitDwell = TimeSpan.FromSeconds(1.5);

    // Originals whose fit the player switched off (null), or whose fit failed (what to report of it), this session, by mod
    // directory.
    private readonly Dictionary<string, string[]?> bodyFitDeclined = new(StringComparer.OrdinalIgnoreCase);
    // The card waiting out BodyFitDwell before its fit starts, and since when.
    private (string Directory, long Since)? bodyFitWaiting;
    // A Keep this look clicked while a fit ran, kept once no fit runs (ResumeKeepAfterFit).
    private (AppearanceRecipe? Over, string? Name)? keepAfterFit;

    // Each session starts with every fit wanted.
    private void ResetBodyFit()
    {
        bodyFitDeclined.Clear();
        bodyFitSourceTried.Clear();
        bodyFitWaiting = null;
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
            return;
        var running = bodyFit is { } job && IsSelectedMod(job.Source.Directory, mod.Directory) ? job : null;
        var declined = bodyFitDeclined.TryGetValue(mod.Directory, out var failure);
        var getting = !plan.CanFit && GettingSourceBody(plan.SourceBody);
        if (!plan.CanFit && plan.Fit is null && !plan.GetsSource && !getting)
        {
            ImGui.Spacing();
            WrappedText(Warning, $"Made for {plan.SourceBody}, with no {plan.Body} version.");
            WrappedText(Muted, $"Cannot fit it: {plan.Blocker}");
            if (plan.Proteus != ProteusRefit.Status.Ready)
                DrawProteusStep(plan.Proteus);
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
        // An outdated fit is about to be made again.
        else if (plan.Fit is not null ? !plan.FitOutdated : failure is not null)
        {
            ImGui.SameLine();
            if (IconButton(FontAwesomeIcon.Flag, "Report this fit on GitHub"))
                requestedAction = () => Util.OpenLink(FitReportAddress(mod, plan, failure));
        }
        if (plan is { FitShowsSkin: true, FitOutdated: false } && running is null)
            WrappedText(Warning, "Shows more skin than as made.");
    }

    // The report of the fit the card shows, else of the one that failed (failure). Reads the shown fit's files, so it is
    // deferred like the switch.
    private string FitReportAddress(ModChoice mod, BodyFitPlan plan, string[]? failure)
    {
        var id = mod.XmaId.Length > 0 ? mod.XmaId : xmaSearch.InstalledFrom(mod.XmaId, mod.Name)?.Mod.Id;
        var page = id is null ? string.Empty : XmaSearch.PageAddress(id);
        var sorcha = $"Sorcha {typeof(SorchaWindow).Assembly.GetName().Version?.ToString(3)}";
        if (plan.Fit is not { } fit)
            return FitReport.Address(mod.Name, page, $"{plan.From} on {plan.Body}", $"{sorcha}, {BodyFit.Stamp(proteusRefit.Version() ?? (0, 0))}", failure ?? [], failed: true);
        var folder = preview.FolderOf(fit.ModDirectory) ?? string.Empty;
        // The fit's name is the original's, then what it goes from and onto in brackets (BodyFit.ModName).
        return FitReport.Address(mod.Name, page, fit.ModName.Trim()[(mod.Name.Trim().Length + 2)..^1], $"{sorcha}, {BodyFit.Version(folder)}",
            FitReport.ReadNotes(folder), failed: false);
    }

    // Starts the card's fit once the card has stayed open BodyFitDwell with the fit wanted and none shown, or one an older
    // Proteus made shown, which comes off first (TakeOffOutdatedFit). Deferred like the switch: a start reads the actor's
    // models, and the fit changes the stack.
    private void WaitToFit(ModChoice mod, BodyFitPlan plan, bool declined)
    {
        if (declined || !plan.CanFit && !plan.GetsSource || plan.Fit is not null && !plan.FitOutdated || bodyFit is not null || bodyFitSource is not null || !CanEdit)
        {
            bodyFitWaiting = null;
            return;
        }
        var now = Stopwatch.GetTimestamp();
        if (bodyFitWaiting is not { } waiting || !IsSelectedMod(waiting.Directory, mod.Directory))
        {
            bodyFitWaiting = (mod.Directory, now);
            return;
        }
        if (Stopwatch.GetElapsedTime(waiting.Since, now) < BodyFitDwell)
            return;
        bodyFitWaiting = null;
        requestedAction = plan.Fit is { } outdated ? () => TakeOffOutdatedFit(outdated)
            : !plan.CanFit ? () => StartBodyFitSource(mod, plan.SourceBody) : () => StartBodyFit(mod);
    }

    private void SwitchBodyFitOn(ModChoice mod)
    {
        bodyFitDeclined.Remove(mod.Directory);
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

    // failure: what to report of a fit that failed; null when the player switched it off.
    private void DeclineBodyFit(string sourceDirectory, string[]? failure = null)
    {
        bodyFitDeclined[sourceDirectory] = failure;
        bodyFitWaiting = null;
    }

    // Whether the player left a running fit's original: took it off, or opened another card while no Keep this look waits
    // for the fit.
    private bool BodyFitLeft(ModChoice source)
        => !IsPreviewed(source) || keepAfterFit is null && !IsSelectedMod(selectedModDirectory, source.Directory);

    // A Keep this look clicked during a fit goes on once the fit is shown, failed or was cancelled.
    private void ResumeKeepAfterFit()
    {
        if (bodyFit is not null || keepAfterFit is not { } keep)
            return;
        keepAfterFit = null;
        QueueKeepLook(keep.Over, keep.Name);
    }
}
