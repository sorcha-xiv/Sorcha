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
// height" (only the clan's tallest raised), whose Glamourer steps were several sizes apart, and "Sorcha height past 100",
// which like "Sorcha height" took most clans' tallest from another race (ClanHeight.OldLargest). Looks saved with them
// keep their size and the slider shows it (OldShown); its first change takes that layer off.
internal sealed class SizeBoost
{
    public const int CreatorMaximum = 100;
    private const int Hundred = 100;

    // Bust continues its clan's line, smallest + (largest - smallest) * size / 100, up to 300 (past 300 the shape looks
    // off). A clan's bust has X 0.92 to 1.08, Y 0.80 to 1.20, Z 0.816 to 1.184 (Lalafell start at 1 on each), and the game
    // scales female busts only.
    public static readonly SizeBoost Bust = new("BustSize", "bust", "Bust size", 300, "Sorcha bust size past 100", ["Sorcha bust size"], false,
        [new("BustMinX", "BustMaxX", 8, 11), new("BustMinY", "BustMaxY", 9, 12), new("BustMinZ", "BustMaxZ", 10, 13)]);

    // A clan's height range is a few percent (Xaela men 1.16 to 1.24), so continuing its line would barely show; past
    // 100 height counts in the clan's tallest instead, largest * size / 100, for both genders: 125 is a quarter taller
    // than the creator allows, up to twice as tall.
    public static readonly SizeBoost Height = new("Height", "height", "Height", 200, "Sorcha height over 100", ["Sorcha height past 100", "Sorcha height"], true,
        [new("MaleMinSize", "MaleMaxSize", 0, 1), new("FemaleMinSize", "FemaleMaxSize", 4, 5)]);

    public static readonly SizeBoost[] All = [Bust, Height];

    // Penumbra.GameData's SubRace names in enum order, two clans to a race.
    private static readonly string[] Clans =
    [
        "Midlander", "Highlander", "Wildwood", "Duskwight", "Plainsfolk", "Dunesfolk", "SeekerOfTheSun", "KeeperOfTheMoon",
        "Seawolf", "Hellsguard", "Raen", "Xaela", "Helion", "Lost", "Rava", "Veena",
    ];
    // human.cmp's racial scaling (Penumbra.GameData's CmpData) follows its colors: two tables of 2,304 and 32 of 1,280, four
    // bytes each. It has ten entries per race, of which the first two are its clans'; the others are other body types'.
    private const int ScalingStart = (2 * 2304 + 32 * 1280) * 4;
    private const int RaceEntries = 10;
    private const int Entries = 8 * RaceEntries;
    // One entry (Penumbra's RspData): 14 floats in RspAttribute order, male height smallest and largest first, female
    // height from the fifth, the bust's smallest X, Y, Z from the ninth, then its largest.
    private const int EntryFloats = 14;
    private const int EntryBytes = EntryFloats * 4;

    // An RSP attribute pair the mod sets and where its clan's smallest and largest are in an entry.
    private readonly record struct Edit(string Smallest, string Largest, int SmallestIndex, int LargestIndex);

    // A clan's shortest and tallest for one gender, as the scale the game draws them at, and the tallest the older height
    // mods were made with: they took the table's last 16 entries for the 16 clans.
    public readonly record struct ClanHeight(float Smallest, float Largest, float OldLargest)
    {
        // The scale a size is drawn at.
        public float Scale(int size)
            => size <= CreatorMaximum ? Smallest + (Largest - Smallest) * size / 100f : Largest * size / 100f;

        // The size drawn nearest to a scale.
        public int Size(float scale)
            => (int)MathF.Round(100f * (scale > Largest ? scale / Largest : Math.Max(0f, (scale - Smallest) / (Largest - Smallest))));
    }

    private readonly string[] oldModNames;
    private readonly bool scalesTallest;
    private readonly Edit[] edits;

