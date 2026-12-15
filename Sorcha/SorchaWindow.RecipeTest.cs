namespace Sorcha;

// /sorcha test recipe: the save half of Keep this look (the same capture and background save, then a check instead of
// wearing, so the harness's `all` never shows anything on the real character; /sorcha test wear covers wearing),
// the look's picture (taken here after the save, since Keep this look takes it at the click and the test never clicks),
// reload, refusal to wear a look with a missing mod, saving over that look (Save to <look>, without wearing it), deletion
// with its picture, and exit. With a look worn it first edits that look the way the studio does (SorchaWindow.LookEditing.cs):
// its mods are the studio's rows with nothing to save, taking the one with the most files off removes them from the actor
// and counts as a change, and Undo brings it back with nothing to save. The worn look itself is never saved over.
internal sealed partial class SorchaWindow
{
    private enum RecipeTestStep
    {
        Idle,
        WaitingForStudio,
        WaitingForEditTakenOff,
        WaitingForEditUndone,
        WaitingForSave,
        WaitingForSaveOver,
        WaitingForPicture,
        WaitingForReload,
        WaitingForDelete,
        WaitingForExit,
    }

    private RecipeTestStep recipeTestStep;
    private ulong recipeTestDeadline;
    private string? recipeTestId;
    private int recipeTestExpectedHeight;
    private string? recipeTestState;
    private string? recipeTestWornBefore;
    private bool recipeTestPictureTaken;
    // The worn look's mod the edit steps took off, and the frame its files are counted at.
    private RecipeLayer? recipeTestEditLayer;
    private ulong recipeTestDueFrame;
    // The test look's name, which saving over it must keep.
    private string recipeTestName = string.Empty;

    public void StartRecipeTest()
    {
        if (!CanStartTest("[Sorcha recipe]", "recipe"))
            return;

        recipeTestStep = RecipeTestStep.WaitingForStudio;
        recipeTestDeadline = pluginInterface.UiBuilder.FrameCount + LongTestTimeoutFrames;
        recipeTestId = null;
        recipeTestWornBefore = wear.WornRecipeId;
        Trace("test.recipe.start", true, "Look save, reload, missing-mod refusal, and exit test started.");
        chatGui.Print("[Sorcha recipe] Starting save, reload, missing-mod, and restoration checks.");
        Open();
    }

