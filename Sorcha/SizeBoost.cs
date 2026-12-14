using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Sorcha;

// Bust size and height past the character creator's 100, where every size on the slider is exactly the size the
// character gets, one per Glamourer step. The game scales a clan's bust and height between its smallest and largest
// (human.cmp's racial scaling) at Glamourer's value v, smallest + (largest - smallest) * v / 100, and Penumbra's RSP
// hooks take those ends from a collection's edits. Glamourer's value cannot go past 100: Glamourer stores a bust over
// 100 but the game draws it as 100, and Penumbra's RspHeightHook reads a height over 100 as 0, the clan's shortest.
// So each size past 100 goes through a mod Sorcha generates, with one option per hundred (Block): the option moves every
// clan's line to run from the size at its hundred to the size at the next (Penumbra RSP edits, both ends), so
// Glamourer's value v is exactly hundred + v. A drag within a hundred changes only Glamourer's value, which neither bust
// nor height redraws for; Penumbra changes, and redraws, only as a drag crosses a hundred. The option is an ordinary
// layer: previews, undo, saved looks, wearing, and Lightless, which sends Penumbra's meta edits to pairs. An RSP edit
// reaches every character drawn with the collection that enables it; wearing allows only the player's own collection
// (RecipeWear).
// Earlier versions made "Sorcha bust size" (only the clan's largest bust raised, options 110% to 500%) and "Sorcha
// height" (only the clan's tallest raised), whose Glamourer steps were several sizes apart. Looks saved with them still
// show their size (OldShown), and the slider's first change takes that layer off.
internal sealed class SizeBoost
{
    public const int CreatorMaximum = 100;
    private const int Hundred = 100;

    // Bust continues its clan's line, smallest + (largest - smallest) * size / 100, up to 300 (past 300 the shape looks
    // off). Every clan's bust has X 0.92 to 1.08, Y 0.80 to 1.20, Z 0.816 to 1.184, and the game scales female busts only.
    public static readonly SizeBoost Bust = new("BustSize", "bust", "Bust size", 300, "Sorcha bust size past 100", "Sorcha bust size", false,
        [new("BustMinX", "BustMaxX", 8, 11), new("BustMinY", "BustMaxY", 9, 12), new("BustMinZ", "BustMaxZ", 10, 13)]);

    // A clan's height range is a few percent (Xaela men 0.962 to 1.038), so continuing its line would barely show; past
    // 100 height counts in the clan's tallest instead, largest * size / 100, for both genders: 125 is a quarter taller
    // than the creator allows, up to twice as tall.
    public static readonly SizeBoost Height = new("Height", "height", "Height", 200, "Sorcha height past 100", "Sorcha height", true,
        [new("MaleMinSize", "MaleMaxSize", 0, 1), new("FemaleMinSize", "FemaleMaxSize", 4, 5)]);

    public static readonly SizeBoost[] All = [Bust, Height];

    // Penumbra.GameData's SubRace names in enum order, which is also human.cmp's racial scaling order (CmpData.GetScale
    // reads entry SubRace - 1).
    private static readonly string[] Clans =
    [
        "Midlander", "Highlander", "Wildwood", "Duskwight", "Plainsfolk", "Dunesfolk", "SeekerOfTheSun", "KeeperOfTheMoon",
        "Seawolf", "Hellsguard", "Raen", "Xaela", "Helion", "Lost", "Rava", "Veena",
    ];
    // One clan's entry (Penumbra's RspData): 14 floats in RspAttribute order, male height smallest and largest first,
    // female height from the fifth, the bust's smallest X, Y, Z from the ninth, then its largest.
    private const int EntryFloats = 14;
    private const int EntryBytes = EntryFloats * 4;

    // An RSP attribute pair the mod sets and where its clan's smallest and largest are in an entry.
    private readonly record struct Edit(string Smallest, string Largest, int SmallestIndex, int LargestIndex);

    private readonly string oldModName;
    private readonly bool scalesTallest;
    private readonly Edit[] edits;

    private SizeBoost(string field, string name, string groupName, int maximum, string modName, string oldModName, bool scalesTallest, Edit[] edits)
    {
        Field = field;
        Name = name;
        GroupName = groupName;
        Maximum = maximum;
        ModName = modName;
        this.oldModName = oldModName;
        this.scalesTallest = scalesTallest;
        this.edits = edits;
    }

    // Glamourer's customize field the slider edits.
    public string Field { get; }
    // The trace prefix and the folder the package is written to.
    public string Name { get; }
    public string GroupName { get; }
    // A whole number of hundreds, so every size past 100 has an option.
    public int Maximum { get; }
    public string ModName { get; }

    public static SizeBoost? For(string field)
    {
        foreach (var boost in All)
            if (boost.Field == field)
                return boost;
        return null;
    }

