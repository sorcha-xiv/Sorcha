using System.Text.Json;

namespace Sorcha;

// Where an installed mod's animation (.pap) and timeline (.tmb) files sit in its meta.json, for the studio's partner
// (SorchaWindow.Partner.cs): its default files and each option group's. The partner is not the studio actor, so its files
// cannot come from what Penumbra serves the actor: a couple mod split into two mods (XMA bundles such as a "Bottom Loop"
// and a "Top Loop" mod) gives the partner a mod the actor does not wear. Files resolves them the way Penumbra 1.7.2.1's
// Mod.GetData does (decompiled): groups from the highest Priority down, a later group first on a tie, each group's
// enabled options (a multi-choice group's from its options' highest Priority down), then the default files, the first
// file for a game path winning. Combining groups and option conditions are not modelled (none seen in emote mods);
// swaps to game files are left out, since the game serves those without a redirect.
internal sealed record AnimationLayout(IReadOnlyDictionary<string, string> Default, AnimationGroup[] Groups)
{
    public static readonly AnimationLayout None = new(new Dictionary<string, string>(), []);

    // Single-choice groups in which at least two options carry animations: often which half of a two-person animation a
    // character plays (e.g. a group "I Am Kissing Partner:" with Off, Partner 1 and Partner 2), sometimes variants of one
    // animation. Nothing tells the two apart, so the details panel lets the player pick the partner's option.
    public AnimationGroup[] Parts { get; } = [.. Groups.Where(group => group.Single && group.Options.Count(option => option.Animations.Count > 0) >= 2)];

