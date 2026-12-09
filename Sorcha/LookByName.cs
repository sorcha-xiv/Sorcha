namespace Sorcha;

// The saved look a name typed in chat means (/sorcha wear <look name>, SorchaWindow.WearCommand.cs). Case and repeated
// spaces don't matter, as saved names are already cleaned that way (RecipeStore.CleanName). A name that is no look's
// whole name may be the start of one, so a macro can say "/sorcha wear beach" for "Beach Day". A name that fits several
// looks finds none; Candidates lists them so the player can tell which to type.
internal static class LookByName
{
    public static (AppearanceRecipe? Look, IReadOnlyList<AppearanceRecipe> Candidates) Find(IReadOnlyList<AppearanceRecipe> looks, string typed)
    {
        var name = Clean(typed);
        if (name.Length == 0)
            return (null, []);
        var exact = looks.Where(look => string.Equals(look.Name, name, StringComparison.OrdinalIgnoreCase)).ToArray();
        var matches = exact.Length > 0 ? exact : looks.Where(look => look.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase)).ToArray();
        return (matches.Length == 1 ? matches[0] : null, matches);
    }

    public static string Clean(string typed) => string.Join(" ", typed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    public static void SelfCheck()
    {
        static AppearanceRecipe Look(string name) => new(2, Guid.NewGuid().ToString("N"), name, "{}", []);
        AppearanceRecipe[] looks = [Look("Raid"), Look("Raid Night"), Look("Casual"), Look("Twin"), Look("twin")];
        if (Find(looks, "  raid ").Look != looks[0] || Find(looks, "RAID   night").Look != looks[1] || Find(looks, "ca").Look != looks[2])
            throw new InvalidOperationException("A look's name, whatever its case and spacing, or the start of only one look's name must find that look.");
        if (Find(looks, "ra") is not (null, { Count: 2 }) || Find(looks, "TWIN") is not (null, { Count: 2 }))
            throw new InvalidOperationException("A name that fits several looks must find none and list them.");
        if (Find(looks, "Zed") is not (null, { Count: 0 }) || Find(looks, "   ") is not (null, { Count: 0 }))
            throw new InvalidOperationException("A name that fits no look must find none.");
    }
}
