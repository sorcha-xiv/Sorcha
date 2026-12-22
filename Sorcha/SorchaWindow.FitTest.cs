using System.Diagnostics;

namespace Sorcha;

// /sorcha test fit: what Fit to my body (SorchaWindow.BodyFit.cs) depends on, then a whole fit. First a survey: whether
// Proteus offers its refit IPC in the version Sorcha calls, and how many chest sizes it lists for the player's model race
// in each installed body mod. Then the studio opens on the worn look and, for its first clothing layer made for another
// body mod than the character's, starts the fit at once, as its card does after a moment: the fit must arrive right above
// the original and show files on the actor. A look on a base body (Rue+) usually wears clothing with a version for it, so when no layer needs a
// fit the studio previews the body built on it (RueXB+) and looks again; that preview ends with the studio. The fit stays
// installed like one the player made (Remove from Penumbra takes it off), and one already installed for that variant and
// size is reused. A worn look without such a layer ends the test after the survey. /sorcha test fit <name> first
// previews the installed clothing mod whose name holds <name> over the worn look and fits only that one, so a look
// without it fails the test with why it was passed; a fit of it an older Proteus made comes off first, as on its card.
// A fit drawn on the actor is then held on the chest from the front and from each side at three quarters, the views of the
// fork's corpus gate, long enough to record (tools\Record-Sorcha.ps1 -Test fit): the files on the actor do not prove
// the drawing, and skin through the cloth shows only in the picture. The fit then comes off as its card's switch takes it
// off, and the original is held in the same views from the same camera, so what the author made is told from what the
// refit did.
internal sealed partial class SorchaWindow
{
    private enum FitTestStep
    {
        Idle,
        WaitingForStudio,
        WaitingForMod,
        WaitingForBody,
        WaitingForFit,
        WaitingForFiles,
        Holding,
        WaitingForOriginal,
        WaitingForExit,
    }

    // Each model's refit has BodyFitRefitLimit, and a dress with legs is two models; Penumbra then installs in seconds.
    private static readonly TimeSpan FitTestLimit = TimeSpan.FromMinutes(11);

    private FitTestStep fitTestStep;
    private long fitTestStarted;
    private ModChoice? fitTestSource;
    // The mod /sorcha test fit <name> previews and fits, else null (the worn look's first layer to fit), and when its
    // preview started.
    private ModChoice? fitTestNamed;
    private long fitTestNamedShown;
    private string fitTestBody = string.Empty;
    // The body mod previewed over the character's own (a BodyMods label), else empty.
    private string fitTestOverBody = string.Empty;
    // When the outfit showed again over that body (0 = not yet), and the frame of the next look for a layer to fit: the
    // game loads the gear's models some frames after the redraw.
    private long fitTestOutfitShown;
    private ulong fitTestDueFrame;
    private static readonly TimeSpan FitTestGearLoad = TimeSpan.FromSeconds(10);
    private string fitTestLayer = string.Empty;
    private string fitTestOutcome = string.Empty;
    private static readonly TimeSpan FitTestViewHold = TimeSpan.FromSeconds(2);
    // Each view and the stage's angle in it, from the front (50 degrees to a side). tools\Record-Sorcha.ps1 pairs the
    // fit's frame with the original's by the names in the test.fit.view traces.
    private static readonly (string Name, float Angle)[] FitTestViews = [("from the front", 0f), ("turned to one side", 0.873f), ("turned to the other side", -0.873f)];
    private int fitTestView;
    private long fitTestViewStarted;
    // Whether the views show the original, the fit taken off, and when that began.
    private bool fitTestOriginal;
    private long fitTestOriginalShown;

    public void StartFitTest() => StartFitTest(string.Empty);

