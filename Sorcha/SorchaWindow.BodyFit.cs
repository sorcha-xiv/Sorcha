using System.Diagnostics;
using Dalamud.Bindings.ImGui;
using static Sorcha.StudioTheme;

namespace Sorcha;

// Fit to my body (BodyFit): under a previewed clothing mod made for another body mod than the character's, with no
// option named for the character's (a pack's own version for it is the body option picking's to choose), a note says
// so. The XIV Mod Archive card cannot: tags and titles only hint at the bodies a mod has, and only the installed options
// and the models the actor draws tell. Under the note, a button fits the mod when Proteus offers its refit IPC
// (ProteusRefit) and both body mods are installed. A click reads the garment
// models the actor draws from the mod; off the framework thread, Proteus refits each onto the size of the character's
// body mod that its settings choose, and the models go into a fit mod. Penumbra installs it like a tryout: recorded in
// the TryoutLedger so the player can remove it, filed under "Sorcha tryouts", and previewed as a layer over the original
// (PreviewOver), which keeps its materials, textures and options. A fit already installed for that variant and size is
// previewed without a refit. One fit runs at a time; closing the studio stops waiting for it, and a fit Penumbra still
// installs then is filed later like a late tryout.
internal sealed partial class SorchaWindow
{
    private const string BodyFitFolder = "body-fit";
    private const ModCategory ClothingParts = ModCategory.Clothing | ModCategory.Chest | ModCategory.Hands | ModCategory.Legs | ModCategory.Feet;
    // A refit takes seconds to minutes; Penumbra installs a pack of a few models in about a second.
    private static readonly TimeSpan BodyFitRefitLimit = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan BodyFitInstallLimit = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan BodyFitPoll = TimeSpan.FromMilliseconds(250);
    // A pack older than this was handed to Penumbra long ago, so the next fit deletes it.
    private static readonly TimeSpan BodyFitPackAge = TimeSpan.FromMinutes(10);

    // Body is the character's body mod and SourceBody the one the mod was made on (BodyMods labels); From names the
    // variant (BodyFit.From). Bodies is null when the fit cannot run: Proteus offers no refit, or a body mod is missing.
    private sealed record BodyFitPlan(string Body, string SourceBody, string From, BodyFitBodies? Bodies);

    // The installed body mods' folders, and the character's body mod's options.
    private sealed record BodyFitBodies(string SourceFolder, string TargetFolder, Dictionary<string, List<string>> TargetChosen);

    // PackPath is null when a fit by that name was already installed at the click.
    private sealed record BodyFitOutcome(string ModName, string? PackPath, int Models);

    private sealed class BodyFitJob(ModChoice source, Task<BodyFitOutcome> work, CancellationTokenSource cancellation)
    {
        public ModChoice Source { get; } = source;
        public Task<BodyFitOutcome> Work { get; } = work;
        public CancellationTokenSource Cancellation { get; } = cancellation;
        // Set once Penumbra has the pack: the name its arrival is matched by.
        public string? Installing { get; set; }
        public string? PackPath { get; set; }
        public long InstallStarted { get; set; }
    }

    private readonly ProteusRefit proteusRefit;
    private BodyFitJob? bodyFit;
    // The plan for the selected mod, made again only when the mod, its options, the stack, the library, the character's
    // body mod or Proteus's availability changes, since the note asks every frame and a plan reads Penumbra settings.
    private (string Directory, object Groups, object Layers, object Mods, string Body, bool Proteus)? bodyFitPlannedFor;
    private BodyFitPlan? bodyFitPlan;

