using System.Diagnostics;

namespace Sorcha;

// The pair tests' copied partners (Partner looks like, SorchaWindow.Partner.cs), once the other-gender partner passed:
// the actor's copy, the actor's copy saved as a partner look the way Saved looks saves the target (QueuePartnerLookSave)
// and picked from the saved looks (deleted at the test's end), then the copy of the player's target when the studio
// opened with one. Each is added the way the
// dropdown adds it and held PairCopyHold while it dances. It must have its look's gender, load every mod file its look
// was copied with (animations aside), still play the emote's loop at the end, stand at the actor's height, and, with the
// actor's gender in the waltz (whose two dancers are one per gender), be served other animation files than the actor:
// the other dancer's part. The saved partner look must also get its picture from the partner (AdvancePartnerLookPicture)
// while its outfit is shown.
internal sealed partial class SorchaWindow
{
    private static readonly TimeSpan PairCopyHold = TimeSpan.FromSeconds(6);
    // How long past the hold the saved look's picture may take to be written and checked (DrawablePictures).
    private static readonly TimeSpan PairPictureWait = TimeSpan.FromSeconds(4);
    private readonly Queue<PartnerLookChoice> pairCopies = new();
    private bool pairCopyDancing;
    // The partner look the test saved, deleted at its end (EndPairTest).
    private string? pairTestLookId;

    private void BeginPairCopies()
    {
        pairCopies.Clear();
        pairCopies.Enqueue(PartnerLookChoice.Actor);
        pairCopies.Enqueue(PartnerLookChoice.Saved);
        if (targetLook is not null)
            pairCopies.Enqueue(PartnerLookChoice.Target);
        AddNextPairCopy();
    }

    private void AddNextPairCopy()
    {
        partnerLookChoice = pairCopies.Dequeue();
        if (partnerLookChoice == PartnerLookChoice.Saved)
        {
            if (brio.Actor is not { } actor || CopyLook(actor, "Sorcha pair test") is not { } copy)
            {
                FailPairTest("The actor's look could not be copied to save it as a partner look.");
                return;
            }
            if (!QueuePartnerLookSave(copy, recipe =>
                {
                    pairTestLookId = partnerSavedLookId = recipe.Id;
                    AddPairCopyPartner();
                }))
            {
                FailPairTest($"The actor's copy could not be saved as a partner look: {actionStatus}");
                return;
            }
            pairTestStep = PairTestStep.SavingCopy;
            return;
        }
        AddPairCopyPartner();
    }

    // Each frame of SavingCopy: the save's afterSave moves the test on, so a save that ended without it failed.
    private void AdvancePairCopySave()
    {
        if (!RecipeBusy)
            FailPairTest($"Saving the actor's copy as a partner look failed: {actionStatus}");
    }

    private void AddPairCopyPartner()
    {
        pairCopyDancing = false;
        pairTestWaitStarted = Stopwatch.GetTimestamp();
        pairTestStep = PairTestStep.WaitingForCopy;
        DrainPairResolves();
        if (!AddPartner(FindPairTestMod()!))
        {
            FailPairTest($"Add partner looking like {partnerLookChoice} failed: {actionStatus}");
            return;
        }
        WatchPartnerResolves();
    }

    // Each frame of WaitingForCopy: true once every copy passed, the last one still on stage.
    private bool AdvancePairCopies()
    {
        if (partnerStage != PartnerStage.Dancing)
        {
            if (partnerMod is null)
                FailPairTest($"The partner looking like {partnerLookChoice} was removed: {actionStatus}");
            else if (Stopwatch.GetElapsedTime(pairTestWaitStarted) > TimeSpan.FromSeconds(10))
                FailPairTest($"The partner looking like {partnerLookChoice} did not start the emote ({partnerStage}, drawn {brio.IsPartnerDrawn()}).");
            return false;
        }
        if (!pairCopyDancing)
        {
            pairCopyDancing = true;
            pairTestWaitStarted = Stopwatch.GetTimestamp();
            return false;
        }
        if (Stopwatch.GetElapsedTime(pairTestWaitStarted) < PairCopyHold)
            return false;
        if (PairPicturePending() && Stopwatch.GetElapsedTime(pairTestWaitStarted) < PairCopyHold + PairPictureWait)
            return false;
        var served = DrainPairResolves();
        StopPairWatch();
        if (CheckCopiedPartner(served) is { } problem)
        {
            FailPairTest(problem);
            return false;
        }
        if (pairCopies.Count == 0)
            return true;
        AddNextPairCopy();
        return false;
    }

