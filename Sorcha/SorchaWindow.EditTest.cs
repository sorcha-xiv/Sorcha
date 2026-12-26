using Newtonsoft.Json.Linq;

namespace Sorcha;

// /sorcha test edit: editing a saved look the way the player does (SorchaWindow.LookEditing.cs), on a copy of the worn
// look so the player's own look is never saved over. With a look worn it opens the studio, which must edit that look
// with nothing to save, and presses Save as new look, which asks for a name, then saves a copy under the name it offers,
// wears it and stays open, editing the copy with nothing to save; the actor already showed the copy, so its model must
// never be hidden by a redraw until it has settled (PenumbraPreview.playerRedrawOwed). On the copy,
// Exit after taking a mod off must ask first and Keep editing must keep the studio open; Undo, a height change of one and
// Save to <copy> must save over the copy in place, wear it and stay open on it. Taking the mod off again must save the unsaved look to disk
// for the copy, and after an undo its Restore must bring the change back (SorchaWindow.Draft.cs). Exit with Discard must
// then delete it and leave the copy as saved, with the mod still on the character. Edit on the original look with a change made must ask, then wear the original and open
// the parts. The copy is then deleted. Sync pairs see the copy (the same look, then one height step taller) while the
// test runs, so `all` in the harness leaves it out.
internal sealed partial class SorchaWindow
{
    private enum EditTestStep
    {
        Idle,
        WaitingForStudio,
        WaitingForCopy,
        WaitingForCopyStudio,
        HoldingExitPrompt,
        WaitingForSaveTo,
        WaitingForDiscardStudio,
        WaitingForDraftFile,
        WaitingForDiscardExit,
        WaitingForDiscardDrawn,
        WaitingForSwitchStudio,
        HoldingEditPrompt,
        WaitingForSwitch,
        WaitingForDelete,
        WaitingForExit,
    }

    // Each step's own time limit; opening the studio takes a few seconds.
    private const ulong EditTestStepFrames = 1800;
    // Long enough for tools\Record-Sorcha.ps1 to catch the question in the footer.
    private const ulong EditTestPromptFrames = 90;

    private EditTestStep editTestStep;
    private ulong editTestDeadline;
    private ulong editTestDueFrame;
    // The worn look as it was when the test started, which must come out of the test unchanged and worn again.
    private AppearanceRecipe? editTestOriginal;
    private string? editTestCopyId;
    // The copy as Save to left it, which Discard must not change.
    private AppearanceRecipe? editTestSaved;
    private string? editTestState;
    // Whether the actor's model was hidden (a redraw) between Save as new look and the actor settling.
    private bool editTestKeepHid;
    // The worn mod with the most files on the actor, which the edits take off.
    private RecipeLayer? editTestLayer;
    private HashSet<string> editTestKnownRecipes = [];

    public void StartEditTest()
    {
        if (!CanStartTest("[Sorcha edit]", "edit"))
            return;
        if (EditedLook is not { } worn || preview.WornLayers.Count == 0)
        {
            FinishEditTest(false, "Wear a saved look with mods first; the test edits a copy of it.");
            return;
        }
        if (recipeProblems.GetValueOrDefault(worn.Id) is { Length: > 0 })
        {
            FinishEditTest(false, "The worn look has missing mods, so it cannot be edited.");
            return;
        }

        editTestOriginal = worn;
        editTestCopyId = null;
        editTestSaved = null;
        editTestLayer = null;
        editTestKnownRecipes = recipeStore.Recipes.Select(recipe => recipe.Id).ToHashSet(StringComparer.Ordinal);
        Trace("test.edit.start", true, "Editing a copy of the worn look: Save as new, the discard question, Save to, Discard and Edit.");
        chatGui.Print("[Sorcha edit] Wearing a copy of your look for about a minute; your own look is put back at the end.");
        Open();
        GoToEditStep(EditTestStep.WaitingForStudio, 0);
    }

    private void GoToEditStep(EditTestStep step, ulong wait)
    {
        var frame = pluginInterface.UiBuilder.FrameCount;
        editTestStep = step;
        editTestDueFrame = frame + wait;
        editTestDeadline = frame + wait + EditTestStepFrames;
    }

    private bool EditTestStudioReady(ulong frame)
        => isOpen && !closeRequested && brio.IsActive && studioSettledFrame != 0 && frame >= studioSettledFrame && CanEdit;

