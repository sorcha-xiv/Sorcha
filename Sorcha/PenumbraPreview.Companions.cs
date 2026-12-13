using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace Sorcha;

internal sealed partial class PenumbraPreview
{
    public CompanionCatalog Companions { get; }

    // The native setup calls take signed shorts. Read the model sheets once, independently of the
    // player's unlocks. Some valid rows lack a localized name.
    private static IEnumerable<CompanionChoice> ReadCompanions(IDataManager data)
    {
        foreach (var row in data.GetExcelSheet<Mount>())
            if (row.RowId is > 0 and <= (uint)short.MaxValue && row.ModelChara.RowId != 0)
                yield return Choice(ModCategory.Mounts, row.RowId, row.ModelChara.RowId, row.Singular.ToString(), row.Icon);
        foreach (var row in data.GetExcelSheet<Companion>())
            if (row.RowId is > 0 and <= (uint)short.MaxValue && row.Model.RowId != 0)
                yield return Choice(ModCategory.Minions, row.RowId, row.Model.RowId, row.Singular.ToString(), row.Icon);

        static CompanionChoice Choice(ModCategory part, uint id, uint model, string name, uint icon)
            => new(part, (short)id, model, string.IsNullOrWhiteSpace(name)
                ? $"{(part == ModCategory.Mounts ? "Mount" : "Minion")} #{id}" : name.Trim(), icon);
    }

    private CompanionChoice[] CompanionTargets(IReadOnlyDictionary<string, object?>? items)
        => items is null ? [] : Companions.ReplacedBy(items.Values.OfType<ModelChara>().Select(model => model.RowId));
}