    public void StartFitTest(string modName)
    {
        if (!CanStartTest("[Sorcha fit]", "fit"))
            return;
        var version = proteusRefit.Version();
        var offered = ProteusRefit.Offers(version);
        Trace("test.fit.api", offered, version is { } api ? $"Sorcha Refit offers refit API {api.Major}.{api.Minor}." : "Sorcha Refit offers no refit IPC.");
        if (!offered || objectTable.LocalPlayer is not { } player || BrioPreview.RaceSexId(player) is not { } raceSex)
        {
            FinishFitTest(false, !offered ? "Load Sorcha Refit (refit API 1.2)." : "No character is logged in.");
            return;
        }
        if (!preview.Refresh())
        {
            FinishFitTest(false, "Penumbra's mod list could not be read.");
            return;
        }
        var race = raceSex.ToString("D4", System.Globalization.CultureInfo.InvariantCulture);
        var listed = 0;
        foreach (var body in preview.Mods.Where(mod => (mod.Categories & ModCategory.Body) != 0).Select(mod => (Mod: mod, Body: BodyMods.OfTitle(mod.Name))))
        {
            if (body.Body is null || preview.FolderOf(body.Mod.Directory) is not { } folder)
                continue;
            var sizes = proteusRefit.Sizes(folder, "_top", race);
            listed += sizes.Length > 0 ? 1 : 0;
            Trace("test.fit.body", true, $"{body.Body.Label}: {sizes.Length} chest size(s) for model c{race}.");
        }
        if (listed == 0)
        {
            FinishFitTest(false, "Sorcha Refit lists chest sizes for no installed body mod.");
            return;
        }

        Trace("test.fit.survey", true, $"Sorcha Refit lists chest sizes for {listed} installed body mod(s).");
        fitTestNamed = null;
        if (modName.Length > 0)
        {
            // A fit carries its source's name ("[Pocky] Laced in Leather (RUE+ on RueXB+ Small, Gen A)"), so fits are passed.
            fitTestNamed = preview.Mods.FirstOrDefault(mod => (mod.Categories & ClothingParts) != 0 && !IsBodyMod(mod)
                && mod.Name.Contains(modName, StringComparison.OrdinalIgnoreCase)
                && !preview.Mods.Any(source => BodyFit.FittedTo(mod.Name, source.Name) is not null));
            if (fitTestNamed is null)
            {
                FinishFitTest(false, $"No installed clothing mod is named like \"{modName}\".");
                return;
            }
        }
        fitTestSource = null;
        fitTestOverBody = string.Empty;
        fitTestOutfitShown = 0;
        fitTestOriginal = false;
        fitTestStarted = Stopwatch.GetTimestamp();
        fitTestStep = FitTestStep.WaitingForStudio;
        Open();
    }