    private bool EditTestStudioClosed => !isOpen && IsSessionRestored && !brio.IsGPosing;

    private AppearanceRecipe? EditTestRecipe(string? id) => recipeStore.Recipes.FirstOrDefault(recipe => recipe.Id == id);

    private static bool SameLook(AppearanceRecipe? left, AppearanceRecipe? right)
        => left is not null && right is not null && left.Name == right.Name && left.GlamourerState == right.GlamourerState
            && SameLayers(left.Layers, right.Layers);

    // The mods the player picked, without the size layers: the height step replaces an older size mod's layer with the
    // current one (ApplySize).
    private static bool SamePickedMods(AppearanceRecipe left, AppearanceRecipe right)
        => SameLayers([.. left.Layers.Where(layer => !SizeBoost.IsAnyLayer(layer))], [.. right.Layers.Where(layer => !SizeBoost.IsAnyLayer(layer))]);

    // What Save to left other than expected, by the names of the state's fields and never their values.
    private string DescribeSaveTo(AppearanceRecipe? saved, AppearanceRecipe original)
    {
        if (saved is null)
            return "the copy is gone";
        if (wear.WornRecipeId != saved.Id)
            return "the copy is not worn";
        if (!SamePickedMods(saved, original))
            return "its mods are not the look's";
        var expected = JObject.Parse(editTestState!).Descendants().OfType<JValue>().ToDictionary(value => value.Path);
        var kept = JObject.Parse(saved.GlamourerState).Descendants().OfType<JValue>().ToDictionary(value => value.Path);
        var changed = expected.Keys.Union(kept.Keys)
            .Where(path => !JToken.DeepEquals(expected.GetValueOrDefault(path), kept.GetValueOrDefault(path)))
            .Take(8);
        return $"the state differs at {string.Join(", ", changed)}";
    }