    // Under a previewed mod's gear rows, after Wear it alone.
    private void DrawBodyFit(ModChoice mod)
    {
        if (bodyFit is { } running && IsSelectedMod(running.Source.Directory, mod.Directory))
        {
            ImGui.Spacing();
            WrappedText(Muted, running.Installing is null ? "Fitting it with Proteus..." : "Installing the fit...");
            return;
        }
        if (!IsPreviewed(mod) || BodyFitPlanFor(mod) is not { } plan)
            return;
        ImGui.Spacing();
        WrappedText(Warning, $"Made for {plan.SourceBody}, with no {plan.Body} version.");
        if (plan.Bodies is null)
            return;
        var label = $"Fit to {plan.Body}";
        ImGui.BeginDisabled(!CanEdit || bodyFit is not null);
        if (SecondaryButton($"{label}##BodyFit", ButtonHeight.Row, FitWidth(label)))
            requestedAction = () => StartBodyFit(mod);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip($"Refits its {plan.From} model to your body with Proteus");
    }

    private BodyFitPlan? BodyFitPlanFor(ModChoice mod)
    {
        var body = CharacterBodyMod;
        var proteus = proteusRefit.IsAvailable(pluginInterface.UiBuilder.FrameCount);
        (string, object, object, object, string, bool) key = (mod.Directory, modOptionGroups, preview.ActiveLayers, preview.Mods, body, proteus);
        if (bodyFitPlannedFor == key)
            return bodyFitPlan;
        bodyFitPlannedFor = key;
        return bodyFitPlan = body.Length > 0 ? PlanBodyFit(mod, body, proteus) : null;
    }

    // Null when the mod is not a clothing layer of the stack made for one other body mod, or it has an option named for
    // the character's.
    private BodyFitPlan? PlanBodyFit(ModChoice mod, string body, bool proteus)
    {
        if ((mod.Categories & ClothingParts) == 0
            || preview.ActiveLayers.FirstOrDefault(layer => layer.Enabled && IsSelectedMod(layer.ModDirectory, mod.Directory)) is not { } layer
            || BodyFit.HasVersion(modOptionGroups.SelectMany(group => group.Options), body))
            return null;
        var chosen = layer.Options.Values.SelectMany(options => options).ToArray();
        var sourceBody = BodyFit.SourceBody(mod.Name, chosen, body);
        if (sourceBody.Length == 0)
            return null;
        var from = BodyFit.From(chosen, sourceBody);
        if (!proteus || InstalledBodyMod(sourceBody, onlyWorn: false) is not { } source || InstalledBodyMod(body, onlyWorn: true) is not { } target
            || preview.FolderOf(source.Directory) is not { } sourceFolder || preview.FolderOf(target.Directory) is not { } targetFolder)
            return new(body, sourceBody, from, null);
        // The stack's setting of the body mod wins over its collection's, as on the actor.
        var targetChosen = preview.ChosenOptions(brio.Actor, target.Directory);
        if (preview.ActiveLayers.FirstOrDefault(candidate => IsSelectedMod(candidate.ModDirectory, target.Directory)) is { } targetLayer)
        {
            foreach (var (group, options) in targetLayer.Options)
                targetChosen[group] = [.. options];
        }
        return new(body, sourceBody, from, new(sourceFolder, targetFolder, targetChosen));
    }

    // The installed Body mod named for the body mod (a BodyMods label), the shortest name first since add-ons name their
    // body too; onlyWorn keeps only one that is on for the actor, as DetectBodyMod reads it.
    private ModChoice? InstalledBodyMod(string label, bool onlyWorn)
    {
        var body = BodyMods.All.First(candidate => candidate.Label == label);
        var layers = preview.ActiveLayers;
        return preview.Mods
            .Where(mod => (mod.Categories & ModCategory.Body) != 0 && body.Name.IsMatch(mod.Name))
            .OrderBy(mod => mod.Name.Length)
            .FirstOrDefault(mod => !onlyWorn || (layers.FirstOrDefault(layer => IsSelectedMod(layer.ModDirectory, mod.Directory)) is { } layer
                ? layer.Enabled
                : preview.IsEnabledFor(brio.Actor, mod.Directory)));
    }

