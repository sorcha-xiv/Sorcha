namespace Sorcha;

// /sorcha test wear: Keep this look end to end. It opens the studio, previews a tattoo that fits the character's body
// (FittingTestTattoo, the tattoo fixture when it fits, since the test needs its files to load) and a chest piece the
// character does not wear, and presses Keep this look, which must save the look with the files of the outfit as shown, wear
// it on the real character and stay in the studio with nothing left to save. Going to a part that shows the outfit the
// other way must then add the look's other half of files (AdvanceLookFiles). It then exits and checks that the character still wears the chest piece and
// the look's worn settings once the studio has closed (the studio's actor shares the character's Glamourer state, so
// Exit's cleanup can put the old outfit back) and that the
// tattoo's files load on the character, holds it so sync plugins can send it (tools\Invoke-SorchaHarness.ps1 reports
// whether Lightless pushed), opens the studio again and previews the same tattoo, which replaces its worn setting; Exit
// must give the worn setting back. Finally it takes the look off and checks that the files are gone and the worn record
// cleared. Lightless pairs can see the tattoo while it is worn, so `all` in the harness leaves this test out.
internal sealed partial class SorchaWindow
{
    private enum WearTestStep
    {
        Idle,
        WaitingForKeepStudio,
        WaitingForKept,
        WaitingForKeptFiles,
        WaitingForKeptExit,
        WaitingForWorn,
        Holding,
        WaitingForStudio,
        WaitingForStudioExit,
        WaitingForTakenOff,
    }

    // Penumbra redraws the character, then its textures stream in.
    private const ulong WearTestSettleFrames = 90;
    // About ten seconds: Lightless batches changes for a few seconds before it pushes.
    private const ulong WearTestHoldFrames = 600;

    private WearTestStep wearTestStep;
    private ulong wearTestDeadline;
    private ulong wearTestNextFrame;
    private string? wearTestRecipeId;
    // Saved looks that existed before the test; any other look was saved by the test and is deleted at its end.
    private HashSet<string> wearTestKnownRecipes = [];
    private RecipeLayer? wearTestLayer;
    private NativeItem? wearTestItem;

    public void StartWearTest()
    {
        if (!CanStartTest("[Sorcha wear]", "wear"))
            return;
        if (wear.WornRecipeId is not null)
        {
            FinishWearTest(false, "A recipe is already worn; take it off first (/sorcha takeoff).");
            return;
        }

        preview.Refresh();
        wearTestLayer = null;
        wearTestRecipeId = null;
        wearTestKnownRecipes = recipeStore.Recipes.Select(recipe => recipe.Id).ToHashSet(StringComparer.Ordinal);
        Trace("test.wear.start", true, "Opening the studio to keep a tattoo look.");
        chatGui.Print("[Sorcha wear] Wearing a test tattoo on your character for about ten seconds.");
        wearTestStep = WearTestStep.WaitingForKeepStudio;
        wearTestDeadline = pluginInterface.UiBuilder.FrameCount + PresentationTestTimeoutFrames;
        wearTestNextFrame = 0;
        Open();
    }

