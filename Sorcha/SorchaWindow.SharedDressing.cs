namespace Sorcha;

// The sender's options on the partner: the target's copied look (targetLook) gets the files its shared look's installed
// mods give for the sender's options (PenumbraPreview.SharedLookFiles, PartnerLook.WithShared), so a partner in it shows
// what the sender's game would, the body under the outfit included, and a look saved from it keeps them. Resolved off the
// frame thread each time the share's plan is made again: at the studio's open, and when Penumbra's mod list changes, as
// after a shared download. A finished queue updates the target copy saved this session and partners wearing it, and a
// saved look's own share picked later (SharedTarget.ForSaved) updates that look the same way, adding to its files.
internal sealed partial class SorchaWindow
{
    // Each install replaces the library twice, first by name and then with page IDs. Resolve the final list
    // once, discarding any earlier result that finished while the queue was running.
    private void AdvanceSharedDressing()
    {
        var refresh = pendingSharedRefresh is not null;
        var target = pendingSharedRefresh ?? studioTarget;
        var onStage = isOpen && !closeRequested;
        var current = onStage && ReferenceEquals(target, studioTarget);
        // Do not consume an early dressing result while this copy waits for the previous download.
        if (refresh ? RecipeBusy : sharedRequests.Count > 0)
            return;
        // Once the studio has left this target, only its saved copy still needs the files.
        if (!current && (!refresh || target.SavedLookId is null))
        {
            pendingSharedRefresh = null;
            return;
        }
        if (ReferenceEquals(target, sharedDownload?.Target) || target.Copy is not { } copy
            || target.Dressing is { IsCompleted: false } || preview.ReadingModFiles)
            return;
        if (!preview.IsReady || target.PlanFor(preview.Mods) is not { } plan)
        {
            if (refresh)
            {
                pendingSharedRefresh = null;
                Trace("shared.dress", false, "The library was unavailable after the download.");
            }
            return;
        }
        if (!ReferenceEquals(plan, target.DressedPlan))
        {
            target.DressedPlan = plan;
            var mods = plan.Steps.Where(step => step.Route == SharedModRoute.Installed).Select(step => (step.Key, step.Mod)).ToArray();
            target.Dressing = Task.Run(() => preview.SharedLookFiles(mods));
            return;
        }
        // A request can find everything installed and this plan already applied.
        pendingSharedRefresh = null;
        if (target.Dressing is not { } dressing)
            return;
        target.Dressing = null;
        if (!dressing.IsCompletedSuccessfully)
        {
            Trace("shared.dress", false, $"The target's shared options could not be read ({dressing.Exception?.GetBaseException().GetType().Name}).");
            if (refresh && current)
                SetAction("Sorcha could not read the shared options to update the partner.", false);
            return;
        }
        var (files, unknown) = dressing.Result;
        var look = copy.WithShared(target.WithKept(files));
        if (current)
            targetLook = look;
        Trace("shared.dress", true, $"The target's look gets {files.Count} files from its share's {plan.Installed} installed mods"
            + (unknown > 0 ? $"; {unknown} of its options are not in this library's copies." : "."));
        if (!refresh)
            return;
        RefreshSavedTarget(target, look);
        if (onStage)
            RefreshSharedPartners(target, look);
    }

    private void RefreshSharedPartners(SharedTarget target, PartnerLook look)
    {
        foreach (var partner in cast)
        {
            var savedTarget = partner.LookChoice == PartnerLookChoice.Saved && target.MatchesSaved(partner.SavedLookId);
            var liveTarget = partner.LookChoice == PartnerLookChoice.Target && ReferenceEquals(target, studioTarget);
            if ((!liveTarget && !savedTarget) || partner.Look is not { } previous
                || look.HasSameFiles(previous.Files) || !brio.IsOnStage(partner.Character))
                continue;
            var updated = previous with { Files = look.Files };
            if (!preview.RefreshPartner(partner.ObjectIndex, previous, updated))
            {
                SetAction("Penumbra could not update the partner's shared look.", false);
                continue;
            }
            partner.Look = updated;
            // The dance runs on the character through a redraw. A pose lives on the rebuilt skeleton, so reapply
            // its chosen file. A partner still arriving waits for the new model before continuing its current stage.
            if (partner.Stage != PartnerStage.Dancing)
                EnterPartnerStage(partner, partner.Stage);
            else if (partnerPose is not null)
                EnterPartnerStage(partner, PartnerStage.Dressing);
            Trace("shared.refresh", true, $"Updated partner {PartnerNumber(partner)} in place.");
        }
    }
}