    // Deferred to Update from the button, like every action that changes the stack.
    private void StartBodyFit(ModChoice mod)
    {
        if (bodyFit is not null)
            return;
        if (BodyFitPlanFor(mod) is not { Bodies: { } bodies } plan || brio.Actor is not { } actor)
        {
            SetAction($"{mod.Name} can no longer be fitted to your body.", false);
            return;
        }
        var garments = SlowStep.Measure(log, "studio.fit-garments", () => preview.GarmentsFrom(actor, mod.Directory));
        if (garments.Length == 0)
        {
            SetAction($"Your character shows no model of {mod.Name} to fit.", false);
            Trace("fit.start", false, "The actor draws no gear model from the mod.");
            return;
        }
        var installed = preview.Mods.Select(candidate => candidate.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var folder = Path.Combine(pluginInterface.GetPluginConfigDirectory(), BodyFitFolder);
        var cancellation = new CancellationTokenSource();
        var work = Task.Run(() => RefitAsync(mod.Name, plan, bodies, garments, installed, folder, cancellation.Token), cancellation.Token);
        bodyFit = new BodyFitJob(mod, work, cancellation);
        Trace("fit.start", true, $"Refitting {garments.Length} model(s) made on {plan.SourceBody} onto {plan.Body}.");
    }

    // Off the framework thread: each garment's size, then one refit after another, then the pack.
    private async Task<BodyFitOutcome> RefitAsync(string modName, BodyFitPlan plan, BodyFitBodies bodies, BodyFit.Garment[] garments,
        IReadOnlySet<string> installed, string folder, CancellationToken cancellation)
    {
        var sized = new List<(BodyFit.Garment Garment, BodyFit.Size Size)>();
        foreach (var garment in garments)
        {
            if (BodyFit.TargetSize(proteusRefit.Sizes(bodies.TargetFolder, garment.Slot, garment.Race), bodies.TargetChosen) is { } size)
                sized.Add((garment, size));
        }
        if (sized.Count == 0)
            throw new InvalidDataException($"Proteus finds no size of {plan.Body} for these clothes. Choose your body's size in Penumbra.");
        var name = BodyFit.ModName(modName, plan.From, plan.Body, sized.Select(entry => entry.Size.Name));
        if (installed.Contains(name))
            return new(name, null, 0);

        var models = new List<(string GamePath, byte[] Model)>();
        var refusal = string.Empty;
        foreach (var (garment, size) in sized)
        {
            var (job, message) = proteusRefit.Start(BodyFit.Request(garment, bodies.SourceFolder, bodies.TargetFolder, size.Rel, bodies.TargetChosen));
            if (job == 0)
            {
                refusal = message;
                continue;
            }
            var started = Stopwatch.GetTimestamp();
            while (true)
            {
                await Task.Delay(BodyFitPoll, cancellation).ConfigureAwait(false);
                var (state, detail, model) = proteusRefit.Result(job);
                if (state == ProteusRefit.Done && model is { Length: > 0 })
                {
                    models.Add((garment.GamePath, model));
                    break;
                }
                if (!ProteusRefit.IsWaiting(state))
                {
                    refusal = detail;
                    break;
                }
                if (Stopwatch.GetElapsedTime(started) > BodyFitRefitLimit)
                {
                    refusal = "Proteus took too long.";
                    break;
                }
            }
        }
        if (models.Count == 0)
            throw new InvalidDataException($"Proteus could not fit it: {refusal}");

        DeleteOldFitPacks(folder);
        var pack = Path.Combine(folder, $"{Guid.NewGuid():N}.pmp");
        BodyFit.WritePack(pack, name, $"Made by Sorcha with Proteus from {modName} ({plan.From}) for {plan.Body}, for your own use. "
            + "Its author's permissions and the Proteus Licence's content rules apply; do not share it.", models);
        return new(name, pack, models.Count);
    }

    private static void DeleteOldFitPacks(string folder)
    {
        if (!Directory.Exists(folder))
            return;
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles())
        {
            if (DateTime.UtcNow - file.LastWriteTimeUtc > BodyFitPackAge)
                DeleteFitPack(file.FullName);
        }
    }