    private void AdvanceWearTest()
    {
        if (wearTestStep == WearTestStep.Idle)
            return;
        var frame = pluginInterface.UiBuilder.FrameCount;
        if (frame > wearTestDeadline)
        {
            FailWearTest("Timed out.");
            return;
        }
        if (frame < wearTestNextFrame)
            return;

        switch (wearTestStep)
        {
            case WearTestStep.WaitingForKeepStudio:
                if (!brio.IsActive || studioSettledFrame == 0 || frame < studioSettledFrame)
                    return;
                if (FittingTestTattoo() is not { } kept)
                {
                    FailWearTest("No installed tattoo fits the character's body.");
                    return;
                }
                wearTestLayer = new RecipeLayer(kept.Directory, kept.Name, true, []);
                if (!preview.Preview(kept, new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal), brio.Actor))
                {
                    FailWearTest($"The studio could not preview the tattoo: {preview.Status}");
                    return;
                }
                wearTestItem = glamourer.ItemsFor(ModCategory.Chest, string.Empty).FirstOrDefault(item => !glamourer.IsSelected(item));
                if (wearTestItem is null || !glamourer.Preview(wearTestItem))
                {
                    FailWearTest($"The studio could not preview a chest piece: {glamourer.Status}");
                    return;
                }
                QueueKeepLook(null);
                if (!RecipeBusy)
                {
                    FailWearTest($"Keep this look did not start: {actionStatus}");
                    return;
                }
                wearTestStep = WearTestStep.WaitingForKept;
                break;

            case WearTestStep.WaitingForKept:
                if (RecipeBusy)
                    return;
                if (actionFailed)
                {
                    FailWearTest($"Keep this look did not wear the look: {actionStatus}");
                    return;
                }
                wearTestRecipeId = wear.WornRecipeId;
                var keptRecipe = recipeStore.Recipes.FirstOrDefault(recipe => recipe.Id == wearTestRecipeId);
                if (keptRecipe is null || !keptRecipe.Layers.Any(layer => IsSelectedMod(layer.ModDirectory, wearTestLayer!.ModDirectory)))
                {
                    FailWearTest("Keep this look did not wear a saved look holding the tattoo.");
                    return;
                }
                if (!isOpen || closeRequested || EditedLook?.Id != keptRecipe.Id || HasLookToKeep)
                {
                    FailWearTest("Keep this look did not stay in the studio editing the kept look with nothing to save.");
                    return;
                }
                var keptBare = glamourer.IsBare;
                if (keptRecipe.Partner is not { } keptFiles || keptFiles.WithBody != keptBare || keptFiles.WithGear == keptBare)
                {
                    FailWearTest("Keep this look did not record the files of the outfit as shown.");
                    return;
                }
                Trace("test.wear.kept", true, "Keep this look saved the look with the outfit's files as shown, wore it and stayed in the studio with nothing to save.");
                if (!glamourer.CanBare)
                {
                    Trace("test.wear.files", true, "Skipped: Glamourer cannot hide the outfit, so the look's other half cannot be recorded.");
                    Close();
                    wearTestStep = WearTestStep.WaitingForKeptExit;
                    break;
                }
                if (!SelectOutfitPart(!keptBare))
                {
                    FailWearTest("No part shows the outfit the other way; flip a part's shirt icon back.");
                    return;
                }
                wearTestStep = WearTestStep.WaitingForKeptFiles;
                break;

            case WearTestStep.WaitingForKeptFiles:
                if (RecipeBusy || recipeStore.Recipes.FirstOrDefault(recipe => recipe.Id == wearTestRecipeId) is not { } filled
                    || PartnerLook.LacksBody(filled) || PartnerLook.LacksGear(filled))
                    return;
                Trace("test.wear.files", true, $"Shown the other way, the kept look gained its other half: {filled.Partner!.Files.Count} files for the partner.");
                Close();
                wearTestStep = WearTestStep.WaitingForKeptExit;
                break;

            case WearTestStep.WaitingForKeptExit:
                if (isOpen || !IsSessionRestored || brio.IsGPosing)
                    return;
                if (!glamourer.PlayerWears(wearTestItem!) || !preview.WornSettingsIntact())
                {
                    FailWearTest("Exit after Keep this look took the kept chest piece or the tattoo's worn setting off the character.");
                    return;
                }
                Trace("test.wear.kept-exit", true, "Exit after Keep this look left the chest piece and the tattoo's worn setting on the character.");
                wearTestStep = WearTestStep.WaitingForWorn;
                wearTestNextFrame = frame + WearTestSettleFrames;
                break;

            case WearTestStep.WaitingForWorn:
                if (preview.WornFilesOnPlayer() is not [> 0 and var files])
                {
                    FailWearTest("The worn tattoo's files did not load on the character.");
                    return;
                }
                Trace("test.wear.worn", true, $"The tattoo {wearTestLayer!.ModName} shows {files} files on the character; holding it so sync plugins can send it.");
                wearTestStep = WearTestStep.Holding;
                wearTestNextFrame = frame + WearTestHoldFrames;
                break;

            case WearTestStep.Holding:
                Open();
                wearTestStep = WearTestStep.WaitingForStudio;
                break;

            case WearTestStep.WaitingForStudio:
                if (!brio.IsActive || studioSettledFrame == 0 || frame < studioSettledFrame)
                    return;
                var tattoo = preview.Mods.FirstOrDefault(mod => IsSelectedMod(mod.Directory, wearTestLayer!.ModDirectory));
                if (tattoo is null || !preview.ActiveLayers.Any(layer => IsSelectedMod(layer.ModDirectory, tattoo.Directory)))
                {
                    FailWearTest("The studio did not open on the worn look's tattoo.");
                    return;
                }
                if (!preview.Preview(tattoo, new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal), brio.Actor)
                    || preview.ActiveLayers is not [var previewed] || !IsSelectedMod(previewed.ModDirectory, tattoo.Directory))
                {
                    FailWearTest($"The studio could not preview the worn tattoo: {preview.Status}");
                    return;
                }
                Trace("test.wear.studio", true, "The studio showed the worn tattoo and previewed it in place of its worn setting.");
                Close();
                wearTestStep = WearTestStep.WaitingForStudioExit;
                break;