    // Sorcha's own size mods, current and older, which belong to the sliders rather than any part's list.
    public static bool IsModName(string name)
        => All.Any(boost => Matches(name, boost.ModName) || Matches(name, boost.oldModName));

    public static bool IsAnyLayer(RecipeLayer layer) => IsModName(layer.ModName);

    // "Bust size past 100" or "Height past 100" for a size layer, else null; the size is on the slider.
    public static string? LayerName(RecipeLayer layer)
    {
        foreach (var boost in All)
            if (boost.IsLayer(layer) || boost.IsOldLayer(layer))
                return $"{boost.GroupName} past {CreatorMaximum}";
        return null;
    }

    private static bool Matches(string name, string modName) => name.Trim().Equals(modName, StringComparison.OrdinalIgnoreCase);

    public int Snap(int value) => Math.Clamp(value, 0, Maximum);

    // The hundred a size's option starts at, as its count (1 for 101 to 200, 2 for 201 to 300), or 0 within the
    // creator's range, which needs no layer.
    public static int Block(int size) => size <= CreatorMaximum ? 0 : (size - 1) / Hundred;

    // Glamourer's value for a size: the size itself, or past 100 its place above the option's hundred.
    public static int Native(int size) => size - Hundred * Block(size);

    // A layer of the boost's current mod (any state).
    public bool IsLayer(RecipeLayer layer) => Matches(layer.ModName, ModName);

    // A layer of the boost's older mod (any state), which a change takes off.
    public bool IsOldLayer(RecipeLayer layer) => Matches(layer.ModName, oldModName);

    public IReadOnlyDictionary<string, IReadOnlyList<string>> Options(int block)
        => new Dictionary<string, IReadOnlyList<string>> { [GroupName] = [OptionName(block)] };

    private static string OptionName(int block) => $"Past {Hundred * block}";

    // The option block of an enabled layer of the current mod, or null.
    public int? LayerBlock(RecipeLayer layer)
    {
        if (!layer.Enabled || !IsLayer(layer) || !layer.Options.TryGetValue(GroupName, out var chosen) || chosen is not [var option])
            return null;
        for (var block = 1; block < Maximum / Hundred; block++)
            if (option == OptionName(block))
                return block;
        return null;
    }

    // The size the slider shows for Glamourer's value under the stack's layers: on an option's line its hundred + the
    // value, under an older mod's option the size it gave (null while a height's clan range is unknown), else the value.
    public int? Shown(int native, IEnumerable<RecipeLayer> layers, (float Smallest, float Largest)? range)
    {
        foreach (var layer in layers)
        {
            if (LayerBlock(layer) is { } block)
                return Hundred * block + native;
            if (OldPercent(layer) is { } percent)
                return OldShown(native, percent, range);
        }
        return native;
    }

