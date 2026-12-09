using Glamourer.Api.Enums;
using Glamourer.Api.IpcSubscribers;
using Newtonsoft.Json.Linq;

namespace Sorcha;

// One of the game's glasses (the Glasses sheet), worn in Dawntrail's glasses slot.
internal sealed record NativeGlasses(ushort Id, string Name, uint IconId);

// The look's glasses (SorchaWindow.Glasses.cs draws the picker). Glamourer keeps them apart from the gear, as the state's
// Bonus.Glasses.BonusId in Penumbra.GameData's CustomItemId form: a Glasses row is its ID with bit 49 set, and "no glasses"
// (or a model without a row) has bits 48 and 49 set. SetBonusItem takes the plain row ID, 0 for none. Keep this look and
// saved looks capture the whole state, glasses included; Exit and wearing a saved look put them back with the gear
// (ApplyFlag.Equipment).
internal sealed partial class GlamourerPreview
{
    private const ulong BonusKindMask = 3ul << 48;
    private const ulong BonusRow = 1ul << 49;

    private readonly SetBonusItem setBonusItem;
    // Loaded off the game thread when the Glasses picker first needs it.
    private Task<IReadOnlyList<NativeGlasses>>? glassesCatalog;

    // False when the installed Glamourer cannot set glasses; the picker is hidden then.
    public bool CanSetGlasses => setBonusItem.Valid;

    // The game's glasses by name. Empty until loaded.
    public IReadOnlyList<NativeGlasses> AllGlasses
        => (glassesCatalog ??= Task.Run(LoadGlasses)) is { IsCompletedSuccessfully: true } loaded ? loaded.Result : [];

    // The Glasses row the look wears, 0 for none.
    public ushort GlassesWorn => GlassesIn(workingState);

    // Puts on the glasses, or takes them off for null.
    public bool SetGlasses(NativeGlasses? glasses)
    {
        var name = glasses?.Name ?? "no glasses";
        if (activeObjectIndex is not { } objectIndex)
        {
            Status = "Connect the Brio GPose actor before changing glasses.";
            return false;
        }

        try
        {
            if (!CheckApi())
                return false;
            if (!setBonusItem.Valid)
            {
                Status = "This Glamourer version cannot change glasses. Update Glamourer and refresh.";
                return false;
            }
            IsActive = true;
            HasLookChanges = true;
            var id = glasses?.Id ?? 0;
            var result = setBonusItem.Invoke(objectIndex, ApiBonusSlot.Glasses, id, Key, ApplyFlag.Once);
            if (result is not (GlamourerApiEc.Success or GlamourerApiEc.NothingDone))
            {
                var restored = Cancel();
                Status = restored
                    ? $"Glamourer rejected {name}: {result}."
                    : $"Glamourer rejected {name}: {result}. Restoration is not confirmed; retry Cancel.";
                return false;
            }

            var (readResult, current) = getState.Invoke(objectIndex, Key);
            if (readResult != GlamourerApiEc.Success || current is null || GlassesIn(current) != id)
                throw new InvalidOperationException("Glamourer did not confirm the requested glasses.");
            workingState = WithLookGear(current);
            Status = glasses is null ? "Glasses taken off." : $"Native preview active: {glasses.Name}.";
            return true;
        }
        catch (Exception exception)
        {
            var restored = Cancel();
            Status = restored
                ? $"Glamourer could not preview {name}; the original appearance was restored."
                : $"Glamourer could not preview {name}; restoration is not confirmed. Retry Cancel.";
            log.Warning("Sorcha could not preview Glamourer glasses ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

    private static ushort GlassesIn(JObject? state)
        => state?["Bonus"]?["Glasses"]?["BonusId"] is { Type: JTokenType.Integer } token
            && token.Value<ulong>() is var id && (id & BonusKindMask) == BonusRow
                ? (ushort)id
                : (ushort)0;

    // Runs on a background thread, like LoadItems: it must not touch Status or other state read by the render thread.
    private IReadOnlyList<NativeGlasses> LoadGlasses()
    {
        try
        {
            return dataManager.GetExcelSheet<Lumina.Excel.Sheets.Glasses>()
                .Where(row => row.RowId is > 0 and <= ushort.MaxValue && row.Icon > 0)
                .Select(row => new NativeGlasses((ushort)row.RowId, row.Name.ToString(), (uint)row.Icon))
                .Where(glasses => !string.IsNullOrWhiteSpace(glasses.Name))
                .OrderBy(glasses => glasses.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not read the game's glasses ({ErrorType}).", exception.GetType().Name);
            return [];
        }
    }

#if DEBUG
    private static void CheckGlasses()
    {
        // "No glasses" as Glamourer 1.7.1.3 saves it in a look, then a Glasses row (CustomItemId's BonusItemId form).
        var none = JObject.Parse("{\"Bonus\":{\"Glasses\":{\"BonusId\":844424946909184,\"Apply\":true}}}");
        var worn = JObject.Parse($"{{\"Bonus\":{{\"Glasses\":{{\"BonusId\":{BonusRow | 25},\"Apply\":true}}}}}}");
        if (GlassesIn(none) != 0 || GlassesIn(worn) != 25 || GlassesIn(null) != 0
            || GlassesIn(JObject.Parse("{\"Equipment\":{}}")) != 0)
            throw new InvalidOperationException("Reading the glasses from Glamourer's state failed.");
    }
#endif
}