    private SizeBoost(string field, string name, string groupName, int maximum, string modName, string[] oldModNames, bool scalesTallest, Edit[] edits)
    {
        Field = field;
        Name = name;
        GroupName = groupName;
        Maximum = maximum;
        ModName = modName;
        this.oldModNames = oldModNames;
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
        => All.Any(boost => Matches(name, boost.ModName) || boost.IsOldModName(name));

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

    // A layer of one of the boost's older mods (any state), which a change takes off.
    public bool IsOldLayer(RecipeLayer layer) => IsOldModName(layer.ModName);

    private bool IsOldModName(string name)
    {
        foreach (var old in oldModNames)
            if (Matches(name, old))
                return true;
        return false;
    }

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
    public int? Shown(int native, IEnumerable<RecipeLayer> layers, ClanHeight? range)
    {
        foreach (var layer in layers)
        {
            if (LayerBlock(layer) is { } block)
                return Hundred * block + native;
            if (OldPercent(layer) is { } percent)
                return OldShown(native, percent, range);
            if (scalesTallest && layer.Enabled && IsOldLayer(layer) && layer.Options.TryGetValue(GroupName, out var chosen) && chosen is [var option] && option == OptionName(1))
                return range?.Size(range.Value.OldLargest * (Hundred + native) / 100f);
        }
        return native;
    }

    // An older mod's chosen percent option past 100 (bust 110% to 500%, height 135% to 200%), or null.
    private int? OldPercent(RecipeLayer layer)
        => layer.Enabled && IsOldLayer(layer) && layer.Options.TryGetValue(GroupName, out var chosen) && chosen is [var option]
            && option.EndsWith('%') && int.TryParse(option[..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var percent)
            && percent > CreatorMaximum
            ? percent
            : null;

    // The percent options placed Glamourer's value on the option's line: bust continued its clan's line to the option,
    // height ran from the clan's shortest to the option times the tallest the mod was made with.
    private int? OldShown(int native, int option, ClanHeight? range)
        => scalesTallest
            ? range?.Size(range.Value.Smallest + (range.Value.OldLargest * option / 100f - range.Value.Smallest) * native / 100f)
            : (int)MathF.Round(option * native / 100f);

    // The actor's clan's heights (Customize Clan 1 to 16, Gender 0 or 1) from ReadScaling's table, which an older height
    // layer needs to show its size; null for a value outside them, or an empty table.
    public static ClanHeight? HeightRange(float[][] scaling, int clan, int gender)
    {
        if (scaling.Length != Entries || clan < 1 || clan > Clans.Length || gender is not (0 or 1))
            return null;
        var edit = Height.edits[gender];
        var entry = ClanEntry(scaling, clan - 1);
        return new(entry[edit.SmallestIndex], entry[edit.LargestIndex], scaling[Entries - Clans.Length + clan - 1][edit.LargestIndex]);
    }

    // A clan's entry (its place in Clans) in ReadScaling's table.
    private static float[] ClanEntry(float[][] scaling, int clan) => scaling[clan / 2 * RaceEntries + clan % 2];

    // human.cmp's racial scaling table, every race's entries in order.
    public static float[][] ReadScaling(byte[] cmp)
    {
        if (cmp.Length < ScalingStart + Entries * EntryBytes)
            throw new InvalidDataException("human.cmp is too short for its racial scaling table.");
        var entries = new float[Entries][];
        for (var row = 0; row < Entries; row++)
        {
            var entry = new float[EntryFloats];
            for (var index = 0; index < EntryFloats; index++)
                entry[index] = BitConverter.ToSingle(cmp, ScalingStart + row * EntryBytes + index * 4);
            entries[row] = entry;
        }
        // A changed file layout would read other numbers; a bust or height scale stays well within these.
        for (var clan = 0; clan < Clans.Length; clan++)
            if (All.SelectMany(boost => boost.edits).Any(edit => ClanEntry(entries, clan)[edit.SmallestIndex] is not (>= 0.2f and <= 5f) || ClanEntry(entries, clan)[edit.LargestIndex] is not (>= 0.2f and <= 5f)))
                throw new InvalidDataException("human.cmp's bust or height scaling is not where Sorcha expects it.");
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
            Manipulations = Clans.SelectMany((name, clan) => edits.SelectMany(edit => new[]
            {
                Rsp(name, edit.Smallest, Scale(ClanEntry(scaling, clan), edit, Hundred * block)),
                Rsp(name, edit.Largest, Scale(ClanEntry(scaling, clan), edit, Hundred * (block + 1))),
            })).ToArray(),
        }).ToArray(),
    };

    private static object Rsp(string clan, string attribute, float entry)
        => new { Type = "Rsp", Manipulation = new { Entry = entry, SubRace = clan, Attribute = attribute } };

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

