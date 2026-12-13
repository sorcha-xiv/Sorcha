namespace Sorcha;

// One studio opening's copy. The download keeps this object even if the next opening copies another target.
// A save can supply its id after the download starts, so both operations use the same instance.
internal sealed class SharedTarget(PartnerLook? copy, SharedLook? share)
{
    public PartnerLook? Copy { get; } = copy;
    public string? SavedLookId { get; set; }
    public SharedLookPlan? DressedPlan { get; set; }
    public Task<(Dictionary<string, string> Files, int Unknown)>? Dressing { get; set; }

    private readonly Dictionary<(SharedModRoute Route, string Key), (string Directory, string Name)> received = [];
    private IReadOnlyList<ModChoice>? plannedMods;
    private SharedLookPlan? plan;

    public void Record(SharedModStep step, ModChoice installed)
    {
        received[(step.Route, step.Key)] = (installed.Directory, installed.Name);
        plan = null;
    }

    public SharedLookPlan? PlanFor(IReadOnlyList<ModChoice> mods)
    {
        if (share is null)
            return null;
        if (plan is null || !ReferenceEquals(mods, plannedMods))
        {
            plan = SharedLookPlan.For(share, mods.Select(mod => (mod.Directory, mod.Name, mod.XmaId)), received);
            plannedMods = mods;
        }
        return plan;
    }

    // A later session can wear the exact saved copy. Its own target is always independent.
    public bool MatchesSaved(string? id) => SavedLookId is not null && SavedLookId == id;

#if DEBUG
    internal static void SelfCheck()
    {
        var share = new SharedLook(SharedLook.CurrentVersion, [new SharedMod("Shared", string.Empty, [])]);
        var first = new SharedTarget(null, share);
        var next = new SharedTarget(null, share);
        ModChoice[] mods = [new("installed", "Package", ModCategory.Other, [], [], null, null, [])];
        var before = first.PlanFor(mods)!;
        var queued = first;
        first.SavedLookId = "first";
        next.SavedLookId = "next";
        queued.Record(before.Downloads.Single(), mods[0]);
        if (!queued.MatchesSaved("first") || queued.MatchesSaved(next.SavedLookId) || new SharedTarget(null, null).MatchesSaved(null)
            || queued.PlanFor(mods)?.Installed != 1 || next.PlanFor(mods)?.Installed != 0
            || !ReferenceEquals(queued.PlanFor(mods), queued.PlanFor(mods)) || queued.PlanFor([])?.Installed != 0)
            throw new InvalidOperationException("A late shared install must update only its original target and saved copy.");
    }
#endif
}