    private void AdvanceFitTest()
    {
        if (fitTestStep == FitTestStep.Idle)
            return;
        if (Stopwatch.GetElapsedTime(fitTestStarted) > FitTestLimit)
        {
            FailFitTest($"Timed out while waiting for {(fitTestStep == FitTestStep.WaitingForFit ? "the fit" : "the studio")}.");
            return;
        }

        switch (fitTestStep)
        {
            case FitTestStep.WaitingForStudio:
                if (!brio.IsActive || studioSettledFrame == 0 || pluginInterface.UiBuilder.FrameCount < studioSettledFrame)
                    return;
                if (fitTestNamed is { } named)
                {
                    OpenModCard(named);
                    if (!PreviewMod(named))
                    {
                        FailFitTest($"Previewing {named.Name} failed: {FailedActionStatus ?? "no reason given"}");
                        return;
                    }
                    Trace("test.fit.named", true, $"Previewing {named.Name} over the worn look.");
                    fitTestNamedShown = Stopwatch.GetTimestamp();
                    fitTestDueFrame = pluginInterface.UiBuilder.FrameCount;
                    fitTestStep = FitTestStep.WaitingForMod;
                    return;
                }
                FitTestOverBodyOrFit();
                break;

            case FitTestStep.WaitingForMod:
                // The game loads the gear's models some frames after the redraw; a mod another layer covers never shows.
                if (glamourer.IsBare || preview.NeedsVisibleFiles || pluginInterface.UiBuilder.FrameCount < fitTestDueFrame)
                    return;
                fitTestDueFrame = pluginInterface.UiBuilder.FrameCount + 30;
                // A fit an older Proteus made, shown over the mod (a saved look's), comes off as the card takes it off, so
                // the original's models show for the refit, which then replaces it (SorchaWindow.BodyFitRenew.cs).
                if (BodyFitPlanFor(fitTestNamed!) is { FitOutdated: true, Fit: { } outdated })
                {
                    TakeOffOutdatedFit(outdated);
                    fitTestNamedShown = Stopwatch.GetTimestamp();
                    return;
                }
                if ((brio.Actor is not { } wearer || preview.GarmentsFrom(wearer, fitTestNamed!.Directory).Length == 0)
                    && Stopwatch.GetElapsedTime(fitTestNamedShown) < FitTestGearLoad)
                {
                    return;
                }
                FitTestOverBodyOrFit();
                break;

            case FitTestStep.WaitingForBody:
                // The body mod's card hides the outfit (SorchaWindow.BareBody.cs); a clothing layer's card shows it again,
                // and the actor must draw it before its models can be read.
                if (WantsBareBody && preview.ActiveLayers.Where(layer => layer.Enabled).Select(layer => FindInstalled(layer.ModDirectory))
                        .FirstOrDefault(mod => mod is not null && (mod.Categories & ClothingParts) != 0) is { } clothing)
                {
                    OpenModCard(clothing);
                    return;
                }
                if (glamourer.IsBare || preview.NeedsVisibleFiles)
                    return;
                if (CharacterBodyMod != fitTestOverBody)
                {
                    FailFitTest($"With {fitTestOverBody} previewed, Sorcha reads the character's body as {(CharacterBodyMod.Length > 0 ? CharacterBodyMod : "unknown")}.");
                    return;
                }
                var frame = pluginInterface.UiBuilder.FrameCount;
                if (fitTestOutfitShown == 0)
                {
                    fitTestOutfitShown = Stopwatch.GetTimestamp();
                    fitTestDueFrame = frame;
                }
                if (frame < fitTestDueFrame)
                    return;
                if (FitTestCandidate() is null && Stopwatch.GetElapsedTime(fitTestOutfitShown) < FitTestGearLoad)
                {
                    fitTestDueFrame = frame + 30;
                    return;
                }
                Trace("test.fit.over", true, $"The worn look needs no fit, so the studio previews {fitTestOverBody} over it.");
                StartFitTestFit();
                break;

            case FitTestStep.WaitingForFit:
                if (bodyFit is not null)
                    return;
                var layers = preview.ActiveLayers;
                var index = -1;
                for (var i = 0; i < layers.Count; i++)
                {
                    if (IsSelectedMod(layers[i].ModDirectory, fitTestSource!.Directory))
                        index = i;
                }
                // ActiveLayers[0] is on top, so the fit is the layer just before the original.
                if (index <= 0 || FindInstalled(layers[index - 1].ModDirectory) is not { } fit
                    || BodyFit.FittedTo(fit.Name, fitTestSource!.Name) is not { } onto || !onto.StartsWith($"{fitTestBody} ", StringComparison.Ordinal))
                {
                    FailFitTest(FailedActionStatus ?? "No fit layer arrived right above the original.");
                    return;
                }
                fitTestLayer = layers[index - 1].ModDirectory;
                Trace("test.fit.arrived", true, $"{fit.Name} is previewed right above the original after {Stopwatch.GetElapsedTime(fitTestStarted).TotalSeconds:0} s.");
                fitTestStep = FitTestStep.WaitingForFiles;
                break;

            case FitTestStep.WaitingForFiles:
                if (preview.NeedsVisibleFiles)
                    return;
                var files = preview.VisibleFiles is { } visible && visible.TryGetValue(fitTestLayer, out var count) ? count : -1;
                if (files < 1)
                {
                    FailFitTest($"The fit layer shows {files} file(s) on the actor (-1 = unmeasured), so the original's models still show.");
                    return;
                }
                Trace("test.fit.files", true, $"The fit layer shows {files} file(s) on the actor.");
                fitTestOutcome = $"{fitTestSource!.Name} was fitted to {fitTestBody}, previewed above the original and drawn on the actor.";
                brio.Frame(CameraFrame.UpperBody);
                fitTestView = 0;
                fitTestViewStarted = Stopwatch.GetTimestamp();
                fitTestStep = FitTestStep.Holding;
                break;

            case FitTestStep.Holding:
                if (Stopwatch.GetElapsedTime(fitTestViewStarted) < FitTestViewHold)
                    return;
                Trace("test.fit.view", true, $"The {(fitTestOriginal ? "original" : "fit")}'s chest was held {FitTestViewHold.TotalSeconds:0} s {FitTestViews[fitTestView].Name}.");
                var next = (fitTestView + 1) % FitTestViews.Length;
                if (next == 0 && fitTestOriginal)
                {
                    // Exit puts the actor's facing back.
                    Close();
                    fitTestStep = FitTestStep.WaitingForExit;
                    return;
                }
                if (!brio.Rotate(FitTestViews[next].Angle - FitTestViews[fitTestView].Angle))
                {
                    FailFitTest($"The actor could not be turned: {brio.Status}");
                    return;
                }
                fitTestView = next;
                fitTestViewStarted = Stopwatch.GetTimestamp();
                if (next != 0)
                    return;
                // Declined first, or the open card fits it again.
                DeclineBodyFit(fitTestSource!.Directory);
                if (!RemoveMod(fitTestLayer))
                {
                    FailFitTest($"The fit did not come off the original: {FailedActionStatus ?? "no reason given"}");
                    return;
                }
                fitTestOriginalShown = Stopwatch.GetTimestamp();
                fitTestStep = FitTestStep.WaitingForOriginal;
                break;

            case FitTestStep.WaitingForOriginal:
                if (Stopwatch.GetElapsedTime(fitTestOriginalShown) > FitTestGearLoad)
                {
                    FailFitTest("The actor did not draw the original's models once the fit was off.");
                    return;
                }
                if (preview.NeedsVisibleFiles || !brio.IsModelDrawn
                    || brio.Actor is not { } bared || preview.GarmentsFrom(bared, fitTestSource!.Directory).Length == 0)
                {
                    return;
                }
                fitTestOriginal = true;
                fitTestViewStarted = Stopwatch.GetTimestamp();
                fitTestStep = FitTestStep.Holding;
                break;

            case FitTestStep.WaitingForExit:
                if (isOpen || !IsSessionRestored)
                    return;
                FinishFitTest(true, fitTestOutcome);
                break;
        }
    }

