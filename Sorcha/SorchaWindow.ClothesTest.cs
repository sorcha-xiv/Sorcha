using System.Diagnostics;
using Glamourer.Api.Enums;

namespace Sorcha;

// /sorcha test clothes: tries twenty installed clothing mods on each saved look to find the cases where a preview
// shows nothing. It opens the studio, wears each saved look there as Saved looks' Edit
// does, then previews each of twenty clothing mods (spread evenly by name over the installed ones that list gear and are
// in no saved look) and takes it off again. Each preview traces its files on screen and the reason PreviewCheck gives,
// the same one the details panel shows (SorchaWindow.PreviewProblems.cs). Where the panel offers a fix (take off the
// piece that hides it, show headgear), the test presses it and requires the mod's files on screen after. A preview with
// nothing on screen and no reason, or a fix that shows nothing, fails its line; the run goes on. At the end the studio
// closes and the look worn before comes back. It wears every saved look on the real character, so it runs by name only.
// /sorcha test clothes 2 tries twenty others: each batch spreads its picks over the
// mods the batches before it did not take.
internal sealed partial class SorchaWindow
{
    private enum ClothesTestStep
    {
        Idle,
        WaitingForStudio,
        WaitingForLook,
        Previewing,
        Checking,
        CheckingFix,
        WaitingForExit,
    }

    private const int ClothesTestMods = 20;
    private const int ClothesTestLooks = 4;
    // A redraw shows the new model within about 20 frames; textures follow (as RecolorTestSettleFrames).
    private const ulong ClothesTestSettleFrames = 90;
    private const ulong ClothesTestLookFrames = 150;
    private static readonly TimeSpan ClothesTestLimit = TimeSpan.FromMinutes(8);

    private ClothesTestStep clothesTestStep;
    private long clothesTestStarted;
    private ulong clothesTestDueFrame;
    private string? clothesTestWornBefore;
    private AppearanceRecipe[] clothesTestLooks = [];
    private ModChoice[] clothesTestPicks = [];
    private int clothesTestLook;
    private int clothesTestMod;
    private int clothesTestShown;
    private int clothesTestExplained;
    private int clothesTestFailures;
    private string clothesTestFix = string.Empty;
    private int clothesTestBatch = 1;

    public void StartClothesTest() => StartClothesTest(1);

    public void StartClothesTest(int batch)
    {
        if (!CanStartTest("[Sorcha clothes]", "clothes"))
            return;
        clothesTestBatch = Math.Max(1, batch);
        clothesTestLooks = [.. recipeStore.Recipes.Take(ClothesTestLooks)];
        if (clothesTestLooks.Length == 0)
        {
            FinishClothesTest(false, "Save a look first; the test wears each saved look.");
            return;
        }
        clothesTestWornBefore = wear.WornRecipeId;
        clothesTestLook = clothesTestMod = clothesTestShown = clothesTestExplained = clothesTestFailures = 0;
        Trace("test.clothes.start", true, $"Previewing {ClothesTestMods} clothing mods (batch {clothesTestBatch}) on {clothesTestLooks.Length} saved looks.");
        chatGui.Print($"[Sorcha clothes] Previewing {ClothesTestMods} clothing mods on each of your {clothesTestLooks.Length} saved looks; the look you wear comes back at the end.");
        Open();
        clothesTestStep = ClothesTestStep.WaitingForStudio;
        clothesTestStarted = Stopwatch.GetTimestamp();
    }

