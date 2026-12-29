using System.Diagnostics;
using System.Numerics;

namespace Sorcha;

// /sorcha test fit: what Fit to my body (SorchaWindow.BodyFit.cs) depends on, then a whole fit. First a survey: whether
// Proteus offers its refit IPC in the version Sorcha calls, and how many chest sizes it lists for the player's model race
// in each installed body mod. Then the studio opens on the worn look and, for its first clothing layer made for another
// body mod than the character's, starts the fit at once, as its card does after a moment: the fit must arrive right above
// the original and show files on the actor. A look on a base body (Rue+) usually wears clothing with a version for it, so when no layer needs a
// fit the studio previews the body built on it (RueXB+) and looks again; that preview ends with the studio. The test
// deletes the fit it installed when it ends; one already installed for that variant and size is reused, and stays. A worn look without such a layer ends the test after the survey. /sorcha test fit <name> first
// previews the installed clothing mod whose name holds <name> over the worn look and fits only that one, so a look
// without it fails the test with why it was passed; a fit of it an older Proteus made comes off first, as on its card.
// When that mod leaves its body open, the test picks the first installed one its card's menu offers and takes the pick
// back at the end (SorchaWindow.BodyFitMadeFor.cs). A source body that is not installed is got first, as the card gets it
// (SorchaWindow.BodyFitSource.cs), when it has a page of its own, and deleted at the end; one XMA would be searched for fails the test.
// So is the mod the named one needs when none is installed, as its preview gets it (SorchaWindow.NeededMods.cs); a fit of
// the named mod already installed shows meanwhile and must still show once that mod is under it, then comes off.
// A fit drawn on the actor is then held on the chest in the views of the fork's corpus sheets (the front, each side at
// three quarters, then from below: the front and each side from behind), then whole from all four sides, long enough to
// record (tools\Record-Sorcha.ps1 -Test fit): the files on the actor do not prove the drawing, and skin through the cloth
// or a hole in the crease under a breast shows only in the picture. A named mod is held alone, as its card's Wear it alone
// shows it, since the look's other clothes would show through an open skirt. The fit then comes off as its card's switch takes it
// off, and the original is held in the same views from the same camera, so what the author made is told from what the
// refit did. /sorcha test fit <name> dyed <dye> (undyed for none) instead dyes the fit before its views, then saves it as a look
// named after both, with its picture and without wearing it, and leaves the fit that look needs installed. A piercing mod's fit is held in no view: the outfit goes back on, and the test says whether its solid clothes
// now hide the fit (CoveredPieces), which they do only where it sits on the body.
internal sealed partial class SorchaWindow
{
    private enum FitTestStep
    {
        Idle,
        WaitingForStudio,
        WaitingForNeeded,
        WaitingForMod,
        WaitingForBody,
        WaitingForSource,
        WaitingForFit,
        WaitingForFiles,
        WaitingForCover,
        Holding,
        WaitingForKeep,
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
    // The dye the fit is saved in as a look (Id 0 for none), or null to save none; the saved look's id, empty until it is written.
    private const string FitTestDyed = " dyed ";
    private NativeDye? fitTestDye;
    private string? fitTestKept;
    // What was known of the mods that need another before the test's refresh, whose background pass finds it again.
    private IReadOnlyDictionary<string, string[]>? fitTestRequirements;
    private string fitTestBody = string.Empty;
    // The body mod previewed over the character's own (a BodyMods label), else empty.
    private string fitTestOverBody = string.Empty;
    // When the outfit showed again over that body (0 = not yet), and the frame of the next look for a layer to fit: the
    // game loads the gear's models some frames after the redraw.
    private long fitTestOutfitShown;
    private ulong fitTestDueFrame;
    private static readonly TimeSpan FitTestGearLoad = TimeSpan.FromSeconds(10);
    // The first pass after a plugin load reads every mod from disk, over 30 seconds on a busy PC.
    private static readonly TimeSpan FitTestRequirementsWait = TimeSpan.FromSeconds(90);
    // The mod directory got because the named mod needs it, else empty; deleted at the end.
    private string fitTestNeeded = string.Empty;
    private string fitTestLayer = string.Empty;
    private string fitTestOutcome = string.Empty;
    private static readonly TimeSpan FitTestViewHold = TimeSpan.FromSeconds(2);
    // When a piercing fit's outfit went back on; the covered check reads a changed look in the background within a second.
    private long fitTestDressed;
    private static readonly TimeSpan FitTestCoverWait = TimeSpan.FromSeconds(8);
    // Each view, the stage's angle in it from the front (50 degrees to a side, 130 from behind), whether the camera looks
    // up from below, and what it frames. tools\Record-Sorcha.ps1 pairs the fit's frame with the original's by the names in the
    // test.fit.view traces.
    private static readonly (string Name, float Angle, bool Below, CameraFrame Frame)[] FitTestViews =
    [
        ("from the front", 0f, false, CameraFrame.UpperBody), ("turned to one side", 0.873f, false, CameraFrame.UpperBody),
        ("turned to the other side", -0.873f, false, CameraFrame.UpperBody), ("from below in front", 0f, true, CameraFrame.UpperBody),
        ("from below and behind on one side", 2.269f, true, CameraFrame.UpperBody), ("from below and behind on the other side", -2.269f, true, CameraFrame.UpperBody),
        ("whole from the front", 0f, false, CameraFrame.FullBody), ("whole from one side", 1.571f, false, CameraFrame.FullBody),
        ("whole from behind", 3.142f, false, CameraFrame.FullBody), ("whole from the other side", -1.571f, false, CameraFrame.FullBody),
    ];
    // The camera pitch of the views from below, about 20 degrees up at the chest and within the game's limit (0.7).
    private const float FitTestBelowPitch = 0.6f;
    private int fitTestView;
    // The camera pitch of the other views, read as the first one ends.
    private float fitTestLevelPitch;
    private long fitTestViewStarted;
    // Whether the views show the original, the fit taken off, and when that began.
    private bool fitTestOriginal;
    private long fitTestOriginalShown;
    // The mod directory the test picked a body for, else empty.
    private string fitTestPickedFor = string.Empty;
    // The mod directories installed before the test, whose fits it leaves alone.
    private HashSet<string> fitTestInstalledBefore = new(StringComparer.OrdinalIgnoreCase);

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
        fitTestRequirements = preview.Requirements;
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
        fitTestDye = null;
        fitTestKept = null;
        if (modName.LastIndexOf(FitTestDyed, StringComparison.OrdinalIgnoreCase) is > 0 and var dyed)
        {
            var dyeName = modName[(dyed + FitTestDyed.Length)..].Trim();
            fitTestDye = dyeName.Equals("undyed", StringComparison.OrdinalIgnoreCase) ? new NativeDye(0, "undyed", 0, 0)
                : glamourer.Dyes.FirstOrDefault(dye => dye.Name.Equals(dyeName, StringComparison.OrdinalIgnoreCase));
            if (fitTestDye is null)
            {
                FinishFitTest(false, $"The game has no dye named \"{dyeName}\", or its dyes are not read yet.");
                return;
            }
            modName = modName[..dyed].Trim();
        }
        if (modName.Length > 0)
        {
            fitTestNamed = FitTestMod(modName);
            if (fitTestNamed is null)
            {
                FinishFitTest(false, $"No installed clothing or piercing mod is named like \"{modName}\".");
                return;
            }
        }
        fitTestSource = null;
        fitTestInstalledBefore = InstalledNow();
        fitTestOverBody = string.Empty;
        fitTestOutfitShown = 0;
        fitTestOriginal = false;
        fitTestStarted = Stopwatch.GetTimestamp();
        fitTestStep = FitTestStep.WaitingForStudio;
        Open();
    }

