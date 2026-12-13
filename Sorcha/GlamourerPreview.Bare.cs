using Glamourer.Api.Enums;
using Lumina.Excel.Sheets;
using Newtonsoft.Json.Linq;

namespace Sorcha;

// Showing the body without its outfit, for viewing only (SorchaWindow.BareBody.cs): the actor wears the game's own
// invisible gear in the chest, hand, leg and foot slots while the look keeps its gear. workingState never holds the
// invisible pieces, and every state read back from the actor gets the look's gear in those slots (WithLookGear) before
// it becomes the look or is saved, so Keep this look and a failed preview's rollback only ever see the outfit.
internal sealed partial class GlamourerPreview
{
    // The Emperor's New Robe, Gloves, Breeches and Boots share one model, set 279 variant 1 (Brio 0.8's
    // SpecialAppearances.EmperorsMainSlotsEquipment). Found by model rather than by name, so every client language
    // finds them. Body mods replace these models too, so a copied look asks for them (PartnerLook.ModelsUnderGear).
    internal const ushort BareModelSet = 279;
    private const byte BareModelVariant = 1;
    private static readonly ApiEquipSlot[] BareSlots = [ApiEquipSlot.Body, ApiEquipSlot.Hands, ApiEquipSlot.Legs, ApiEquipSlot.Feet];

    // The invisible item for each slot, looked up off the game thread from Refresh.
    private Task<IReadOnlyDictionary<ApiEquipSlot, ulong>>? bareItems;
    // The slots where the actor shows invisible gear; empty while it wears the look's own gear.
    private readonly HashSet<ApiEquipSlot> bareSlots = [];
    // Hidden slots where a chosen item went on since (Wear), such as a piercing mod's chest piece on Piercings. Putting
    // the look's gear back there hides the slot again (PutBack); otherwise the look's own chest would show while the
    // rest of the outfit stays hidden.
    private readonly HashSet<ApiEquipSlot> uncoveredSlots = [];

    public bool IsBare => bareSlots.Count > 0;

    // SetBare can run: the invisible gear's lookup has finished.
    public bool CanBare => bareItems is { IsCompleted: true };

    // Shows the body without its outfit, or the look's gear again. On failure the outfit is put back and Status says so.
    public bool SetBare(bool bare)
    {
        if (bare == IsBare)
            return true;
        if (workingState is null || activeObjectIndex is not { } objectIndex)
        {
            Status = "Connect the Brio GPose actor before changing what it wears.";
            return false;
        }
        if (!CheckApi())
            return false;
        if (!bare)
            return Redress(objectIndex);

        var items = bareItems is { IsCompletedSuccessfully: true } loaded ? loaded.Result : new Dictionary<ApiEquipSlot, ulong>();
        if (items.Count == 0)
        {
            Status = "The game's invisible gear was not found, so your outfit stays on.";
            return false;
        }
        try
        {
            IsActive = true;
            foreach (var (slot, id) in items)
            {
                var result = setItem.Invoke(objectIndex, slot, id, new List<byte> { 0, 0 }, Key, ApplyFlag.Once);
                if (result is not (GlamourerApiEc.Success or GlamourerApiEc.NothingDone))
                    throw new InvalidOperationException($"Glamourer rejected the invisible gear: {result}.");
                bareSlots.Add(slot);
            }
            var (readResult, current) = getState.Invoke(objectIndex, Key);
            if (readResult != GlamourerApiEc.Success
                || items.Any(pair => current?["Equipment"]?[pair.Key.ToString()]?["ItemId"]?.Value<ulong>() != pair.Value))
                throw new InvalidOperationException("Glamourer did not confirm the invisible gear.");
            Status = "Outfit hidden.";
            return true;
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not hide the outfit ({ErrorType}).", exception.GetType().Name);
            var redressed = Redress(objectIndex);
            Status = redressed
                ? "Glamourer could not hide your outfit, so it stays on."
                : "Glamourer could not hide your outfit, and putting it back is not confirmed. Use Reset.";
            return false;
        }
    }

