namespace Sorcha;

// Saved looks (recipes on disk): Keep this look, wearing and taking off, and the background file work they need; the
// Saved looks page itself is SorchaWindow.SavedLooks.cs.
// Keep this look saves the studio's look and wears it on the real character (RecipeWear, where sync pairs see it); while
// a worn look is edited it saves over that look instead (SorchaWindow.LookEditing.cs). The studio stays open and then
// edits the look it just wore, so several looks can be saved in one session. The studio never holds a saved look
// itself: wearing adopts the character's state as the studio's start (ChangeWorn), and Exit always returns the GPose
// actor to that start, so there is no activation state to record or recover.
internal sealed partial class SorchaWindow
{
    // About 5 s: a keep whose actor never settles (the model stays hidden) saves what is loaded then, with no picture.
    private const ulong KeepLookLimitFrames = 300;

    // A Keep this look click waiting for the actor to settle (AdvanceKeepLook): Over is the look to save over, or null for
    // a new look named Name (null for NewLookName); Since is the click.
    private sealed record PendingKeep(AppearanceRecipe? Over, string? Name, ulong Since);

    private PendingKeep? pendingKeep;
    // Worn looks whose missing half (AdvanceLookFiles) this session already checked with the outfit hidden and shown, so
    // each is copied once; a keep clears its look, whose files it replaced.
    private readonly HashSet<string> lookBodyChecked = new(StringComparer.Ordinal);
    private readonly HashSet<string> lookGearChecked = new(StringComparer.Ordinal);

    private bool RecipeBusy => pendingKeep is not null || pendingRecipeSave is not null || pendingRecipeIo is not null;

    // Whether the running save is one whose finish goes to the handler named handler (afterRecipeSave): it tells a button's
    // own save, which shows the working mark on it, from other saved-look work, which only disables it.
    private bool RecipeSaveRuns(string handler) => pendingRecipeSave is not null && afterRecipeSave?.Method.Name == handler;

    // Whether Keep this look's own save runs: waiting for the actor to settle, or writing the look, whose save hands the
    // recipe to KeepSavedLook. Other saved-look work (a partner look, a worn look's missing files, a rename) is RecipeBusy
    // too, but the player did not click Keep for it, so Keep does not show it as its own wait (the working standard).
    private bool KeepRunning => pendingKeep is not null || RecipeSaveRuns(nameof(KeepSavedLook));

    // over: the saved look to save over (Save to <look>), or null for a new look named name. The files a look keeps for the
    // studio's partner are the ones Penumbra serves the actor, and only what is loaded is served: right after a change the
    // look's mods may not be loaded yet, with the outfit hidden its gear mods load none, and with it shown the body under
    // it loads none (a body mod's models). So the keep waits until the actor has settled, then saves the half on screen
    // with the look's picture when the outfit shows (SorchaWindow.LookPictures.cs); the other half is recorded once the
    // studio shows the worn look the other way (AdvanceLookFiles). The keep never changes what the actor shows, so it
    // needs no cover: the wear's redraw looks like any preview's. The look itself always keeps its outfit
    // (GlamourerPreview.WithLookGear). A fit still on its way is waited for (keepAfterFit, SorchaWindow.BodyFitAuto.cs), so
    // the look keeps the fit the player is about to see rather than the original under it.
    private void QueueKeepLook(AppearanceRecipe? over, string? name = null)
    {
        if (RecipeBusy)
        {
            SetAction("Wait for the current save to finish.", false);
            return;
        }
        if (bodyFit is not null)
        {
            keepAfterFit = (over, name);
            return;
        }
        pendingKeep = new PendingKeep(over, name, pluginInterface.UiBuilder.FrameCount);
    }

    // Each studio frame: saves a waiting keep once the actor has settled, or at KeepLookLimitFrames.
    private void AdvanceKeepLook()
    {
        if (pendingKeep is not { } keep || !ActorSettled && pluginInterface.UiBuilder.FrameCount < keep.Since + KeepLookLimitFrames)
            return;
        pendingKeep = null;
        var capture = CaptureLookFrame();
        if (QueueLookSave(KeepSavedLook, keep.Over, name: keep.Name))
            keptLookCapture = capture;
        else
            DropCapture(capture);
    }

    private void DropPendingKeep()
    {
        pendingKeep = null;
        keepAfterFit = null;
    }

