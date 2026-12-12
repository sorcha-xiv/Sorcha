using Penumbra.Api.Enums;
using Penumbra.Api.IpcSubscribers;

namespace Sorcha;

// When the player's character shares its collection with other players and NPCs (a fresh Penumbra has only the Base
// collection), PlayerCollection refuses to wear a look there. This part says how to fix that and, when exactly one other
// collection could be the character's own, offers it: the studio shows one button (SorchaWindow.CollectionOffer.cs),
// and only that click changes Penumbra's saved setup, by assigning the collection to Your Character. Sorcha never
// picks among several collections and never creates one: Penumbra's API creates only temporary collections, which
// start empty (the character would lose its other mods) and vanish at a restart. With none or several, the studio's
// button opens Penumbra on its Collections tab instead, where the player follows the steps in Status.
// Collection names can hold character names, so they are drawn on the button only, never put in Status or the log.
internal sealed partial class PenumbraPreview
{
    private readonly GetCollections getCollections;
    private readonly SetCollection setCollection;
    private readonly OpenMainWindow openMainWindow;

    // Offer is the one collection that could be the character's own, or null when there are none or several.
    internal sealed record CollectionRefusal((Guid Id, string Name)? Offer);

    // Set when the last PlayerCollection call refused a shared collection; null otherwise.
    public CollectionRefusal? SharedCollectionRefusal { get; private set; }

    private const string SharedCollection =
        "Your character uses a Penumbra collection shared with other players and NPCs, so a look worn there would dress them too.";

    // Sets Status and SharedCollectionRefusal.
    private void RefuseSharedCollection()
    {
        (Guid Id, string Name)[] free;
        try
        {
            free = FreeCollections(getCollections.Invoke(), SharedAssignments());
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not list Penumbra's collections ({ErrorType}).", exception.GetType().Name);
            free = [];
        }
        SharedCollectionRefusal = new(free.Length == 1 ? free[0] : null);
        Status = free.Length switch
        {
            0 => $"{SharedCollection} In Penumbra's Collections tab:\n1. Create a collection.\n2. Have it inherit the one your character uses now, so your mods stay.\n3. Assign it to Your Character.\nThen wear the look again.",
            1 => SharedCollection,
            _ => $"{SharedCollection} In Penumbra's Collections tab, assign one of your other collections to Your Character, then wear the look again.",
        };
    }

    // Every collection assigned to more than one character: Base, each race, gender and NPC group, and the
    // interface's, which a fresh Penumbra also sets to Base.
    private HashSet<Guid> SharedAssignments()
        => Enum.GetValues<ApiCollectionType>()
            .Where(type => type is > ApiCollectionType.Yourself and < ApiCollectionType.Default
                or ApiCollectionType.Default or ApiCollectionType.Interface)
            .Select(type => getCollection.Invoke(type)?.Id)
            .OfType<Guid>()
            .ToHashSet();

    // The collections the character could have to itself, by name: all but Penumbra's None and the shared ones. One
    // assigned to another single character still counts, since the API cannot list those assignments.
    internal static (Guid Id, string Name)[] FreeCollections(IReadOnlyDictionary<Guid, string> collections, IReadOnlySet<Guid> shared)
        => collections
            .Where(pair => pair.Key != Guid.Empty && !shared.Contains(pair.Key))
            .OrderBy(pair => pair.Value, StringComparer.OrdinalIgnoreCase)
            .Select(pair => (Id: pair.Key, Name: pair.Value))
            .ToArray();

    // The player's click on the offer: assigns the collection to Your Character, then checks that the character now
    // uses it. An assignment for this one character comes before Your Character in Penumbra, so when one points
    // elsewhere the change is undone and the player is sent to Penumbra.
    public bool UseForYourCharacter(Guid collectionId)
    {
        SharedCollectionRefusal = null;
        try
        {
            if (!HasSupportedApi())
            {
                Status = ApiUnsupported;
                return false;
            }
            var (result, previous) = setCollection.Invoke(ApiCollectionType.Yourself, collectionId, allowCreateNew: true);
            if (result is not (PenumbraApiEc.Success or PenumbraApiEc.NothingChanged))
            {
                Status = $"Penumbra did not assign the collection to your character: {result}.";
                return false;
            }
            var (valid, _, effective) = getCollectionForObject.Invoke(PlayerObjectIndex);
            if (valid && effective.Id == collectionId)
            {
                log.Information("Sorcha assigned a collection to Your Character at the player's request.");
                return true;
            }

            if (result == PenumbraApiEc.Success)
            {
                var undone = setCollection.Invoke(ApiCollectionType.Yourself, previous?.Id, allowCreateNew: true, allowDelete: true).Item1;
                if (undone is not (PenumbraApiEc.Success or PenumbraApiEc.NothingChanged))
                    log.Warning("Sorcha could not undo its Your Character assignment: {Result}.", undone);
            }
            Status = "Penumbra assigns this character a shared collection by name, which comes before Your Character. Change that assignment in Penumbra's Collections tab, then wear the look again.";
            return false;
        }
        catch (Exception exception)
        {
            Status = "Penumbra is unavailable. Confirm that it is installed and enabled.";
            log.Warning("Sorcha could not assign a collection to Your Character ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

    // The player's click when there is no single collection to offer. Only opens Penumbra's window.
    public bool OpenCollectionsTab()
    {
        try
        {
            var result = openMainWindow.Invoke(TabType.Collections);
            if (result == PenumbraApiEc.Success)
                return true;
            Status = $"Penumbra did not open its Collections tab: {result}.";
            return false;
        }
        catch (Exception exception)
        {
            Status = "Penumbra is unavailable. Confirm that it is installed and enabled.";
            log.Warning("Sorcha could not open Penumbra's Collections tab ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

#if DEBUG
    private static void CollectionSelfCheck()
    {
        var none = Guid.Empty;
        var shared = Guid.NewGuid();
        var mine = Guid.NewGuid();
        var other = Guid.NewGuid();
        var collections = new Dictionary<Guid, string> { [none] = "None", [shared] = "Default", [mine] = "mine", [other] = "Alt" };

        // A fresh Penumbra: only None and Base, so nothing to offer.
        if (FreeCollections(new Dictionary<Guid, string> { [none] = "None", [shared] = "Default" }, new HashSet<Guid> { shared }).Length != 0)
            throw new InvalidOperationException("Penumbra's None or the shared collection was offered.");
        // One collection of the player's own besides Base: that one.
        var one = FreeCollections(collections, new HashSet<Guid> { shared, other });
        if (one.Length != 1 || one[0].Id != mine)
            throw new InvalidOperationException("The player's own collection was not the one found.");
        // Several: listed by name, ignoring case, so the caller can tell there is more than one.
        var several = FreeCollections(collections, new HashSet<Guid> { shared });
        if (several.Length != 2 || several[0].Id != other || several[1].Id != mine)
            throw new InvalidOperationException("The player's collections were not all found, in name order.");
    }
#endif
}