    // An older mod's chosen option past 100 (bust 110% to 500%, height 135% to 200%), or null.
    private int? OldPercent(RecipeLayer layer)
        => layer.Enabled && IsOldLayer(layer) && layer.Options.TryGetValue(GroupName, out var chosen) && chosen is [var option]
            && option.EndsWith('%') && int.TryParse(option[..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var percent)
            && percent > CreatorMaximum
            ? percent
            : null;

    // The older mods placed Glamourer's value on the option's line: bust continued its clan's line to the option, height
    // ran from the clan's shortest to the option times its tallest.
    private int? OldShown(int native, int option, (float Smallest, float Largest)? range)
    {
        if (!scalesTallest)
            return (int)MathF.Round(option * native / 100f);
        if (range is not (var smallest, var largest))
            return null;
        return (int)MathF.Round(100f * (smallest + (largest * option / 100f - smallest) * native / 100f) / largest);
    }

    // The actor's clan's shortest and tallest (Customize Clan 1 to 16, Gender 0 or 1) from ReadScaling's entries, which an
    // older height layer needs to show its size; null for a value outside them.
    public static (float Smallest, float Largest)? HeightRange(float[][] scaling, int clan, int gender)
    {
        if (clan < 1 || clan > scaling.Length || gender is not (0 or 1))
            return null;
        var edit = Height.edits[gender];
        return (scaling[clan - 1][edit.SmallestIndex], scaling[clan - 1][edit.LargestIndex]);
    }

    // Every clan's entry from human.cmp, whose racial scaling table ends the file (16 entries in clan order).
    public static float[][] ReadScaling(byte[] cmp)
    {
        var start = cmp.Length - Clans.Length * EntryBytes;
        if (start < 0)
            throw new InvalidDataException("human.cmp is too short for its racial scaling table.");
        var entries = new float[Clans.Length][];
        for (var clan = 0; clan < Clans.Length; clan++)
        {
            var entry = new float[EntryFloats];
            for (var index = 0; index < EntryFloats; index++)
                entry[index] = BitConverter.ToSingle(cmp, start + clan * EntryBytes + index * 4);
            // A changed file layout would read other numbers; a bust or height scale stays well within these.
            if (All.SelectMany(boost => boost.edits).Any(edit => entry[edit.SmallestIndex] is not (>= 0.2f and <= 5f) || entry[edit.LargestIndex] is not (>= 0.2f and <= 5f)))
                throw new InvalidDataException("human.cmp's bust or height scaling is not where Sorcha expects it.");
            entries[clan] = entry;
        }
        return entries;
    }

    // The scale a size gives on a clan's line for one attribute pair.
    private float Scale(float[] entry, Edit edit, int size)
        => scalesTallest
            ? entry[edit.LargestIndex] * size / 100f
            : entry[edit.SmallestIndex] + (entry[edit.LargestIndex] - entry[edit.SmallestIndex]) * size / 100f;

    // The Penumbra package (format 3, like the ones Penumbra imports from TexTools and the site): no files, one group.
    public void WritePackage(string path, float[][] scaling)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        Write("meta.json", new
        {
            FileVersion = 3,
            Name = ModName,
            Author = "Sorcha",
            Description = $"Made by Sorcha for its {GroupName.ToLowerInvariant()} slider past 100. Sorcha turns it on for your character only; leave it off in your collections.",
            Version = "1",
            Website = string.Empty,
            ModTags = Array.Empty<string>(),
        });
        Write("default_mod.json", new
        {
            Name = string.Empty,
            Description = string.Empty,
            Files = new Dictionary<string, string>(),
            FileSwaps = new Dictionary<string, string>(),
            Manipulations = Array.Empty<object>(),
        });
        Write($"group_001_{GroupName.ToLowerInvariant()}.json", Group(scaling));

        void Write(string entry, object value)
        {
            using var writer = new StreamWriter(archive.CreateEntry(entry).Open(), new UTF8Encoding(false));
            writer.Write(JsonSerializer.Serialize(value));
        }
    }

    // One option per hundred past 100, each running every clan's line from the size at its hundred to the next.
    private object Group(float[][] scaling) => new
    {
        Name = GroupName,
        Description = string.Empty,
        Priority = 0,
        Type = "Single",
        DefaultSettings = 0,
        Options = Enumerable.Range(1, Maximum / Hundred - 1).Select(block => new
        {
            Name = OptionName(block),
            Description = string.Empty,
            Files = new Dictionary<string, string>(),
            FileSwaps = new Dictionary<string, string>(),
            Manipulations = scaling.SelectMany((entry, clan) => edits.SelectMany(edit => new[]
            {
                Rsp(clan, edit.Smallest, Scale(entry, edit, Hundred * block)),
                Rsp(clan, edit.Largest, Scale(entry, edit, Hundred * (block + 1))),
            })).ToArray(),
        }).ToArray(),
    };

    private static object Rsp(int clan, string attribute, float entry)
        => new { Type = "Rsp", Manipulation = new { Entry = entry, SubRace = Clans[clan], Attribute = attribute } };

