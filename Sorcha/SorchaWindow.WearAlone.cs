using Dalamud.Bindings.ImGui;
using Glamourer.Api.Enums;
using static Sorcha.StudioTheme;

namespace Sorcha;

// Wear it alone, under a previewed mod's gear rows: empties the other chest, hand, leg and foot slots
// (AppearancePlan.OtherClothing) with Glamourer's Nothing, so the outfit shows as in the mod's pictures. A mod's preview
// keeps the rest of the outfit, and a mod cannot say what it covers: a chest piece modeled as a dress over the legs may
// still have game flags that draw the leg, hand and foot gear under it (needed for bare legs), and its thigh bones are
// common in plain tops too, so neither tells Sorcha which other slots would clip through it. Taking the mod off puts
// the emptied slots back (SorchaWindow.PreviewSwitches.cs). A Gear row set to Keep your own is still the mod's slot
// here, so the player's gear the row keeps is never emptied.
internal sealed partial class SorchaWindow
{
    private void DrawWearAlone(ModChoice mod)
    {
        if (!IsPreviewed(mod)
            || AppearancePlan.OtherClothing(modEquipment.Select(item => item.Slot), slot => glamourer.GearIn(slot)?.Id) is not { Length: > 0 } slots)
            return;
        ImGui.Spacing();
        ImGui.BeginDisabled(!CanEdit);
        if (SecondaryButton("Wear it alone##WearAlone", ButtonHeight.Row))
            TakeOffForMod(mod, slots, $"Your {ClothesIn(slots)} are off. Taking this mod off puts them back.");
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip($"Takes off your {ClothesIn(slots)} so they don't show through it.\nTaking this mod off puts them back.");
    }

    // Puts Nothing in the slots for a previewed mod, recorded with its preview so taking the mod off puts them back. Also
    // used to take off a worn piece that hides the mod's (SorchaWindow.PreviewProblems.cs).
    private bool TakeOffForMod(ModChoice mod, IReadOnlyList<ApiEquipSlot> slots, string done)
    {
        var nothing = slots.Select(GlamourerPreview.NothingFor).OfType<NativeItem>().ToArray();
        var before = slots.Select(glamourer.GearIn).OfType<SlotGear>().ToArray();
        var status = string.Empty;
        var worn = RunPreview(() =>
        {
            foreach (var item in nothing)
            {
                if (glamourer.Preview(item))
                    continue;
                status = glamourer.Status;
                return false;
            }
            status = done;
            return true;
        }, () => status);
        if (worn)
            RememberLaterSwitch(mod, before, nothing);
        return worn;
    }

    private static string ClothesIn(IReadOnlyList<ApiEquipSlot> slots)
    {
        var names = slots.Select(slot => slot switch
        {
            ApiEquipSlot.Body => "top",
            ApiEquipSlot.Hands => "gloves",
            ApiEquipSlot.Legs => "pants",
            _ => "shoes",
        }).ToArray();
        return names.Length == 1 ? names[0] : $"{string.Join(", ", names[..^1])} and {names[^1]}";
    }
}
