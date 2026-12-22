using Glamourer.Api.Enums;

namespace Sorcha;

// The presentation test previews an outfit that brings an accessory, then another outfit over it: the accessory must
// leave with the first outfit (OutfitLeftovers) and return when the second comes off. The second is previewed twice: with
// the first one's preview on record, which gives the slot back the actor's own piece, then without it, as when a saved
// look wears the first outfit, which empties the slot.
internal sealed partial class SorchaWindow
{
    private ModChoice? presentationOutfit;
    private ModChoice? presentationNextOutfit;
    // The outfit's accessories, and what the actor wore in their slots before it.
    private NativeItem[] presentationAccessories = [];
    private SlotGear[] presentationOwnAccessories = [];
    private int presentationOutfitStep;

    private void StartOutfitProbe(ulong frame)
    {
        presentationOutfitStep = 0;
        presentationOutfit = SwitchingOutfits().FirstOrDefault(_ => SwitchedAccessories().Length > 0);
        if (presentationOutfit is null)
        {
            Trace("test.presentation.outfit", true, "Skipped: no installed outfit mod brings an accessory the actor is not wearing.");
            StartRotationProbe(frame);
            return;
        }

        SelectMod(presentationOutfit);
        presentationAccessories = SwitchedAccessories();
        presentationOwnAccessories = [.. presentationAccessories.Select(item => glamourer.GearIn(item.Slot)).OfType<SlotGear>()];
        if (!PreviewMod(presentationOutfit) || !presentationAccessories.All(glamourer.IsSelected))
        {
            FailPresentationTest($"Previewing {presentationOutfit.Name} did not put on its accessories: {actionStatus}");
            return;
        }
        presentationTestStep = PresentationTestStep.WaitingAfterOutfitPreview;
        presentationTestNextFrame = frame + TestPreviewFrames;
    }

    private void AdvanceOutfitProbe(ulong frame)
    {
        presentationTestNextFrame = frame + TestPreviewFrames;
        var slots = presentationAccessories.Select(item => item.Slot).ToArray();
        switch (presentationOutfitStep++)
        {
            case 0:
                presentationNextOutfit = SwitchingOutfits().FirstOrDefault(_ =>
                    selectedEquipment.ContainsKey(ApiEquipSlot.Body) && selectedEquipment.ContainsKey(ApiEquipSlot.Legs)
                    && !modEquipment.Any(item => slots.Contains(item.Slot)));
                if (presentationNextOutfit is null)
                {
                    FailPresentationTest($"No installed outfit mod replaces both clothing pieces of {presentationOutfit!.Name}.");
                    return;
                }
                if (!PreviewMod(presentationNextOutfit) || presentationOwnAccessories.Any(own => glamourer.GearIn(own.Slot) != own))
                    FailPresentationTest($"{presentationNextOutfit.Name} over {presentationOutfit!.Name} did not put back the actor's own {string.Join(", ", slots)}: {actionStatus}");
                return;

            case 1:
            case 3:
                if (!ToggleMod(presentationNextOutfit!) || !presentationAccessories.All(glamourer.IsSelected))
                    FailPresentationTest($"Taking {presentationNextOutfit!.Name} off did not bring back the {string.Join(", ", slots)} of {presentationOutfit!.Name}: {actionStatus}");
                return;

            case 2:
                previewSwitches.Remove(presentationOutfit!.Directory);
                if (!PreviewMod(presentationNextOutfit!) || slots.Any(slot => glamourer.GearIn(slot)?.Id != GlamourerPreview.NothingFor(slot)!.Id))
                    FailPresentationTest($"{presentationNextOutfit!.Name} left the {string.Join(", ", slots)} of {presentationOutfit.Name} on: {actionStatus}");
                return;

            default:
                Trace("test.presentation.outfit", true, $"{presentationNextOutfit!.Name} took off the {string.Join(", ", slots)} that {presentationOutfit!.Name} brought, and taking it off brought them back.");
                if (!preview.Cancel() || !glamourer.Cancel())
                {
                    FailPresentationTest("Outfit preview rollback failed.");
                    return;
                }
                StartRotationProbe(frame);
                return;
        }
    }

    // The clothing mods whose preview would switch every chest and legs piece they have, at least one, each selected as it
    // is reached, so selectedEquipment holds the gear its preview will use.
    private IEnumerable<ModChoice> SwitchingOutfits()
        => preview.Mods
            .Where(mod => (mod.Categories & ModCategory.Clothing) != 0 && !IsPreviewed(mod) && RequirementOf(mod).ShownBase is null)
            .OrderBy(mod => mod.Directory, StringComparer.OrdinalIgnoreCase)
            .Where(mod =>
            {
                SelectMod(mod);
                var clothing = selectedEquipment.Values.Where(item => item.Slot is ApiEquipSlot.Body or ApiEquipSlot.Legs).ToArray();
                return clothing.Length > 0 && !clothing.Any(glamourer.IsSelected);
            });

    private NativeItem[] SwitchedAccessories()
        => [.. selectedEquipment.Values.Where(item => (item.Categories & ModCategory.Accessories) != 0 && !glamourer.IsSelected(item))];
}