    // Each studio frame: a worn look the studio shows unchanged, kept with its outfit shown, lacks the files of the body
    // under it, and one kept with the outfit hidden lacks its gear's (PartnerLook.LacksBody, LacksGear). Once the actor has
    // settled with the outfit the other way, which a part's own outfit choice brings, those files are added in the
    // background. The studio never changes the outfit for it.
    private void AdvanceLookFiles()
    {
        var bare = glamourer.IsBare;
        var checkedLooks = bare ? lookBodyChecked : lookGearChecked;
        if (RecipeBusy || closeRequested || !brio.IsActive || wear.WornNowId is not { } id || checkedLooks.Contains(id) || !ActorSettled || HasLookToKeep)
            return;
        checkedLooks.Add(id);
        if (EditedLook is not { } look || (bare ? !PartnerLook.LacksBody(look) : !PartnerLook.LacksGear(look))
            || CopyActorFiles() is not { } served || PartnerLook.Complete(look.Partner, served) is not { } files)
            return;
        afterRecipeSave = _ => Trace("look.files", true, bare ? "The worn look now keeps the body under its outfit." : "The worn look now keeps its outfit's files.");
        pendingRecipeSave = Task.Run(() => recipeStore.CompleteLookFiles(id, files));
    }

    // What Penumbra serves the actor now, so the look can also dress the studio's partner (PartnerLook.Saved): with the
    // outfit hidden, the body under it and none of its gear.
    private LookFiles? CopyActorFiles()
        => brio.Actor is { } actor && preview.CopyLook(actor.ObjectIndex) is { } copied
            ? new LookFiles(copied.Files, copied.Meta, WithBody: glamourer.IsBare, WithGear: !glamourer.IsBare)
            : null;

    // Captures the studio's look and saves it in the background, as a new look or over the given one; AdvanceRecipeIo
    // hands the saved recipe to afterSave. Keep this look wears it; the recipe test only checks it, so it never shows on
    // the real character. A new look needs a change, except while a look is edited, where it copies that look; saving over
    // a look needs one too. partner: the files the look keeps for the partner, or null for what the actor is served now.
    // name: a new look's name, or null for NewLookName.
    private bool QueueLookSave(Action<AppearanceRecipe> afterSave, AppearanceRecipe? over = null, LookFiles? partner = null, string? name = null)
    {
        if (RecipeBusy)
        {
            SetAction("Wait for the current save to finish.", false);
            return false;
        }
        if (!HasLookToKeep && (over is not null || EditedLook is null))
        {
            SetAction("Preview a change before keeping a look.", false);
            return false;
        }
        if (!glamourer.TryCaptureState(out var state))
        {
            SetAction(glamourer.Status, false);
            return false;
        }

        var layers = preview.ActiveLayers.ToArray();
        var buttPercent = butt.Shown;
        name ??= NewLookName(layers);
        partner ??= CopyActorFiles();
        afterRecipeSave = afterSave;
        pendingRecipeSave = over is { Id: var id }
            ? Task.Run(() => recipeStore.Update(id, state, layers, buttPercent, partner))
            : Task.Run(() => recipeStore.Save(name, state, layers, buttPercent, partner));
        return true;
    }

    private void KeepSavedLook(AppearanceRecipe recipe)
    {
        // A look saved over lost its old picture (RecipeStore.Update); the studio must not keep drawing it.
        // Kept with its outfit hidden, it has no picture until Saved looks takes one (AdvanceLookPicture).
        drawablePictures.Forget(recipeStore.PicturePath(recipe.Id));
        lookPicturesTaken.Remove(recipe.Id);
        SaveLookPicture(keptLookCapture, recipe.Id);
        keptLookCapture = null;
        lookBodyChecked.Remove(recipe.Id);
        lookGearChecked.Remove(recipe.Id);
        ForgetDraft();
        if (closeRequested)
            return;
        if (!ChangeWorn(() => wear.Wear(recipe, shownOnActor: true)))
        {
            // The save itself succeeded; without this the player keeps clicking Keep this look and saves it again.
            SetAction($"{wear.Status} Your look is saved: wear it from Saved looks.", false);
            OfferCollection(recipe, kept: true);
            return;
        }
        SetAction(string.Empty, true);
        Trace("look.keep", true, "Look saved and worn on the character; the studio now edits it.");
    }

    // The name a new look gets unless the player gives another: "<look> copy" while a look is edited, else LookName.
    private string NewLookName(IReadOnlyList<RecipeLayer> layers)
        => EditedLook is { } edited ? CopyName(edited.Name) : LookName(layers);

