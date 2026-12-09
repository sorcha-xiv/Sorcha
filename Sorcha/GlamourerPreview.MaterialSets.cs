using System.Collections.Concurrent;
using System.Numerics;
using Glamourer.Api.Enums;
using Lumina.Data.Files;

namespace Sorcha;

// Which material set an item wears: items sharing a gear model differ by variant, and the model's .imc file maps each
// variant to a material folder (v0001, v0002, ...) for each slot. A mod made for one item replaces the model of every
// variant but often only that item's materials; on another variant the new model asks for materials that variant does
// not have, and the piece does not draw (Penumbra logs the missing material failing to load).
// AppearancePlan.PreviewableEquipment uses this to put on the items the mod was made for. Read from the game's data with
// Lumina on first use per model, then kept.
internal sealed partial class GlamourerPreview
{
    private readonly ConcurrentDictionary<string, ImcFile?> imcFiles = new(StringComparer.Ordinal);

    // The material set the item's variant uses in its slot, or null when unknown (a weapon, a missing or short .imc).
    public int? MaterialSet(NativeItem item)
    {
        if (item.ModelFolder is not { Length: 5 } folder || PartBit(item.Slot) is not { } part)
            return null;
        var path = folder[0] == 'e' ? $"chara/equipment/{folder}/{folder}.imc" : $"chara/accessory/{folder}/{folder}.imc";
        var imc = imcFiles.GetOrAdd(path, key =>
        {
            try
            {
                return dataManager.GetFile<ImcFile>(key);
            }
            catch (Exception exception)
            {
                log.Warning("Sorcha could not read a gear model's variants ({ErrorType}).", exception.GetType().Name);
                return null;
            }
        });
        return imc is null ? null : MaterialId(imc.PartMask, imc.GetParts(), part, item.Variant);
    }

    // Lumina keeps the parts present in the file's mask, in bit order; a variant's entries follow the default one.
    private static int? MaterialId(ushort partMask, ImcFile.ImageChangeParts[] parts, int part, byte variant)
    {
        if ((partMask & (1 << part)) == 0)
            return null;
        var index = BitOperations.PopCount((uint)(partMask & ((1 << part) - 1)));
        if (index >= parts.Length)
            return null;
        if (variant == 0)
            return parts[index].DefaultVariant.MaterialId;
        return variant <= parts[index].Variants.Length ? parts[index].Variants[variant - 1].MaterialId : null;
    }

    // A slot's part in its model's .imc: gear head to feet, then accessories ears to left ring, each from 0.
    private static int? PartBit(ApiEquipSlot slot)
        => slot switch
        {
            ApiEquipSlot.Head or ApiEquipSlot.Ears => 0,
            ApiEquipSlot.Body or ApiEquipSlot.Neck => 1,
            ApiEquipSlot.Hands or ApiEquipSlot.Wrists => 2,
            ApiEquipSlot.Legs or ApiEquipSlot.RFinger => 3,
            ApiEquipSlot.Feet or ApiEquipSlot.LFinger => 4,
            _ => null,
        };
}
