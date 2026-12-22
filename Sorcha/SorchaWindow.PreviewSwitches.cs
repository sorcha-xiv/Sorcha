using Glamourer.Api.Enums;

namespace Sorcha;

// What a mod's preview switches on the look besides the mod itself (PreviewMod): the game items of its gear rows,
// the hairstyle a hair mod reshapes and the ears an ear mod reshapes. Taking the mod off puts back what the look had
// before its first preview. Only a slot that still shows one of the items the preview put on, and a hairstyle still
// the mod's, go back; anything the player changed since stays. A mod that was on before the studio's history began (a
// worn look) has no record, so its gear stays. A preview that replaces another mod's layer (a second hair mod) takes
// over what that mod had switched, so taking the new one off goes back to the look before either. Records follow the
// undo history (ClearUndo) and outlive a take-off, so undoing a take-off and taking the mod off again still works.
// Headgear shown for a hat mod (SorchaWindow.PreviewProblems.cs) is hidden again when the mod comes off, unless the
// look shows no headgear any more or the player hid it meanwhile. A Gear row switched to Keep your own puts its slot
// back the same way when the mod is previewed again (PreviewMod). An outfit's first preview also switches the accessories
// the outfit it replaces leaves behind (LeftoverGear).
internal sealed partial class SorchaWindow
{
    private sealed class PreviewSwitch(SlotGear[] gearBefore, int? hairstyleBefore, int? hairstyle, RecipeLayer[] layersBefore,
        int? earShapeBefore = null, int? earShape = null)
    {
        public SlotGear[] GearBefore { get; set; } = gearBefore;
        public HashSet<ulong> ItemsPutOn { get; } = [];
        public int? HairstyleBefore { get; set; } = hairstyleBefore;
        public int? Hairstyle { get; } = hairstyle;
        public int? EarShapeBefore { get; set; } = earShapeBefore;
        public int? EarShape { get; } = earShape;
        // The preview's layers just before this one, to find the layers it replaced.
        public RecipeLayer[] LayersBefore { get; } = layersBefore;
        // The look hid headgear until this mod's preview showed it.
        public bool HeadgearWasHidden { get; set; }
    }

    private readonly Dictionary<string, PreviewSwitch> previewSwitches = new(StringComparer.OrdinalIgnoreCase);

    // Read before a preview runs; null when the mod is already previewed (an option or gear change), whose first
    // preview's record stays. slots: every slot of the mod's Gear rows, also those kept with the player's own gear, so
    // a piece chosen there later still goes back when the mod comes off.
    private PreviewSwitch? CaptureSwitch(ModChoice mod, IEnumerable<ApiEquipSlot> slots, int? hairstyle, int? earShape)
        => IsPreviewed(mod)
            ? null
            : new PreviewSwitch(
                slots.Select(glamourer.GearIn).OfType<SlotGear>().ToArray(),
                hairstyle is null ? null : glamourer.Hairstyle,
                hairstyle,
                [.. preview.ActiveLayers],
                earShape is null ? null : glamourer.EarShape,
                earShape);

    // What the mod's first preview puts in the accessory slots that a replaced outfit leaves behind (OutfitLeftovers): the
    // gear the slot had before that outfit when its preview is on record, else Nothing. gear: the items the preview puts on.
    private SlotGear[] LeftoverGear(ModChoice mod, IReadOnlyList<NativeItem> gear, IReadOnlyCollection<ApiEquipSlot> slots)
    {
        if (IsPreviewed(mod))
            return [];
        var layers = preview.ActiveLayers.Where(layer => layer.Enabled)
            .Select(layer => FindInstalled(layer.ModDirectory)).OfType<ModChoice>()
            .Where(worn => (worn.Categories & ModCategory.Clothing) != 0 && !IsBodyMod(worn))
            .Select(worn => OutfitLeftovers.Slots.Where(slot => ChangesWornItem(worn, slot)).ToHashSet())
            .ToArray();
        var replaced = gear.Where(item => !glamourer.IsSelected(item)).Select(item => item.Slot).ToArray();
        return [.. OutfitLeftovers.Of(layers, replaced, slots).Select(GearBeforeOutfit)];
    }

    private bool ChangesWornItem(ModChoice mod, ApiEquipSlot slot)
        => glamourer.WornItem(slot) is { } worn && mod.EquipmentItemIds.Contains((uint)worn.Id)
            && (worn.ModelFolder is not { } folder || preview.ReshapedBy(mod).Contains(folder));

