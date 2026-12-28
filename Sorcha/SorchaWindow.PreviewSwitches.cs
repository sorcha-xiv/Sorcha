using Glamourer.Api.Enums;

namespace Sorcha;

// What a mod's preview switches on the look besides the mod itself (PreviewMod): the game items of its gear rows,
// the hairstyle a hair mod reshapes and the ears an ear mod reshapes. Taking the mod off puts back what the look had
// before its first preview. Only a slot that still shows one of the items the preview put on, and a hairstyle still
// the mod's, go back; anything the player changed since stays. A mod that was on before the studio's history began (a
// worn look) has no record, so its slots are left empty and the character's own hairstyle and ears (OwnLook) come back,
// except where another mod still on changes the item, hairstyle or ears shown (HeldBy). Empty, not the character's own
// gear: that is the game's plain clothing, whose built-in body would replace the look's body mod there. A preview that replaces another mod's
// layer (a second hair mod) takes over what that mod had switched, so taking the new one off goes back to the look before
// either, and gear that belonged to a mod taken off meanwhile gives way to what that mod had replaced (GearUnder).
// Records follow the undo history (ClearUndo) and outlive a take-off, so undoing a take-off and taking the mod off again
// still works.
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
        // The base this mod's preview put under it, which comes off with it (LeavingWith).
        public string? BroughtBase { get; set; }
        // The mod was on before the history began, so the record starts without what the mod replaced (RememberWornSwitch).
        public bool Worn { get; init; }
    }

    // What the mods of some layers show of the look: their items, and whether they reshape the hairstyle and ears shown.
    private sealed record HeldLook(HashSet<ulong> Items, bool Hairstyle, bool EarShape);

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
        return Emptied(slot)!;
    }

    // Null for a weapon, whose slot Glamourer does not empty.
    private static SlotGear? Emptied(ApiEquipSlot slot)
        => GlamourerPreview.NothingFor(slot) is { } nothing ? new SlotGear(slot, nothing.Id, 0, 0) : null;

    // After the preview succeeded. leftovers: what it put in the slots LeftoverGear named.
    private void RememberSwitch(ModChoice mod, PreviewSwitch? captured, IReadOnlyList<NativeItem> gear, IReadOnlyList<SlotGear> leftovers)
    {
        if (captured is not null)
        {
            foreach (var replaced in captured.LayersBefore)
            {
                if (IsLayered(replaced.ModDirectory) || !previewSwitches.TryGetValue(replaced.ModDirectory, out var older))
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
    // record already holds keeps its earlier gear. A worn mod without a record gets one for these slots, completed when it
    // comes off (RememberWornSwitch).
    private void RememberLaterSwitch(ModChoice mod, IReadOnlyList<SlotGear> before, IReadOnlyList<NativeItem> putOn)
    {
        if (!previewSwitches.TryGetValue(mod.Directory, out var known))
            previewSwitches[mod.Directory] = known = new PreviewSwitch([], null, null, [.. preview.ActiveLayers]) { Worn = true };
        known.GearBefore = [.. known.GearBefore, .. before.Where(slot => known.GearBefore.All(had => had.Slot != slot.Slot))];
        known.ItemsPutOn.UnionWith(putOn.Select(item => item.Id));
    }

    // Headgear shown for a mod already previewed: taking the mod off hides it again.
    private void RememberHeadgearShown(ModChoice mod)
    {
        if (!previewSwitches.TryGetValue(mod.Directory, out var known))
            previewSwitches[mod.Directory] = known = new PreviewSwitch([], null, null, [.. preview.ActiveLayers]) { Worn = true };
        known.HeadgearWasHidden = true;
    }

    // Gives a mod that was on before the history began its record: every item it can show, over empty slots, and the
    // hairstyle and ears it reshapes, over the character's own. What a partial record already holds stays. A body
    // mod's items are the invisible pieces a bare look wears on purpose (LoadModGear), so they get none. Runs before the
    // mod's layer comes off, since the ears it reshapes are read from the drawn model.
    private void RememberWornSwitch(string directory)
    {
        previewSwitches.TryGetValue(directory, out var known);
        if (known is { Worn: false } || FindInstalled(directory) is not { } mod)
            return;
        var gear = IsBodyMod(mod) ? [] : PreviewableGear(AppearancePlan.GearSource(mod, RequirementOf(mod).ShownBase));
        var had = known?.GearBefore ?? [];
        var own = OwnLook.Features(objectTable.LocalPlayer, glamourer.Identity);
        var worn = new PreviewSwitch(
            [.. had, .. gear.Select(item => item.Slot).Distinct().Where(slot => had.All(before => before.Slot != slot)).Select(Emptied).OfType<SlotGear>()],
            Offered("Hairstyle", own?.Hairstyle),
            RequiredHairstyle(mod),
            known?.LayersBefore ?? [],
            Offered("TailShape", own?.EarShape),
            RequiredEarShape(mod))
        {
            Worn = true,
            HeadgearWasHidden = known?.HeadgearWasHidden == true,
        };
        worn.ItemsPutOn.UnionWith([.. known?.ItemsPutOn ?? [], .. gear.Select(item => item.Id)]);
        previewSwitches[directory] = worn;

        // Glamourer refuses a value the actor's own menus do not list, which would undo the whole take-off.
        int? Offered(string field, int? value)
            => value is { } shown && glamourer.Control(field)?.Choices.Any(choice => choice.Value == shown) == true ? shown : null;
    }

    // A body mod holds nothing: its invisible pieces are no reason to leave a slot of an outfit taken off as it is.
    private HeldLook HeldBy(IEnumerable<RecipeLayer> layers)
    {
        ModChoice[] mods = [.. layers.Where(layer => layer.Enabled).Select(layer => FindInstalled(layer.ModDirectory)).OfType<ModChoice>()];
        return new HeldLook(
            [.. mods.Where(mod => !IsBodyMod(mod)).SelectMany(PreviewableGear).Select(item => item.Id)],
            mods.Any(mod => RequiredHairstyle(mod) is { } hairstyle && hairstyle == glamourer.Hairstyle),
            mods.Any(mod => RequiredEarShape(mod) is { } earShape && earShape == glamourer.EarShape));
    }

    private bool IsLayered(string directory) => IndexOfLayer(preview.ActiveLayers, directory) >= 0;

    // Runs inside the take-off's RunPreview, so a failure rolls the whole take-off back. others: what the mods left on
    // hold, which only a worn mod's record yields to; any other record knows what the look had before its mod.
    private bool PutBackSwitch(string directory, HeldLook others)
    {
        if (!previewSwitches.TryGetValue(directory, out var known))
            return true;
        var held = known.Worn ? others : new HeldLook([], false, false);
        if (!PutBackGear(known, known.GearBefore.Where(before => glamourer.GearIn(before.Slot) is { } now && !held.Items.Contains(now.Id))))
            return false;
        if (known.HeadgearWasHidden && glamourer.HeadgearShown == true && !glamourer.SetHeadgearShown(false))
            return false;
        if (!held.Hairstyle && known.HairstyleBefore is { } hairstyle && glamourer.Hairstyle == known.Hairstyle && hairstyle != known.Hairstyle
            && !glamourer.PreviewHairstyle(hairstyle))
            return false;
        return held.EarShape || known.EarShapeBefore is not { } earShape || glamourer.EarShape != known.EarShape || earShape == known.EarShape
            || glamourer.PreviewEarShape(earShape);
    }

    // The look's own gear in the slots, where they still show an item the mod's preview put on. Runs inside the
    // preview's RunPreview.
    private bool PutBackKept(ModChoice mod, IReadOnlyCollection<ApiEquipSlot> slots)
        => !previewSwitches.TryGetValue(mod.Directory, out var known)
            || PutBackGear(known, [.. known.GearBefore.Where(before => slots.Contains(before.Slot))]);

    private bool PutBackGear(PreviewSwitch known, IEnumerable<SlotGear> slots)
    {
        foreach (var slot in slots)
        {
            if (glamourer.GearIn(slot.Slot) is { } now && known.ItemsPutOn.Contains(now.Id)
                && GearUnder(known, slot) is var before && now.Id != before.Id && !glamourer.PutBack(before))
                return false;
        }
        return true;
    }

    // The gear a record goes back to. Gear that a mod under it had put on, and that mod is off by now, would come back as
    // the game's plain item, so what that mod had replaced is worn instead. Mods previewed again over each other can lead
    // back to one already passed; an empty slot ends that.
    private SlotGear GearUnder(PreviewSwitch known, SlotGear before)
    {
        HashSet<PreviewSwitch> passed = [known];
        while (known.LayersBefore.Where(layer => !IsLayered(layer.ModDirectory))
            .Select(layer => previewSwitches.GetValueOrDefault(layer.ModDirectory)).OfType<PreviewSwitch>()
            .FirstOrDefault(gone => gone.ItemsPutOn.Contains(before.Id) && gone.GearBefore.Any(ReplacedBefore)) is { } off)
        {
            if (!passed.Add(off))
                return Emptied(before.Slot) ?? before;
            before = off.GearBefore.First(ReplacedBefore);
            known = off;
        }
        return before;

        bool ReplacedBefore(SlotGear earlier) => earlier.Slot == before.Slot && earlier.Id != before.Id;
    }
}
