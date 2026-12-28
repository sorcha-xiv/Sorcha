using System.Buffers.Binary;
using System.Numerics;
using Glamourer.Api.Enums;

namespace Sorcha;

// Whether a worn piece lets another slot draw. The game reads each model set's flags (EQP): the chest piece's decide
// whether the hat, gloves, pants, necklace and bracelets draw, the gloves' whether bracelets and rings do, the pants'
// whether the shoes do, a shown hat's whether the necklace and the race's earrings do. Long sleeves and armor hide
// bracelets, so a mod worn in the bracelet slot shows nothing under such a chest piece. A mod can change a chest's
// flags (ModFiles.ChestFlags); PenumbraPreview.ChestFlags applies those of the look's layers over the game's. A mod on
// outside those layers can change them too, so PreviewCheck also requires the hidden piece's model to be missing from the
// actor before it warns.
internal static class GearCover
{
    public const string GameFile = "chara/xls/equipmentparameter/equipmentparameter.eqp";
    private const int BlockSize = 160;
    // From Penumbra 1.7.2.1's EqpEntry.
    private const ulong ShowLeg = 0x0100;
    private const ulong ShowHand = 0x0200;
    private const ulong ShowHead = 0x0400;
    private const ulong ShowNecklace = 0x0800;
    private const ulong ShowBracelet = 0x1000;
    private const ulong ShowFoot = 0x20_0000;
    private const ulong HandShowBracelet = 0x1000_0000;
    private const ulong HandShowRingL = 0x2000_0000;
    private const ulong HandShowRingR = 0x4000_0000;
    private const ulong HeadShowNecklace = 0x2000_0000_0000;
    private const ulong HeadShowEarringsHyurRoe = 0x4000_0000_0000;
    private const ulong HeadShowEarringsLalaElezen = 0x8000_0000_0000;
    private const ulong HeadShowEarringsMiqoHrothViera = 0x1_0000_0000_0000;
    private const ulong HeadShowEarringsAuRa = 0x2_0000_0000_0000;

    // A model set's 64-bit entry in the game's EQP file: a mask of the blocks of 160 sets the file holds, then those
    // blocks' entries in order. The mask sits in set 0's place, and set 0 reads as set 1. Null for a set in a block the
    // file leaves out.
    public static ulong? GameEntry(ReadOnlySpan<byte> eqp, int set)
    {
        if (eqp.Length < sizeof(ulong) || set < 0 || set / BlockSize >= 64)
            return null;
        set = Math.Max(set, 1);
        var present = BinaryPrimitives.ReadUInt64LittleEndian(eqp);
        var block = set / BlockSize;
        if ((present >> block & 1) == 0)
            return null;
        var rank = BitOperations.PopCount(present & ((1UL << block) - 1));
        var offset = sizeof(ulong) * (rank * BlockSize + set % BlockSize);
        return offset + sizeof(ulong) <= eqp.Length ? BinaryPrimitives.ReadUInt64LittleEndian(eqp[offset..]) : null;
    }

    // The slots whose worn pieces' flags decide whether this slot draws: bracelets need both the chest's and the gloves'
    // leave.
    public static ApiEquipSlot[] CoveredBy(ApiEquipSlot slot)
        => slot switch
        {
            ApiEquipSlot.Head or ApiEquipSlot.Hands or ApiEquipSlot.Legs => [ApiEquipSlot.Body],
            ApiEquipSlot.Neck => [ApiEquipSlot.Body, ApiEquipSlot.Head],
            ApiEquipSlot.Ears => [ApiEquipSlot.Head],
            ApiEquipSlot.Wrists => [ApiEquipSlot.Body, ApiEquipSlot.Hands],
            ApiEquipSlot.RFinger or ApiEquipSlot.LFinger => [ApiEquipSlot.Hands],
            ApiEquipSlot.Feet => [ApiEquipSlot.Legs],
            _ => [],
        };

    // Whether a piece with these flags, worn in the cover slot, may hide what is worn in the slot. Earrings depend on the
    // race (Glamourer's Customize Race, 1 to 8); an unknown race hides none.
    public static bool Hides(ApiEquipSlot cover, ulong coverFlags, ApiEquipSlot slot, int race = 0)
        => (cover, slot) switch
        {
            (ApiEquipSlot.Body, ApiEquipSlot.Head) => Hidden(coverFlags, ShowHead),
            (ApiEquipSlot.Body, ApiEquipSlot.Hands) => Hidden(coverFlags, ShowHand),
            (ApiEquipSlot.Body, ApiEquipSlot.Legs) => Hidden(coverFlags, ShowLeg),
            (ApiEquipSlot.Body, ApiEquipSlot.Neck) => Hidden(coverFlags, ShowNecklace),
            (ApiEquipSlot.Body, ApiEquipSlot.Wrists) => Hidden(coverFlags, ShowBracelet),
            (ApiEquipSlot.Hands, ApiEquipSlot.Wrists) => Hidden(coverFlags, HandShowBracelet),
            (ApiEquipSlot.Hands, ApiEquipSlot.RFinger) => Hidden(coverFlags, HandShowRingR),
            (ApiEquipSlot.Hands, ApiEquipSlot.LFinger) => Hidden(coverFlags, HandShowRingL),
            (ApiEquipSlot.Legs, ApiEquipSlot.Feet) => Hidden(coverFlags, ShowFoot),
            (ApiEquipSlot.Head, ApiEquipSlot.Neck) => Hidden(coverFlags, HeadShowNecklace),
            (ApiEquipSlot.Head, ApiEquipSlot.Ears) => EarringBit(race) is { } bit && Hidden(coverFlags, bit),
            _ => false,
        };

