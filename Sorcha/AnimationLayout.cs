using System.Text.Json;

namespace Sorcha;

// Where an installed mod's animation (.pap) and timeline (.tmb) files sit in its meta.json, for the studio's partner
// (SorchaWindow.Partner.cs): its default files and each option group's. The partner is not the studio actor, so its files
// cannot come from what Penumbra serves the actor: a couple mod split into two mods (XMA bundles such as a "Bottom Loop"
// and a "Top Loop" mod) gives the partner a mod the actor does not wear. Files resolves them the way Penumbra 1.7.2.1's
// Mod.GetData does (decompiled): groups from the highest Priority down, a later group first on a tie, each group's
// enabled options (a multi-choice group's from its options' highest Priority down), then the default files, the first
// file for a game path winning, a container's files before its swaps. A Combining group's options are flags, and its
// container at the bit mask of the enabled ones (option i is bit i) holds the files (CombiningModGroup.AddData). Option
// conditions and Imc groups (which carry no files) are not modelled. Swaps to other game files (FileSwaps: an NPC's or another emote's animation) count
// too: the partner does not wear the mod, so without them it plays the game's own emote. ReadLook keeps a look's files
// instead (every chara/ file but animations), the same way, for a shared look's mods on the partner
// (PenumbraPreview.SharedLookFiles); its "animations" are then those files, and Parts and FirstAnimations mean nothing.
// A mod with no animation or timeline has its effect files (vfx/) as its "animations": they are all an emote effect mod
// (EmoteEffects) shows, on the actor and on the partner.
internal sealed record AnimationLayout(IReadOnlyDictionary<string, string> Default, IReadOnlyDictionary<string, string> DefaultSwaps, AnimationGroup[] Groups)
{
    public static readonly AnimationLayout None = new(new Dictionary<string, string>(), new Dictionary<string, string>(), []);

    // Single-choice groups in which at least two options carry animations: often which half of a two-person animation a
    // character plays (e.g. a group "I Am Kissing Partner:" with Off, Partner 1 and Partner 2), sometimes variants of one
    // animation. Nothing tells the two apart, so the details panel lets the player pick the partner's option.
    public AnimationGroup[] Parts { get; } = [.. Groups.Where(group => group.Single && group.Options.Count(option => option.HasAnimations) >= 2)];

    // Every game path it holds, in any option.
    public IEnumerable<string> Paths => Default.Keys.Concat(DefaultSwaps.Keys)
        .Concat(Groups.SelectMany(group => group.Options.Concat(group.Containers ?? []))
            .SelectMany(option => option.Animations.Keys.Concat(option.Swaps.Keys)));

