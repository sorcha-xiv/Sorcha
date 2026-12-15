using System.Diagnostics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using static Sorcha.StudioTheme;

namespace Sorcha;

// Fit to my body, when it happens (the fit itself is SorchaWindow.BodyFit.cs). A previewed clothing mod that needs a fit
// gets one on its own once its card has stayed open BodyFitDwell, so browsing past cards starts no refit; opening another
// card or taking the mod off cancels a fit still refitting (BodyFitLeft). The card shows one switch, "Fit to <body>": on
// while the fit shows or is on its way, off once the player switched it off or the fit failed (for the session); switched
// on again, the fit starts at once. A missing source body is got first, behind the same switch
// (SorchaWindow.BodyFitSource.cs). Without Proteus's refit or a body mod Sorcha cannot get, the card says only what the
// mod was made for, with what is missing as its tooltip; when Proteus is what is missing, one button opens Dalamud's
// installer on it (ProteusStep). The refit ships as Proteus (Sorcha build) in Sorcha's repository, under Proteus's own
// internal name, so an official Proteus must be uninstalled first.
// Keep this look waits for a running fit (QueueKeepLook), so a kept look holds the fit the player saw. The stack shows a
// fit and its original as one row (SorchaWindow.CurrentLook.cs).
internal sealed partial class SorchaWindow
{
    private static readonly TimeSpan BodyFitDwell = TimeSpan.FromSeconds(1.5);

    // Originals whose fit the player switched off, or whose fit failed, this session, by mod directory.
    private readonly HashSet<string> bodyFitDeclined = new(StringComparer.OrdinalIgnoreCase);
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
    }

    // Under a previewed mod's gear rows, after Wear it alone.
    private void DrawBodyFit(ModChoice mod)
    {
        if (!IsPreviewed(mod) || BodyFitPlanFor(mod) is not { } plan)
            return;
        var running = bodyFit is { } job && IsSelectedMod(job.Source.Directory, mod.Directory) ? job : null;
        var declined = bodyFitDeclined.Contains(mod.Directory);
        var getting = plan.Bodies is null && GettingSourceBody(plan.SourceBody);
        if (plan.Bodies is null && plan.Fit is null && !plan.GetsSource && !getting)
        {
            ImGui.Spacing();
            WrappedText(Warning, $"Made for {plan.SourceBody}, with no {plan.Body} version.");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"Cannot fit it: {plan.Blocker}");
            if (plan.Proteus != ProteusRefit.Status.Ready)
                DrawProteusStep(plan.Proteus);
            return;
        }
        WaitToFit(mod, plan, declined);

        ImGui.Spacing();
        var on = plan.Fit is not null || running is not null || getting || !declined;
        // Switching on refits, which needs Proteus and both body mods (or getting the source body); another mod's fit, or a
        // body being got for one, blocks it too.
        ImGui.BeginDisabled(!CanEdit || !on && (plan.Bodies is null && !plan.GetsSource || bodyFit is not null || bodyFitSource is not null));
        if (ImGui.Checkbox($"Fit to {plan.Body}##BodyFit", ref on))
        {
            var fit = plan.Fit;
            requestedAction = on ? () => SwitchBodyFitOn(mod) : () => SwitchBodyFitOff(mod, fit, getting);
        }
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip(plan.Fit is { } shown
                ? $"Refitted to {BodyFit.FittedTo(shown.ModName, mod.Name)} with Proteus"
                : plan.Bodies is null ? $"Gets {plan.SourceBody}, left off, for Proteus to refit from"
                : $"Refits its {plan.From} model to your body with Proteus");
        }
        if (running is not null || getting)
        {
            ImGui.SameLine();
            WorkingText(getting ? $"Getting {plan.SourceBody}" : running!.Installing is null ? "Fitting" : "Installing");
        }
    }

    // What stands in the way of a refit, as the card's tooltip says it, and the installer button that clears it.
    private static (string Blocker, string Action, PluginInstallerOpenKind Kind) ProteusStep(ProteusRefit.Status status) => status switch
    {
        ProteusRefit.Status.Missing => ("Proteus is not installed", "Install Proteus", PluginInstallerOpenKind.AllPlugins),
        ProteusRefit.Status.Stopped => ("Proteus is installed but not running", "Enable Proteus", PluginInstallerOpenKind.InstalledPlugins),
        ProteusRefit.Status.Old => ("this Proteus's body refit is too old", "Update Proteus", PluginInstallerOpenKind.InstalledPlugins),
        ProteusRefit.Status.NoRefit => ("this Proteus has no body refit. Uninstall it, then install Proteus (Sorcha build)",
            "Get Proteus (Sorcha build)", PluginInstallerOpenKind.AllPlugins),
        _ => (string.Empty, string.Empty, PluginInstallerOpenKind.AllPlugins),
    };

    private void DrawProteusStep(ProteusRefit.Status status)
    {
        var step = ProteusStep(status);
        ImGui.Spacing();
        if (SecondaryButton($"{step.Action}##ProteusStep", ButtonHeight.Row, FitWidth(step.Action)))
            pluginInterface.OpenPluginInstallerTo(step.Kind, "Proteus");
    }

    // Starts the card's fit once the card has stayed open BodyFitDwell with the fit wanted and none shown, or one an older
    // Proteus made shown, which comes off first (TakeOffOutdatedFit). Deferred like the switch: a start reads the actor's
    // models, and the fit changes the stack.
    private void WaitToFit(ModChoice mod, BodyFitPlan plan, bool declined)
    {
        if (declined || plan.Bodies is null && !plan.GetsSource || plan.Fit is not null && !plan.FitOutdated || bodyFit is not null || bodyFitSource is not null || !CanEdit)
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
            : plan.Bodies is null ? () => StartBodyFitSource(mod, plan.SourceBody) : () => StartBodyFit(mod);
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

    private void DeclineBodyFit(string sourceDirectory)
    {
        bodyFitDeclined.Add(sourceDirectory);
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
