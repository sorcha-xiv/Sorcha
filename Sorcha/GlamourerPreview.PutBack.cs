using Glamourer.Api.Enums;
using Newtonsoft.Json.Linq;

namespace Sorcha;

// One slot of the look: its item (Glamourer's id, which also covers an empty slot) and its two dyes.
internal sealed record SlotGear(ApiEquipSlot Slot, ulong Id, byte FirstDye, byte SecondDye);

// Reading a slot or the hairstyle of the look and putting an earlier one back, for taking a mod off
// (SorchaWindow.PreviewSwitches.cs); the item in a slot, for Character > Outfit's slot rows (SorchaWindow.GameItems.cs).
internal sealed partial class GlamourerPreview
{
    // The item catalog by item and slot, built the first time a worn item is looked up after the catalog loaded.
    private Dictionary<(ulong Id, ApiEquipSlot Slot), NativeItem>? itemsBySlot;

    public int? Hairstyle => workingState?["Customize"]?["Hairstyle"]?["Value"]?.Value<int>();
    // The ears of an Elezen, Lalafell or Viera (TailShape, the tail of the other races).
    public int? EarShape => workingState?["Customize"]?["TailShape"]?["Value"]?.Value<int>();

    // Glamourer's empty item for an armor or accessory slot, first in that slot's Outfit popup so a slot can be emptied.
    // Its id is Glamourer's own (ItemManager.NothingId in Glamourer 1.7.1.3: 4294967167 minus the slot's
    // EquipSlot.ToSlot()), which SetItem accepts and its state reports, so wearing it, the slot row's "Nothing" and a kept
    // look need nothing else. ToSlot makes the left ring the right one, so both rings share an id; the left ring's own
    // number gives an id Glamourer does not know. Weapons get none: the main hand cannot be empty, and an empty off
    // hand's id depends on the weapon type.
    public static NativeItem? NothingFor(ApiEquipSlot slot)
        => slot is ApiEquipSlot.Head or ApiEquipSlot.Body or ApiEquipSlot.Hands or ApiEquipSlot.Legs or ApiEquipSlot.Feet
            or ApiEquipSlot.Ears or ApiEquipSlot.Neck or ApiEquipSlot.Wrists or ApiEquipSlot.RFinger or ApiEquipSlot.LFinger
            ? new NativeItem(4294967167UL - (byte)(slot is ApiEquipSlot.LFinger ? ApiEquipSlot.RFinger : slot), "Nothing", 0, CategoryFor(slot), slot, null)
            : null;

    // The look's item in the slot, or null while the catalog loads and for an empty slot, whose id (Glamourer's
    // "Nothing") is not in it. Called every frame by the slot rows, so it never waits for the catalog.
    public NativeItem? WornItem(ApiEquipSlot slot)
    {
        if (workingState?["Equipment"]?[slot.ToString()]?["ItemId"]?.Value<ulong>() is not { } id
            || items is not { IsCompletedSuccessfully: true } loaded)
            return null;
        if (itemsBySlot is null)
        {
            itemsBySlot = [];
            foreach (var item in loaded.Result)
                itemsBySlot.TryAdd((item.Id, item.Slot), item);
        }
        return itemsBySlot.GetValueOrDefault((id, slot));
    }

    // The look's gear in the slot; a slot showing invisible gear (GlamourerPreview.Bare.cs) answers with the look's own.
    public SlotGear? GearIn(ApiEquipSlot slot)
    {
        if (workingState?["Equipment"]?[slot.ToString()]?["ItemId"]?.Value<ulong>() is not { } id)
            return null;
        var (first, second) = DyesOn(slot);
        return new SlotGear(slot, id, first, second);
    }

    public bool PutBack(SlotGear gear)
    {
        // A hidden slot keeps its invisible gear on the actor, and a slot a chosen item uncovered gets it back (Rebare);
        // the look gets the item, and showing the outfit again puts it on (Redress).
        if (uncoveredSlots.Contains(gear.Slot) && !Rebare(gear.Slot))
            return false;
        if (bareSlots.Contains(gear.Slot))
        {
            if (workingState?["Equipment"]?[gear.Slot.ToString()] is not JObject look)
                return false;
            look["ItemId"] = gear.Id;
            look["Stain"] = gear.FirstDye;
            look["Stain2"] = gear.SecondDye;
            return true;
        }
        // The catalog has finished loading by the time a mod's gear went on; an empty slot's id is not in it.
        var name = items is { IsCompletedSuccessfully: true } loaded
            ? loaded.Result.FirstOrDefault(item => item.Id == gear.Id && item.Slot == gear.Slot)?.Name
            : null;
        return Wear(new NativeItem(gear.Id, name ?? "your earlier gear", 0, ModCategory.None, gear.Slot, null), (gear.FirstDye, gear.SecondDye));
    }
}
