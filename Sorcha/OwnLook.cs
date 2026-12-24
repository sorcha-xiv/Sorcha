using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using Glamourer.Api.Enums;

namespace Sorcha;

// The character as the game itself has it, whatever Glamourer shows: the equipped items with their glamours and dyes, and
// the hairstyle and ears. It is what a mod of a worn look gives way to when it comes off, since such a mod has no record
// of what it replaced (SorchaWindow.PreviewSwitches.cs).
internal static class OwnLook
{
    // Null for a slot without an equipped item of its own here (weapons, whose items depend on the job) and while the
    // game has not loaded the equipment.
    public static unsafe SlotGear? Gear(ApiEquipSlot slot)
    {
        if (EquippedIndex(slot) is not { } index || GlamourerPreview.NothingFor(slot) is not { } nothing)
            return null;
        var manager = InventoryManager.Instance();
        var equipped = manager == null ? null : manager->GetInventoryContainer(InventoryType.EquippedItems);
        if (equipped == null || !equipped->IsLoaded)
            return null;
        var item = equipped->GetInventorySlot(index);
        if (item == null || item->IsEmpty())
            return new SlotGear(slot, nothing.Id, 0, 0);
        var glamour = item->GetGlamourId();
        return new SlotGear(slot, glamour != 0 ? glamour : item->GetBaseItemId(), item->GetStain(0), item->GetStain(1));
    }

    // Null when the look shows another race, clan or gender, whose hairstyles and ears are not the character's.
    public static (int Hairstyle, int EarShape)? Features(ICharacter? player, (int Race, int Clan, int Gender)? shown)
    {
        if (player is null)
            return null;
        var own = player.Customize;
        return own.Length > 22 && shown == (own[0], own[4], own[1]) ? (own[6], own[22]) : null;
    }

    // The slot's place in the game's equipped items, where 5 is the waist slot no item uses any more.
    private static int? EquippedIndex(ApiEquipSlot slot) => slot switch
    {
        ApiEquipSlot.Head => 2,
        ApiEquipSlot.Body => 3,
        ApiEquipSlot.Hands => 4,
        ApiEquipSlot.Legs => 6,
        ApiEquipSlot.Feet => 7,
        ApiEquipSlot.Ears => 8,
        ApiEquipSlot.Neck => 9,
        ApiEquipSlot.Wrists => 10,
        ApiEquipSlot.RFinger => 11,
        ApiEquipSlot.LFinger => 12,
        _ => null,
    };
}
