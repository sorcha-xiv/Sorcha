using Penumbra.Api.Enums;
using Penumbra.Api.IpcSubscribers;

namespace Sorcha;

// The studio partner's mods (SorchaWindow.Partner.cs): a temporary collection assigned to the partner alone. Penumbra
// refuses mod settings on a temporary collection (its SetTemporaryModSettings looks in the saved collections only,
// CollectionMissing), so the collection holds a temporary mod instead: the animation and timeline files of the mod the
// partner plays from, resolved from its meta.json for the partner's choices (AnimationLayout.Files). That mod may not be
// on the studio actor at all (the other mod of a couple split in two), so nothing is copied from what Penumbra serves
// the actor. Temporary collections start empty and inherit nothing, so the partner shows the game's own models with
// the mod's animations, and none of the player's collections changes. Brio's clone first counts
// as a copy of the player in Penumbra's cutscene table (the copy's parent); a copy resolves to its parent's collection
// and Glamourer identity, so the partner is cut loose from it (parent -1) before anything is assigned. Release deletes
// the collection, which also ends its assignment.
internal sealed partial class PenumbraPreview
{
    private const string PartnerIdentity = "Sorcha";
    private const string PartnerCollectionName = "Sorcha partner";

    private readonly CreateTemporaryCollection createTemporaryCollection;
    private readonly AddTemporaryMod addTemporaryMod;
    private readonly AssignTemporaryCollection assignTemporaryCollection;
    private readonly DeleteTemporaryCollection deleteTemporaryCollection;
    private readonly GetCutsceneParentIndex getCutsceneParent;
    private readonly SetCutsceneParentIndex setCutsceneParent;
    private Guid? partnerCollection;

    // The cutscene parent Penumbra had for the partner before Sorcha cut it loose (-1 for none), for the pair test's trace.
    public int PartnerParentBefore { get; private set; } = -1;

    // Cuts the partner loose from the player in Penumbra's cutscene table. False when Penumbra refused.
    public bool DetachPartner(int partnerIndex)
        => Guarded(() =>
        {
            PartnerParentBefore = getCutsceneParent.Invoke(partnerIndex);
            if (PartnerParentBefore == -1)
                return true;
            var result = setCutsceneParent.Invoke(partnerIndex, -1);
            if (result != PenumbraApiEc.Success)
                log.Warning("Penumbra kept the partner's cutscene parent ({Result}).", result);
            return result == PenumbraApiEc.Success;
        }, false, "detach the partner from the player");

    // How many animation files the partner got from the mod, or 0 when Penumbra refused or the choices give none (options
    // that change no animation, or a part of Off). choices: option group -> enabled options; others take their defaults.
    // Redraws the partner.
    public int DressPartner(int partnerIndex, ModChoice mod, IReadOnlyDictionary<string, string[]> choices)
        => Guarded(() =>
        {
            ReleasePartner();
            var files = FilesOf(mod);
            var redirects = FolderOf(mod.Directory) is { } folder
                ? files.Layout.Files(choices, files.Defaults, folder)
                : new Dictionary<string, string>(StringComparer.Ordinal);
            if (redirects.Count == 0)
            {
                log.Warning("The partner's choices give it none of the mod's animation files.");
                return 0;
            }
            if (createTemporaryCollection.Invoke(PartnerIdentity, PartnerCollectionName, out var collection) != PenumbraApiEc.Success)
                return 0;
            partnerCollection = collection;
            var assigned = assignTemporaryCollection.Invoke(collection, partnerIndex, forceAssignment: true);
            var added = addTemporaryMod.Invoke(PartnerCollectionName, collection, redirects, string.Empty, 0);
            if (assigned != PenumbraApiEc.Success || added != PenumbraApiEc.Success)
            {
                log.Warning("Penumbra refused the partner's collection (assign {Assigned}, files {Added}).", assigned, added);
                ReleasePartner();
                return 0;
            }
            redrawObject.Invoke(partnerIndex, RedrawType.Redraw);
            return redirects.Count;
        }, 0, "give the partner its mod");

    // Deletes the partner's collection; true when none is left.
    public bool ReleasePartner()
    {
        if (partnerCollection is not { } collection)
            return true;
        var deleted = Guarded(() => deleteTemporaryCollection.Invoke(collection) is PenumbraApiEc.Success or PenumbraApiEc.CollectionMissing,
            false, "delete the partner's collection");
        if (deleted)
            partnerCollection = null;
        return deleted;
    }

    // Test support: whether the partner resolves to its own collection and the actor still to its own.
    public (bool PartnerOwn, bool ActorKept) PartnerCollections(int partnerIndex, int actorIndex)
        => Guarded(() =>
        {
            var (_, _, partnerSees) = getCollectionForObject.Invoke(partnerIndex);
            var (valid, _, actorSees) = getCollectionForObject.Invoke(actorIndex);
            return (partnerSees.Id == partnerCollection, valid && actorSees.Id == activeCollectionId);
        }, (false, false), "read the partner's collection");
}
