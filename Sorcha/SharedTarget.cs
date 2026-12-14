namespace Sorcha;

// One studio opening's copy, or a saved partner look's kept share picked in a later session (ForSaved), or that share alone
// for its Saved looks row (SorchaWindow.PartnerLookRows.cs). The download keeps this object even if the next opening copies
// another target. A save can supply its id after the download starts, so both operations use the same instance.
internal sealed class SharedTarget(PartnerLook? copy, SharedLook? share)
{
    public PartnerLook? Copy { get; } = copy;
    public string? SavedLookId { get; set; }
    public bool HasShare => share is not null;
    // A saved look's files when ForSaved read it; null for a studio opening's copy.
    private IReadOnlyDictionary<string, string>? kept;

    // What a save of this copy keeps of its share (RecipeStore.SavePartnerLook), or null without one.
    public SavedShare? ToSaved() => share is not null && Copy is not null ? new SavedShare(share, [.. Copy.Files.Keys]) : null;

    // A saved partner look that kept its character's share, as its own target: the copy is the saved files at the copy's
    // paths, so they still win. Files gone from disk are left out, as when the partner wears the look (PartnerLook.Saved).
    public static SharedTarget? ForSaved(AppearanceRecipe recipe)
    {
        if (recipe is not { PartnerOnly: true, Share: { } saved } || PartnerLook.Saved(recipe) is not ({ } look, _))
            return null;
        var copyPaths = saved.CopyPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var copyFiles = look.Files.Where(file => copyPaths.Contains(file.Key)).ToDictionary(file => file.Key, file => file.Value, StringComparer.OrdinalIgnoreCase);
        return new SharedTarget(look with { Files = copyFiles }, saved.Look) { SavedLookId = recipe.Id, kept = look.Files };
    }

    // The files the share's installed mods give now, over the files a saved look already has. A later session can miss
    // a mod that only an earlier session's download recognized (Record), so a refresh adds and replaces but never drops.
    public IReadOnlyDictionary<string, string> WithKept(IReadOnlyDictionary<string, string> shared)
    {
        if (kept is null)
            return shared;
        var files = new Dictionary<string, string>(kept, StringComparer.OrdinalIgnoreCase);
        foreach (var (gamePath, file) in shared)
            files[gamePath] = file;
        return files;
    }
    public SharedLookPlan? DressedPlan { get; set; }
    public Task<(Dictionary<string, string> Files, int Unknown)>? Dressing { get; set; }

    private readonly Dictionary<(SharedModRoute Route, string Key, string? Variant), (string Directory, string Name)> received = [];
    // Why a shared mod was not installed this session, by its name in the share.
    private readonly Dictionary<string, string> problems = new(StringComparer.Ordinal);
    private IReadOnlyList<ModChoice>? plannedMods;
    private SharedLookPlan? plan;
    // Missing's text for missingPlan.
    private string? missing;
    private SharedLookPlan? missingPlan;

    public void Record(SharedModStep step, ModChoice installed)
    {
        received[step.Identity] = (installed.Directory, installed.Name);
        problems.Remove(step.Mod.Name);
        plan = null;
    }

    public void Failed(SharedModStep step, string problem)
    {
        problems[step.Mod.Name] = problem;
        missing = null;
    }

    // A new target for the same saved look keeps what an earlier one learned this session: the packages a download
    // recognized under another name, and why the others failed.
    public void KeepFrom(SharedTarget? earlier)
    {
        if (earlier is null || ReferenceEquals(earlier, this))
            return;
        foreach (var (identity, package) in earlier.received)
            received.TryAdd(identity, package);
        foreach (var (name, problem) in earlier.problems)
            problems.TryAdd(name, problem);
        plan = null;
        missing = null;
    }

    // One line per shared mod that is not installed, empty when none: its name, and why when a download failed this
    // session or the share names no page Sorcha downloads from. Kept until the plan or a failure changes, since its
    // tooltip draws it every frame.
    public string Missing(IReadOnlyList<ModChoice> mods)
    {
        if (PlanFor(mods) is not { } current)
            return string.Empty;
        if (missing is null || !ReferenceEquals(current, missingPlan))
        {
            missingPlan = current;
            missing = string.Join("\n", current.Steps.Where(step => step.Route != SharedModRoute.Installed).Select(step =>
                (problems.GetValueOrDefault(step.Mod.Name) ?? step.Reason) is { Length: > 0 } why ? $"{step.Mod.Name.Trim()} ({why})" : step.Mod.Name.Trim()));
        }
        return missing;
    }