    public static void SelfCheck()
    {
        if (Bust.Snap(-3) != 0 || Bust.Snap(237) != 237 || Bust.Snap(900) != 300 || Height.Snap(137) != 137 || Height.Snap(900) != 200
            || For("Height") != Height || For("BustSize") != Bust || For("Face") is not null)
            throw new InvalidOperationException("A size must stay within 0 and the boost's maximum.");

        // Every size shows back as itself, with Glamourer's value within the creator's 100.
        foreach (var boost in All)
        {
            if (boost.Maximum % Hundred != 0)
                throw new InvalidOperationException($"{boost.GroupName}'s maximum must be a whole number of hundreds.");
            for (var size = 0; size <= boost.Maximum; size++)
            {
                var block = Block(size);
                RecipeLayer[] layers = block == 0 ? [] : [new("dir", boost.ModName, true, boost.Options(block).ToDictionary(pair => pair.Key, pair => pair.Value.ToArray()))];
                if (boost.Shown(Native(size), layers, null) != size || Native(size) is < 0 or > CreatorMaximum || (block > 0 && boost.LayerBlock(layers[0]) != block))
                    throw new InvalidOperationException($"{boost.GroupName} {size} must show back as itself.");
            }
        }
        if (Block(100) != 0 || Block(101) != 1 || Block(200) != 1 || Block(201) != 2 || Native(185) != 85 || Native(200) != 100 || Native(201) != 1)
            throw new InvalidOperationException("A size past 100 must take its hundred's option.");
        var off = new RecipeLayer("dir", Bust.ModName, false, Bust.Options(1).ToDictionary(pair => pair.Key, pair => pair.Value.ToArray()));
        if (Bust.Shown(50, [off], null) != 50 || Height.LayerBlock(off) is not null || Height.LayerBlock(off with { Enabled = true }) is not null)
            throw new InvalidOperationException("Only an enabled layer of the boost's own mod places its size.");

        // Older mods' layers: bust 300% at Glamourer's 62 showed 186; height needs the clan's range.
        var oldBust = new RecipeLayer("old", "Sorcha bust size", true, new() { [Bust.GroupName] = ["300%"] });
        var oldHeight = new RecipeLayer("old", "Sorcha height", true, new() { [Height.GroupName] = ["200%"] });
        if (Bust.Shown(62, [oldBust], null) != 186 || Bust.Shown(62, [oldBust with { Options = new() { [Bust.GroupName] = ["100%"] } }], null) != 62
            || Height.Shown(100, [oldHeight], null) is not null || Height.Shown(100, [oldHeight], (0.962f, 1.038f)) != 200
            || Bust.Shown(62, [oldHeight], null) != 62 || !Bust.IsOldLayer(oldBust) || Bust.IsLayer(oldBust) || !Height.IsOldLayer(oldHeight))
            throw new InvalidOperationException("An older size layer must show the size its option gave.");
        if (LayerName(off) != "Bust size past 100" || LayerName(oldBust) != "Bust size past 100" || LayerName(oldHeight) != "Height past 100"
            || !IsAnyLayer(oldBust) || !IsModName(" sorcha HEIGHT ") || !IsModName("Sorcha bust size past 100") || IsModName("Au ra height"))
            throw new InvalidOperationException("Size layers must be told apart from each other and from other mods.");

        var cmp = new byte[100 + Clans.Length * EntryBytes];
        for (var clan = 0; clan < Clans.Length; clan++)
            for (var index = 0; index < EntryFloats; index++)
                BitConverter.TryWriteBytes(cmp.AsSpan(100 + clan * EntryBytes + index * 4), index < 8 ? (index is 1 or 5 ? 1.04f : 0.96f) : index < 11 ? 0.8f : 1.2f);
        var scaling = ReadScaling(cmp);
        if (scaling.Length != 16 || scaling[15][9] != 0.8f || scaling[0][13] != 1.2f
            || HeightRange(scaling, 12, 1) != (0.96f, 1.04f) || HeightRange(scaling, 17, 0) is not null || HeightRange(scaling, 12, 2) is not null)
            throw new InvalidOperationException("human.cmp's racial scaling must be read from the end of the file.");

        // Bust 0.8 to 1.2: 100 to 200 runs 1.2 to 1.6, 200 to 300 runs 1.6 to 2.0. Height 1.04 tallest: 100 to 200 runs
        // 1.04 to 2.08.
        CheckGroup(Bust, ["Past 100", "Past 200"], 96, 1, "BustMinY", "BustMaxY", 1.6f, 2.0f);
        CheckGroup(Height, ["Past 100"], 64, 0, "FemaleMinSize", "FemaleMaxSize", 1.04f, 2.08f);

        BitConverter.TryWriteBytes(cmp.AsSpan(100 + 9 * 4), float.NaN);
        try
        {
            ReadScaling(cmp);
            throw new InvalidOperationException("A range that is not a scale must be refused.");
        }
        catch (InvalidDataException)
        {
        }

        void CheckGroup(SizeBoost boost, string[] names, int editsPerOption, int last, string smallest, string largest, float lastSmallest, float lastLargest)
        {
            using var document = JsonDocument.Parse(JsonSerializer.Serialize(boost.Group(scaling)));
            var options = document.RootElement.GetProperty("Options");
            var top = options[last].GetProperty("Manipulations");
            // The first clan's second attribute pair: bust Y, or female height.
            const int pair = 2;
            if (!options.EnumerateArray().Select(option => option.GetProperty("Name").GetString()).SequenceEqual(names)
                || options.EnumerateArray().Any(option => option.GetProperty("Manipulations").GetArrayLength() != editsPerOption)
                || top[pair].GetProperty("Manipulation").GetProperty("Attribute").GetString() != smallest
                || top[pair + 1].GetProperty("Manipulation").GetProperty("Attribute").GetString() != largest
                || MathF.Abs(top[pair].GetProperty("Manipulation").GetProperty("Entry").GetSingle() - lastSmallest) > 1e-4f
                || MathF.Abs(top[pair + 1].GetProperty("Manipulation").GetProperty("Entry").GetSingle() - lastLargest) > 1e-4f)
                throw new InvalidOperationException($"The {boost.GroupName.ToLowerInvariant()} mod must run every clan's line from each hundred to the next.");
        }
    }
}
