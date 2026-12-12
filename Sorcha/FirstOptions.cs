namespace Sorcha;

// The choices that turn on a mod's first options of one kind (animations, AnimationLayout.FirstAnimations; gear models,
// ModFiles.FirstModels) when neither its default files nor its default choices turn any on, so its preview shows the mod
// instead of the game's own emote or gear: the first option of that kind in each group that has one, a checkbox group
// keeping its defaults. Empty when the defaults already turn one on. SorchaWindow.SelectMod starts a mod's options
// from them; the player can pick other options as usual.
internal static class FirstOptions
{
    // An option group, its options in meta.json order and whether each holds a file of the kind.
    internal sealed record Group(string Name, bool Single, IReadOnlyList<(string Name, bool Has)> Options);

    public static Dictionary<string, string[]> Of(bool defaultHas, IEnumerable<Group> groups, IReadOnlyDictionary<string, string[]> defaults)
    {
        var choices = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (defaultHas)
            return choices;
        foreach (var group in groups)
        {
            var enabled = defaults.GetValueOrDefault(group.Name) ?? [];
            var on = group.Options.Where(option => enabled.Contains(option.Name, StringComparer.Ordinal));
            if ((group.Single ? on.Take(1) : on).Any(option => option.Has))
            {
                choices.Clear();
                return choices;
            }
            if (group.Options.Where(option => option.Has).Select(option => option.Name).FirstOrDefault() is { } first)
                choices[group.Name] = group.Single ? [first] : [.. enabled.Intersect(group.Options.Select(option => option.Name)), first];
        }
        return choices;
    }
}