    private static void DeleteFitPack(string? path)
    {
        try
        {
            if (path is not null)
                File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Deleted by the next fit instead (DeleteOldFitPacks).
        }
    }

    // Runs every frame with the downloads: hands a finished refit's pack to Penumbra and enforces the install's limit. The
    // arrival is matched in ClaimBodyFitArrival.
    private void AdvanceBodyFit()
    {
        if (bodyFit is not { } current)
            return;
        if (current.Installing is { } name)
        {
            if (Stopwatch.GetElapsedTime(current.InstallStarted) > BodyFitInstallLimit)
            {
                lateTryouts.Add((name, null));
                FailBodyFit($"Penumbra did not install the fit of {current.Source.Name} in time. Penumbra's import window may say why.", "time limit");
            }
            return;
        }
        if (!current.Work.IsCompleted)
            return;
        if (!current.Work.IsCompletedSuccessfully)
        {
            var error = current.Work.Exception?.GetBaseException();
            FailBodyFit(error is InvalidDataException ? error.Message
                : error is IOException or UnauthorizedAccessException ? "Sorcha could not save the fit. Check that your disk has free space."
                : $"{current.Source.Name} could not be fitted.", error?.GetType().Name ?? "Canceled");
            return;
        }
        var outcome = current.Work.Result;
        if (ModNamed(outcome.ModName) is { } existing)
        {
            bodyFit = null;
            DeleteFitPack(outcome.PackPath);
            Trace("fit.reuse", true, "The fit for this variant and size is already installed.");
            ShowArrival(current.Source.Directory, existing);
            return;
        }
        if (outcome.PackPath is null)
        {
            FailBodyFit($"The fit of {current.Source.Name} left Penumbra. Click Fit again.", "installed fit gone");
            return;
        }
        if (!preview.InstallPackage(outcome.PackPath))
        {
            DeleteFitPack(outcome.PackPath);
            FailBodyFit("Penumbra did not accept the fit. Check that Penumbra is running.", "InstallMod refused");
            return;
        }
        current.Installing = outcome.ModName;
        current.PackPath = outcome.PackPath;
        current.InstallStarted = Stopwatch.GetTimestamp();
        Trace("fit.install", true, $"{outcome.Models} model(s) refitted; Penumbra queued the fit.");
    }

    // Called by AdvanceArrivals with the mods that just arrived: the fit being installed is recorded, filed and previewed
    // over the original.
    private void ClaimBodyFitArrival(IReadOnlyList<ModChoice> arrived)
    {
        if (bodyFit is not { Installing: { } name } current
            || arrived.LastOrDefault(mod => string.Equals(mod.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)) is not { } fit)
            return;
        bodyFit = null;
        RecordTryout(fit, InstalledPicture(current.Source));
        var filed = preview.MoveInLibrary(fit, TryoutFolder);
        DeleteFitPack(current.PackPath);
        Trace("fit.installed", filed, filed ? $"The fit arrived and was filed under {TryoutFolder}." : $"The fit arrived; Penumbra did not file it under {TryoutFolder}.");
        ShowArrival(current.Source.Directory, fit);
    }

    // Stops waiting for a fit. A pack Penumbra already has still installs; FileLateTryouts files it later.
    private void CancelBodyFit()
    {
        if (bodyFit is not { } current)
            return;
        bodyFit = null;
        current.Cancellation.Cancel();
        if (current.Installing is { } name)
            lateTryouts.Add((name, null));
        Trace("fit.cancel", true, current.Installing is null ? "Stopped waiting for the refit." : "Stopped waiting for Penumbra to install the fit.");
    }

    private void FailBodyFit(string message, string reason)
    {
        var current = bodyFit;
        bodyFit = null;
        current?.Cancellation.Cancel();
        SetAction(message, false);
        Trace("fit.fail", false, $"{reason}.");
    }
}
