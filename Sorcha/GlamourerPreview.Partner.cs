using Glamourer.Api.Enums;
using Lumina.Excel.Sheets;
using Newtonsoft.Json.Linq;

namespace Sorcha;

// The look of the studio's partner (SorchaWindow.Partner.cs): the studio actor's outfit on the other gender of its race,
// with the character creator's defaults for that gender (ApplyIdentityPreset, as the Gender picker does) and nothing worn
// where a piece has no model for that body (WithGearItDraws). The partner is a
// Brio actor with its own Glamourer identity, so nothing here reaches the player's look, and Revert puts the clone back
// before Brio deletes it: Glamourer keeps states by identity, and Brio names its actors by slot, so a later Brio actor in
// that slot would otherwise inherit the partner's look.
// A copied look (PartnerLook) is put on as it is instead. Sync plugins built on Mare Synchronos, Lightless among them, lock
// the state they apply to a pair with the key below, which they share in source; a copy reads a locked state with that key
// and never unlocks, changes or reverts it.
internal sealed partial class GlamourerPreview
{
    private const uint SyncLockKey = 0x6D617265;

    // Any character's state for a copy, or null when Glamourer has none or keeps it locked from both keys. A copy of the
    // studio actor holds the look's gear where the outfit is hidden for viewing (WithLookGear), never the invisible gear.
    public JObject? CopyState(int objectIndex)
    {
        try
        {
            var (result, state) = getState.Invoke(objectIndex, Key);
            if (result == GlamourerApiEc.InvalidKey)
                (result, state) = getState.Invoke(objectIndex, SyncLockKey);
            if (result == GlamourerApiEc.Success && state is not null)
                return objectIndex == activeObjectIndex ? WithLookGear(state) : state;
            log.Warning("Glamourer gave no state to copy ({Result}).", result);
            return null;
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not read a look through Glamourer ({ErrorType}).", exception.GetType().Name);
            return null;
        }
    }

    public bool WearOnPartner(int partnerIndex, JObject state)
    {
        try
        {
            var applied = applyState.Invoke((JObject)state.DeepClone(), partnerIndex, Key, RestoreFlags);
            if (applied == GlamourerApiEc.Success)
                return true;
            log.Warning("Glamourer refused the partner's copied look ({Result}).", applied);
            return false;
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not dress the partner through Glamourer ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

    // The studio actor's look as the other gender of its race, for WearOnPartner; null when Glamourer refused.
    // partnerRaceSexId: that body's code (1701: male Viera), null when unknown.
    public JObject? OtherGenderOf(int actorIndex, ushort? partnerRaceSexId)
    {
        if (CopyState(actorIndex) is not { } state || state["Customize"]?["Gender"]?["Value"]?.Value<int>() is not { } gender)
            return null;
        try
        {
            if (ApplyIdentityPreset(state, "Gender", 1 - gender))
            {
                var bodies = GearBodies(partnerRaceSexId, female: gender == 0);
                return WithGearItDraws(state, (slot, id) => HasModel(slot, id, bodies));
            }
            log.Warning("The game has no creator row for the partner's gender.");
            return null;
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not build the partner's look ({ErrorType}).", exception.GetType().Name);
            return null;
        }
    }

    // The bodies whose gear models a body draws: its own, then the shared ones the game falls back to. Women use men's
    // models where a piece has no women's, but men never use women's, so a women's swimsuit leaves a man without a chest.
    private static ushort[] GearBodies(ushort? raceSexId, bool female)
        => [.. new ushort?[] { raceSexId, raceSexId == 1201 ? 1101 : null, female ? 201 : null, 101 }.OfType<ushort>().Distinct()];

    // A state wearing Glamourer's empty item in each armor slot whose piece is not drawn, so the slot shows the body.
    // Glamourer swaps such gear only with its restricted gear protection on, a setting that is the player's.
    private static JObject WithGearItDraws(JObject state, Func<ApiEquipSlot, ulong, bool> drawn)
    {
        foreach (var slot in (ApiEquipSlot[])[ApiEquipSlot.Head, .. BareSlots])
            if (state["Equipment"]?[slot.ToString()] is JObject gear && gear["ItemId"]?.Value<ulong>() is { } id && !drawn(slot, id))
                gear["ItemId"] = NothingFor(slot)!.Id;
        return state;
    }

    // Whether the game has the item's model for one of the bodies. True for what is not an item of the game (Glamourer's
    // empty and custom ones), which stays as it is.
    private bool HasModel(ApiEquipSlot slot, ulong id, ushort[] bodies)
    {
        if (id > uint.MaxValue || dataManager.GetExcelSheet<Item>().GetRowOrDefault((uint)id) is not { ModelMain: not 0 } item
            || ReshapedModels.Folder(slot, item.ModelMain) is not { } set)
            return true;
        return bodies.Any(body => dataManager.FileExists($"chara/equipment/{set}/model/c{body:D4}{set}_{ReshapedModels.SlotSuffix(slot)}.mdl"));
    }

#if DEBUG
    private static void CheckPartnerGear()
    {
        var state = JObject.Parse("{\"Equipment\":{\"Body\":{\"ItemId\":10},\"Legs\":{\"ItemId\":11},\"Ears\":{\"ItemId\":10}}}");
        var worn = WithGearItDraws(state, (_, id) => id != 10)["Equipment"]!;
        if (worn["Body"]!["ItemId"]!.Value<ulong>() != NothingFor(ApiEquipSlot.Body)!.Id || worn["Legs"]!["ItemId"]!.Value<ulong>() != 11
            || worn["Ears"]!["ItemId"]!.Value<ulong>() != 10 || !GearBodies(1701, false).SequenceEqual<ushort>([1701, 101])
            || !GearBodies(1801, true).SequenceEqual<ushort>([1801, 201, 101]) || !GearBodies(null, false).SequenceEqual<ushort>([101]))
            throw new InvalidOperationException("The other gender must wear nothing where a piece has no model for it, and keep the rest.");
    }
#endif

    public bool RevertPartner(int partnerIndex)
    {
        try
        {
            var result = revertState.Invoke(partnerIndex, Key, RestoreFlags);
            return result is GlamourerApiEc.Success or GlamourerApiEc.NothingDone or GlamourerApiEc.ActorNotFound;
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not revert the partner through Glamourer ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

    // Test support: a Customize field of any actor's state, or null.
    public int? ValueOf(int objectIndex, string field)
    {
        try
        {
            var (result, state) = getState.Invoke(objectIndex, Key);
            return result == GlamourerApiEc.Success && state?["Customize"]?[field]?["Value"] is JValue { Type: JTokenType.Integer } value
                ? value.Value<int>()
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