    private void AdvanceRecipeTest()
    {
        if (recipeTestStep == RecipeTestStep.Idle)
            return;

        var frame = pluginInterface.UiBuilder.FrameCount;
        if (frame > recipeTestDeadline)
        {
            FailRecipeTest("Timed out while waiting for a recipe state transition.");
            return;
        }

        switch (recipeTestStep)
        {
            case RecipeTestStep.WaitingForStudio:
                if (!brio.IsActive || studioSettledFrame == 0 || frame < studioSettledFrame)
                    return;
                if (StartRecipeEdit(frame))
                    StartRecipeSave();
                break;

            case RecipeTestStep.WaitingForEditTakenOff:
                if (frame < recipeTestDueFrame)
                    return;
                if (preview.FilesOn(brio.Actor, [recipeTestEditLayer!]) is not [0] || !HasLookToKeep)
                {
                    FailRecipeTest("Taking a worn look's mod off in the studio left its files on the actor or counted as no change.");
                    return;
                }
                if (!UndoLastStep())
                {
                    FailRecipeTest("Undo could not put the worn look's mod back.");
                    return;
                }
                recipeTestDueFrame = frame + RecipeEditSettleFrames;
                recipeTestStep = RecipeTestStep.WaitingForEditUndone;
                break;

            case RecipeTestStep.WaitingForEditUndone:
                if (frame < recipeTestDueFrame)
                    return;
                if (preview.FilesOn(brio.Actor, [recipeTestEditLayer!]) is not [> 0 and var back] || HasLookToKeep
                    || !SameLayers(preview.ActiveLayers, preview.WornLayers))
                {
                    FailRecipeTest("Undo did not bring the worn look back as saved.");
                    return;
                }
                Trace("test.recipe.edit", true, $"The worn look's mods were the studio's rows; one taken off left the actor and Undo brought its {back} files back with nothing to save.");
                StartRecipeSave();
                break;

            case RecipeTestStep.WaitingForSave:
                if (pendingRecipeSave is not null)
                    return;
                var recipe = recipeStore.Recipes.FirstOrDefault(candidate => candidate.Id == recipeTestId);
                var tattoo = FindTestMod(PresentationTestMod);
                if (recipe is null || tattoo is null
                    || recipe.GlamourerState != recipeTestState
                    || !recipe.Layers.Any(layer => IsSelectedMod(layer.ModDirectory, tattoo.Directory))
                    || recipe.Name != (EditedLook is { } edited ? CopyName(edited.Name) : LookName(recipe.Layers)))
                {
                    FailRecipeTest("The saved look did not hold the previewed height, tattoo and name.");
                    return;
                }
                // Saving alone changes nothing: the studio keeps its preview and nothing is worn.
                if (glamourer.ActorValue("Height") != recipeTestExpectedHeight || !preview.IsActive
                    || wear.WornRecipeId != recipeTestWornBefore)
                {
                    FailRecipeTest("Saving the look changed the preview or what the character wears.");
                    return;
                }

                recipeTestPictureTaken = false;
                recipeTestStep = RecipeTestStep.WaitingForPicture;
                break;

            case RecipeTestStep.WaitingForPicture:
                // Test-only file reads on the framework thread, a few bytes each.
                var picturePath = recipeStore.PicturePath(recipeTestId!);
                if (!File.Exists(picturePath))
                {
                    // Taken once the preview's redraw has settled, as Keep this look would; written in the background.
                    if (!recipeTestPictureTaken && CaptureLookFrame() is { } capture)
                    {
                        recipeTestPictureTaken = true;
                        SaveLookPicture(capture, recipeTestId!);
                    }
                    return;
                }
                if (PictureSize.Read(picturePath) is not { } pictureSize || pictureSize.Width != LookPicture.Width || pictureSize.Height != LookPicture.Height)
                {
                    FailRecipeTest("The look's picture was not written at its size.");
                    return;
                }
                // A copy outside recipes\ outlives the test look, so the picture can be inspected after the run.
                File.Copy(picturePath, Path.Combine(pluginInterface.GetPluginConfigDirectory(), "recipe-test-picture.jpg"), overwrite: true);
                Trace("test.recipe.picture", true, $"The look's picture was written, {LookPicture.Width}x{LookPicture.Height}; a copy is recipe-test-picture.jpg.");
                QueueRecipeIo(recipeStore.Reload);
                recipeTestStep = RecipeTestStep.WaitingForReload;
                break;

            case RecipeTestStep.WaitingForReload:
                if (pendingRecipeIo is not null)
                    return;
                var reloaded = recipeStore.Recipes.FirstOrDefault(candidate => candidate.Id == recipeTestId);
                if (reloaded is null || reloaded.GlamourerState != recipeTestState)
                {
                    FailRecipeTest("The saved look did not survive a reload.");
                    return;
                }

                // Wear checks for missing mods before it writes or applies anything.
                var degraded = reloaded with
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Name = "Missing fixture",
                    Layers = [new RecipeLayer("__sorcha_missing_fixture__", "Missing fixture", true, [])],
                };
                if (wear.Wear(degraded) || wear.WornRecipeId != recipeTestWornBefore)
                {
                    FailRecipeTest("A look with a missing mod was worn instead of refused.");
                    return;
                }

                if (!CheckRejectedReplacement(degraded.Layers[0]))
                {
                    FailRecipeTest("A failed replacement lost the previous preview or the worn settings.");
                    return;
                }
                Trace("test.recipe.rollback", true, "Penumbra refused a partial stack, restored worn settings and recovered the preview.");

                // Save to <look>: take the tattoo off, then save over the test's own look.
                recipeTestName = reloaded.Name;
                var fixture = FindTestMod(PresentationTestMod);
                if (fixture is null || !RemoveMod(fixture.Directory) || !QueueLookSave(_ => { }, reloaded))
                {
                    FailRecipeTest($"Saving over the look could not start: {actionStatus}");
                    return;
                }
                recipeTestStep = RecipeTestStep.WaitingForSaveOver;
                break;

            case RecipeTestStep.WaitingForSaveOver:
                if (pendingRecipeSave is not null)
                    return;
                var savedOver = recipeStore.Recipes.FirstOrDefault(candidate => candidate.Id == recipeTestId);
                var removed = FindTestMod(PresentationTestMod);
                if (savedOver is null || removed is null || savedOver.Name != recipeTestName
                    || savedOver.Layers.Any(layer => IsSelectedMod(layer.ModDirectory, removed.Directory))
                    || !SameLayers(savedOver.Layers, preview.ActiveLayers) || File.Exists(recipeStore.PicturePath(savedOver.Id))
                    || wear.WornRecipeId != recipeTestWornBefore)
                {
                    FailRecipeTest("Saving over the look did not replace its mods in place, or changed what is worn.");
                    return;
                }
                Trace("test.recipe.save-over", true, "Saving over the look kept its id and name, replaced its mods, dropped its old picture and wore nothing.");
                if (recipeTestId is not { } recipeToDelete)
                {
                    FailRecipeTest("The recipe test identifier was lost.");
                    return;
                }
                QueueRecipeIo(() => recipeStore.Delete(recipeToDelete));
                recipeTestStep = RecipeTestStep.WaitingForDelete;
                break;

            case RecipeTestStep.WaitingForDelete:
                if (pendingRecipeIo is not null)
                    return;
                if (recipeStore.Recipes.Any(candidate => candidate.Id == recipeTestId) || File.Exists(recipeStore.PicturePath(recipeTestId!)))
                {
                    FailRecipeTest("The generated test recipe or its picture was not deleted.");
                    return;
                }

                Close();
                recipeTestStep = RecipeTestStep.WaitingForExit;
                recipeTestDeadline = frame + 600;
                break;

            case RecipeTestStep.WaitingForExit:
                if (isOpen || brio.IsGPosing || !IsSessionRestored)
                    return;
                // Exit gives back every worn setting the studio replaced or turned off.
                if (preview.WornLayers.Count > 0 && !preview.WornSettingsIntact())
                {
                    FinishRecipeTest(false, "Exit did not give the worn look's mods their worn settings back.");
                    return;
                }
                FinishRecipeTest(true, "Editing the worn look, save of the studio look, reload, missing-mod refusal, saving over it, deletion, and restoration passed.");
                break;
        }
    }

    // The first layer is valid, the second must fail. Check both cleanup boundaries: Penumbra gives back
    // worn settings before RunPreview reinstates the previous stack.
    private bool CheckRejectedReplacement(RecipeLayer missing)
    {
        var before = preview.ActiveLayers;
        if (!preview.IsActive || before.Count == 0)
            return false;
        var restored = false;
        var applied = RunPreview(() =>
        {
            var accepted = preview.ApplyLayers([before[0], missing], brio.Actor);
            restored = !preview.IsActive && (preview.WornLayers.Count == 0 || preview.WornSettingsIntact());
            return accepted;
        }, () => "Rejected a missing layer.");
        return !applied && restored && preview.IsActive && SameLayers(before, preview.ActiveLayers);
    }

    // A redraw shows the new model within about 20 frames; its files follow.
    private const ulong RecipeEditSettleFrames = 90;

    // True when there is no worn look to edit, so the save steps start now. Else checks the studio edits it and takes its
    // mod with the most files on the actor off, as its row's remove icon does.
    private bool StartRecipeEdit(ulong frame)
    {
        var worn = preview.WornLayers;
        if (EditedLook is null || worn.Count == 0)
        {
            Trace("test.recipe.edit", true, "No look with mods is worn; the edit checks were skipped.");
            return true;
        }
        if (!SameLayers(preview.ActiveLayers, worn) || HasLookToKeep)
        {
            FailRecipeTest("The studio did not open on the worn look's mods with nothing to save.");
            return false;
        }
        var counts = preview.FilesOn(brio.Actor, worn);
        var most = counts is null ? -1 : Array.IndexOf(counts, counts.Max());
        if (most < 0 || counts![most] == 0)
        {
            Trace("test.recipe.edit", true, "No worn mod shows files on the actor; the edit checks were skipped.");
            return true;
        }
        recipeTestEditLayer = worn[most];
        if (!RemoveMod(recipeTestEditLayer.ModDirectory))
        {
            FailRecipeTest($"Taking a worn look's mod off in the studio failed: {actionStatus}");
            return false;
        }
        recipeTestDueFrame = frame + RecipeEditSettleFrames;
        recipeTestStep = RecipeTestStep.WaitingForEditTakenOff;
        return false;
    }

    private void StartRecipeSave()
    {
        var height = glamourer.ControlsFor(ModCategory.Body).FirstOrDefault(control => control.Field == "Height");
        var mod = FindTestMod(PresentationTestMod);
        if (height is null || mod is null)
        {
            FailRecipeTest("The height control or tattoo fixture is unavailable.");
            return;
        }

        var originalHeight = glamourer.GetValue(height);
        recipeTestExpectedHeight = originalHeight < height.Maximum ? originalHeight + 1 : originalHeight - 1;
        // The player's path (RunPreview), so the look picture's wait for a settled actor (LookFrameSettled) applies.
        if (!PreviewNative(height, recipeTestExpectedHeight) || !PreviewMod(mod) || !glamourer.TryCaptureState(out var state))
        {
            FailRecipeTest("The native or Penumbra preview could not start.");
            return;
        }

        recipeTestState = state;
        QueueLookSave(saved => recipeTestId = saved.Id);
        if (pendingRecipeSave is null)
        {
            FailRecipeTest($"The look could not be saved: {actionStatus}");
            return;
        }
        recipeTestStep = RecipeTestStep.WaitingForSave;
    }

    private void FailRecipeTest(string detail)
    {
        var cleaned = RestoreAndStop();
        // Delete off the framework thread; if other recipe I/O is still running, QueueRecipeIo declines.
        if (recipeTestId is { } testRecipe)
            QueueRecipeIo(() => recipeStore.Delete(testRecipe));
        if (cleaned)
            isOpen = false;
        FinishRecipeTest(false, cleaned ? detail : $"{detail} Automatic cleanup also failed.");
    }

    private void FinishRecipeTest(bool passed, string detail)
    {
        Trace("test.recipe.finish", passed, detail);
        chatGui.Print($"[Sorcha recipe] {(passed ? "PASS" : "FAIL")} - {detail} See dalamud.log for the sanitized trace.");
        recipeTestStep = RecipeTestStep.Idle;
        recipeTestId = null;
    }
}