    // Previews the body built on the character's own (RueXB+ over Rue+) when no layer needs a fit yet, else fits.
    private void FitTestOverBodyOrFit()
    {
        var own = CharacterBodyMod;
        if (FitTestCandidate() is null && own.Length > 0
            && BodyMods.All.FirstOrDefault(body => body.BuiltOn == own) is { } over
            && InstalledBodyMod(over.Label, onlyWorn: false) is { } overMod)
        {
            // A body mod's card has no Gear rows (LoadModGear), so the outfit stays on, as a player switching body gets it.
            OpenModCard(overMod);
            if (!PreviewMod(overMod))
            {
                FailFitTest($"Previewing {over.Label} over {own} failed: {FailedActionStatus ?? "no reason given"}");
                return;
            }
            fitTestOverBody = over.Label;
            fitTestStep = FitTestStep.WaitingForBody;
            return;
        }
        StartFitTestFit();
    }

    // The first enabled clothing layer of the stack made for another body mod whose models the actor draws, with its plan,
    // else null: a layer that a higher one covers has nothing to fit. The card's note and switch read the selected mod's
    // options, so each layer's card is opened as a click does. skipped gets why each clothing layer before it was passed.
    private (ModChoice Mod, BodyFitPlan Plan)? FitTestCandidate(List<string>? skipped = null)
    {
        foreach (var layer in preview.ActiveLayers.Where(layer => layer.Enabled).ToArray())
        {
            if (FindInstalled(layer.ModDirectory) is not { } mod || (mod.Categories & ClothingParts) == 0
                || (fitTestNamed is { } named && !IsSelectedMod(layer.ModDirectory, named.Directory)))
            {
                continue;
            }
            OpenModCard(mod);
            string reason;
            if (BodyFitPlanFor(mod) is { } plan)
            {
                if (brio.Actor is { } actor && preview.GarmentsFrom(actor, mod.Directory).Length > 0)
                    return (mod, plan);
                var loaded = preview.VisibleFiles is { } visible && visible.TryGetValue(mod.Directory, out var count) ? count : -1;
                reason = $"made for {plan.SourceBody}, but the actor draws none of its models ({loaded} of its files loaded, -1 = unmeasured)";
            }
            else
            {
                reason = BodyFit.HasVersion(modOptionGroups.SelectMany(group => group.Options), CharacterBodyMod)
                    ? $"has a {CharacterBodyMod} option"
                    : $"no single other body in its name or its options ({string.Join(", ", BodyFit.DecidingOptions(ActorOptions(mod, layer), mod.Name, ModDescription(mod.Directory)))})";
            }
            skipped?.Add($"{mod.Name}: {reason}");
        }
        return null;
    }