    private SlotGear GearBeforeOutfit(ApiEquipSlot slot)
    {
        var now = glamourer.GearIn(slot)?.Id;
        foreach (var layer in preview.ActiveLayers)
        {
            if (now is { } id && previewSwitches.TryGetValue(layer.ModDirectory, out var known) && known.ItemsPutOn.Contains(id)
                && known.GearBefore.FirstOrDefault(before => before.Slot == slot) is { } earlier && earlier.Id != id)
                return earlier;
        }
        return new SlotGear(slot, GlamourerPreview.NothingFor(slot)!.Id, 0, 0);
    }

    // After the preview succeeded. leftovers: what it put in the slots LeftoverGear named.
    private void RememberSwitch(ModChoice mod, PreviewSwitch? captured, IReadOnlyList<NativeItem> gear, IReadOnlyList<SlotGear> leftovers)
    {
        if (captured is not null)
        {
            foreach (var replaced in captured.LayersBefore)
            {
                if (preview.ActiveLayers.Any(layer => IsSelectedMod(layer.ModDirectory, replaced.ModDirectory))
                    || !previewSwitches.TryGetValue(replaced.ModDirectory, out var older))
                    continue;
                captured.GearBefore = [.. captured.GearBefore.Select(slot => older.ItemsPutOn.Contains(slot.Id)
                    && older.GearBefore.FirstOrDefault(candidate => candidate.Slot == slot.Slot) is { } earlier ? earlier : slot)];
                if (captured.HairstyleBefore is { } shown && shown == older.Hairstyle)
                    captured.HairstyleBefore = older.HairstyleBefore;
                if (captured.EarShapeBefore is { } ears && ears == older.EarShape)
                    captured.EarShapeBefore = older.EarShapeBefore;
            }
            previewSwitches[mod.Directory] = captured;
        }
        if (previewSwitches.TryGetValue(mod.Directory, out var known))
            known.ItemsPutOn.UnionWith([.. gear.Select(item => item.Id), .. leftovers.Select(left => left.Id)]);
    }

    // Gear switched for a mod already previewed (Wear it alone): taking the mod off puts these slots back too. A slot the
    // record already holds keeps its earlier gear. A worn mod without a record gets one for these slots only.
    private void RememberLaterSwitch(ModChoice mod, IReadOnlyList<SlotGear> before, IReadOnlyList<NativeItem> putOn)
    {
        if (!previewSwitches.TryGetValue(mod.Directory, out var known))
            previewSwitches[mod.Directory] = known = new PreviewSwitch([], null, null, [.. preview.ActiveLayers]);
        known.GearBefore = [.. known.GearBefore, .. before.Where(slot => known.GearBefore.All(had => had.Slot != slot.Slot))];
        known.ItemsPutOn.UnionWith(putOn.Select(item => item.Id));
    }

    // Headgear shown for a mod already previewed: taking the mod off hides it again.
    private void RememberHeadgearShown(ModChoice mod)
    {
        if (!previewSwitches.TryGetValue(mod.Directory, out var known))
            previewSwitches[mod.Directory] = known = new PreviewSwitch([], null, null, [.. preview.ActiveLayers]);
        known.HeadgearWasHidden = true;
    }

    // Runs inside the take-off's RunPreview, so a failure rolls the whole take-off back.
    private bool PutBackSwitch(string directory)
    {
        if (!previewSwitches.TryGetValue(directory, out var known))
            return true;
        if (!PutBackGear(known, known.GearBefore))
            return false;
        if (known.HeadgearWasHidden && glamourer.HeadgearShown == true && !glamourer.SetHeadgearShown(false))
            return false;
        if (known.HairstyleBefore is { } hairstyle && glamourer.Hairstyle == known.Hairstyle && hairstyle != known.Hairstyle
            && !glamourer.PreviewHairstyle(hairstyle))
            return false;
        return known.EarShapeBefore is not { } earShape || glamourer.EarShape != known.EarShape || earShape == known.EarShape
            || glamourer.PreviewEarShape(earShape);
    }

    // The look's own gear in the slots, where they still show an item the mod's preview put on. Runs inside the
    // preview's RunPreview.
    private bool PutBackKept(ModChoice mod, IReadOnlyCollection<ApiEquipSlot> slots)
        => !previewSwitches.TryGetValue(mod.Directory, out var known)
            || PutBackGear(known, [.. known.GearBefore.Where(before => slots.Contains(before.Slot))]);

    private bool PutBackGear(PreviewSwitch known, IEnumerable<SlotGear> slots)
    {
        foreach (var before in slots)
        {
            if (glamourer.GearIn(before.Slot) is { } now && known.ItemsPutOn.Contains(now.Id) && now.Id != before.Id
                && !glamourer.PutBack(before))
                return false;
        }
        return true;
    }
}