    private static bool Hidden(ulong flags, ulong show) => (flags & show) == 0;

    // Hyur 1, Elezen 2, Lalafell 3, Miqo'te 4, Roegadyn 5, Au Ra 6, Hrothgar 7, Viera 8.
    private static ulong? EarringBit(int race)
        => race switch
        {
            1 or 5 => HeadShowEarringsHyurRoe,
            2 or 3 => HeadShowEarringsLalaElezen,
            4 or 7 or 8 => HeadShowEarringsMiqoHrothViera,
            6 => HeadShowEarringsAuRa,
            _ => null,
        };

    // What the slot holds, for the player: "bracelets", "pants".
    public static string Worn(ApiEquipSlot slot)
        => slot switch
        {
            ApiEquipSlot.Head => "hats",
            ApiEquipSlot.Hands => "gloves",
            ApiEquipSlot.Legs => "pants",
            ApiEquipSlot.Feet => "shoes",
            ApiEquipSlot.Neck => "necklaces",
            ApiEquipSlot.RFinger or ApiEquipSlot.LFinger => "rings",
            ApiEquipSlot.Ears => "earrings",
            _ => "bracelets",
        };

#if DEBUG
    public static void SelfCheck()
    {
        // Blocks 0 and 5 (sets 800 to 959); set 833 is the Fierce Tyrant's Cuirass and Gauntlets, as the game's file has it.
        var eqp = new byte[sizeof(ulong) * 2 * BlockSize];
        BinaryPrimitives.WriteUInt64LittleEndian(eqp, 1UL | 1UL << 5);
        BinaryPrimitives.WriteUInt64LittleEndian(eqp.AsSpan(sizeof(ulong)), 7);
        BinaryPrimitives.WriteUInt64LittleEndian(eqp.AsSpan(sizeof(ulong) * (BlockSize + 33)), 0x0310170F0F656783);
        // [Felis] Arkesia's Glory's flags for set 6096 (16139) show both; the game's own (0x2F13) hide bracelets. A robe
        // without ShowLeg hides pants; pants without ShowFoot hide shoes; gloves without HandShowBracelet hide bracelets. A
        // hat without the Au Ra earring bit hides an Au Ra's earrings, not a Viera's; with no race, none.
        const ApiEquipSlot body = ApiEquipSlot.Body;
        if (GameEntry(eqp, 833) is not { } cuirass || !Hides(body, cuirass, ApiEquipSlot.Wrists) || !Hides(body, cuirass, ApiEquipSlot.Neck)
            || Hides(body, cuirass, ApiEquipSlot.Legs) || Hides(body, cuirass, ApiEquipSlot.Hands) || Hides(body, cuirass, ApiEquipSlot.Head)
            || Hides(body, cuirass, ApiEquipSlot.Feet) || Hides(ApiEquipSlot.Legs, cuirass, ApiEquipSlot.Feet)
            || !Hides(ApiEquipSlot.Hands, cuirass, ApiEquipSlot.Wrists)
            || GameEntry(eqp, 6096) is not null || GameEntry(eqp, 0) != 7 || GameEntry(eqp, 1) != 7 || GameEntry(eqp[..8], 0) is not null
            || Hides(body, 16139, ApiEquipSlot.Wrists) || Hides(body, 16139, ApiEquipSlot.Neck) || !Hides(body, 0x2F13, ApiEquipSlot.Wrists) || Hides(body, 0x2F13, ApiEquipSlot.Neck)
            || Hides(body, cuirass, ApiEquipSlot.Ears) || !Hides(body, 0x0601, ApiEquipSlot.Legs)
            || !Hides(ApiEquipSlot.Head, 0x1_0000_0000_0000, ApiEquipSlot.Ears, 6) || Hides(ApiEquipSlot.Head, 0x1_0000_0000_0000, ApiEquipSlot.Ears, 8)
            || Hides(ApiEquipSlot.Head, 0, ApiEquipSlot.Ears) || !Hides(ApiEquipSlot.Head, 0, ApiEquipSlot.Neck) || !Hides(ApiEquipSlot.Legs, 0x01_0000, ApiEquipSlot.Feet)
            || Hides(ApiEquipSlot.Legs, 0x21_0000, ApiEquipSlot.Feet) || Hides(body, 0x01_0000, ApiEquipSlot.Feet)
            || !Hides(ApiEquipSlot.Hands, 0x0300_0000, ApiEquipSlot.Wrists) || !Hides(ApiEquipSlot.Hands, 0x0300_0000, ApiEquipSlot.RFinger)
            || Hides(ApiEquipSlot.Hands, 0x7100_0000, ApiEquipSlot.Wrists) || Hides(ApiEquipSlot.Hands, 0x7100_0000, ApiEquipSlot.LFinger)
            || !CoveredBy(ApiEquipSlot.Wrists).SequenceEqual([body, ApiEquipSlot.Hands])
            || !CoveredBy(ApiEquipSlot.Feet).SequenceEqual([ApiEquipSlot.Legs]) || CoveredBy(body).Length != 0)
            throw new InvalidOperationException("A worn piece's game flags must say which other slots it hides.");
    }
#endif
}