    private void StartFitTestFit()
    {
        var skipped = new List<string>();
        var candidate = FitTestCandidate(skipped);
        if (skipped.Count > 0)
        {
            // The gear models the actor draws, to tell a layer covered by another from gear the look does not wear.
            var gear = preview.MeasuredGamePaths.Where(path => path.StartsWith("chara/equipment/", StringComparison.OrdinalIgnoreCase) && path.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase))
                .Select(Path.GetFileNameWithoutExtension).Order(StringComparer.Ordinal);
            Trace("test.fit.layers", true, $"Passed {skipped.Count} clothing layer(s): {string.Join("; ", skipped)}. The actor draws gear {string.Join(", ", gear)}.");
        }
        if (candidate is not ({ } source, { } plan))
        {
            if (fitTestNamed is { } named)
            {
                FailFitTest($"{named.Name} gets no fit: {(skipped.Count > 0 ? string.Join("; ", skipped) : "it is not a layer of the studio's look")}.");
                return;
            }
            var body = CharacterBodyMod.Length > 0 ? CharacterBodyMod : "an unknown body mod";
            fitTestOutcome = $"The survey passed; the worn look on {body} has no clothing layer made for another body mod, so no fit ran.";
            Close();
            fitTestStep = FitTestStep.WaitingForExit;
            return;
        }
        fitTestSource = source;
        if (plan.Bodies is null)
        {
            FailFitTest($"{source.Name} is made for {plan.SourceBody}, but {plan.SourceBody} or {plan.Body} is not installed as a body mod.");
            return;
        }
        fitTestBody = plan.Body;
        StartBodyFit(source);
        if (bodyFit is null)
        {
            FailFitTest($"The fit of {source.Name} did not start: {FailedActionStatus ?? "no reason given"}");
            return;
        }
        Trace("test.fit.start", true, $"Fitting {source.Name} ({plan.From}) to {plan.Body}.");
        fitTestStep = FitTestStep.WaitingForFit;
    }

    private void FailFitTest(string detail)
    {
        CancelBodyFit();
        var cleaned = RestoreAndStop();
        if (cleaned)
            isOpen = false;
        FinishFitTest(false, cleaned ? detail : $"{detail} Automatic cleanup also failed.");
    }

    private void FinishFitTest(bool passed, string detail)
    {
        Trace("test.fit.finish", passed, detail);
        chatGui.Print($"[Sorcha fit] {(passed ? "PASS" : "FAIL")} - {detail} See dalamud.log for the sanitized trace.");
        fitTestStep = FitTestStep.Idle;
        fitTestNamed = null;
    }
}