            case WearTestStep.WaitingForStudioExit:
                if (isOpen || !IsSessionRestored || brio.IsGPosing)
                    return;
                if (!preview.WornSettingsIntact())
                {
                    FailWearTest("Exit did not give the worn tattoo its worn setting back.");
                    return;
                }
                Trace("test.wear.studio-exit", true, "Exit gave the worn setting back.");
                if (!wear.TakeOff())
                {
                    FailWearTest($"Taking the recipe off failed: {wear.Status}");
                    return;
                }
                Trace("test.wear.takeoff", true, "Test look taken off.");
                wearTestStep = WearTestStep.WaitingForTakenOff;
                wearTestNextFrame = frame + WearTestSettleFrames;
                break;

            case WearTestStep.WaitingForTakenOff:
                var remaining = preview.FilesOnPlayer([wearTestLayer!]);
                var recordCleared = wear.WornRecipeId is null && recipeStore.ReadWorn() is null;
                DeleteWearTestRecipe();
                if (remaining is not [0] || !recordCleared)
                {
                    FinishWearTest(false, $"After taking off, {(remaining is [var left] ? left.ToString() : "unknown")} tattoo files remained and the record was {(recordCleared ? "cleared" : "kept")}.");
                    return;
                }
                FinishWearTest(true, "Keep this look wore the tattoo and a chest piece on the character and stayed in the studio, the look gained its other half of files, the chest piece stayed on after Exit, the tattoo's files loaded, the studio gave its worn setting back, then it was taken off with nothing left behind.");
                break;
        }
    }

    // Goes to the first part whose outfit shows the given way, as its navigation button does; false when the player's
    // shirt icons leave none, with the selection unchanged.
    private bool SelectOutfitPart(bool bare)
    {
        var (section, category) = (selectedSection, selectedCategory);
        for (selectedSection = 0; selectedSection < AppearanceNavigation.AppearanceSections.Length; selectedSection++)
            for (selectedCategory = 0; selectedCategory < AppearanceNavigation.AppearanceSections[selectedSection].Children.Length; selectedCategory++)
                if (WantsBareBody == bare)
                {
                    SelectCategory();
                    return true;
                }
        (selectedSection, selectedCategory) = (section, category);
        return false;
    }

    private void FailWearTest(string detail)
    {
        var cleaned = !isOpen || RestoreAndStop();
        if (cleaned)
            isOpen = false;
        var takenOff = wear.WornRecipeId is null || wear.TakeOff();
        DeleteWearTestRecipe();
        FinishWearTest(false, cleaned && takenOff ? detail : $"{detail} Cleanup also failed; use Exit and /sorcha takeoff.");
    }

    // A small test-only write on the framework thread; the player never waits on it.
    private void DeleteWearTestRecipe()
    {
        foreach (var recipe in recipeStore.Recipes.Where(recipe => !wearTestKnownRecipes.Contains(recipe.Id)).ToArray())
            recipeStore.Delete(recipe.Id);
        wearTestRecipeId = null;
    }

    private void FinishWearTest(bool passed, string detail)
    {
        Trace("test.wear.finish", passed, detail);
        chatGui.Print($"[Sorcha wear] {(passed ? "PASS" : "FAIL")} - {detail} See dalamud.log for the sanitized trace.");
        wearTestStep = WearTestStep.Idle;
    }
}