    private void AdvanceEditTest()
    {
        if (editTestStep == EditTestStep.Idle)
            return;
        var frame = pluginInterface.UiBuilder.FrameCount;
        if (frame > editTestDeadline)
        {
            FailEditTest($"Timed out at {editTestStep}.");
            return;
        }
        if (frame < editTestDueFrame)
            return;
        var original = editTestOriginal!;

        switch (editTestStep)
        {
            case EditTestStep.WaitingForStudio:
                if (!EditTestStudioReady(frame))
                    return;
                if (EditedLook?.Id != original.Id || !SameLayers(preview.ActiveLayers, preview.WornLayers) || HasLookToKeep)
                {
                    FailEditTest("The studio did not open on the worn look with nothing to save.");
                    return;
                }
                // Save as new look, without a change: a copy, under the name the prompt offers.
                AskLookName();
                if (newLookName != CopyName(original.Name))
                {
                    FailEditTest("Save as new look did not offer '<look> copy' as the name.");
                    return;
                }
                SaveNamedLook();
                if (!RecipeBusy)
                {
                    FailEditTest($"Save as new look did not start: {actionStatus}");
                    return;
                }
                editTestKeepHid = false;
                GoToEditStep(EditTestStep.WaitingForCopy, 0);
                break;

            case EditTestStep.WaitingForCopy:
                editTestKeepHid |= brio.IsLocalActorModelShown() == false;
                if (RecipeBusy)
                    return;
                if (actionFailed)
                {
                    FailEditTest($"Save as new look did not wear the copy: {actionStatus}");
                    return;
                }
                if (!isOpen || closeRequested)
                {
                    FailEditTest("Save as new look closed the studio.");
                    return;
                }
                var copy = recipeStore.Recipes.FirstOrDefault(recipe => !editTestKnownRecipes.Contains(recipe.Id));
                editTestCopyId = copy?.Id;
                if (copy is null || wear.WornRecipeId != copy.Id || !SameLayers(copy.Layers, original.Layers) || copy.Name != CopyName(original.Name))
                {
                    FailEditTest("Save as new look did not save and wear a copy named after the look, with the look's mods.");
                    return;
                }
                // The worn settings the studio's previews cover are set when it closes, so they are checked after Exit.
                if (!SameLook(EditTestRecipe(original.Id), original))
                {
                    FailEditTest("Save as new look changed the original look.");
                    return;
                }
                Trace("test.edit.save-as-new", true, $"Save as new look saved a copy named '<look> copy' with the look's {copy.Layers.Count()} mods, wore it and stayed in the studio; the original is unchanged.");
                GoToEditStep(EditTestStep.WaitingForCopyStudio, 0);
                break;

            case EditTestStep.WaitingForCopyStudio:
                editTestKeepHid |= brio.IsLocalActorModelShown() == false;
                if (!EditTestStudioReady(frame) || !ActorSettled)
                    return;
                if (EditedLook?.Id != editTestCopyId || HasLookToKeep)
                {
                    FailEditTest("The studio did not edit the worn copy with nothing to save.");
                    return;
                }
                if (editTestKeepHid)
                {
                    FailEditTest("Save as new look redrew the actor, which already showed the copy.");
                    return;
                }
                Trace("test.edit.no-redraw", true, "Save as new look wore the copy without redrawing the actor.");
                var worn = preview.WornLayers;
                var counts = preview.FilesOn(brio.Actor, worn);
                var most = counts is null ? -1 : Array.IndexOf(counts, counts.Max());
                if (most < 0 || counts![most] == 0)
                {
                    FailEditTest("No worn mod shows files on the actor, so taking one off cannot be checked.");
                    return;
                }
                editTestLayer = worn[most];
                if (!RemoveMod(editTestLayer.ModDirectory) || !HasLookToKeep)
                {
                    FailEditTest($"Taking a mod off the copy did not count as a change: {actionStatus}");
                    return;
                }
                RequestExit();
                if (discardThen is null || !isOpen || closeRequested)
                {
                    FailEditTest("Exit with a change to the edited look closed the studio without asking.");
                    return;
                }
                Trace("test.edit.exit-asks", true, "Exit with a mod taken off the edited look asked before discarding.");
                GoToEditStep(EditTestStep.HoldingExitPrompt, EditTestPromptFrames);
                break;

            case EditTestStep.HoldingExitPrompt:
                AnswerDiscard(false);
                if (discardThen is not null || !isOpen || closeRequested || !HasLookToKeep)
                {
                    FailEditTest("Keep editing did not leave the studio open with the change.");
                    return;
                }
                if (!UndoLastStep() || HasLookToKeep)
                {
                    FailEditTest("Undo did not bring the copy back with nothing to save.");
                    return;
                }
                var height = glamourer.ControlsFor(ModCategory.Body).FirstOrDefault(control => control.Field == "Height");
                if (height is null)
                {
                    FailEditTest("The height control is unavailable.");
                    return;
                }
                // The slider's size, which past 100 is not Glamourer's value; one step that stays within its hundred, so
                // the look keeps its size layer (SizeBoost.Block), unless an older size mod's gives way to the current one.
                var current = NativeSliderValue(height);
                if (!PreviewNative(height, current % 100 == 0 && current > 0 ? current - 1 : current + 1) || !HasLookToKeep
                    || !glamourer.TryCaptureState(out var state))
                {
                    FailEditTest($"The height change could not be previewed: {actionStatus}");
                    return;
                }
                editTestState = state;
                Trace("test.edit.keep-editing", true, "Keep editing kept the studio and the change; Undo brought the copy back, then the height changed by one.");
                // Save to <copy>.
                QueueKeepLook(EditedLook);
                if (!RecipeBusy)
                {
                    FailEditTest($"Save to the copy did not start: {actionStatus}");
                    return;
                }
                GoToEditStep(EditTestStep.WaitingForSaveTo, 0);
                break;

            case EditTestStep.WaitingForSaveTo:
                if (RecipeBusy)
                    return;
                if (actionFailed)
                {
                    FailEditTest($"Save to the copy did not wear it: {actionStatus}");
                    return;
                }
                if (!isOpen || closeRequested)
                {
                    FailEditTest("Save to the copy closed the studio.");
                    return;
                }
                var before = EditTestRecipe(editTestCopyId);
                if (before is null || wear.WornRecipeId != before.Id || before.GlamourerState != editTestState
                    || !SamePickedMods(before, original))
                {
                    FailEditTest($"Save to the copy did not save the height change over it in place and wear it: {DescribeSaveTo(before, original)}.");
                    return;
                }
                if (recipeStore.Recipes.Count != editTestKnownRecipes.Count + 1 || !SameLook(EditTestRecipe(original.Id), original))
                {
                    FailEditTest("Save to the copy added a look or changed the original.");
                    return;
                }
                editTestSaved = before;
                Trace("test.edit.save-to", true, "Save to the copy kept its id, name and mods, saved the height change, wore it and stayed in the studio.");
                GoToEditStep(EditTestStep.WaitingForDiscardStudio, 0);
                break;

            case EditTestStep.WaitingForDiscardStudio:
                if (!EditTestStudioReady(frame))
                    return;
                if (EditedLook?.Id != editTestCopyId || HasLookToKeep)
                {
                    FailEditTest("The studio did not stay on the saved copy with nothing to save.");
                    return;
                }
                if (!RemoveMod(editTestLayer!.ModDirectory))
                {
                    FailEditTest($"Taking a mod off the copy failed: {actionStatus}");
                    return;
                }
                // The draft a crash would leave, saved as AdvanceDraft does (it waits while a test runs), then offered and
                // restored as the next session does.
                SaveDraft();
                if (savedDraft is not { } draft || draft.EditedLookId != editTestCopyId || !SameLayers(draft.Layers, preview.ActiveLayers))
                {
                    FailEditTest("A change to the edited look was not kept as the unsaved look.");
                    return;
                }
                if (!UndoLastStep() || HasLookToKeep)
                {
                    FailEditTest("Undo did not bring the copy back before the restore.");
                    return;
                }
                draftOffered = true;
                if (DraftOffer != draft || !RestoreDraft() || !HasLookToKeep || !SameLayers(preview.ActiveLayers, draft.Layers) || DraftOffer is not null)
                {
                    FailEditTest($"Restore did not bring the unsaved look back: {actionStatus}");
                    return;
                }
                GoToEditStep(EditTestStep.WaitingForDraftFile, 0);
                break;

            case EditTestStep.WaitingForDraftFile:
                if (!draftIo.IsCompleted)
                    return;
                if (recipeStore.ReadDraft() is not { } written || written.EditedLookId != editTestCopyId || !SameLayers(written.Layers, preview.ActiveLayers))
                {
                    FailEditTest("The unsaved look was not written to disk.");
                    return;
                }
                Trace("test.edit.draft", true, "Taking a mod off saved the unsaved look to disk for the copy; after an undo, Restore brought the change back.");
                RequestExit();
                if (discardThen is null)
                {
                    FailEditTest("Exit with a change did not ask the second time.");
                    return;
                }
                AnswerDiscard(true);
                if (!closeRequested && isOpen)
                {
                    FailEditTest("Discard did not leave the studio.");
                    return;
                }
                GoToEditStep(EditTestStep.WaitingForDiscardExit, 0);
                break;

            case EditTestStep.WaitingForDiscardExit:
                if (!EditTestStudioClosed)
                    return;
                // The character's mods are counted once Penumbra has drawn it again.
                GoToEditStep(EditTestStep.WaitingForDiscardDrawn, WearTestSettleFrames);
                break;

            case EditTestStep.WaitingForDiscardDrawn:
                if (!draftIo.IsCompleted)
                    return;
                if (savedDraft is not null || recipeStore.ReadDraft() is not null)
                {
                    FailEditTest("Exit with Discard kept the unsaved look.");
                    return;
                }
                if (!SameLook(EditTestRecipe(editTestCopyId), editTestSaved) || wear.WornRecipeId != editTestCopyId)
                {
                    FailEditTest("Exit with Discard changed the saved copy or stopped wearing it.");
                    return;
                }
                if (!preview.WornSettingsIntact())
                {
                    FailEditTest("Exit with Discard did not give the copy's worn settings back.");
                    return;
                }
                if (preview.FilesOnPlayer([editTestLayer!]) is not [> 0])
                {
                    FailEditTest("After Exit with Discard the character loads none of the copy's mod files.");
                    return;
                }
                Trace("test.edit.discard", true, "Exit with Discard closed the studio, deleted the unsaved look, left the copy as saved and kept the mod on the character.");
                Open();
                GoToEditStep(EditTestStep.WaitingForSwitchStudio, 60);
                break;

            case EditTestStep.WaitingForSwitchStudio:
                if (!EditTestStudioReady(frame))
                    return;
                if (!RemoveMod(editTestLayer!.ModDirectory) || !HasLookToKeep)
                {
                    FailEditTest($"Taking a mod off the copy failed: {actionStatus}");
                    return;
                }
                EditLookClicked(EditTestRecipe(original.Id) ?? original);
                if (discardThen is null || requestedAction is not null || wear.WornRecipeId != editTestCopyId)
                {
                    FailEditTest("Edit on another look with a change made did not ask first.");
                    return;
                }
                Trace("test.edit.edit-asks", true, "Edit on the original look with a change made asked before discarding.");
                GoToEditStep(EditTestStep.HoldingEditPrompt, EditTestPromptFrames);
                break;

            case EditTestStep.HoldingEditPrompt:
                AnswerDiscard(true);
                if (requestedAction is null)
                {
                    FailEditTest("Discard did not queue the edit of the original look.");
                    return;
                }
                // Update runs the queued Edit before the next Advance.
                GoToEditStep(EditTestStep.WaitingForSwitch, 2);
                break;

            case EditTestStep.WaitingForSwitch:
                if (requestedAction is not null || !EditTestStudioReady(frame))
                    return;
                if (wear.WornRecipeId != original.Id || EditedLook?.Id != original.Id || selectedSection != 0
                    || !SameLayers(preview.ActiveLayers, original.Layers) || HasLookToKeep)
                {
                    FailEditTest($"Edit did not wear the original look and open its parts with nothing to save: {actionStatus}");
                    return;
                }
                Trace("test.edit.edit", true, "Discard then Edit wore the original look again and opened the parts with its mods and nothing to save.");
                var copyId = editTestCopyId!;
                if (!QueueRecipeIo(() => recipeStore.Delete(copyId)))
                {
                    FailEditTest("The copy could not be deleted.");
                    return;
                }
                GoToEditStep(EditTestStep.WaitingForDelete, 0);
                break;

            case EditTestStep.WaitingForDelete:
                if (pendingRecipeIo is not null)
                    return;
                if (EditTestRecipe(editTestCopyId) is not null || File.Exists(recipeStore.PicturePath(editTestCopyId!)))
                {
                    FailEditTest("The copy or its picture was not deleted.");
                    return;
                }
                editTestCopyId = null;
                // Nothing changed, so Exit must close without asking.
                RequestExit();
                if (discardThen is not null)
                {
                    FailEditTest("Exit with nothing changed asked anyway.");
                    return;
                }
                GoToEditStep(EditTestStep.WaitingForExit, 0);
                break;

            case EditTestStep.WaitingForExit:
                if (!EditTestStudioClosed)
                    return;
                if (wear.WornRecipeId != original.Id || !SameLook(EditTestRecipe(original.Id), original) || !preview.WornSettingsIntact())
                {
                    FinishEditTest(false, "The original look was not worn again as it was saved.");
                    return;
                }
                FinishEditTest(true, "Save as new, the discard question with Keep editing and Discard, Save to, Edit on another look and restoration of the original look passed.");
                break;
        }
    }

    private void FailEditTest(string detail)
    {
        discardThen = null;
        requestedAction = null;
        // CanStartTest refused with a draft on disk, so any draft now is the test's own.
        draftOffered = false;
        ForgetDraft();
        var cleaned = !isOpen || RestoreAndStop();
        if (cleaned)
            isOpen = false;
        // Wear the original look again, then delete every look the test saved (test-only writes on the framework thread).
        var original = editTestOriginal is { } start ? EditTestRecipe(start.Id) : null;
        var rewore = original is null || wear.WornRecipeId == original.Id || wear.Wear(original);
        foreach (var recipe in recipeStore.Recipes.Where(recipe => !editTestKnownRecipes.Contains(recipe.Id)).ToArray())
            recipeStore.Delete(recipe.Id);
        editTestCopyId = null;
        FinishEditTest(false, cleaned && rewore ? detail : $"{detail} Cleanup also failed; use Exit and wear your look from Saved looks.");
    }

    private void FinishEditTest(bool passed, string detail)
    {
        Trace("test.edit.finish", passed, detail);
        chatGui.Print($"[Sorcha edit] {(passed ? "PASS" : "FAIL")} - {detail} See dalamud.log for the sanitized trace.");
        editTestStep = EditTestStep.Idle;
    }
}
