namespace Sorcha;

// The unsaved look: the look in progress kept on disk (RecipeStore.Draft.cs), so a game crash, a plugin reload or GPose
// ending under the studio does not lose it. A change is saved once the actor has gone DraftDelayFrames without another
// (a slider drag saves once), and an undo back to the look the studio started from deletes it, as do Keep this look and
// leaving on purpose (Exit, or Discard when it asks). The next session offers it in the footer, only while the look worn
// when it was saved is still worn, so Save to never lands on another look. Restoring is always the player's click: a
// look whose mods crashed the game would crash it again on every open. While the offer waits, nothing is saved over it.
internal sealed partial class SorchaWindow
{
    // About 1 s.
    private const ulong DraftDelayFrames = 60;

    // The draft on disk: read at load, then kept in step with each queued write and delete.
    private LookDraft? savedDraft;
    // The session opened with a draft the player has not answered yet.
    private bool draftOffered;
    // The actor change (actorChangedFrame) the draft was last saved or dropped for.
    private ulong draftSavedFor;
    // Draft writes and deletes, in order, off the framework thread.
    private Task draftIo = Task.CompletedTask;

    private LookDraft? DraftOffer
        => draftOffered && savedDraft is { } draft && draft.EditedLookId == wear.WornRecipeId ? draft : null;

    private void LoadDraft()
    {
        try
        {
            savedDraft = recipeStore.ReadDraft();
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not read its unsaved look ({ErrorType}).", exception.GetType().Name);
        }
    }

    // Open: a draft left by the last session is offered; only a change from here on saves a new one.
    private void BeginDraft()
    {
        draftOffered = savedDraft is not null;
        draftSavedFor = actorChangedFrame;
    }

    // Tests never save one, so a test's look is never offered to the player (CanStartTest refuses while a draft exists).
    private void AdvanceDraft()
    {
        if (draftSavedFor == actorChangedFrame || pluginInterface.UiBuilder.FrameCount < actorChangedFrame + DraftDelayFrames
            || !CanEdit || IsTestRunning || DraftOffer is not null)
            return;
        SaveDraft();
    }

    private void SaveDraft()
    {
        draftSavedFor = actorChangedFrame;
        if (!HasLookToKeep)
        {
            ForgetDraft();
            return;
        }
        if (!glamourer.TryCaptureState(out var state))
            return;
        var draft = new LookDraft(state, preview.ActiveLayers.ToArray(), butt.Shown, wear.WornRecipeId);
        savedDraft = draft;
        draftOffered = false;
        QueueDraftIo(() => recipeStore.SaveDraft(draft));
    }

    // The look in progress was kept or dropped on purpose. A draft still waiting for an answer stays for the next session.
    private void ForgetDraft()
    {
        draftSavedFor = actorChangedFrame;
        if (savedDraft is null || DraftOffer is not null)
            return;
        savedDraft = null;
        draftOffered = false;
        QueueDraftIo(recipeStore.DeleteDraft);
    }

    private void QueueDraftIo(Action operation)
        => draftIo = draftIo.ContinueWith(_ =>
        {
            try
            {
                operation();
            }
            catch (Exception exception)
            {
                log.Warning("Sorcha could not update its unsaved look ({ErrorType}).", exception.GetType().Name);
            }
        }, TaskScheduler.Default);

    // The footer's Restore, one undo step. Mods deleted since are left out and named as missing, never replaced.
    private bool RestoreDraft()
    {
        if (DraftOffer is not { } draft)
            return false;
        var layers = draft.Layers.Where(layer => FindInstalled(layer.ModDirectory) is not null).ToArray();
        var restored = RunPreview(
            () => glamourer.ApplySavedState(draft.GlamourerState) && preview.ApplyLayers(layers, brio.Actor)
                && (draft.ButtPercent == butt.Shown || brio.Actor is { } actor && butt.Preview(actor, draft.ButtPercent)),
            () => "Sorcha could not restore your unsaved look.");
        // A failed restore was rolled back; the offer stays so the player can retry or discard it.
        draftOffered = !restored;
        var missing = draft.Layers.Length - layers.Length;
        if (restored && missing > 0)
            SetAction(missing == 1 ? "One mod of your unsaved look is no longer installed."
                : $"{missing} mods of your unsaved look are no longer installed.", false);
        Trace("look.draft-restore", restored, restored ? $"Unsaved look restored; {missing} mod(s) missing." : "Unsaved look not restored.");
        return restored;
    }

    private void DiscardDraft()
    {
        draftOffered = false;
        ForgetDraft();
    }

    // In place of the footer's buttons until answered, like the discard question.
    private void DrawDraftPrompt()
    {
        switch (DrawFooterQuestion("Restore your unsaved look?", "Discard", "Restore", CanEdit))
        {
            case true:
                RestoreDraft();
                break;
            case false:
                DiscardDraft();
                break;
        }
    }
}