    private void AdvanceClothesTest()
    {
        if (clothesTestStep == ClothesTestStep.Idle)
            return;
        if (Stopwatch.GetElapsedTime(clothesTestStarted) > ClothesTestLimit && clothesTestStep != ClothesTestStep.WaitingForExit)
        {
            FailClothesTest("Timed out.");
            return;
        }

        var frame = pluginInterface.UiBuilder.FrameCount;
        switch (clothesTestStep)
        {
            case ClothesTestStep.WaitingForStudio:
                if (!EditTestStudioReady(frame))
                    return;
                clothesTestPicks = ClothesTestPicks();
                if (clothesTestPicks.Length == 0)
                {
                    FailClothesTest($"No installed clothing mod is left for batch {clothesTestBatch}: {ClothesTestLeftOut()}.");
                    return;
                }
                WearClothesTestLook(frame);
                break;

            case ClothesTestStep.WaitingForLook:
                if (requestedAction is not null || frame < clothesTestDueFrame || !EditTestStudioReady(frame))
                    return;
                var look = clothesTestLooks[clothesTestLook];
                if (wear.WornRecipeId != look.Id)
                {
                    FailClothesTest($"{look.Name} was not worn in the studio: {wear.Status}");
                    return;
                }
                Trace($"test.clothes.{clothesTestLook + 1}.look", true, $"Wearing {look.Name}.");
                clothesTestMod = 0;
                clothesTestStep = ClothesTestStep.Previewing;
                break;

            case ClothesTestStep.Previewing:
                if (frame < clothesTestDueFrame || !EditTestStudioReady(frame))
                    return;
                var mod = clothesTestPicks[clothesTestMod];
                OpenModCard(mod);
                if (!PreviewMod(mod))
                {
                    ClothesTestLine(false, $"{mod.Name}: Preview failed: {actionStatus}");
                    NextClothesTestMod(frame);
                    return;
                }
                clothesTestDueFrame = frame + ClothesTestSettleFrames;
                clothesTestStep = ClothesTestStep.Checking;
                break;

            case ClothesTestStep.Checking:
                if (frame < clothesTestDueFrame || preview.NeedsVisibleFiles)
                    return;
                var checkedMod = clothesTestPicks[clothesTestMod];
                if (CheckClothesTestPreview(checkedMod) is { } fixable && FixLabel(fixable) is { } label)
                {
                    if (!FixPreviewProblem(checkedMod, fixable))
                        ClothesTestLine(false, $"{checkedMod.Name}: {label} failed: {actionStatus}", "fix");
                    else
                    {
                        clothesTestFix = label;
                        clothesTestDueFrame = frame + ClothesTestSettleFrames;
                        clothesTestStep = ClothesTestStep.CheckingFix;
                        return;
                    }
                }
                TakeOffClothesTestMod(frame);
                break;

            case ClothesTestStep.CheckingFix:
                if (frame < clothesTestDueFrame || preview.NeedsVisibleFiles)
                    return;
                var fixedMod = clothesTestPicks[clothesTestMod];
                var shown = preview.VisibleFiles is { } after && after.TryGetValue(fixedMod.Directory, out var fixedFiles) ? fixedFiles : -1;
                var left = PreviewProblemOf(fixedMod);
                ClothesTestLine(shown > 0, $"{fixedMod.Name}: after {clothesTestFix}, {shown} files on screen"
                    + (left is null ? string.Empty : $"; {left.Kind}: {left.Text}") + (shown > 0 ? string.Empty : ClothesTestLoaded(fixedMod)), "fix");
                TakeOffClothesTestMod(frame);
                break;

            case ClothesTestStep.WaitingForExit:
                if (!EditTestStudioClosed)
                    return;
                var rewore = RewearClothesTestLook();
                var summary = $"{clothesTestShown} previews showed, {clothesTestExplained} showed nothing with a reason given, "
                    + $"{clothesTestFailures} failed, over {clothesTestLooks.Length} looks and {clothesTestPicks.Length} mods.";
                FinishClothesTest(clothesTestFailures == 0 && rewore,
                    rewore ? summary : $"{summary} The look worn before did not come back: {wear.Status}");
                break;
        }
    }

    // Clothing and accessory mods that list gear and are in no saved look, spread evenly by name over those the earlier
    // batches did not take. Batch 1 leaves out mods named for a body mod (clothes made for Bibo+ or TBSE); later
    // batches take them too, since a Body mod is left out by its category anyway.
    private ModChoice[] ClothesTestPicks()
    {
        var all = ClothesTestCandidates();
        var picks = Spread([.. all.Where(mod => !BodyMods.IsBodyModName(mod.Name))]);
        var left = all.Except(picks).ToList();
        for (var batch = 2; batch <= clothesTestBatch; batch++)
        {
            picks = Spread(left);
            left.RemoveAll(picks.Contains);
        }
        return picks;

        static ModChoice[] Spread(IReadOnlyList<ModChoice> mods)
            => mods.Count <= ClothesTestMods
                ? [.. mods]
                : [.. Enumerable.Range(0, ClothesTestMods).Select(index => mods[index * mods.Count / ClothesTestMods])];
    }

    // Why the clothing mods outside the candidates were left out, counted.
    private string ClothesTestLeftOut()
    {
        var clothing = preview.Mods.Where(mod => (mod.Categories & ModCategory.Clothing) != 0).ToArray();
        var inLooks = recipeStore.Recipes.SelectMany(recipe => recipe.Layers).Select(layer => layer.ModDirectory)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return $"{clothing.Length} clothing mods, {ClothesTestCandidates().Length} candidates; "
            + $"{clothing.Count(mod => (mod.Categories & (ModCategory.Body | ModCategory.Hair | ModCategory.Tattoos)) != 0)} also body, hair or tattoo, "
            + $"{clothing.Count(mod => mod.EquipmentItemIds.Length == 0)} list no gear, "
            + $"{clothing.Count(mod => BodyMods.IsBodyModName(mod.Name))} named like a body mod, "
            + $"{clothing.Count(mod => inLooks.Contains(mod.Directory))} in saved looks";
    }