    // Puts the look's own gear back on the actor, with its dyes and crests as workingState has them.
    private bool Redress(int objectIndex)
    {
        try
        {
            var dressed = (JObject)workingState!.DeepClone();
            MarkApplied(dressed);
            var result = applyState.Invoke(dressed, objectIndex, Key, ApplyFlag.Once | ApplyFlag.Equipment);
            if (result is not (GlamourerApiEc.Success or GlamourerApiEc.NothingDone))
            {
                Status = $"Glamourer could not put your outfit back: {result}.";
                return false;
            }
            ClearBare();
            Status = "Outfit shown.";
            return true;
        }
        catch (Exception exception)
        {
            Status = "Glamourer could not put your outfit back.";
            log.Warning("Sorcha could not put the outfit back ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

    // The actor wears the look's gear everywhere again (or a whole state went on): no slot is hidden or uncovered.
    private void ClearBare()
    {
        bareSlots.Clear();
        uncoveredSlots.Clear();
    }

    // From Wear: the item shows in its slot even where the outfit was hidden.
    private void Uncover(ApiEquipSlot slot)
    {
        if (bareSlots.Remove(slot))
            uncoveredSlots.Add(slot);
    }

    // From PutBack, for an uncovered slot: the invisible gear goes on again, and the slot counts as hidden.
    private bool Rebare(ApiEquipSlot slot)
    {
        if (activeObjectIndex is not { } objectIndex || bareItems is not { IsCompletedSuccessfully: true } loaded
            || !loaded.Result.TryGetValue(slot, out var id))
        {
            Status = "Sorcha could not hide that part of your outfit again.";
            return false;
        }
        try
        {
            if (!CheckApi())
                return false;
            var result = setItem.Invoke(objectIndex, slot, id, new List<byte> { 0, 0 }, Key, ApplyFlag.Once);
            if (result is not (GlamourerApiEc.Success or GlamourerApiEc.NothingDone))
            {
                Status = $"Glamourer could not hide that part of your outfit again: {result}.";
                return false;
            }
            uncoveredSlots.Remove(slot);
            bareSlots.Add(slot);
            return true;
        }
        catch (Exception exception)
        {
            Status = "Glamourer could not hide that part of your outfit again.";
            log.Warning("Sorcha could not hide a slot again ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

    // Whether the actor itself (Glamourer's state, not Sorcha's record) wears the invisible gear in the slot; null when it
    // cannot be read. For /sorcha test outfit.
    public bool? ActorShowsInvisible(ApiEquipSlot slot)
    {
        if (activeObjectIndex is not { } objectIndex || bareItems is not { IsCompletedSuccessfully: true } loaded
            || !loaded.Result.TryGetValue(slot, out var invisible))
            return null;
        try
        {
            var (result, state) = getState.Invoke(objectIndex, Key);
            return result == GlamourerApiEc.Success && state?["Equipment"]?[slot.ToString()]?["ItemId"]?.Value<ulong>() is { } worn ? worn == invisible : null;
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not read the actor's gear ({ErrorType}).", exception.GetType().Name);
            return null;
        }
    }

    public bool IsInvisibleGear(ulong id) => bareItems is { IsCompletedSuccessfully: true } loaded && loaded.Result.Values.Contains(id);

    private JObject WithLookGear(JObject actorState) => WithGear(actorState, workingState, bareSlots);

    // A copy of a state with the invisible gear in the chest, hand, leg and foot slots, so the partner hides its outfit
    // with the actor (SorchaWindow.Partner.cs). The state is copied as it is while the invisible gear is not found yet.
    public JObject Unclothed(JObject state)
        => WithInvisibleGear(state, bareItems is { IsCompletedSuccessfully: true } loaded ? loaded.Result : new Dictionary<ApiEquipSlot, ulong>());

    private static JObject WithInvisibleGear(JObject state, IReadOnlyDictionary<ApiEquipSlot, ulong> items)
    {
        var bare = (JObject)state.DeepClone();
        if (bare["Equipment"] is not JObject equipment)
            return bare;
        foreach (var (slot, id) in items)
            if (equipment[slot.ToString()] is JObject gear)
            {
                gear["ItemId"] = id;
                gear["Apply"] = true;
            }
        return bare;
    }

    // The actor's state with the look's gear in the given slots.
    private static JObject WithGear(JObject actorState, JObject? look, IEnumerable<ApiEquipSlot> slots)
    {
        var state = (JObject)actorState.DeepClone();
        if (state["Equipment"] is not JObject equipment)
            return state;
        foreach (var slot in slots)
            if (look?["Equipment"]?[slot.ToString()] is { } gear)
                equipment[slot.ToString()] = gear.DeepClone();
        return state;
    }

    // Runs on a background thread, like LoadItems: it must not touch Status or other state read by the render thread.
    private IReadOnlyDictionary<ApiEquipSlot, ulong> LoadBareItems()
    {
        var found = new Dictionary<ApiEquipSlot, ulong>();
        try
        {
            foreach (var item in dataManager.GetExcelSheet<Item>())
            {
                if ((ushort)item.ModelMain != BareModelSet || (byte)(item.ModelMain >> 16) != BareModelVariant || item.EquipSlotCategory.RowId == 0)
                    continue;
                foreach (var slot in Slots(item.EquipSlotCategory.Value).Where(BareSlots.Contains))
                    found.TryAdd(slot, item.RowId);
            }
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not find the game's invisible gear ({ErrorType}).", exception.GetType().Name);
        }
        return found;
    }

#if DEBUG
    private static void CheckLookGear()
    {
        var look = JObject.Parse("{\"Customize\":{\"Hairstyle\":{\"Value\":1}},\"Equipment\":{\"Body\":{\"ItemId\":10,\"Stain\":3,\"Stain2\":0},\"Hands\":{\"ItemId\":11},\"Head\":{\"ItemId\":12}}}");
        var actor = JObject.Parse("{\"Customize\":{\"Hairstyle\":{\"Value\":2}},\"Equipment\":{\"Body\":{\"ItemId\":900,\"Stain\":0,\"Stain2\":0},\"Hands\":{\"ItemId\":901},\"Head\":{\"ItemId\":12}}}");
        var kept = WithGear(actor, look, [ApiEquipSlot.Body]);
        if (kept["Equipment"]?["Body"]?["ItemId"]?.Value<ulong>() != 10
            || DyesIn(kept, ApiEquipSlot.Body) != (3, 0)
            || kept["Equipment"]?["Hands"]?["ItemId"]?.Value<ulong>() != 901
            || kept["Customize"]?["Hairstyle"]?["Value"]?.Value<int>() != 2
            || actor["Equipment"]?["Body"]?["ItemId"]?.Value<ulong>() != 900)
            throw new InvalidOperationException("A state read while the outfit is hidden must keep the look's gear in the hidden slots only, and take the rest from the actor.");
        var unclothed = WithInvisibleGear(look, new Dictionary<ApiEquipSlot, ulong> { [ApiEquipSlot.Body] = 900, [ApiEquipSlot.Feet] = 903 });
        if (unclothed["Equipment"]?["Body"]?["ItemId"]?.Value<ulong>() != 900
            || unclothed["Equipment"]?["Body"]?["Apply"]?.Value<bool>() != true
            || unclothed["Equipment"]?["Hands"]?["ItemId"]?.Value<ulong>() != 11
            || unclothed["Equipment"]?["Feet"] is not null
            || look["Equipment"]?["Body"]?["ItemId"]?.Value<ulong>() != 10)
            throw new InvalidOperationException("An unclothed copy must put the invisible gear in the slots the state has, and leave the rest and the original alone.");
    }
#endif
}
