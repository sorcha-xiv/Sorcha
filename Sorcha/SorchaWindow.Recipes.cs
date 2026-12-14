using Dalamud.Interface.Textures.TextureWraps;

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
    // About 5 s: a keep whose actor never settles (Glamourer refused to show the outfit, the model stays hidden) saves
    // what is loaded then, with no picture.
    private const ulong KeepLookLimitFrames = 300;

    // A Keep this look click waiting for the actor to settle (AdvanceKeepLook): Over is the look to save over, or null for
    // a new look named Name (null for NewLookName); Since is when its current step began. Clothed holds the files
    // recorded with the outfit shown, and the picture taken then, once the keep moves on to the outfit hidden.
    private sealed record PendingKeep(AppearanceRecipe? Over, string? Name, ulong Since, LookFiles? Clothed = null, Task<IDalamudTextureWrap>? Capture = null);

    private PendingKeep? pendingKeep;

    private bool RecipeBusy => pendingKeep is not null || pendingRecipeSave is not null || pendingRecipeIo is not null;

    // over: the saved look to save over (Save to <look>), or null for a new look named name. The files a look keeps for the studio's
    // partner are the ones Penumbra serves the actor, and only what is loaded is served: right after a change the look's
    // mods may not be loaded yet, with the outfit hidden its gear mods load none, and with it shown the body under it
    // loads none (a body mod's models). So the keep waits until the actor has settled with its outfit shown
    // (WantsBareBody is false meanwhile), records those files and takes the look's picture
    // (SorchaWindow.LookPictures.cs), then hides the outfit, waits again and adds the bare body's files, so a partner in
    // the look is right either way. The look itself always keeps its outfit (GlamourerPreview.WithLookGear). All of it
    // happens behind the black cover (keepCoverFrame), which lifts once the worn look has settled (AdvanceKeepCover).
    private void QueueKeepLook(AppearanceRecipe? over, string? name = null)
    {
        if (RecipeBusy)
        {
            SetAction("Wait for the current save to finish.", false);
            return;
        }
        pendingKeep = new PendingKeep(over, name, pluginInterface.UiBuilder.FrameCount);
        keepCoverFrame = pendingKeep.Since;
        keepCoverLiftFrame = 0;
    }

    // Each studio frame: moves a waiting keep on once the actor has settled, or at KeepLookLimitFrames for each step.
    private void AdvanceKeepLook()
    {
        if (pendingKeep is not { } keep)
            return;
        var frame = pluginInterface.UiBuilder.FrameCount;
        if (keep.Clothed is null)
        {
            if (!LookFrameSettled && frame < keep.Since + KeepLookLimitFrames)
                return;
            var capture = CaptureLookFrame();
            if (CopyActorFiles() is { } clothed && glamourer.CanBare)
            {
                pendingKeep = keep with { Since = frame, Clothed = clothed, Capture = capture };
                return;
            }
            pendingKeep = null;
            SaveKeptLook(keep, null, capture);
            return;
        }
        if (!(glamourer.IsBare && ActorSettled) && frame < keep.Since + KeepLookLimitFrames)
            return;
        pendingKeep = null;
        SaveKeptLook(keep, PartnerLook.Merge(keep.Clothed, glamourer.IsBare ? CopyActorFiles() : null), keep.Capture);
    }

    private void DropPendingKeep()
    {
        DropCapture(pendingKeep?.Capture);
        pendingKeep = null;
    }

    private void SaveKeptLook(PendingKeep keep, LookFiles? partner, Task<IDalamudTextureWrap>? capture)
    {
        if (QueueLookSave(KeepSavedLook, keep.Over, partner, keep.Name))
            keptLookCapture = capture;
        else
        {
            DropCapture(capture);
            keepCoverFrame = 0;
        }
    }

    // What Penumbra serves the actor now, so the look can also dress the studio's partner (PartnerLook.Saved).
    private LookFiles? CopyActorFiles()
        => brio.Actor is { } actor && preview.CopyLook(actor.ObjectIndex) is { } copied ? new LookFiles(copied.Files, copied.Meta) : null;

    // Captures the studio's look and saves it in the background, as a new look or over the given one; AdvanceRecipeIo
    // hands the saved recipe to afterSave. Keep this look wears it; the recipe test only checks it, so it never shows on
    // the real character. A new look needs a change, except while a look is edited, where it copies that look; saving over
    // a look needs one too, unless it lacks the partner's body (PartnerLook.LacksBody). partner: the files the look keeps
    // for the partner, or null for what the actor is served now. name: a new look's name, or null for NewLookName.
    private bool QueueLookSave(Action<AppearanceRecipe> afterSave, AppearanceRecipe? over = null, LookFiles? partner = null, string? name = null)
    {
        if (RecipeBusy)
        {
            SetAction("Wait for the current save to finish.", false);
            return false;
        }
        if (!HasLookToKeep && (over is null ? EditedLook is null : !PartnerLook.LacksBody(over)))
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
        drawablePictures.Forget(recipeStore.PicturePath(recipe.Id));
        SaveLookPicture(keptLookCapture, recipe.Id);
        keptLookCapture = null;
        ForgetDraft();
        if (closeRequested)
            return;
        if (!ChangeWorn(() => wear.Wear(recipe)))
        {
            // The save itself succeeded; without this the player keeps clicking Keep this look and saves it again.
            SetAction($"{wear.Status} Your look is saved: wear it from Saved looks.", false);
            OfferCollection(recipe, kept: true);
            keepCoverFrame = 0;
            return;
        }
        SetAction(string.Empty, true);
        Trace("look.keep", true, "Look saved and worn on the character; the studio now edits it.");
    }

    // The name a new look gets unless the player gives another: "<look> copy" while a look is edited, else LookName.
    private string NewLookName(IReadOnlyList<RecipeLayer> layers)
        => EditedLook is { } edited ? CopyName(edited.Name) : LookName(layers);

    // Named after its top mods, so the Saved looks list says what each look is; RecipeStore dates an unnamed one. The
    // bust size and height mods are a slider's value, not a mod the player picked, so they name nothing.
    internal static string LookName(IReadOnlyList<RecipeLayer> layers)
    {
        var names = layers.Where(layer => layer.Enabled && !SizeBoost.IsAnyLayer(layer)).Select(layer => layer.ModName.Trim()).Where(name => name.Length > 0).ToArray();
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
                keepCoverFrame = 0;
                SetAction("Sorcha could not save the look.", false);
                log.Warning("Sorcha recipe save failed ({ErrorType}).", exception.GetType().Name);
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
            log.Warning("Sorcha recipe file operation failed ({ErrorType}).", exception.GetType().Name);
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

    private void RunWearAction(Func<bool> action)
        => SetAction(wear.Status, ChangeWorn(action));

    private void TakeOffWornLook()
    {
        EndLookEdit();
        RunWearAction(wear.TakeOff);
    }

    // Wearing or taking off a look in the studio ends the edit of the look worn before (its changes were confirmed
    // dropped, ConfirmDiscard), so the studio then edits the new look as it was saved. Keep this look does not: it wears
    // the very look on screen.
    private void EndLookEdit()
    {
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
            // The new look's mods are not the player's new previews: they stay folded in Current appearance.
            FoldAllParts();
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