        // Older mods' layers: bust 300% at Glamourer's 62 showed 186; height needs the clan's range. A Xaela man's 125 was
        // made from 1.038 instead of 1.24, so he is drawn at 105.
        var oldBust = new RecipeLayer("old", "Sorcha bust size", true, new() { [Bust.GroupName] = ["300%"] });
        var oldHeight = new RecipeLayer("old", "Sorcha height", true, new() { [Height.GroupName] = ["200%"] });
        var oldHeightPast = new RecipeLayer("old", "Sorcha height past 100", true, new() { [Height.GroupName] = ["Past 100"] });
        if (Bust.Shown(62, [oldBust], null) != 186 || Bust.Shown(62, [oldBust with { Options = new() { [Bust.GroupName] = ["100%"] } }], null) != 62
            || Height.Shown(100, [oldHeight], null) is not null || Height.Shown(100, [oldHeight], new(0.962f, 1.038f, 1.038f)) != 200
            || Height.Shown(25, [oldHeightPast], null) is not null || Height.Shown(25, [oldHeightPast], new(1.16f, 1.24f, 1.038f)) != 105
            || Height.Shown(1, [oldHeightPast], new(1.16f, 1.24f, 1.038f)) != 0 || !Height.IsOldLayer(oldHeightPast) || Height.IsLayer(oldHeightPast)
            || Bust.Shown(62, [oldHeight], null) != 62 || !Bust.IsOldLayer(oldBust) || Bust.IsLayer(oldBust) || !Height.IsOldLayer(oldHeight))
            throw new InvalidOperationException("An older size layer must show the size its option gave.");
        if (LayerName(off) != "Bust size past 100" || LayerName(oldBust) != "Bust size past 100" || LayerName(oldHeight) != "Height past 100"
            || !IsAnyLayer(oldBust) || !IsModName(" sorcha HEIGHT ") || !IsModName("Sorcha bust size past 100") || IsModName("Au ra height"))
            throw new InvalidOperationException("Size layers must be told apart from each other and from other mods.");

        // Every entry's tallest woman is 1.04 plus its place in thousandths, so a clan read from another's entry shows.
        var cmp = new byte[ScalingStart + Entries * EntryBytes];
        for (var row = 0; row < Entries; row++)
            for (var index = 0; index < EntryFloats; index++)
                BitConverter.TryWriteBytes(cmp.AsSpan(ScalingStart + row * EntryBytes + index * 4), index < 8 ? (index is 1 or 5 ? 1.04f + row / 1000f : 0.96f) : index < 11 ? 0.8f : 1.2f);
        var scaling = ReadScaling(cmp);
        if (HeightRange(scaling, 1, 1) != new ClanHeight(0.96f, 1.04f, 1.04f + 64 / 1000f) || HeightRange(scaling, 12, 1) != new ClanHeight(0.96f, 1.04f + 51 / 1000f, 1.04f + 75 / 1000f)
            || HeightRange(scaling, 16, 0) != new ClanHeight(0.96f, 1.04f + 71 / 1000f, 1.04f + 79 / 1000f)
            || HeightRange(scaling, 17, 0) is not null || HeightRange(scaling, 12, 2) is not null || HeightRange([], 12, 1) is not null)
            throw new InvalidOperationException("A clan's height must be read from its race's own entries.");
        // Each size is drawn taller than the one before, across 100 too.
        var xaela = new ClanHeight(1.16f, 1.24f, 1.038f);
        for (var size = 0; size <= Height.Maximum; size++)
            if (xaela.Size(xaela.Scale(size)) != size || (size > 0 && xaela.Scale(size) <= xaela.Scale(size - 1)))
                throw new InvalidOperationException($"Height {size} must be drawn taller than {size - 1}.");

        // Bust 0.8 to 1.2: 100 to 200 runs 1.2 to 1.6, 200 to 300 runs 1.6 to 2.0. Height 1.04 tallest: 100 to 200 runs
        // 1.04 to 2.08.
        CheckGroup(Bust, ["Past 100", "Past 200"], 96, 1, "BustMinY", "BustMaxY", 1.6f, 2.0f);
        CheckGroup(Height, ["Past 100"], 64, 0, "FemaleMinSize", "FemaleMaxSize", 1.04f, 2.08f);

        BitConverter.TryWriteBytes(cmp.AsSpan(ScalingStart + 9 * 4), float.NaN);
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
