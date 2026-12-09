using Dalamud.Game;
using Lumina.Excel.Sheets;

namespace Sorcha;

// The game's gear by English name for GearSlots, whatever the client's language: online mods describe what they
// replace in English.
internal sealed partial class GlamourerPreview
{
    // Started with the equipment catalog by Refresh, once per plugin load.
    private Task<GearSlots>? gearNames;

    // Null until the background load has finished.
    public GearSlots? GearNames => gearNames is { IsCompletedSuccessfully: true } loaded ? loaded.Result : null;

    // Runs on a background thread, like LoadItems: it must not touch Status or other state read by the render thread.
    private GearSlots LoadGearNames()
    {
        try
        {
            var sheet = dataManager.GetExcelSheet<Item>(ClientLanguage.English);
            return new GearSlots(sheet
                .Where(item => item.RowId > 0 && item.ModelMain != 0 && item.EquipSlotCategory.RowId > 0)
                .Select(item => (item.Name.ToString(), Slots(item.EquipSlotCategory.Value)
                    .Aggregate(ModCategory.None, (all, slot) => all | CategoryFor(slot)))));
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not read the game's English item names ({ErrorType}).", exception.GetType().Name);
            return new GearSlots([]);
        }
    }
}