    // The installed clothing or piercing mod whose name holds the words. A fit carries its source's name ("[Pocky] Laced in
    // Leather (RUE+ on RueXB+ Small, Gen A)"), so fits are passed.
    private ModChoice? FitTestMod(string words)
        => preview.Mods.FirstOrDefault(mod => IsRefittable(mod) && !IsBodyMod(mod)
            && mod.Name.Contains(words, StringComparison.OrdinalIgnoreCase)
            && !preview.Mods.Any(source => BodyFit.FittedTo(mod.Name, source.Name) is not null));

    // The mods on disk: the library still lists one deleted since its last refresh, as a test run just before deletes its
    // fits, and the same fit made again takes the same directory.
    private HashSet<string> InstalledNow()
        => preview.Mods.Where(mod => Directory.Exists(preview.FolderOf(mod.Directory))).Select(mod => mod.Directory).ToHashSet(StringComparer.OrdinalIgnoreCase);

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
                    if (ReferenceEquals(preview.Requirements, fitTestRequirements) && Stopwatch.GetElapsedTime(fitTestStarted) < FitTestRequirementsWait)
                        return;
                    OpenModCard(named);
                    if (!PreviewMod(named))
                    {
                        FailFitTest($"Previewing {named.Name} failed: {FailedActionStatus ?? "no reason given"}");
                        return;
                    }
                    // A mod that shows only over another brings it: alone, its models miss their material and the game
                    // draws none of the piece, the body in it included.
                    // Until the test starts the fit itself, or the open card puts an installed one over the models it looks for.
                    DeclineBodyFit(named.Directory);
                    if (!RequirementOf(named).Met)
                    {
                        if (neededFetch is null)
                        {
                            FailFitTest($"{named.Name} was previewed without the mod it needs.");
                            return;
                        }
                        if (preview.Mods.FirstOrDefault(mod => BodyFit.FittedTo(mod.Name, named.Name) is not null) is { } madeEarlier)
                            ShowFit(named.Directory, madeEarlier);
                        fitTestNamedShown = Stopwatch.GetTimestamp();
                        fitTestStep = FitTestStep.WaitingForNeeded;
                        return;
                    }
                    ShowFitTestNamed(named);
                    return;
                }
                FitTestOverBodyOrFit();
                break;

            case FitTestStep.WaitingForNeeded:
                if (neededFetch is not null || tryout is not null)
                {
                    fitTestNamedShown = Stopwatch.GetTimestamp();
                    return;
                }
                // The arrival is read as the mod's base by the library's next background pass.
                if (RequirementOf(fitTestNamed!) is not { ShownBase: { } got })
                {
                    if (Stopwatch.GetElapsedTime(fitTestNamedShown) > FitTestRequirementsWait)
                        FailFitTest($"{fitTestNamed!.Name} did not get the mod it needs: {FailedActionStatus ?? "nothing arrived under it"}");
                    return;
                }
                if (!fitTestInstalledBefore.Contains(got.Directory))
                    fitTestNeeded = got.Directory;
                if (preview.Mods.Any(mod => BodyFit.FittedTo(mod.Name, fitTestNamed!.Name) is not null)
                    && (FitShownOver(fitTestNamed!) is not { } covered || !RemoveMod(covered.Directory)))
                {
                    FailFitTest($"The fit of {fitTestNamed!.Name} did not stay over it when {got.Name} arrived: {FailedActionStatus ?? "it was covered"}");
                    return;
                }
                Trace("test.fit.needed", true, $"{fitTestNamed!.Name}'s preview got {got.Name}, which it needs, and put it under it.");
                ShowFitTestNamed(fitTestNamed);
                break;

            case FitTestStep.WaitingForMod:
                // The game loads the gear's models some frames after the redraw; a mod another layer covers never shows. A
                // piercing mod's card hides the outfit (SorchaWindow.BareBody.cs).
                if (glamourer.IsBare != WantsBareBody || preview.NeedsVisibleFiles || pluginInterface.UiBuilder.FrameCount < fitTestDueFrame)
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
                if ((brio.Actor is not { } wearer || preview.GarmentsFrom(wearer, fitTestNamed!.Directory, IsPiercingMod(fitTestNamed)).Length == 0)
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

            case FitTestStep.WaitingForSource:
                if (bodyFitSource is null)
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
                // What its flag copies of the fit, built but not copied. A reused fit can date from before fits kept notes.
                var notes = preview.FolderOf(fit.Directory) is { } fitFolder ? FitNotes.Read(fitFolder) : [];
                var report = ReportFit(fitTestSource!, ActorOptions(fitTestSource!, layers[index])).ToArray();
                if (!report.Any(line => line.StartsWith($"Shown fit: {fit.Name}", StringComparison.Ordinal)) || notes.Except(report).Any()
                    || notes.Length == 0 && !fitTestInstalledBefore.Contains(fit.Directory))
                {
                    FailFitTest($"The fit cannot be reported in full: {notes.Length} garment note(s), {report.Length} report line(s).");
                    return;
                }
                Trace("test.fit.report", true, $"Its report names the fit and holds its {notes.Length} garment note(s).");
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
                // The fit shows in the original's place, so neither the original's row nor its card may call it hidden.
                var stack = preview.ActiveLayers;
                var note = HiddenLayerNote(IndexOfLayer(stack, fitTestSource!.Directory), stack, AppearancePlan.Conflicts(stack, preview.Mods), preview.VisibleFiles);
                if ((note ?? (PreviewProblemOf(fitTestSource!) is { Kind: PreviewProblemKind.HiddenByLayer } covering ? covering.Text : null)) is { } hidden)
                {
                    FailFitTest($"The original is called hidden while its fit shows: {hidden}");
                    return;
                }
                fitTestOutcome = $"{fitTestSource!.Name} was fitted to {fitTestBody}, previewed above the original and drawn on the actor.";
                if (IsPiercingMod(fitTestSource!))
                {
                    ShowPartForCoveredTest(ModCategory.Chest);
                    fitTestDressed = Stopwatch.GetTimestamp();
                    fitTestStep = FitTestStep.WaitingForCover;
                    return;
                }
                if (fitTestNamed is { } alone && AppearancePlan.OtherClothing(modEquipment.Select(item => item.Slot), slot => glamourer.GearIn(slot)?.Id) is { Length: > 0 } others
                    && !TakeOffForMod(alone, others, string.Empty))
                {
                    FailFitTest($"The look's other clothes did not come off: {FailedActionStatus ?? "no reason given"}");
                    return;
                }
                if (fitTestDye is { } dye)
                {
                    foreach (var item in modEquipment.Where(glamourer.IsSelected).ToArray())
                    {
                        ApplyDye(item, 0, dye.Id, null);
                        if (glamourer.DyesOn(item.Slot).First != dye.Id)
                        {
                            FailFitTest($"{item.Name} did not take the dye: {FailedActionStatus ?? "no reason given"}");
                            return;
                        }
                    }
                }
                brio.Frame(FitTestViews[0].Frame);
                fitTestView = 0;
                fitTestViewStarted = Stopwatch.GetTimestamp();
                fitTestStep = FitTestStep.Holding;
                break;

            case FitTestStep.WaitingForCover:
                var hides = !glamourer.IsBare && coveredPieces.HidesPiecesOf(preview.FolderOf(fitTestLayer));
                if (!hides && Stopwatch.GetElapsedTime(fitTestDressed) < FitTestCoverWait)
                    return;
                Trace("test.fit.cover", true, hides ? "The outfit hides the fitted piercings." : "The outfit leaves the fitted piercings showing.");
                fitTestOutcome += hides ? " The outfit hides it." : " The outfit does not cover it.";
                Close();
                fitTestStep = FitTestStep.WaitingForExit;
                break;

            case FitTestStep.Holding:
                if (Stopwatch.GetElapsedTime(fitTestViewStarted) < FitTestViewHold)
                    return;
                if (brio.ReadCamera() is not { } camera || brio.ActorYaw is not { } facing)
                {
                    FailFitTest("The camera or the actor's facing could not be read while holding a view.");
                    return;
                }
                Trace("test.fit.view", true, $"The {(fitTestOriginal ? "original" : "fit")} was held {FitTestViewHold.TotalSeconds:0} s {FitTestViews[fitTestView].Name}. Camera pitch {camera.Pitch:0.00}, elevation {camera.Elevation:0.00}, the actor turned {StageInput.WrapAngle(facing - camera.Azimuth):0.00} from it.");
                if (fitTestView == 0 && !fitTestOriginal)
                    fitTestLevelPitch = camera.Pitch;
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
                var pitch = FitTestViews[next].Below ? FitTestBelowPitch : fitTestLevelPitch;
                var keeps = next == 0 && fitTestDye is not null;
                if (!brio.Frame(keeps ? CameraFrame.FullBody : FitTestViews[next].Frame) || !brio.OrbitCamera(new Vector2(0f, (camera.Pitch - pitch) / StageInput.RadiansPerPixel(1920f)), 1920f))
                {
                    FailFitTest("The camera could not be moved to the next view.");
                    return;
                }
                fitTestView = next;
                fitTestViewStarted = Stopwatch.GetTimestamp();
                if (next != 0)
                    return;
                if (keeps)
                {
                    fitTestStep = FitTestStep.WaitingForKeep;
                    return;
                }
                // Declined first, or the open card fits it again.
                DeclineBodyFit(fitTestSource!.Directory);
                if (!RemoveMod(fitTestLayer))
                {
                    FailFitTest($"The fit did not come off the original: {FailedActionStatus ?? "no reason given"}");
                    return;
                }
                if (!IsPreviewed(fitTestSource))
                {
                    FailFitTest("The original came off with its fit.");
                    return;
                }
                fitTestOriginalShown = Stopwatch.GetTimestamp();
                fitTestStep = FitTestStep.WaitingForOriginal;
                break;

            case FitTestStep.WaitingForKeep:
                if (pendingRecipeSave is not null)
                    return;
                if (fitTestKept is { } kept)
                {
                    if (kept.Length == 0)
                    {
                        FailFitTest($"The look could not be saved: {FailedActionStatus ?? "no reason given"}");
                        return;
                    }
                    if (!File.Exists(recipeStore.PicturePath(kept)) && Stopwatch.GetElapsedTime(fitTestViewStarted) < FitTestGearLoad)
                        return;
                    fitTestOutcome += $" It was saved as a look ({fitTestDye!.Name}).";
                    Close();
                    fitTestStep = FitTestStep.WaitingForExit;
                    return;
                }
                if (Stopwatch.GetElapsedTime(fitTestViewStarted) < FitTestViewHold || CaptureLookFrame() is not { } picture)
                    return;
                var saving = QueueLookSave(saved =>
                {
                    fitTestKept = saved.Id;
                    SaveLookPicture(picture, saved.Id);
                    // The look needs its fit, so the test leaves it installed.
                    fitTestInstalledBefore.UnionWith(saved.Layers.Select(layer => layer.ModDirectory));
                    fitTestViewStarted = Stopwatch.GetTimestamp();
                }, name: $"{fitTestSource!.Name}, {fitTestDye!.Name}");
                fitTestKept = string.Empty;
                if (!saving)
                    DropCapture(picture);
                break;

            case FitTestStep.WaitingForOriginal:
                if (Stopwatch.GetElapsedTime(fitTestOriginalShown) > FitTestGearLoad)
                {
                    FailFitTest("The actor did not draw the original's models once the fit was off.");
                    return;
                }
                if (preview.NeedsVisibleFiles || !brio.IsModelDrawn
                    || brio.Actor is not { } bared || preview.GarmentsFrom(bared, fitTestSource!.Directory, piercings: false).Length == 0)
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

    private void ShowFitTestNamed(ModChoice named)
    {
        Trace("test.fit.named", true, $"Previewing {named.Name} over {(RequirementOf(named).ShownBase is { } original ? $"{original.Name} and " : string.Empty)}the worn look.");
        fitTestNamedShown = Stopwatch.GetTimestamp();
        fitTestDueFrame = pluginInterface.UiBuilder.FrameCount;
        fitTestStep = FitTestStep.WaitingForMod;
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
    // else null: a layer that a higher one covers has nothing to fit. Unless the test names the mod, one that shows only shoes
    // or gloves is passed too, since Sorcha Refit refuses those that reach no leg or arm. The card's note and switch read the selected mod's
    // options, so each layer's card is opened as a click does. skipped gets why each clothing layer before it was passed.
    private (ModChoice Mod, BodyFitPlan Plan)? FitTestCandidate(List<string>? skipped = null)
    {
        foreach (var layer in preview.ActiveLayers.Where(layer => layer.Enabled).ToArray())
        {
            if (FindInstalled(layer.ModDirectory) is not { } mod || !IsRefittable(mod)
                || (fitTestNamed is { } named && !IsSelectedMod(layer.ModDirectory, named.Directory)))
            {
                continue;
            }
            OpenModCard(mod);
            string reason;
            if (BodyFitPlanFor(mod) is { } plan)
            {
                var garments = brio.Actor is { } actor ? preview.GarmentsFrom(actor, mod.Directory, IsPiercingMod(mod)) : [];
                if (fitTestNamed is null ? garments.Any(garment => !BodyFit.IsEnd(garment.Slot)) : garments.Length > 0)
                    return (mod, plan);
                var loaded = preview.VisibleFiles is { } visible && visible.TryGetValue(mod.Directory, out var count) ? count : -1;
                reason = garments.Length > 0
                    ? $"made for {plan.SourceBody}, but the actor draws only its shoes or gloves"
                    : $"made for {plan.SourceBody}, but the actor draws none of its models ({loaded} of its files loaded, -1 = unmeasured)";
            }
            else
            {
                reason = FitNote(mod) is { Length: > 0 } said ? $"its card says \"{said}\""
                    : HasOwnVersion(mod, CharacterBodyMod) ? $"has its own {CharacterBodyMod} version"
                    : $"no single other body in its name, its options or its site page ({string.Join(", ", BodyFit.DecidingOptions(ActorOptions(mod, layer), mod.Name, ModDescription(mod.Directory)))})";
            }
            skipped?.Add($"{mod.Name}: {reason}");
        }
        return null;
    }

    private void StartFitTestFit()
    {
        var skipped = new List<string>();
        var candidate = FitTestCandidate(skipped);
        if (candidate is null && fitTestNamed is { } open && PickFitTestBody(open))
            candidate = FitTestCandidate(skipped);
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
        // Tried once: the plan then finds the body, or GetsSource is false.
        if (plan.GetsSource && BodyMods.All.First(body => body.Label == plan.SourceBody).Page.Length > 0)
        {
            fitTestStep = FitTestStep.WaitingForSource;
            StartBodyFitSource(source, plan.SourceBody);
            return;
        }
        if (plan.Bodies is null)
        {
            FailFitTest($"{source.Name} is made for {plan.SourceBody} and cannot be fitted to {plan.Body}: {plan.Blocker}.");
            return;
        }
        fitTestBody = plan.Body;
        bodyFitDeclined.Remove(source.Directory);
        StartBodyFit(source);
        if (bodyFit is null)
        {
            FailFitTest($"The fit of {source.Name} did not start: {FailedActionStatus ?? "no reason given"}");
            return;
        }
        Trace("test.fit.start", true, $"Fitting {source.Name} ({plan.From}) to {plan.Body}.");
        fitTestStep = FitTestStep.WaitingForFit;
    }

    private bool PickFitTestBody(ModChoice mod)
    {
        if (!AsksMadeFor(mod) || settings.MadeFor(mod.Directory).Length > 0
            || bodyFitPicks.FirstOrDefault(label => label != CharacterBodyMod && InstalledBodyMod(label, onlyWorn: false) is not null) is not { } body)
            return false;
        PickMadeFor(mod, body);
        fitTestPickedFor = mod.Directory;
        var planned = BodyFitPlanFor(mod)?.SourceBody;
        Trace("test.fit.made-for", planned == body, $"{mod.Name} names no body; its menu's {body} was picked, and its card plans a fit from {planned ?? "no body"}.");
        return planned == body;
    }

    private void FailFitTest(string detail)
    {
        ResetNeeded();
        CancelBodyFit();
        StopBodyFitSource();
        var cleaned = RestoreAndStop();
        if (cleaned)
            isOpen = false;
        FinishFitTest(false, cleaned ? detail : $"{detail} Automatic cleanup also failed.");
    }

    private void FinishFitTest(bool passed, string detail)
    {
        if (fitTestSource is { } source)
        {
            foreach (var made in preview.Mods.Where(mod => !fitTestInstalledBefore.Contains(mod.Directory)
                && (BodyFit.FittedTo(mod.Name, source.Name) is not null || IsBodyMod(mod) && tryoutLedger.Contains(mod.Directory))).ToArray())
            {
                if (RemoveTryout(made.Directory))
                    continue;
                passed = false;
                detail = $"{detail} {made.Name}, which it installed, was not deleted; remove it from Penumbra.";
            }
            fitTestSource = null;
        }
        // A saved look that wears it (dyed) keeps it.
        if (fitTestNeeded.Length > 0 && !fitTestInstalledBefore.Contains(fitTestNeeded) && !RemoveTryout(fitTestNeeded))
        {
            passed = false;
            detail = $"{detail} The mod it got for {fitTestNamed?.Name} was not deleted; remove it from Penumbra.";
        }
        fitTestNeeded = string.Empty;
        if (fitTestPickedFor.Length > 0)
        {
            settings.SetMadeFor(fitTestPickedFor, string.Empty);
            fitTestPickedFor = string.Empty;
        }
        Trace("test.fit.finish", passed, detail);
        chatGui.Print($"[Sorcha fit] {(passed ? "PASS" : "FAIL")} - {detail} See dalamud.log for the sanitized trace.");
        fitTestStep = FitTestStep.Idle;
        fitTestNamed = null;
    }
}
