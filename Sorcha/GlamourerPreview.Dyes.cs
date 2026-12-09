using Glamourer.Api.Enums;
using Lumina.Excel.Sheets;
using Newtonsoft.Json.Linq;

namespace Sorcha;

// One of the game's dyes (the Stain sheet). Color is ImGui's ABGR; Shade is the in-game dye window's color group.
internal sealed record NativeDye(byte Id, string Name, uint Color, byte Shade);

// The game's dyes on the look's gear (SorchaWindow.Dyes.cs draws them). Glamourer keeps a slot's two dye channels as
// "Stain" and "Stain2" in its state, 0 for none; SetItem takes them with the item, so a dye goes on by wearing the
// same item again with new dyes. They are part of the look, so Keep this look and saved looks keep them.
internal sealed partial class GlamourerPreview
{
    // Loaded off the game thread from Refresh, like the item catalog.
    private Task<IReadOnlyList<NativeDye>>? dyes;

    // In the in-game dye window's order: by color group, then within it. Empty until loaded.
    public IReadOnlyList<NativeDye> Dyes => dyes is { IsCompletedSuccessfully: true } loaded ? loaded.Result : [];

    public (byte First, byte Second) DyesOn(ApiEquipSlot slot) => DyesIn(workingState, slot);

    // Dyes one channel (0 or 1) of the item, putting it on if its slot shows something else (a mod's gear before its
    // preview). The other channel keeps its dye.
    public bool SetDye(NativeItem item, int channel, byte dye)
    {
        var current = DyesOn(item.Slot);
        var wanted = channel == 0 ? (dye, current.Second) : (current.First, dye);
        if (!Wear(item, wanted))
            return false;
        if (DyesOn(item.Slot) != wanted)
        {
            Status = $"Glamourer did not keep this dye on {item.Name}.";
            return false;
        }
        Status = dye == 0
            ? $"Dye removed from {item.Name}."
            : $"{Dyes.FirstOrDefault(candidate => candidate.Id == dye)?.Name ?? "Dye"} on {item.Name}.";
        return true;
    }

    private static (byte First, byte Second) DyesIn(JObject? state, ApiEquipSlot slot)
    {
        var gear = state?["Equipment"]?[slot.ToString()];
        return ((byte)(gear?["Stain"]?.Value<int>() ?? 0), (byte)(gear?["Stain2"]?.Value<int>() ?? 0));
    }

    // Runs on a background thread, like LoadItems: it must not touch Status or other state read by the render thread.
    private IReadOnlyList<NativeDye> LoadDyes()
    {
        try
        {
            return dataManager.GetExcelSheet<Stain>()
                .Where(stain => stain.RowId is > 0 and <= byte.MaxValue)
                .Select(stain => (Stain: stain, Name: stain.Name.ToString()))
                .Where(entry => !string.IsNullOrWhiteSpace(entry.Name))
                .OrderBy(entry => entry.Stain.Shade).ThenBy(entry => entry.Stain.SubOrder)
                .Select(entry => new NativeDye((byte)entry.Stain.RowId, entry.Name, ImGuiColor(entry.Stain.Color), entry.Stain.Shade))
                .ToArray();
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not read the game's dyes ({ErrorType}).", exception.GetType().Name);
            return [];
        }
    }

    // The Stain sheet's 0xRRGGBB as ImGui's opaque 0xAABBGGRR.
    private static uint ImGuiColor(uint rgb)
        => 0xFF000000u | ((rgb & 0xFFu) << 16) | (rgb & 0xFF00u) | ((rgb >> 16) & 0xFFu);

#if DEBUG
    private static void CheckDyes()
    {
        // The shape of a state Glamourer returns (seen in a saved look, Glamourer 1.7.1.3).
        var state = JObject.Parse("{\"Equipment\":{\"Body\":{\"ItemId\":32806,\"Apply\":true,\"ApplyStain\":true,\"Stain\":12,\"Stain2\":101},\"Hands\":{\"ItemId\":47921}}}");
        if (DyesIn(state, ApiEquipSlot.Body) != (12, 101)
            || DyesIn(state, ApiEquipSlot.Hands) != (0, 0)
            || DyesIn(state, ApiEquipSlot.Feet) != (0, 0)
            || DyesIn(null, ApiEquipSlot.Body) != (0, 0)
            || ImGuiColor(0x123456) != 0xFF563412u)
            throw new InvalidOperationException("Reading a slot's dyes from Glamourer's state failed.");
    }
#endif
}