    // Named after its top mods, so the Saved looks list says what each look is; RecipeStore dates an unnamed one. The
    // bust size and height mods are a slider's value, not a mod the player picked, so they name nothing, and a body fit
    // is its original, which names the look.
    internal static string LookName(IReadOnlyList<RecipeLayer> layers)
    {
        var picked = layers.Where(layer => layer.Enabled && !SizeBoost.IsAnyLayer(layer)).Select(layer => layer.ModName.Trim()).ToArray();
        var fitOf = BodyFit.FitSources(picked);
        var names = picked.Where((name, index) => fitOf[index] < 0 && name.Length > 0).ToArray();
        return names.Length switch
        {
            0 => string.Empty,
            1 => names[0],
            2 => $"{names[0]} + {names[1]}",
            _ => $"{names[0]} + {names.Length - 1} more",
        };
    }

    // Save as new look while a look is edited: "<look> copy", with the look's name cut so the suffix survives
    // RecipeStore's name limit.
    internal static string CopyName(string lookName)
    {
        const string suffix = " copy";
        var name = lookName.Trim();
        var room = RecipeStore.MaxNameLength - suffix.Length;
        return (name.Length > room ? name[..room].TrimEnd() : name) + suffix;
    }

    private void AdvanceRecipeIo()
    {
        if (pendingRecipeSave is { IsCompleted: true } save)
        {
            pendingRecipeSave = null;
            var afterSave = afterRecipeSave;
            afterRecipeSave = null;
            try
            {
                var recipe = save.GetAwaiter().GetResult();
                if (preview.IsReady)
                    RefreshRecipeHealth();
                afterSave?.Invoke(recipe);
            }
            catch (Exception exception)
            {
                DropCapture(keptLookCapture);
                keptLookCapture = null;
                SetAction("Sorcha could not save the look.", false);
                log.Warning("Sorcha recipe save failed ({Error}).", ErrorPlace.Of(exception));
            }
        }

        if (pendingRecipeIo is not { IsCompleted: true } io)
            return;

        pendingRecipeIo = null;
        try
        {
            io.GetAwaiter().GetResult();
            if (preview.IsReady)
                RefreshRecipeHealth();
            SetAction(recipeStore.Status, true);
        }
        catch (Exception exception)
        {
            SetAction("Sorcha could not update its saved looks.", false);
            log.Warning("Sorcha recipe file operation failed ({Error}).", ErrorPlace.Of(exception));
        }
    }

    private void RefreshRecipeHealth()
    {
        recipeProblems.Clear();
        foreach (var recipe in recipeStore.Recipes)
            recipeProblems[recipe.Id] = preview.MissingParts(recipe).ToArray();
    }

    private bool QueueRecipeIo(Action operation)
    {
        if (RecipeBusy)
        {
            SetAction("Wait for the current save to finish.", false);
            return false;
        }
        pendingRecipeIo = Task.Run(operation);
        return true;
    }

    // The status is read after the action, which sets it.
    private void RunWearAction(Func<bool> action)
    {
        var succeeded = ChangeWorn(action);
        SetAction(wear.Status, succeeded);
    }

    private void TakeOffWornLook()
    {
        EndLookEdit();
        RunWearAction(wear.TakeOff);
    }

    // Wearing or taking off a look in the studio ends the edit of the look worn before (its changes were confirmed
    // dropped, ConfirmDiscard), so the studio then edits the new look as it was saved. A save still waiting for a fit goes
    // with them, or it would save the next look. Keep this look does not: it wears the very look on screen.
    private void EndLookEdit()
    {
        DropPendingKeep();
        if (isOpen && !RestorePreview())
            log.Warning("Sorcha could not fully restore the studio before changing the worn look.");
    }

    // Runs a wear or take-off. Either changes the real character's Glamourer state, which the studio's actor shares, so
    // the studio then starts from that state (GlamourerPreview.AdoptCurrentState) and Exit no longer undoes it, nor
    // does Undo: its steps were taken over the look worn before.
    private bool ChangeWorn(Func<bool> action)
    {
        var changes = wear.NativeChanges;
        var succeeded = action();
        if (isOpen)
        {
            ClearUndo();
            NoteActorChanged();
        }
        if (isOpen && wear.NativeChanges != changes)
            glamourer.AdoptCurrentState();
        return succeeded;
    }

    // /sorcha takeoff: works without opening the studio.
    public void TakeOffWornRecipe()
    {
        if (wear.WornRecipeId is null && !wear.HasUnreadableRecord)
        {
            chatGui.Print("[Sorcha] No look is worn.");
            return;
        }
        EndLookEdit();
        var succeeded = ChangeWorn(wear.TakeOff);
        chatGui.Print($"[Sorcha] {wear.Status}");
        Trace("wear.takeoff", succeeded, succeeded ? "Worn recipe taken off by command." : "Take off failed.");
    }
}
