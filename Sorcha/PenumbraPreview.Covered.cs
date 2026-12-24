using Penumbra.Api.Enums;

namespace Sorcha;

// The look's covered piercings (CoveredPieces): one temporary mod under CoveredTag on the dressed character's
// collection, whose variant entries (GearVariant) turn their attributes off. It changes no file, setting or look, a sync
// plugin sends it with the collection's other manipulations, and it ends with the game.
internal sealed partial class PenumbraPreview
{
    private const string CoveredTag = "Sorcha covered piercings";
    // Above every mod of the look, whose top layer has one less (ApplyLayers): Penumbra keeps the first of two equals.
    private const int CoveredPriority = int.MaxValue;

    // The collection Sorcha dresses: the studio's preview, else the worn look's. Null when neither has mods on.
    public Guid? DressedCollection => activeCollectionId ?? (wornLayers.Count > 0 ? wornCollectionId : null);

    // Changes with the mods Sorcha dresses the character in.
    public int DressedVersion => HashCode.Combine(DressedCollection, appearanceVersion, System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(wornLayers));

    // Turns the given attributes off for each accessory variant, in place of what an earlier call turned off, and returns
    // every variant's own entry, as it is without the change. game gives the game's own entry, for a variant no mod changes; a variant
    // without either is left out. Null when Penumbra refused, which leaves nothing hidden.
    public IReadOnlyDictionary<GearVariant.Key, GearVariant>? HideAttributes(Guid collectionId, int objectIndex,
        IReadOnlyDictionary<GearVariant.Key, int> attributes, Func<GearVariant.Key, GearVariant?> game)
        => Guarded<IReadOnlyDictionary<GearVariant.Key, GearVariant>?>(() =>
        {
            // The collection's own entries can only be read without the earlier change over them.
            removeTemporaryMod.Invoke(CoveredTag, collectionId, CoveredPriority);
            var manipulations = getMetaManipulations.Invoke(objectIndex);
            var own = new Dictionary<GearVariant.Key, GearVariant>();
            var changed = new Dictionary<GearVariant.Key, GearVariant>();
            foreach (var (key, hidden) in attributes)
            {
                if ((GearVariant.FromPenumbra(manipulations, key) ?? game(key)) is not { } entry)
                    continue;
                own[key] = entry;
                if (entry.Without(hidden) is var rest && rest != entry)
                    changed[key] = rest;
            }
            if (changed.Count == 0)
                return own;
            var result = addTemporaryMod.Invoke(CoveredTag, collectionId, new Dictionary<string, string>(), GearVariant.ToPenumbra(changed), CoveredPriority);
            if (result == PenumbraApiEc.Success)
                return own;
            log.Warning("Penumbra refused to hide covered piercings: {Result}.", result);
            return null;
        }, null, "hide covered piercings");

    // Takes the change off a collection; the character shows its piercings again from its next redraw.
    public void ShowAttributes(Guid collectionId)
        => Guarded(() => removeTemporaryMod.Invoke(CoveredTag, collectionId, CoveredPriority), PenumbraApiEc.UnknownError, "show piercings again");
}
