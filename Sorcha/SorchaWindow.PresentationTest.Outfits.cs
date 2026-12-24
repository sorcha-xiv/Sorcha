using Glamourer.Api.Enums;

namespace Sorcha;

// The presentation test previews an outfit that brings an accessory, then another outfit over it: the accessory must
// leave with the first outfit (OutfitLeftovers) and return when the second comes off. The second is previewed twice: with
// the first one's preview on record, which gives the slot back the actor's own piece, then without it, as when a saved
// look wears the first outfit, which empties the slot. Without that record the first outfit must also leave none of its
// items behind (RememberWornSwitch): taken off alone, then taken off under the second outfit before it. A hair mod
// without a record must give way to the character's own hairstyle the same way.
internal sealed partial class SorchaWindow
{
    private ModChoice? presentationOutfit;
    private ModChoice? presentationNextOutfit;
    // The outfit's accessories, and what the actor wore in their slots before it.
    private NativeItem[] presentationAccessories = [];
    private SlotGear[] presentationOwnAccessories = [];
    // Every slot the outfit dresses, except the weapons.
    private ApiEquipSlot[] presentationOutfitSlots = [];
    // A hair mod, the worn look's own included, for another hairstyle than the character's own; null when none is
    // installed for its race.
    private ModChoice? presentationWornHair;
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
        presentationOutfitSlots = [.. selectedEquipment.Keys.Where(slot => GlamourerPreview.NothingFor(slot) is not null)];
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

            case 4:
                if (!ToggleMod(presentationOutfit!) || SlotsNotOwn() is { Length: > 0 })
                    FailPresentationTest($"Taking {presentationOutfit!.Name} off without a record left its {string.Join(", ", SlotsNotOwn())} on: {actionStatus}");
                return;

            case 5:
                if (!PreviewMod(presentationOutfit!))
                    FailPresentationTest($"Previewing {presentationOutfit!.Name} again failed: {actionStatus}");
                previewSwitches.Remove(presentationOutfit!.Directory);
                return;

            case 6:
                if (!PreviewMod(presentationNextOutfit!))
                    FailPresentationTest($"Previewing {presentationNextOutfit!.Name} again failed: {actionStatus}");
                return;

            case 7:
                if (!ToggleMod(presentationOutfit!))
                    FailPresentationTest($"Taking {presentationOutfit!.Name} off under {presentationNextOutfit!.Name} failed: {actionStatus}");
                return;

            case 8:
                if (!ToggleMod(presentationNextOutfit!) || SlotsNotOwn() is { Length: > 0 })
                    FailPresentationTest($"Taking {presentationNextOutfit!.Name} off after {presentationOutfit!.Name} left {string.Join(", ", SlotsNotOwn())} on: {actionStatus}");
                return;

            case 9:
                if (OwnHairstyle is not { } own)
                {
                    // A look of another race, clan or gender has no use for the character's own hairstyle.
                    if (objectTable.LocalPlayer?.Customize.Length is not > 22 || glamourer.Identity is null)
                        FailPresentationTest("The character's own features could not be read.");
                    return;
                }
                presentationWornHair = preview.Mods.FirstOrDefault(mod => (mod.Categories & ModCategory.Hair) != 0
                    && RequiredHairstyle(mod) is { } style && style != own
                    && glamourer.Control("Hairstyle")?.Choices.Any(choice => choice.Value == style) == true);
                if (presentationWornHair is null)
                    return;
                if (!IsPreviewed(presentationWornHair) && !PreviewMod(presentationWornHair))
                    FailPresentationTest($"Previewing {presentationWornHair.Name} failed: {actionStatus}");
                previewSwitches.Remove(presentationWornHair.Directory);
                return;

            case 10:
                if (presentationWornHair is not null && (!ToggleMod(presentationWornHair) || glamourer.ActorValue("Hairstyle") != OwnHairstyle))
                    FailPresentationTest($"Taking {presentationWornHair.Name} off without a record did not bring the character's own hairstyle back: {actionStatus}");
                return;

            default:
                Trace("test.presentation.worn-hair-takeoff", true, presentationWornHair is null
                    ? OwnHairstyle is null
                        ? "Skipped: the look is of another race, clan or gender than the character."
                        : "Skipped: no installed hair mod for the character's race reshapes another hairstyle than its own."
                    : $"{presentationWornHair.Name} without a record gave way to the character's own hairstyle.");
                Trace("test.presentation.outfit", true, $"{presentationNextOutfit!.Name} took off the {string.Join(", ", slots)} that {presentationOutfit!.Name} brought, and taking it off brought them back.");
                Trace("test.presentation.worn-takeoff", true, $"{presentationOutfit.Name} without a record gave its {string.Join(", ", presentationOutfitSlots)} back to the character's own gear, alone and from under {presentationNextOutfit.Name}.");
                if (!preview.Cancel() || !glamourer.Cancel())
                {
                    FailPresentationTest("Outfit preview rollback failed.");
                    return;
                }
                StartRotationProbe(frame);
                return;
        }
    }

    private int? OwnHairstyle => OwnLook.Features(objectTable.LocalPlayer, glamourer.Identity)?.Hairstyle;

    // The outfit's slots that show neither the character's own item nor one a mod still on changes.
    private ApiEquipSlot[] SlotsNotOwn()
    {
        var held = HeldBy(preview.ActiveLayers).Items;
        return [.. presentationOutfitSlots.Where(slot => glamourer.GearIn(slot) is { } now && now.Id != OwnLook.Gear(slot)?.Id && !held.Contains(now.Id))];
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