    private string? CheckCopiedPartner(List<(string GamePath, string FullPath)> served)
    {
        var label = partnerLookChoice switch
        {
            PartnerLookChoice.Actor => "The actor's copy",
            PartnerLookChoice.Saved => "The saved partner look",
            _ => "The target's copy",
        };
        if (brio.Actor is not { } actor || brio.Partner is not { } partner || partnerLook is not { } look || playingEmote is not { } play)
            return $"{label}, the actor or the emote is gone.";
        var partnerGender = glamourer.ValueOf(partner.ObjectIndex, "Gender");
        if (partnerGender is null || partnerGender != look.Gender)
            return $"{label} has gender {partnerGender}; its look has {look.Gender}.";
        if (preview.CopyLook(partner.ObjectIndex) is not { } partnerServed)
            return $"Penumbra has no files for {label.ToLowerInvariant()}.";
        // A clothed partner does not load the body models a copy adds for under its gear (PartnerLook.BodyModelsUnder). The
        // target is copied dressed in the world, so with the outfit hidden its partner cannot load that gear, and it must
        // load the body under it instead.
        var targetBare = partnerBare && partnerLookChoice == PartnerLookChoice.Target;
        var modFiles = look.Files.Where(file => Path.IsPathRooted(file.Value)).Select(file => file.Key)
            .Where(gamePath => partnerBare ? !targetBare || !gamePath.StartsWith("chara/equipment/", StringComparison.OrdinalIgnoreCase) : !PartnerLook.IsBodyModel(gamePath))
            .ToArray();
        var missing = modFiles.Where(gamePath => !partnerServed.Files.TryGetValue(gamePath, out var file) || !Path.IsPathRooted(file)).ToArray();
        if (missing.Length > 0)
            return $"{label} loads {modFiles.Length - missing.Length} of its look's {modFiles.Length} mod files; missing: {PartnerLook.DescribeKinds(missing)}.";
        var loop = PartnerMotion(play.ModDirectory, play.Emote).Loop;
        if (brio.ReadPartnerStance() is not { } stance || stance.BaseOverride != loop)
            return $"{label} left the emote's loop within {PairCopyHold.TotalSeconds:F0} s ({DescribeStance(brio.ReadPartnerStance())}).";
        var sameGender = look.Gender == glamourer.ValueOf(actor.ObjectIndex, "Gender");
        if (sameGender && pairTestKind == PairTestKind.Waltz
            && !served.Any(resolve => preview.ServedToPreviewActor(resolve.GamePath) is { } actorFile
                && !string.Equals(FullPathOf(actorFile), FullPathOf(resolve.FullPath), StringComparison.OrdinalIgnoreCase)))
            return $"{label} has the actor's gender but was served the actor's own animation files ({served.Count} loads).";
        if (CheckPartnerHeight(label) is { } height)
            return height;
        if (PairPicturePending())
            return $"{label} got no picture from the partner ({(pairTestLookId is { } id && lookPicturesTaken.Contains(id) ? "taken, not written" : "never taken")}).";
        if (partnerLookChoice == PartnerLookChoice.Saved)
            pairTestFindings.Add(partnerBare ? "no partner look picture: the outfit is hidden" : "the partner look's picture was taken from the partner");
        pairTestFindings.Add($"{label.ToLowerInvariant()}: model c{brio.PartnerRaceSexId():D4}, all {modFiles.Length} of its mod files{(partnerBare ? " with the outfit hidden" : string.Empty)}, "
            + $"still on the loop after {PairCopyHold.TotalSeconds:F0} s{(sameGender ? ", dancing the other gender's part" : string.Empty)}");
        return null;
    }

    // The saved partner look, shown clothed, has no readable picture yet. A bare partner takes none by design.
    private bool PairPicturePending()
        => partnerLookChoice == PartnerLookChoice.Saved && !partnerBare && pairTestLookId is { } id
            && drawablePictures.State(recipeStore.PicturePath(id)) != PictureCheck.Allowed;

    private void DeletePairTestLook()
    {
        if (pairTestLookId is not { } id)
            return;
        pairTestLookId = null;
        try
        {
            recipeStore.Delete(id);
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not delete the pair test's partner look ({ErrorType}).", exception.GetType().Name);
        }
    }

    // Animation files Penumbra resolves for the partner on stage now, into pairTestResolves.
    private void WatchPartnerResolves()
    {
        if (brio.Partner is not { } partner)
            return;
        var address = partner.Address;
        pairTestWatch = preview.WatchResolves((gameObject, gamePath, fullPath) =>
        {
            if (gameObject == address && gamePath.EndsWith(".pap", StringComparison.OrdinalIgnoreCase))
                pairTestResolves.Enqueue((gamePath, fullPath));
        });
    }
}
