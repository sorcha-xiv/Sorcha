namespace Sorcha;

// The two sheets have separate row numbers. Penumbra identifies the shared ModelChara row, which can
// belong to several mounts or minions. Keep all matches so the player can choose between them.
internal sealed record CompanionChoice(ModCategory Part, short Id, uint Model, string Name, uint Icon = 0)
{
    public string Number { get; } = Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

internal sealed class CompanionCatalog
{
    private readonly CompanionChoice[] mounts;
    private readonly CompanionChoice[] minions;
    private readonly ILookup<uint, CompanionChoice> byModel;

    public CompanionCatalog(IEnumerable<CompanionChoice> rows)
    {
        var sorted = rows.Where(row => row.Id > 0 && row.Model > 0)
            .OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ThenBy(row => row.Id).ToArray();
        mounts = sorted.Where(row => row.Part == ModCategory.Mounts).ToArray();
        minions = sorted.Where(row => row.Part == ModCategory.Minions).ToArray();
        byModel = sorted.ToLookup(row => row.Model);
    }

    public IReadOnlyList<CompanionChoice> For(ModCategory part)
        => part == ModCategory.Mounts ? mounts : minions;

    public IReadOnlyList<CompanionChoice> Search(ModCategory part, string text)
    {
        var all = For(part);
        var term = text.Trim();
        return term.Length == 0 ? all : all.Where(row => row.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
            || row.Number == term).ToArray();
    }

    public CompanionChoice[] ReplacedBy(IEnumerable<uint> models)
        => [.. models.Distinct().SelectMany(model => byModel[model]).OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase)];

    public static CompanionChoice? Pick(IReadOnlyList<CompanionChoice> choices, ModCategory part, CompanionChoice? selected)
        => selected is not null && selected.Part == part && choices.Contains(selected) ? selected
            : choices.FirstOrDefault(choice => choice.Part == part)
                ?? choices.FirstOrDefault(choice => choice.Part == ModCategory.Mounts) ?? choices.FirstOrDefault();

#if DEBUG
    public static void SelfCheck()
    {
        var mount = new CompanionChoice(ModCategory.Mounts, 1, 33, "Mount");
        var minion = new CompanionChoice(ModCategory.Minions, 1, 44, "Minion");
        var second = new CompanionChoice(ModCategory.Minions, 2, 44, "Other");
        var catalog = new CompanionCatalog([second, mount, minion, mount with { Model = 0 }, minion with { Id = 0 }]);
        var both = catalog.ReplacedBy([44, 33, 44, 999]);
        if (!catalog.For(ModCategory.Mounts).SequenceEqual([mount]) || !catalog.For(ModCategory.Minions).SequenceEqual([minion, second])
            || !catalog.Search(ModCategory.Minions, "OTHER").SequenceEqual([second])
            || !catalog.Search(ModCategory.Mounts, "1").SequenceEqual([mount])
            || !catalog.ReplacedBy([44]).SequenceEqual([minion, second]) || both.Length != 3
            || Pick(both, ModCategory.Mounts, null) != mount || Pick(both, ModCategory.Minions, second) != second
            || Pick(both, ModCategory.None, null) != mount || Pick(both, ModCategory.Minions, mount) != minion
            || Pick([], ModCategory.Mounts, null) is not null
            || ModCatalog.ClassifyMod("Hair", "Hair", ModCatalog.Companions | ModCategory.Hair) != ModCatalog.Companions)
            throw new InvalidOperationException("Companion previews must match the model, keep shared targets and respect the selected row.");
    }
#endif
}
