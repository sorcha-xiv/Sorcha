using Penumbra.Api.Enums;
using Penumbra.Api.IpcSubscribers;

namespace Sorcha;

// The studio partners' mods (SorchaWindow.Partner.cs): a temporary collection for each partner, assigned to it alone and
// kept by its object index. Penumbra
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
// a partner's collection, which also ends its assignment.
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
    // Keep the exact animation choices at spawn, even if the next partner's choices change during a download.
    private sealed record PartnerCollection(Guid Id, IReadOnlyDictionary<string, string> Animations);
    private readonly Dictionary<int, PartnerCollection> partnerCollections = [];
    private readonly PartnerAnimations partnerAnimations;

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

    // CopyLook for the studio's partner: the files a character is served now plus the models under its gear that its own
    // collection serves (PartnerLook.ModelsUnderGear), so a partner in the copy shows that body with its outfit hidden.
    // Penumbra answers without loading anything; a model its collection does not change is left to the game.
    public (Dictionary<string, string> Files, string Meta)? CopyCharacter(int objectIndex)
    {
        if (CopyLook(objectIndex) is not { } copied)
            return null;
        Guarded(() =>
        {
            foreach (var model in PartnerLook.ModelsUnderGear(copied.Files.Keys))
                if (!copied.Files.ContainsKey(model) && resolveGameObjectPath.Invoke(model, objectIndex) is { Length: > 0 } file
                    && (Path.IsPathRooted(file) ? file : file.Replace('\\', '/')) is var served
                    && !string.Equals(served, model, StringComparison.OrdinalIgnoreCase))
                    copied.Files[model] = served;
            return true;
        }, false, "ask for a character's body under its gear");
        return copied;
    }

    // A shared look's installed mods as files (game path -> a file in the mod's folder, or a swapped game file), since
    // their settings cannot go on a temporary collection: each mod's look files for the sender's options
    // (AnimationLayout.ReadLook; a group the sender sent no choice for takes this copy's defaults), the higher priority
    // winning where two serve one path, as in the sender's collection, and a tie keeping the share's order. Unknown counts
    // the sender's options this library's copies lack. Reads each mod's meta.json, so it runs off the frame thread.
    public (Dictionary<string, string> Files, int Unknown) SharedLookFiles(IEnumerable<(string Directory, SharedMod Mod)> mods)
    {
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var unknown = 0;
        foreach (var (directory, mod) in mods.OrderByDescending(mod => mod.Mod.Priority))
        {
            if (FolderOf(directory) is not { } folder)
                continue;
            var layout = ReshapedModels.ReadLook(folder);
            unknown += layout.UnknownChoices(mod.Options);
            foreach (var (gamePath, file) in layout.Files(mod.Options, FilesOf(directory).Defaults, folder))
                files.TryAdd(gamePath, file);
        }
        return (files, unknown);
    }

    // How many animation files the partner got from the mod, or 0 when Penumbra refused or the choices give none (options
    // that change no animation, or a part of Off). choices: option group -> enabled options; others take their defaults.
    // look: a copied character's files and meta, under the mod's animations. otherGendersPart: the partner has the actor's
    // gender, so it gets the other gender's animations (AnimationLayout.OtherGendersPart). A race the mod leaves out
    // gets another's animation when its body takes it (AnimationLayout.ForEveryRace). Redraws the partner.
    public int DressPartner(int partnerIndex, ModChoice mod, IReadOnlyDictionary<string, string[]> choices, PartnerLook? look, bool otherGendersPart)
        => Guarded(() =>
        {
            ReleasePartner(partnerIndex);
            var files = FilesOf(mod);
            var animations = FolderOf(mod.Directory) is { } folder
                ? files.Layout.Files(choices, files.Defaults, folder)
                : new Dictionary<string, string>(StringComparer.Ordinal);
            // The partner can take a mod or an option the actor does not wear, so CrashingMod has not covered it.
            foreach (var path in animations.Where(animation => files.CrashingFiles?.Contains(animation.Value) == true).Select(animation => animation.Key).ToArray())
                animations.Remove(path);
            if (animations.Count == 0)
            {
                log.Warning("The partner's choices give it none of the mod's animation files.");
                return 0;
            }
            if (otherGendersPart)
                animations = AnimationLayout.OtherGendersPart(animations);
            animations = AnimationLayout.ForEveryRace(animations, partnerAnimations.Fits, partnerAnimations.Fitted);
            return GivePartner(partnerIndex, animations, look) ? animations.Count : 0;
        }, 0, "give the partner its mod");

    // The bodies the mod's loop is made for when the partner's own cannot take it, so it plays the game's; null when it
    // plays the mod's or the mod does not change that loop. gameRace: the race whose file the game plays the loop from for
    // the partner (1 to 18).
    public string? PartnerLoopMadeFor(int partnerIndex, int race, int gameRace, string loopKey)
    {
        if (!partnerCollections.TryGetValue(partnerIndex, out var collection)
            || AnimationLayout.LoopFiles(collection.Animations, loopKey) is not { Count: > 0 } loops || loops.ContainsKey(race) || loops.ContainsKey(gameRace))
            return null;
        var bodies = loops.Values.Distinct(StringComparer.OrdinalIgnoreCase).Select(partnerAnimations.MadeFor).OfType<int>().Distinct().Order().Select(AnimationSkeletons.Body).ToArray();
        return bodies.Length > 0 ? string.Join(" or ", bodies) : null;
    }

    // A pose's partner: its own collection with a copied character's files and meta, or empty for the game's own models.
    // False when Penumbra refused. Redraws the partner.
    public bool DressPosePartner(int partnerIndex, PartnerLook? look)
        => Guarded(() =>
        {
            ReleasePartner(partnerIndex);
            return GivePartner(partnerIndex, new Dictionary<string, string>(StringComparer.Ordinal), look);
        }, false, "give the partner its own collection");

    // The partner's collection with the animations over the look's files; nothing is added when both are empty.
    private bool GivePartner(int partnerIndex, IReadOnlyDictionary<string, string> animations, PartnerLook? look)
    {
        if (createTemporaryCollection.Invoke(PartnerIdentity, PartnerCollectionName, out var id) != PenumbraApiEc.Success)
            return false;
        var collection = new PartnerCollection(id, animations);
        partnerCollections[partnerIndex] = collection;
        var assigned = assignTemporaryCollection.Invoke(id, partnerIndex, forceAssignment: true);
        var added = animations.Count == 0 && look is null or { Files.Count: 0, Meta.Length: 0 }
            ? PenumbraApiEc.Success : SetPartnerFiles(collection, look);
        if (assigned != PenumbraApiEc.Success || added != PenumbraApiEc.Success)
        {
            log.Warning("Penumbra refused the partner's collection (assign {Assigned}, files {Added}).", assigned, added);
            ReleasePartner(partnerIndex);
            return false;
        }
        redrawObject.Invoke(partnerIndex, RedrawType.Redraw);
        return true;
    }

    // Penumbra replaces the temporary mod with the same tag and priority after validating its files. Keep the
    // collection assigned throughout so a refused update leaves the partner wearing its previous look.
    private PenumbraApiEc SetPartnerFiles(PartnerCollection collection, PartnerLook? look)
    {
        var redirects = new Dictionary<string, string>(collection.Animations, StringComparer.OrdinalIgnoreCase);
        if (look is not null)
            foreach (var (gamePath, file) in look.Files)
                redirects.TryAdd(gamePath, file);
        return addTemporaryMod.Invoke(PartnerCollectionName, collection.Id, redirects, look?.Meta ?? string.Empty, 0);
    }

    public bool RefreshPartner(int partnerIndex, PartnerLook previous, PartnerLook look)
        => Guarded(() =>
        {
            if (!partnerCollections.TryGetValue(partnerIndex, out var collection) || SetPartnerFiles(collection, look) != PenumbraApiEc.Success)
                return false;
            try
            {
                redrawObject.Invoke(partnerIndex, RedrawType.Redraw);
                return true;
            }
            catch
            {
                if (SetPartnerFiles(collection, previous) != PenumbraApiEc.Success)
                    log.Warning("Penumbra could not restore the partner's files after a failed redraw.");
                throw;
            }
        }, false, "refresh the partner's shared look");

    // Deletes the partner's collection; true when none is left.
    public bool ReleasePartner(int partnerIndex)
    {
        if (!partnerCollections.TryGetValue(partnerIndex, out var collection))
            return true;
        var deleted = Guarded(() => deleteTemporaryCollection.Invoke(collection.Id) is PenumbraApiEc.Success or PenumbraApiEc.CollectionMissing,
            false, "delete the partner's collection");
        if (deleted)
            partnerCollections.Remove(partnerIndex);
        return deleted;
    }

    // Every partner's collection, for the studio's cleanup; true when none is left.
    public bool ReleasePartners()
    {
        var released = true;
        foreach (var partnerIndex in partnerCollections.Keys.ToArray())
            released &= ReleasePartner(partnerIndex);
        if (released)
            partnerAnimations.Clear();
        return released;
    }

    // Test support: whether a file served to the partner is a copy fitted to its body.
    public bool IsFittedAnimation(string path) => partnerAnimations.IsCopy(path);

    // Test support: whether the partner resolves to its own collection and the actor still to its own.
    public (bool PartnerOwn, bool ActorKept) PartnerCollections(int partnerIndex, int actorIndex)
        => Guarded(() =>
        {
            var (_, _, partnerSees) = getCollectionForObject.Invoke(partnerIndex);
            var (valid, _, actorSees) = getCollectionForObject.Invoke(actorIndex);
            return (partnerCollections.TryGetValue(partnerIndex, out var own) && partnerSees.Id == own.Id, valid && actorSees.Id == activeCollectionId);
        }, (false, false), "read the partner's collection");
}