    private ModChoice[] ClothesTestCandidates()
    {
        const ModCategory gear = ModCategory.Clothing | ModCategory.Headwear | ModCategory.Chest | ModCategory.Hands
            | ModCategory.Legs | ModCategory.Feet | ModCategory.Accessories;
        var inLooks = recipeStore.Recipes.SelectMany(recipe => recipe.Layers).Select(layer => layer.ModDirectory)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidates = preview.Mods
            .Where(mod => (mod.Categories & gear) != 0 && (mod.Categories & (ModCategory.Body | ModCategory.Hair | ModCategory.Tattoos)) == 0
                && mod.EquipmentItemIds.Length > 0 && !inLooks.Contains(mod.Directory))
            .OrderBy(mod => mod.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return candidates;
    }

    private void WearClothesTestLook(ulong frame)
    {
        EditLookClicked(clothesTestLooks[clothesTestLook]);
        // A change left from the previous look's previews is dropped, as Discard does.
        if (discardThen is not null)
            AnswerDiscard(true);
        clothesTestDueFrame = frame + ClothesTestLookFrames;
        clothesTestStep = ClothesTestStep.WaitingForLook;
    }

    private void TakeOffClothesTestMod(ulong frame)
    {
        if (!RemoveMod(clothesTestPicks[clothesTestMod].Directory))
        {
            FailClothesTest($"Taking {clothesTestPicks[clothesTestMod].Name} off failed: {actionStatus}");
            return;
        }
        NextClothesTestMod(frame);
    }

    private void NextClothesTestMod(ulong frame)
    {
        clothesTestDueFrame = frame + 30;
        if (++clothesTestMod < clothesTestPicks.Length)
        {
            clothesTestStep = ClothesTestStep.Previewing;
            return;
        }
        if (++clothesTestLook < clothesTestLooks.Length)
        {
            WearClothesTestLook(frame);
            return;
        }
        discardThen = null;
        Close();
        clothesTestStep = ClothesTestStep.WaitingForExit;
    }

    // Traces the preview's line and returns its problem.
    private PreviewProblem? CheckClothesTestPreview(ModChoice mod)
    {
        var files = preview.VisibleFiles is { } visible && visible.TryGetValue(mod.Directory, out var count) ? count : -1;
        var problem = PreviewProblemOf(mod);
        var gear = string.Join(", ", selectedEquipment.Select(pair => $"{pair.Key} {pair.Value.Name} ({pair.Value.ModelFolder})"));
        var detail = $"{mod.Name}: {files} files on screen; gear {gear}";
        if (problem is not null)
            detail += $"; {problem.Kind}: {problem.Text}";
        if (problem is { Kind: PreviewProblemKind.NotDrawn } || files < 0)
            detail += ClothesTestLoaded(mod);
        // No file and no problem: an installed fit of the mod draws in its place (LayersOver).
        var byFit = files == 0 && problem is null;
        if (byFit)
            detail += "; shown by its installed fit";
        if ((files > 0 || byFit) && problem is null)
            clothesTestShown++;
        else if (files >= 0 && problem is not null and not { Kind: PreviewProblemKind.NotDrawn })
            clothesTestExplained++;
        ClothesTestLine(files > 0 || byFit || problem is not null and not { Kind: PreviewProblemKind.NotDrawn }, detail);
        return problem;
    }

    // What the game loads for the mod's pieces and the worn gloves and chest, to find the next reason.
    private string ClothesTestLoaded(ModChoice mod)
    {
        var models = preview.GearModelsOf(mod);
        var sets = models.Select(path => path.Split('/')).Where(parts => parts.Length > 2).Select(parts => parts[2])
            .Concat(selectedEquipment.Values.Select(item => item.ModelFolder).OfType<string>())
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var loaded = preview.MeasuredGamePaths.Where(path => sets.Any(set => path.Contains($"/{set}/", StringComparison.OrdinalIgnoreCase)))
            .Where(path => path.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase)).Take(4);
        var worn = string.Join(", ", new[] { ApiEquipSlot.Body, ApiEquipSlot.Hands }
            .Select(slot => glamourer.WornItem(slot) is { } item ? $"{slot} {item.Name} ({item.ModelFolder})" : $"{slot} unknown"));
        return $"; mod models {string.Join(", ", models.Take(4))}; loaded {string.Join(", ", loaded)}; wearing {worn}";
    }

    private void ClothesTestLine(bool passed, string detail, string step = "")
    {
        if (!passed)
            clothesTestFailures++;
        var suffix = step.Length == 0 ? string.Empty : $".{step}";
        Trace($"test.clothes.{clothesTestLook + 1}.{clothesTestMod + 1:00}{suffix}", passed, $"{clothesTestLooks[clothesTestLook].Name} / {detail}");
    }

    // The look worn before the test, or none.
    private bool RewearClothesTestLook()
    {
        if (wear.WornRecipeId == clothesTestWornBefore)
            return true;
        if (clothesTestWornBefore is null)
            return wear.TakeOff();
        return recipeStore.Recipes.FirstOrDefault(recipe => recipe.Id == clothesTestWornBefore) is { } before && wear.Wear(before);
    }

    private void FailClothesTest(string detail)
    {
        discardThen = null;
        requestedAction = null;
        var cleaned = !isOpen || RestoreAndStop();
        if (cleaned)
            isOpen = false;
        var rewore = RewearClothesTestLook();
        FinishClothesTest(false, cleaned && rewore ? detail : $"{detail} Cleanup also failed; use Exit and wear your look from Saved looks.");
    }

    private void FinishClothesTest(bool passed, string detail)
    {
        Trace("test.clothes.finish", passed, detail);
        chatGui.Print($"[Sorcha clothes] {(passed ? "PASS" : "FAIL")} - {detail} See dalamud.log for the sanitized trace.");
        clothesTestStep = ClothesTestStep.Idle;
    }
}