    // Game path -> full file path, or the game path a swap serves, for the given choices (group -> enabled options; a
    // group without one takes defaults, Penumbra's DefaultSettings as ModFiles.Defaults reads them). Only files inside
    // modFolder are kept: meta.json is untrusted.
    public Dictionary<string, string> Files(IReadOnlyDictionary<string, string[]> choices, IReadOnlyDictionary<string, string[]> defaults, string modFolder)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modFolder)) + Path.DirectorySeparatorChar;
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var group in Groups.Reverse().OrderByDescending(group => group.Priority))
        {
            var enabled = choices.GetValueOrDefault(group.Name) ?? defaults.GetValueOrDefault(group.Name) ?? [];
            if (group.Containers is { } containers)
            {
                var mask = 0;
                for (var index = 0; index < group.Options.Length; index++)
                    if (enabled.Contains(group.Options[index].Name, StringComparer.Ordinal))
                        mask |= 1 << index;
                Add(containers[mask].Animations, containers[mask].Swaps);
                continue;
            }
            var options = group.Options.Where(option => enabled.Contains(option.Name, StringComparer.Ordinal));
            foreach (var option in group.Single ? options.Take(1) : options.OrderByDescending(option => option.Priority))
                Add(option.Animations, option.Swaps);
        }
        Add(Default, DefaultSwaps);
        return files;

        void Add(IReadOnlyDictionary<string, string> animations, IReadOnlyDictionary<string, string> swaps)
        {
            foreach (var (path, relative) in animations)
                if (!files.ContainsKey(path) && FileIn(root, relative) is { } file)
                    files[path] = file;
            foreach (var (path, target) in swaps)
                files.TryAdd(path, target);
        }
    }

    // The choices that play a mod whose defaults turn on none of its animations (Glimpse of us, XMA 66098: each emote's
    // animations are options of a checkbox group with nothing checked, so its preview played the game's own emote and its
    // partner got no file): FirstOptions with animations as the kind.
    public Dictionary<string, string[]> FirstAnimations(IReadOnlyDictionary<string, string[]> defaults)
        => FirstOptions.Of(Default.Count > 0 || DefaultSwaps.Count > 0,
            Groups.Select(group => new FirstOptions.Group(group.Name, group.Single, [.. group.Options.Select(option => (option.Name, option.HasAnimations))])),
            defaults);

    // For a partner of the actor's gender: each animation the files give the other gender of a race also served to that
    // race's own gender in its place, so the partner plays the other half of a couple emote instead of the actor's half on
    // the actor's spot. Couple mods give each gender its own part under the same file name (XMA 43160: every male race's
    // path gets the c0101 dancer, every female race's the c0801 one). Race codes pair up, odd male and even female (c0101
    // and c0201 up to c1701 and c1801); a race the files give no other-gender part keeps its own.
    public static Dictionary<string, string> OtherGendersPart(IReadOnlyDictionary<string, string> files)
    {
        var swapped = new Dictionary<string, string>(files, StringComparer.Ordinal);
        foreach (var (path, file) in files)
            if (RaceOf(path) is { } race)
                swapped[WithRace(path, race % 2 == 1 ? race + 1 : race - 1)] = file;
        return swapped;
    }

    // The files with each body animation made to fit the race it is served to, and also served to the races they leave
    // out. A mod often replaces one race's file only ("M Roe Hroth", "tall slim race"), so a partner of a race the game
    // sends to another file would play the game's own emote. A race left out gets its own gender's file, the one most races share first (c0101, c0801) and a Lalafell's
    // last, else the other gender's, among those its body takes (fits: race and file, AnimationSkeletons). When it takes
    // none, it gets a copy fitted to every body (fitted: a file to its copy, or null when it cannot be), of the first of
    // them that has one. Face animations belong to one race's face and stay as they are.
    public static Dictionary<string, string> ForEveryRace(IReadOnlyDictionary<string, string> files, Func<int, string, bool> fits, Func<string, string?> fitted)
    {
        var filled = new Dictionary<string, string>(files, StringComparer.Ordinal);
        foreach (var animation in files.Keys.Where(IsBodyAnimation).GroupBy(path => WithRace(path, 1), StringComparer.Ordinal))
        {
            var given = animation.ToDictionary(path => RaceOf(path)!.Value, path => files[path]);
            for (var race = 1; race <= LastRace; race++)
            {
                string[] choices = given.TryGetValue(race, out var own) ? [own]
                    : [.. given.OrderBy(from => ((from.Key - race) % 2 != 0, from.Key is 11 or 12, from.Key is not (1 or 8), from.Key)).Select(from => from.Value)];
                if ((choices.FirstOrDefault(file => fits(race, file)) ?? choices.Select(fitted).FirstOrDefault(copy => copy is not null)) is { } best)
                    filled[WithRace(animation.Key, race)] = best;
            }
        }
        return filled;
    }

    // An emote's or pose's loop among files: every race's file for it, by race (1 to 18).
    public static Dictionary<int, string> LoopFiles(IReadOnlyDictionary<string, string> files, string loopKey)
    {
        var ending = $"/animation/a0001/bt_common/{loopKey}.pap";
        return files.Where(file => file.Key.EndsWith(ending, StringComparison.OrdinalIgnoreCase) && RaceOf(file.Key) is not null)
            .GroupBy(file => RaceOf(file.Key)!.Value).ToDictionary(race => race.Key, race => race.First().Value);
    }

    private const string HumanRoot = "chara/human/c";
    private const int LastRace = 18;

    // The race and gender of a character animation's game path (chara/human/cXXYY/animation/...): its XX, or null.
    private static int? RaceOf(string path)
        => path.StartsWith(HumanRoot, StringComparison.Ordinal) && path.Length >= HumanRoot.Length + 4
            && int.TryParse(path.AsSpan(HumanRoot.Length, 2), out var race) && race is >= 1 and <= LastRace
            && path.AsSpan(HumanRoot.Length + 4).StartsWith("/animation/", StringComparison.Ordinal)
                ? race
                : null;

    private static bool IsBodyAnimation(string path)
        => RaceOf(path) is not null && path.AsSpan(HumanRoot.Length + 4).StartsWith("/animation/a", StringComparison.Ordinal);

    private static string WithRace(string path, int race)
        => string.Concat(HumanRoot, race.ToString("D2", System.Globalization.CultureInfo.InvariantCulture), path.AsSpan(HumanRoot.Length + 2));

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
        => Read(root, IsAnimationPath) is var layout && layout.Paths.Any() ? layout : Read(root, IsEffectPath);

    public static AnimationLayout ReadLook(JsonElement root) => Read(root, IsLookPath);

    // The options of choices (group -> enabled options) this layout has no such group or option for: a sender's copy of
    // the mod that differs from this one.
    public int UnknownChoices(IReadOnlyDictionary<string, string[]> choices)
        => choices.Sum(choice => Groups.FirstOrDefault(group => group.Name == choice.Key) is { } group
            ? choice.Value.Count(option => !group.Options.Any(known => known.Name == option))
            : choice.Value.Length);

    // keep: the game paths (lower case, forward slashes) kept, for files and for both ends of a swap.
    private static AnimationLayout Read(JsonElement root, Func<string, bool> keep)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return None;
        var hasData = root.TryGetProperty("DefaultData", out var data);
        var defaults = hasData ? Animations(data, keep) : new Dictionary<string, string>();
        var defaultSwaps = hasData ? Swaps(data, keep) : new Dictionary<string, string>();
        var groups = new List<AnimationGroup>();
        if (root.TryGetProperty("Groups", out var list) && list.ValueKind == JsonValueKind.Array)
            foreach (var group in list.EnumerateArray())
            {
                if (group.ValueKind != JsonValueKind.Object
                    || !group.TryGetProperty("Name", out var name) || name.ValueKind != JsonValueKind.String
                    || !group.TryGetProperty("Type", out var type) || type.GetString() is not ("Single" or "Multi" or "Combining")
                    || !group.TryGetProperty("Options", out var options) || options.ValueKind != JsonValueKind.Array)
                    continue;
                var read = options.EnumerateArray()
                    .Where(option => option.ValueKind == JsonValueKind.Object && option.TryGetProperty("Name", out var optionName)
                        && optionName.ValueKind == JsonValueKind.String)
                    .Select(option => new AnimationOption(option.GetProperty("Name").GetString()!, Priority(option), Animations(option, keep), Swaps(option, keep)))
                    .ToArray();
                AnimationOption[]? containers = null;
                if (type.GetString() == "Combining")
                {
                    // One container per combination of its options (Penumbra allows at most 8); any other count is not
                    // a group Penumbra would load.
                    containers = group.TryGetProperty("Containers", out var containerList) && containerList.ValueKind == JsonValueKind.Array
                        ? [.. containerList.EnumerateArray().Select(container => new AnimationOption(string.Empty, 0, Animations(container, keep), Swaps(container, keep)))]
                        : [];
                    if (read.Length > 8 || containers.Length != 1 << read.Length)
                        continue;
                }
                // Kept in the file's order even without animations: priorities and ties depend on it, and Off is a choice.
                groups.Add(new AnimationGroup(name.GetString()!, type.GetString() == "Single", Priority(group), read, containers));
            }
        return new AnimationLayout(defaults, defaultSwaps, [.. groups]);
    }

    private static int Priority(JsonElement element)
        => element.TryGetProperty("Priority", out var priority) && priority.TryGetInt32(out var value) ? value : 0;

    private static Dictionary<string, string> Animations(JsonElement container, Func<string, bool> keep)
    {
        var animations = new Dictionary<string, string>(StringComparer.Ordinal);
        if (container.ValueKind != JsonValueKind.Object || !container.TryGetProperty("Files", out var files) || files.ValueKind != JsonValueKind.Object)
            return animations;
        foreach (var file in files.EnumerateObject())
        {
            var path = file.Name.Replace('\\', '/').ToLowerInvariant();
            if (keep(path) && file.Value.ValueKind == JsonValueKind.String && file.Value.GetString() is { Length: > 0 } relative)
                animations[path] = relative;
        }
        return animations;
    }

    // A container's swaps of an animation to another game animation: game path -> the game path served in its place.
    private static Dictionary<string, string> Swaps(JsonElement container, Func<string, bool> keep)
    {
        var swaps = new Dictionary<string, string>(StringComparer.Ordinal);
        if (container.ValueKind != JsonValueKind.Object || !container.TryGetProperty("FileSwaps", out var list) || list.ValueKind != JsonValueKind.Object)
            return swaps;
        foreach (var swap in list.EnumerateObject())
        {
            var path = swap.Name.Replace('\\', '/').ToLowerInvariant();
            if (keep(path) && swap.Value.ValueKind == JsonValueKind.String
                && swap.Value.GetString()?.Replace('\\', '/').ToLowerInvariant() is { } target && keep(target)
                && !target.StartsWith('/') && !target.Contains(':', StringComparison.Ordinal) && !target.Split('/').Contains(".."))
                swaps[path] = target;
        }
        return swaps;
    }

    private static bool IsAnimationPath(string path)
        => path.EndsWith(".pap", StringComparison.Ordinal) || path.EndsWith(".tmb", StringComparison.Ordinal);

    private static bool IsEffectPath(string path) => path.StartsWith("vfx/", StringComparison.Ordinal);

    // A character's own files, the part of a look the partner can show: animations stay the emote's (PartnerLook.Redirects
    // leaves them out of a copy too), and UI, sound or world files never show on a character.
    private static bool IsLookPath(string path) => path.StartsWith("chara/", StringComparison.Ordinal) && !IsAnimationPath(path);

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

        // A couple emote made of swaps to the game's own animations (an NPC's on the giver, a cutscene's on the taker), in
        // two options, with swaps that try to leave the game's paths and a file that outranks a swap of the same path.
        const string comfort = "chara/human/c0101/animation/a0001/bt_common/emote/comfort.pap";
        const string swapMeta = """
            { "DefaultData": { "FileSwaps": { "chara/human/c0101/animation/a0001/bt_common/emote/sulk.pap": "chara/action/event_base/hug.pap",
                "chara/human/c0101/animation/a0001/bt_common/emote/kneel.pap": "C:/x.pap" } },
              "Groups": [ { "Type": "Single", "Name": "I am", "Options": [
                { "Name": "Giver", "FileSwaps": { "Chara\\Human\\C0101\\animation\\a0001\\bt_common\\emote\\comfort.pap": "chara/action/npc/give.pap" } },
                { "Name": "Taker", "FileSwaps": { "chara/human/c0101/animation/a0001/bt_common/emote/comfort.pap": "chara/action/npc/take.pap",
                  "chara/human/c0101/animation/a0001/bt_common/emote/wave.pap": "../wave.pap" } },
                { "Name": "Own file", "Files": { "chara/human/c0101/animation/a0001/bt_common/emote/comfort.pap": "own.pap" },
                  "FileSwaps": { "chara/human/c0101/animation/a0001/bt_common/emote/comfort.pap": "chara/action/npc/give.pap" } } ] } ] }
            """;
        using var swapDocument = JsonDocument.Parse(swapMeta);
        var swapped = Read(swapDocument.RootElement);
        var swapFolder = Path.Combine(Path.GetTempPath(), "sorcha-swaps");
        Dictionary<string, string> As(string part)
            => swapped.Files(new Dictionary<string, string[]> { ["I am"] = [part] }, new Dictionary<string, string[]>(), swapFolder);
        var taker = As("Taker");
        if (swapped.Parts is not [{ Name: "I am" }] || As("Giver").GetValueOrDefault(comfort) != "chara/action/npc/give.pap"
            || taker.GetValueOrDefault(comfort) != "chara/action/npc/take.pap" || taker.Count != 2
            || taker.GetValueOrDefault("chara/human/c0101/animation/a0001/bt_common/emote/sulk.pap") != "chara/action/event_base/hug.pap"
            || As("Own file").GetValueOrDefault(comfort) != Path.Combine(swapFolder, "own.pap"))
            throw new InvalidOperationException("A couple emote made of swaps must give the partner its swaps.");

        // Glimpse of us, trimmed: every animation behind a checkbox that is off, beside a group with a non-animated default.
        const string silentMeta = """
            { "Groups": [
              { "Type": "Multi", "Name": "/comfort", "Options": [
                { "Name": "With Expression", "Files": { "chara/human/c0101/animation/a0001/bt_common/emote/comfort.pap": "a.pap" } },
                { "Name": "Without Expression", "Files": { "chara/human/c0101/animation/a0001/bt_common/emote/comfort.pap": "b.pap" } } ] },
              { "Type": "Multi", "Name": "Extras", "Options": [ { "Name": "Ring", "Files": { "a.mdl": "a.mdl" } },
                { "Name": "Sit", "FileSwaps": { "chara/human/c0101/animation/a0001/bt_common/emote/sit.pap": "chara/human/c0101/animation/a0001/bt_common/emote/kneel.pap" } } ] },
              { "Type": "Single", "Name": "Skin", "Options": [ { "Name": "A", "Files": { "a.tex": "a.tex" } } ] } ] }
            """;
        using var silentDocument = JsonDocument.Parse(silentMeta);
        var silent = Read(silentDocument.RootElement);
        var silentDefaults = new Dictionary<string, string[]> { ["/comfort"] = [], ["Extras"] = ["Ring"], ["Skin"] = ["A"] };
        if (silent.FirstAnimations(silentDefaults) is not { Count: 2 } first || !first["/comfort"].SequenceEqual(["With Expression"])
            || !first["Extras"].SequenceEqual(["Ring", "Sit"])
            || silent.FirstAnimations(new Dictionary<string, string[]> { ["/comfort"] = ["Without Expression"] }).Count != 0
            || layout.FirstAnimations(new Dictionary<string, string[]>()).Count != 0)
            throw new InvalidOperationException("A mod whose defaults play none of its animations must get its first ones on.");

        // An emote effect mod's effects behind a checkbox that is off, and the same effects beside an animation.
        const string effect = "vfx/emote_sp/bubble_emt/eff/em_bubble1_0c.avfx";
        using var effectDocument = JsonDocument.Parse($$"""
            { "Groups": [ { "Type": "Multi", "Name": "Color", "Options": [ { "Name": "Pink", "Files": { "{{effect}}": "pink.avfx", "a.tex": "a.tex" } } ] } ] }
            """);
        using var bothDocument = JsonDocument.Parse($$"""{ "DefaultData": { "Files": { "{{effect}}": "a.avfx", "{{dance}}": "a.pap" } } }""");
        var effectOnly = Read(effectDocument.RootElement);
        if (!effectOnly.Paths.SequenceEqual([effect]) || !Read(bothDocument.RootElement).Paths.SequenceEqual([dance])
            || !effectOnly.FirstAnimations(new Dictionary<string, string[]> { ["Color"] = [] })["Color"].SequenceEqual(["Pink"]))
            throw new InvalidOperationException("A mod's effects are its animations only when it has no animation.");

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

        var look = ReadLook(document.RootElement).Files(new Dictionary<string, string[]> { ["I Am Kissing Partner:"] = ["Partner 2"] }, defaults, folder);
        if (look.Count != 1 || look.GetValueOrDefault("chara/human/c1801/obj/body/b0001/texture/c1801b0001_base.tex") != Path.Combine(folder, "skin.tex")
            || layout.UnknownChoices(new Dictionary<string, string[]> { ["I Am Kissing Partner:"] = ["Off", "Partner 9"], ["Gone"] = ["X"] }) != 2)
            throw new InvalidOperationException("A look's layout keeps a character's files but animations, and counts the choices this copy of the mod lacks.");

        // Rue+'s Combining groups, trimmed: two flags and a container per combination, beside one with a container missing.
        const string combiningMeta = """
            { "Groups": [
              { "Type": "Combining", "Name": "Body", "Options": [ { "Name": "Soft" }, { "Name": "Big" } ], "Containers": [ { },
                { "Files": { "chara/a.mdl": "soft.mdl" } }, { "Files": { "chara/a.mdl": "big.mdl" } }, { "Files": { "chara/a.mdl": "both.mdl" } } ] },
              { "Type": "Combining", "Name": "Broken", "Options": [ { "Name": "X" } ], "Containers": [ { } ] } ] }
            """;
        using var combiningDocument = JsonDocument.Parse(combiningMeta);
        var combining = ReadLook(combiningDocument.RootElement);
        string? BodyFile(params string[] flags)
            => combining.Files(new Dictionary<string, string[]> { ["Body"] = flags }, new Dictionary<string, string[]>(), folder).GetValueOrDefault("chara/a.mdl");
        if (combining.Groups.Length != 1 || BodyFile("Big", "Soft") != Path.Combine(folder, "both.mdl") || BodyFile("Big") != Path.Combine(folder, "big.mdl")
            || BodyFile() is not null)
            throw new InvalidOperationException("A Combining group serves the container at the bit mask of its enabled options.");

        const string male = "chara/human/c1301/animation/a0001/bt_common/emote/dance05_loop.pap";
        const string female = "chara/human/c1401/animation/a0001/bt_common/emote/dance05_loop.pap";
        const string viera = "chara/human/c1801/animation/a0001/bt_common/emote/dance05_loop.pap";
        var parts = OtherGendersPart(new Dictionary<string, string> { [male] = "lead.pap", [female] = "follow.pap", [viera] = "follow.pap", ["a.tex"] = "a.tex" });
        if (parts.GetValueOrDefault(male) != "follow.pap" || parts.GetValueOrDefault(female) != "lead.pap"
            || parts.GetValueOrDefault(viera) != "follow.pap" || parts.GetValueOrDefault("chara/human/c1701/animation/a0001/bt_common/emote/dance05_loop.pap") != "follow.pap"
            || parts.GetValueOrDefault("a.tex") != "a.tex" || parts.Count != 5)
            throw new InvalidOperationException("A partner of the actor's gender must get the other gender's part where the mod has one.");

        static string Emote(int race) => $"chara/human/c{race:D2}01/animation/a0001/bt_common/emote/dance_male_loop.pap";
        const string face = "chara/human/c0901/animation/f0001/nonresident/smile.pap";
        var roegadyn = ForEveryRace(new Dictionary<string, string> { [Emote(9)] = "top.pap", [face] = "face.pap", ["a.tmb"] = "a.tmb" }, (race, _) => race is 9 or 10 or 15, _ => null);
        var pair = ForEveryRace(new Dictionary<string, string> { [Emote(1)] = "m.pap", [Emote(8)] = "f.pap", [Emote(11)] = "lala.pap", [Emote(13)] = "raen.pap" }, (_, _) => true, _ => null);
        var borrowed = ForEveryRace(new Dictionary<string, string> { [Emote(1)] = "m.pap", [Emote(8)] = "f.pap" }, (_, file) => file == "m.pap", _ => null);
        var copied = ForEveryRace(new Dictionary<string, string> { [Emote(9)] = "top.pap", [Emote(8)] = "f.pap" }, (race, file) => race == 9 && file == "top.pap", file => file == "top.pap" ? "copy.pap" : null);
        if (copied[Emote(9)] != "top.pap" || copied[Emote(17)] != "copy.pap" || copied[Emote(18)] != "copy.pap" || copied[Emote(8)] != "f.pap")
            throw new InvalidOperationException("A race whose body takes none of the mod's files must get a fitted copy, and a given file that cannot be fitted must stay.");
        if (roegadyn.Count != 5 || !LoopFiles(roegadyn, "emote/dance_male_loop").Keys.Order().SequenceEqual([9, 10, 15])
            || roegadyn[Emote(15)] != "top.pap" || borrowed[Emote(18)] != "m.pap" || borrowed[Emote(8)] != "f.pap"
            || pair.Count != LastRace || pair[Emote(13)] != "raen.pap" || pair[Emote(17)] != "m.pap" || pair[Emote(18)] != "f.pap"
            || pair[Emote(11)] != "lala.pap" || pair[Emote(12)] != "f.pap")
            throw new InvalidOperationException("A partner of a race the mod leaves out must get its animation from another race its body takes, its own gender's first.");
    }
#endif
}

// A Single, Multi or Combining option group, in meta.json's order. Its options' Animations: game path (lower case,
// forward slashes) -> file inside the mod's folder, as meta.json gives it (untrusted; AnimationLayout.Files keeps only
// files inside it). Containers: a Combining group's files, one per bit mask of its options (which then carry none).
internal sealed record AnimationGroup(string Name, bool Single, int Priority, AnimationOption[] Options, AnimationOption[]? Containers = null);

// Swaps: game path -> the game animation served in its place (FileSwaps).
internal sealed record AnimationOption(string Name, int Priority, IReadOnlyDictionary<string, string> Animations, IReadOnlyDictionary<string, string> Swaps)
{
    public bool HasAnimations => Animations.Count > 0 || Swaps.Count > 0;
}