    public SharedLookPlan? PlanFor(IReadOnlyList<ModChoice> mods)
    {
        if (share is null)
            return null;
        if (plan is null || !ReferenceEquals(mods, plannedMods))
        {
            plan = SharedLookPlan.For(share, mods, received);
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
        var missing = first.Missing(mods);
        if (missing != "Shared (" + SharedLookPlan.NoPage + ")" || !ReferenceEquals(missing, first.Missing(mods))
            || new SharedTarget(null, null).Missing(mods).Length != 0)
            throw new InvalidOperationException("A missing shared mod is named with where its page is, and the list is kept for its tooltip.");
        first.Failed(before.Downloads.Single(), "No unique match");
        if (first.Missing(mods) != "Shared (No unique match)")
            throw new InvalidOperationException("A failed download says why in its missing line.");
        var queued = first;
        first.SavedLookId = "first";
        next.SavedLookId = "next";
        queued.Record(before.Downloads.Single(), mods[0]);
        if (!queued.MatchesSaved("first") || queued.MatchesSaved(next.SavedLookId) || new SharedTarget(null, null).MatchesSaved(null)
            || queued.PlanFor(mods)?.Installed != 1 || next.PlanFor(mods)?.Installed != 0
            || !ReferenceEquals(queued.PlanFor(mods), queued.PlanFor(mods)) || queued.PlanFor([])?.Installed != 0
            || queued.Missing(mods).Length != 0)
            throw new InvalidOperationException("A late shared install must update only its original target and saved copy.");
        var successor = new SharedTarget(null, share);
        successor.KeepFrom(queued);
        if (successor.PlanFor(mods)?.Installed != 1)
            throw new InvalidOperationException("A new target for the same saved look keeps the packages an earlier download recognized.");

        var copy = new PartnerLook("Friend", new Newtonsoft.Json.Linq.JObject(), new Dictionary<string, string> { ["chara/top.tex"] = "chara/swap.tex" }, "meta");
        var saving = new SharedTarget(copy, share);
        var recipe = new AppearanceRecipe(2, Guid.NewGuid().ToString("N"), "Friend", "{}", [],
            Partner: new LookFiles(new Dictionary<string, string> { ["chara/top.tex"] = "chara/swap.tex", ["chara/body.mdl"] = "chara/old.mdl" }, "meta"),
            PartnerOnly: true, Share: saving.ToSaved());
        if (recipe.Share is not { CopyPaths: ["chara/top.tex"] } || new SharedTarget(null, share).ToSaved() is not null
            || !ReferenceEquals(saving.WithKept(copy.Files), copy.Files)
            || ForSaved(recipe) is not { HasShare: true, Copy: { Files.Count: 1 } laterCopy } later || laterCopy.Files["chara/top.tex"] != "chara/swap.tex"
            || !later.MatchesSaved(recipe.Id) || ForSaved(recipe with { Share = null }) is not null || ForSaved(recipe with { PartnerOnly = false }) is not null)
            throw new InvalidOperationException("A saved partner look keeps its share and the copy's paths, and comes back as its own target.");
        var refreshed = laterCopy.WithShared(later.WithKept(new Dictionary<string, string> { ["CHARA/top.tex"] = "shared top", ["chara/hand.tex"] = "new" }));
        if (refreshed.Files.Count != 3 || refreshed.Files["chara/top.tex"] != "chara/swap.tex" || refreshed.Files["chara/body.mdl"] != "chara/old.mdl"
            || refreshed.Files["chara/hand.tex"] != "new"
            || laterCopy.WithShared(later.WithKept(new Dictionary<string, string> { ["chara/body.mdl"] = "chara/new.mdl" })).Files["chara/body.mdl"] != "chara/new.mdl")
            throw new InvalidOperationException("A saved look's share fills in and replaces its shared files, never the copy's, and keeps those it no longer resolves.");
    }
#endif
}
