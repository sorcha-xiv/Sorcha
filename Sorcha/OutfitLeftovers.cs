using Glamourer.Api.Enums;

namespace Sorcha;

// The accessories an outfit leaves behind when another outfit's preview replaces its clothing. An outfit mod may draw
// tattoos, straps or jewellery on a ring or a bracelet, and a preview changes only its own mod's slots, so those pieces
// would stay on alone. Gloves and shoes stay: wearing one mod's shoes with another's dress is a look players build, and
// Wear it alone takes them off (SorchaWindow.WearAlone.cs).
internal static class OutfitLeftovers
{
    // The slots that hold an outfit: without either piece on, its accessories have nothing left to go with.
    private static readonly ApiEquipSlot[] Clothing = [ApiEquipSlot.Body, ApiEquipSlot.Legs];
    private static readonly ApiEquipSlot[] Accessories =
        [ApiEquipSlot.Ears, ApiEquipSlot.Neck, ApiEquipSlot.Wrists, ApiEquipSlot.RFinger, ApiEquipSlot.LFinger];

    // The slots of outfits and accessories together, which is all a caller needs to read of each layer.
    public static readonly ApiEquipSlot[] Slots = [.. Clothing, .. Accessories];

    // layers: for each layer of the stack, top first, the slots whose worn item it changes. replaced: the slots the new
    // outfit puts another item in. own: every slot the new outfit has gear for. An accessory belongs to the top layer
    // that changes it, as Penumbra draws it, and comes off when all the clothing that layer still showed is replaced.
    public static ApiEquipSlot[] Of(IReadOnlyList<IReadOnlySet<ApiEquipSlot>> layers, IReadOnlyCollection<ApiEquipSlot> replaced,
        IReadOnlyCollection<ApiEquipSlot> own)
        => [.. Accessories.Where(slot => !own.Contains(slot)
            && layers.FirstOrDefault(layer => layer.Contains(slot)) is { } owner
            && owner.Overlaps(Clothing) && Clothing.Where(owner.Contains).All(replaced.Contains))];

#if DEBUG
    public static void SelfCheck()
    {
        // [Anno] Loco Moco Vacation draws its hip and thigh tattoos on the right ring; its fit is the layer above it.
        HashSet<ApiEquipSlot> outfit = [ApiEquipSlot.Body, ApiEquipSlot.Legs, ApiEquipSlot.RFinger];
        HashSet<ApiEquipSlot> necklace = [ApiEquipSlot.Neck];
        HashSet<ApiEquipSlot> ring = [ApiEquipSlot.RFinger];
        ApiEquipSlot[] both = [ApiEquipSlot.Body, ApiEquipSlot.Legs];
        if (!Of([outfit, outfit, necklace], both, both).SequenceEqual([ApiEquipSlot.RFinger]))
            throw new InvalidOperationException("Replacing an outfit's clothing must take its accessories off, and no other mod's.");
        if (Of([outfit], [ApiEquipSlot.Legs], [ApiEquipSlot.Legs]).Length != 0 || Of([outfit], [], both).Length != 0)
            throw new InvalidOperationException("An outfit still showing a piece, or worn under a recolor of the same items, must keep its accessories.");
        if (Of([ring, outfit], both, both).Length != 0 || Of([outfit], both, [.. both, ApiEquipSlot.RFinger]).Length != 0)
            throw new InvalidOperationException("An accessory a higher layer changes, or the new outfit has its own for, must stay.");
    }
#endif
}
