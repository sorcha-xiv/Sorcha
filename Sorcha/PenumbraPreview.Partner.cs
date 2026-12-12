using Penumbra.Api.Enums;
using Penumbra.Api.IpcSubscribers;

namespace Sorcha;

// The studio partner's mods (SorchaWindow.Partner.cs): a temporary collection assigned to the partner alone. Penumbra
// refuses mod settings on a temporary collection (its SetTemporaryModSettings looks in the saved collections only,
// CollectionMissing), so the collection holds a temporary mod instead: the animation and timeline files of the mod the
// partner plays from, resolved from its meta.json for the partner's choices (AnimationLayout.Files). That mod may not be
// on the studio actor at all (the other mod of a couple split in two), so nothing is copied from what Penumbra serves
// the actor. Temporary collections start empty and inherit nothing, so the partner shows the game's own models with
// the mod's animations, or a copied character's files and meta under them (PartnerLook), and none of the player's
// collections changes. A pose's partner (DressPosePartner) gets the copied look alone: Brio holds its pose. Brio's clone
// first counts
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
    private readonly GetMetaManipulations getMetaManipulations;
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

    // The files any character is served now and its collection's meta, for PartnerLook; null when Penumbra has none.
    public (Dictionary<string, string> Files, string Meta)? CopyLook(int objectIndex)
        => Guarded<(Dictionary<string, string>, string)?>(
            () => getResourcePaths.Invoke((ushort)objectIndex) is [{ } served]
                ? (PartnerLook.Redirects(served), getMetaManipulations.Invoke(objectIndex))
                : null,
            null, "copy a character's files");

    // CopyLook for the studio's partner: the files a character is served now plus the body models under its gear that its
    // own collection serves (PartnerLook.BodyModelsUnder), so a partner in the copy shows that body with its outfit hidden.
    // Penumbra answers without loading anything; a model its collection does not change is left to the game.
    public (Dictionary<string, string> Files, string Meta)? CopyCharacter(int objectIndex)
    {
        if (CopyLook(objectIndex) is not { } copied)
            return null;
        Guarded(() =>
        {
            foreach (var model in PartnerLook.BodyModelsUnder(copied.Files.Keys))
                if (!copied.Files.ContainsKey(model) && resolveGameObjectPath.Invoke(model, objectIndex) is { Length: > 0 } file
                    && (Path.IsPathRooted(file) ? file : file.Replace('\\', '/')) is var served
                    && !string.Equals(served, model, StringComparison.OrdinalIgnoreCase))
                    copied.Files[model] = served;
            return true;
        }, false, "ask for a character's body under its gear");
        return copied;
    }

    // How many animation files the partner got from the mod, or 0 when Penumbra refused or the choices give none (options
    // that change no animation, or a part of Off). choices: option group -> enabled options; others take their defaults.
    // look: a copied character's files and meta, under the mod's animations. otherGendersPart: the partner has the actor's
    // gender, so it gets the other gender's animations (AnimationLayout.OtherGendersPart). Redraws the partner.
    public int DressPartner(int partnerIndex, ModChoice mod, IReadOnlyDictionary<string, string[]> choices, PartnerLook? look, bool otherGendersPart)
        => Guarded(() =>
        {
            ReleasePartner();
            var files = FilesOf(mod);
            var animations = FolderOf(mod.Directory) is { } folder
                ? files.Layout.Files(choices, files.Defaults, folder)
                : new Dictionary<string, string>(StringComparer.Ordinal);
            if (animations.Count == 0)
            {
                log.Warning("The partner's choices give it none of the mod's animation files.");
                return 0;
            }
            if (otherGendersPart)
                animations = AnimationLayout.OtherGendersPart(animations);
            return GivePartner(partnerIndex, animations, look) ? animations.Count : 0;
        }, 0, "give the partner its mod");

    // A pose's partner: its own collection with a copied character's files and meta, or empty for the game's own models.
    // False when Penumbra refused. Redraws the partner.
    public bool DressPosePartner(int partnerIndex, PartnerLook? look)
        => Guarded(() =>
        {
            ReleasePartner();
            return GivePartner(partnerIndex, new Dictionary<string, string>(StringComparer.Ordinal), look);
        }, false, "give the partner its own collection");

    // The partner's collection with the animations over the look's files; nothing is added when both are empty.
    private bool GivePartner(int partnerIndex, IReadOnlyDictionary<string, string> animations, PartnerLook? look)
    {
        var redirects = new Dictionary<string, string>(look?.Files ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
        foreach (var (gamePath, file) in animations)
            redirects[gamePath] = file;
        var meta = look?.Meta ?? string.Empty;
        if (createTemporaryCollection.Invoke(PartnerIdentity, PartnerCollectionName, out var collection) != PenumbraApiEc.Success)
            return false;
        partnerCollection = collection;
        var assigned = assignTemporaryCollection.Invoke(collection, partnerIndex, forceAssignment: true);
        var added = redirects.Count == 0 && meta.Length == 0 ? PenumbraApiEc.Success
            : addTemporaryMod.Invoke(PartnerCollectionName, collection, redirects, meta, 0);
        if (assigned != PenumbraApiEc.Success || added != PenumbraApiEc.Success)
        {
            log.Warning("Penumbra refused the partner's collection (assign {Assigned}, files {Added}).", assigned, added);
            ReleasePartner();
            return false;
        }
        redrawObject.Invoke(partnerIndex, RedrawType.Redraw);
        return true;
    }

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
