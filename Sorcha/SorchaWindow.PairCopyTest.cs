using System.Diagnostics;

namespace Sorcha;

// The pair tests' copied partners (Partner looks like, SorchaWindow.Partner.cs), once the other-gender partner passed:
// the actor's copy, the actor's copy saved as a partner look the way Saved looks saves the target (QueuePartnerLookSave)
// and picked from the saved looks (deleted at the test's end), then the copy of the player's target when the studio
// opened with one, shown clothed and then again with the outfit hidden (the shirt icon's per-part setting, flipped back at
// the test's end), where it must wear its body mod's Emperor's New models. Each is added the way the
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
    private readonly Queue<(PartnerLookChoice Choice, bool Bare)> pairCopies = new();
    private bool pairCopyDancing;
    // The part whose outfit setting the test left flipped, flipped back at its end (EndPairTest).
    private string? pairTestFlippedOutfit;
    // The partner look the test saved, deleted at its end (EndPairTest).
    private string? pairTestLookId;

    private void BeginPairCopies()
    {
        pairCopies.Clear();
        pairCopies.Enqueue((PartnerLookChoice.Actor, false));
        pairCopies.Enqueue((PartnerLookChoice.Saved, false));
        if (targetLook is not null)
        {
            pairCopies.Enqueue((PartnerLookChoice.Target, false));
            pairCopies.Enqueue((PartnerLookChoice.Target, true));
        }
        if (pairTestKind == PairTestKind.Duet)
            pairCopies.Enqueue((PartnerLookChoice.Target, false));
        AddNextPairCopy();
    }

    private void AddNextPairCopy()
    {
        (partnerLookChoice, var bare) = pairCopies.Dequeue();
        ShowPairTestOutfit(bare);
        if (IsSharedDuetCopy && !PrepareSharedDuetCopy())
        {
            FailPairTest("The actor's state could not be copied for the shared look.");
            return;
        }
        if (partnerLookChoice == PartnerLookChoice.Saved)
        {
            if (brio.Actor is not { } actor || CopyLook(actor, "Sorcha pair test") is not { } copy)
            {
                FailPairTest("The actor's look could not be copied to save it as a partner look.");
                return;
            }
            if (!QueuePartnerLookSave(copy, null, recipe =>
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

    // Hides or shows the outfit on the current part the way its shirt icon does, so the actor and the partner follow it.
    private void ShowPairTestOutfit(bool bare)
    {
        if (bare == WantsBareBody)
            return;
        settings.FlipOutfit(OutfitPart);
        pairTestFlippedOutfit = pairTestFlippedOutfit is null ? OutfitPart : null;
    }

    private void RestorePairTestOutfit()
    {
        if (pairTestFlippedOutfit is not { } part)
            return;
        pairTestFlippedOutfit = null;
        settings.FlipOutfit(part);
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
        if (FirstPartner is not { Stage: PartnerStage.Dancing })
        {
            if (partnerMod is null)
                FailPairTest($"The partner looking like {partnerLookChoice} was removed: {actionStatus}");
            else if (Stopwatch.GetElapsedTime(pairTestWaitStarted) > TimeSpan.FromSeconds(10))
                FailPairTest($"The partner looking like {partnerLookChoice} did not start the emote ({FirstPartner?.Stage}, drawn {brio.IsPartnerDrawn(FirstPartner?.Character)}).");
            return false;
        }
        if (!pairCopyDancing)
        {
            pairCopyDancing = true;
            if (IsSharedDuetCopy)
                FinishSharedDuetDownload();
            pairTestWaitStarted = Stopwatch.GetTimestamp();
            return false;
        }
        if (Stopwatch.GetElapsedTime(pairTestWaitStarted) < PairCopyHold || IsSharedDuetCopy && (RecipeBusy || SharedDownloadBusy))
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
        if (brio.Actor is not { } actor || FirstPartner is not { Look: { } look } partner || !brio.IsOnStage(partner.Character) || playingEmote is not { } play)
            return $"{label}, the actor or the emote is gone.";
        if (IsSharedDuetCopy && !CheckSharedDuetCopy(partner, look))
            return "The shared download did not update both the dancing partner and its saved look.";
        var partnerBare = partner.Bare;
        var partnerGender = glamourer.ValueOf(partner.ObjectIndex, "Gender");
        if (partnerGender is null || partnerGender != look.Gender)
            return $"{label} has gender {partnerGender}; its look has {look.Gender}.";
        if (preview.CopyLook(partner.ObjectIndex) is not { } partnerServed)
            return $"Penumbra has no files for {label.ToLowerInvariant()}.";
        // A clothed partner does not load the models a copy adds for under its gear (PartnerLook.ModelsUnderGear). The
        // target is copied dressed in the world, so with the outfit hidden its partner cannot load that gear, and it must
        // load the body under it instead. A bare partner loads one race's Emperor's New model per slot, checked apart.
        var targetBare = partnerBare && partnerLookChoice == PartnerLookChoice.Target;
        // The copy records the target's loaded resources. The share adds whole packages, including other races
        // and outfits. Check those redirects against the partner's collection even when this model never loads them.
        var copy = partnerLookChoice == PartnerLookChoice.Target ? studioTarget.Copy ?? look : look;
        if (!ReferenceEquals(copy, look))
        {
            var extra = look.Files.Where(file => !copy.Files.ContainsKey(file.Key) && Path.IsPathRooted(file.Value)).ToArray();
            var unresolved = extra.Where(file => preview.DiskFileServed(partner.ObjectIndex, file.Key) is not { } path
                || !string.Equals(FullPathOf(path), FullPathOf(file.Value), StringComparison.OrdinalIgnoreCase)).Select(file => file.Key).ToArray();
            if (unresolved.Length > 0)
                return $"{label} does not resolve {unresolved.Length} of {extra.Length} additional shared files: {PartnerLook.DescribeKinds(unresolved)}.";
            Trace("test.pair.redirects", true, $"Penumbra resolves all {extra.Length} additional shared files for the partner.");
        }
        var modFiles = copy.Files.Where(file => Path.IsPathRooted(file.Value)).Select(file => file.Key)
            .Where(gamePath => PartnerLook.EmperorsSlot(gamePath) is null)
            .Where(gamePath => partnerBare ? !targetBare || !gamePath.StartsWith("chara/equipment/", StringComparison.OrdinalIgnoreCase) : !PartnerLook.IsModelUnderGear(gamePath))
            .ToArray();
        bool ServedFromDisk(string gamePath) => partnerServed.Files.TryGetValue(gamePath, out var file) && Path.IsPathRooted(file);
        // Checked first: the game's own Emperor's New models use the game's skin materials, so the look's skin files would
        // be missing too.
        var emperorsSlots = look.Files.Where(file => Path.IsPathRooted(file.Value)).Select(file => file.Key)
            .GroupBy(PartnerLook.EmperorsSlot).Where(slot => slot.Key is not null).ToArray();
        var bareMissing = partnerBare ? emperorsSlots.Where(slot => !slot.Any(ServedFromDisk)).Select(slot => slot.Key).ToArray() : [];
        if (bareMissing.Length > 0)
            return $"{label} wears the game's own Emperor's New models in {string.Join(", ", bareMissing)} where its look has the body mod's.";
        // A sync plugin's pair (Lightless) shares only the files its character loads now, so a pair copied dressed may hold
        // none of its body mod's Emperor's New models. Its bare partner then wears the game's, which use the game's skin
        // materials, so the look's skin files are not loaded and are not asked for.
        var bareWithoutBody = targetBare && emperorsSlots.Length == 0;
        var missing = bareWithoutBody ? [] : modFiles.Where(gamePath => !ServedFromDisk(gamePath)).ToArray();
        if (missing.Length > 0)
            return $"{label} loads {modFiles.Length - missing.Length} of its look's {modFiles.Length} mod files{(partnerBare ? $" with the outfit hidden (the body mod's Emperor's New models in {emperorsSlots.Length} slots)" : string.Empty)}; missing: {PartnerLook.DescribeKinds(missing)}.";
        var loop = PartnerMotion(play.ModDirectory, play.Emote).Loop;
        if (brio.ReadPartnerStance(partner.Character) is not { } stance || stance.BaseOverride != loop)
            return $"{label} left the emote's loop within {PairCopyHold.TotalSeconds:F0} s ({DescribeStance(brio.ReadPartnerStance(partner.Character))}).";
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
        var files = bareWithoutBody
            ? "with the outfit hidden, the game's Emperor's New models (its collection shares none of its body mod's)"
            : $"all {modFiles.Length} of its mod files{(partnerBare ? $" with the outfit hidden, the body mod's Emperor's New models in {emperorsSlots.Length} slots" : string.Empty)}";
        pairTestFindings.Add($"{label.ToLowerInvariant()}: model c{brio.PartnerRaceSexId(partner.Character):D4}, {files}, "
            + $"still on the loop after {PairCopyHold.TotalSeconds:F0} s{(sameGender ? ", dancing the other gender's part" : string.Empty)}");
        return null;
    }

    // The saved partner look, shown clothed, has no readable picture yet. A bare partner takes none by design.
    private bool PairPicturePending()
        => partnerLookChoice == PartnerLookChoice.Saved && FirstPartner is { Bare: false } && pairTestLookId is { } id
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
        if (FirstPartner?.Character is not { } partner || !brio.IsOnStage(partner))
            return;
        var address = partner.Address;
        pairTestWatch = preview.WatchResolves((gameObject, gamePath, fullPath) =>
        {
            if (gameObject == address && gamePath.EndsWith(".pap", StringComparison.OrdinalIgnoreCase))
                pairTestResolves.Enqueue((gamePath, fullPath));
        });
    }
}