    // Game path -> full file path for the given choices (group -> enabled options; a group without one takes defaults,
    // Penumbra's DefaultSettings as ModFiles.Defaults reads them). Only files inside modFolder are kept: meta.json is untrusted.
    public Dictionary<string, string> Files(IReadOnlyDictionary<string, string[]> choices, IReadOnlyDictionary<string, string[]> defaults, string modFolder)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modFolder)) + Path.DirectorySeparatorChar;
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var group in Groups.Reverse().OrderByDescending(group => group.Priority))
        {
            var enabled = choices.GetValueOrDefault(group.Name) ?? defaults.GetValueOrDefault(group.Name) ?? [];
            var options = group.Options.Where(option => enabled.Contains(option.Name, StringComparer.Ordinal));
            foreach (var option in group.Single ? options.Take(1) : options.OrderByDescending(option => option.Priority))
                Add(option.Animations);
        }
        Add(Default);
        return files;

        void Add(IReadOnlyDictionary<string, string> animations)
        {
            foreach (var (path, relative) in animations)
                if (!files.ContainsKey(path) && FileIn(root, relative) is { } file)
                    files[path] = file;
        }
    }

    // The full path of a mod file, or null when it would leave the mod's folder (root ends with a separator).
    public static string? FileIn(string root, string relative)
    {
        var local = relative.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        if (Path.IsPathRooted(local))
            return null;
        var file = Path.GetFullPath(Path.Combine(root, local));
        return file.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? file : null;
    }

    public static AnimationLayout Read(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return None;
        var defaults = root.TryGetProperty("DefaultData", out var data) ? Animations(data) : new Dictionary<string, string>();
        var groups = new List<AnimationGroup>();
        if (root.TryGetProperty("Groups", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var group in list.EnumerateArray())
            {
                if (group.ValueKind != JsonValueKind.Object
                    || !group.TryGetProperty("Name", out var name) || name.ValueKind != JsonValueKind.String
                    || !group.TryGetProperty("Type", out var type) || type.GetString() is not ("Single" or "Multi")
                    || !group.TryGetProperty("Options", out var options) || options.ValueKind != JsonValueKind.Array)
                    continue;
                var read = options.EnumerateArray()
                    .Where(option => option.ValueKind == JsonValueKind.Object && option.TryGetProperty("Name", out var optionName)
                        && optionName.ValueKind == JsonValueKind.String)
                    .Select(option => new AnimationOption(option.GetProperty("Name").GetString()!, Priority(option), Animations(option)))
                    .ToArray();
                // Kept in the file's order even without animations: priorities and ties depend on it, and Off is a choice.
                groups.Add(new AnimationGroup(name.GetString()!, type.GetString() == "Single", Priority(group), read));
            }
        return new AnimationLayout(defaults, [.. groups]);
    }

    private static int Priority(JsonElement element)
        => element.TryGetProperty("Priority", out var priority) && priority.TryGetInt32(out var value) ? value : 0;

    private static Dictionary<string, string> Animations(JsonElement container)
    {
        var animations = new Dictionary<string, string>(StringComparer.Ordinal);
        if (container.ValueKind != JsonValueKind.Object || !container.TryGetProperty("Files", out var files) || files.ValueKind != JsonValueKind.Object)
            return animations;
        foreach (var file in files.EnumerateObject())
        {
            var path = file.Name.Replace('\\', '/').ToLowerInvariant();
            if ((path.EndsWith(".pap", StringComparison.Ordinal) || path.EndsWith(".tmb", StringComparison.Ordinal))
                && file.Value.ValueKind == JsonValueKind.String && file.Value.GetString() is { Length: > 0 } relative)
                animations[path] = relative;
        }
        return animations;
    }

#if DEBUG
    public static void SelfCheck()
    {
        const string sit = "chara/human/c1801/animation/a0001/bt_common/emote/s_pose01_loop.pap";
        const string dance = "chara/human/c0101/animation/a0001/bt_common/emote/harvestdance_loop.pap";
        // [Mittens] Making out's group, trimmed, plus a default dance, a higher-priority checkbox group that overrides it,
        // a group of textures only, and options that try to leave the mod's folder.
        const string meta = """
            { "DefaultData": { "Files": { "chara/human/c0101/animation/a0001/bt_common/emote/harvestdance_loop.pap": "default.pap" } },
              "Groups": [
              { "Type": "Single", "Name": "I Am Kissing Partner:", "Options": [
                { "Name": "Off" },
                { "Name": "Partner 1", "Files": { "Chara\\Human\\C1801\\animation\\a0001\\bt_common\\emote\\s_pose01_loop.pap": "partner 1\\a.pap" } },
                { "Name": "Partner 2", "Files": { "chara/human/c1801/animation/a0001/bt_common/emote/s_pose01_loop.pap": "partner 2\\a.pap",
                  "chara/human/c1801/obj/body/b0001/texture/c1801b0001_base.tex": "skin.tex" } },
                { "Name": "Escape", "Files": { "chara/human/c1801/animation/a0001/bt_common/emote/s_pose01_loop.pap": "..\\elsewhere\\a.pap" } },
                { "Name": "Rooted", "Files": { "chara/human/c1801/animation/a0001/bt_common/emote/s_pose01_loop.pap": "C:\\x.pap" } } ] },
              { "Type": "Multi", "Name": "Extras", "Priority": 2, "Options": [
                { "Name": "Low", "Files": { "chara/human/c0101/animation/a0001/bt_common/emote/harvestdance_loop.pap": "low.pap" } },
                { "Name": "High", "Priority": 1, "Files": { "chara/human/c0101/animation/a0001/bt_common/emote/harvestdance_loop.pap": "high.pap" } } ] },
              { "Type": "Single", "Name": "Skin", "Options": [ { "Name": "A", "Files": { "a.tex": "a.tex" } }, { "Name": "B", "Files": { "a.tex": "b.tex" } } ] }
            ] }
            """;
        using var document = JsonDocument.Parse(meta, new JsonDocumentOptions { AllowTrailingCommas = true });
        var layout = Read(document.RootElement);
        if (layout.Parts is not [{ Name: "I Am Kissing Partner:", Options: [{ Name: "Off", Animations.Count: 0 }, { Name: "Partner 1" }, ..] }]
            || layout.Groups.Length != 3)
            throw new InvalidOperationException("Animation layout reading failed.");

        var folder = Path.Combine(Path.GetTempPath(), "sorcha-layout");
        var defaults = new Dictionary<string, string[]> { ["I Am Kissing Partner:"] = ["Off"], ["Extras"] = [] };
        Dictionary<string, string> With(string part, params string[] extras)
            => layout.Files(new Dictionary<string, string[]> { ["I Am Kissing Partner:"] = [part], ["Extras"] = extras }, defaults, folder);
        var second = With("Partner 2");
        var off = layout.Files(new Dictionary<string, string[]>(), defaults, folder);
        var both = With("Partner 1", "Low", "High");
        var low = With("Partner 1", "Low");
        if (second.GetValueOrDefault(sit) != Path.Combine(folder, "partner 2", "a.pap") || second.GetValueOrDefault(dance) != Path.Combine(folder, "default.pap")
            || off.ContainsKey(sit) || off.Count != 1
            || With("Escape").ContainsKey(sit) || With("Rooted").ContainsKey(sit)
            || both.GetValueOrDefault(dance) != Path.Combine(folder, "high.pap") || low.GetValueOrDefault(dance) != Path.Combine(folder, "low.pap")
            || both.GetValueOrDefault(sit) != Path.Combine(folder, "partner 1", "a.pap"))
            throw new InvalidOperationException("Animation file resolving failed.");
    }
#endif
}

// A Single or Multi option group, in meta.json's order. Its options' Animations: game path (lower case, forward slashes)
// -> file inside the mod's folder, as meta.json gives it (untrusted; AnimationLayout.Files keeps only files inside it).
internal sealed record AnimationGroup(string Name, bool Single, int Priority, AnimationOption[] Options);

internal sealed record AnimationOption(string Name, int Priority, IReadOnlyDictionary<string, string> Animations);
