using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Sorcha;

// Bust size and height past the character creator's 100, each through a mod Sorcha generates. The game scales a clan's
// bust and height between its smallest and largest (human.cmp's racial scaling) at Glamourer's value (0 to 100), and
// Penumbra's RSP hooks take those ends from a collection's edits, but Glamourer's value cannot go past 100: bust size
// keeps one byte, and Penumbra's RspHeightHook reads a height over 100 as 0, the clan's shortest, for every character
// drawn with a mod collection. So each mod has one option that raises every clan's largest to the slider's maximum
// (Penumbra RSP edits), and past 100 Glamourer's value places the character on that longer line (Native). A drag past
// 100 then changes only Glamourer's value, which neither bust size nor height redraws for, so it follows the pointer
// as within 100; Penumbra changes, and redraws, only as a drag crosses 100. The option is an ordinary layer: previews,
// undo, saved looks, wearing, and Lightless, which sends Penumbra's meta edits to pairs. An RSP edit reaches every
// character drawn with the collection that enables it; wearing allows only the player's own collection (RecipeWear).
internal sealed class SizeBoost
{
    public const int CreatorMaximum = 100;

    // Bust continues its clan's line, smallest + (largest - smallest) * value / 100, up to 300 (150 through Glamourer
    // alone barely shows; past 300 the shape looks off). Every clan's bust has X 0.92 to 1.08, Y 0.80 to 1.20, Z 0.816 to
    // 1.184, and the game scales female busts only.
    public static readonly SizeBoost Bust = new("BustSize", "bust", "Sorcha bust size", "Bust size", 300, false,
        [new("BustMaxX", 8, 11), new("BustMaxY", 9, 12), new("BustMaxZ", 10, 13)]);

    // A clan's height range is a few percent (Xaela men 0.962 to 1.038), so continuing its line would barely show; past
    // 100 height counts in the clan's tallest instead, largest * value / 100, for both genders: 125 is a quarter taller
    // than the creator allows, up to twice as tall.
    public static readonly SizeBoost Height = new("Height", "height", "Sorcha height", "Height", 200, true,
        [new("MaleMaxSize", 0, 1), new("FemaleMaxSize", 4, 5)]);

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

    // An RSP attribute the mod raises, and where its clan's smallest and largest are in an entry.
    internal readonly record struct Edit(string Attribute, int Smallest, int Largest);

    private readonly Edit[] edits;
    private readonly bool scalesLargest;

    private SizeBoost(string field, string name, string modName, string groupName, int maximum, bool scalesLargest, Edit[] edits)
    {
        Field = field;
        Name = name;
        ModName = modName;
        GroupName = groupName;
        Maximum = maximum;
        this.scalesLargest = scalesLargest;
        this.edits = edits;
    }

    // Glamourer's customize field the slider edits.
    public string Field { get; }
    // The trace prefix and the folder the package is written to.
    public string Name { get; }
    public string ModName { get; }
    public string GroupName { get; }
    public int Maximum { get; }

    public static SizeBoost? For(string field)
    {
        foreach (var boost in All)
            if (boost.Field == field)
                return boost;
        return null;
    }

    public static bool IsModName(string name) => All.Any(boost => name.Trim().Equals(boost.ModName, StringComparison.OrdinalIgnoreCase));

    public static bool IsAnyLayer(RecipeLayer layer) => IsModName(layer.ModName);

    // "Bust size past 100" or "Height past 100" for a boost layer, else null; the size is on the slider.
    public static string? LayerName(RecipeLayer layer)
    {
        foreach (var boost in All)
            if (boost.Percent(layer) is not null)
                return $"{boost.GroupName} past {CreatorMaximum}";
        return null;
    }

    public int Snap(int value) => Math.Clamp(value, 0, Maximum);

    public bool IsLayer(RecipeLayer layer) => layer.ModName.Trim().Equals(ModName, StringComparison.OrdinalIgnoreCase);

    // The option a layer of the mod has, or null for another mod's layer or an option name that is no size past 100.
    // Older looks hold bust options other than the maximum (110% to 500%, a mod installed by an older version still has
    // them since it is only made when missing), which Native and Shown read the same way.
    public int? Percent(RecipeLayer layer)
        => layer.Enabled && IsLayer(layer) && layer.Options.TryGetValue(GroupName, out var chosen) && chosen is [var option]
            && option.EndsWith('%') && int.TryParse(option[..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var percent)
            && percent > CreatorMaximum
            ? percent
            : null;

    public IReadOnlyDictionary<string, IReadOnlyList<string>> Options()
        => new Dictionary<string, IReadOnlyList<string>> { [GroupName] = [OptionName(Maximum)] };

    private static string OptionName(int percent) => percent.ToString(CultureInfo.InvariantCulture) + "%";

    // The actor's clan's shortest and tallest (Customize Clan 1 to 16, Gender 0 or 1) from ReadScaling's entries, which
    // height needs to place a size on its option's line; null for a value outside them. Bust's line is the same for
    // every clan.
    public static (float Smallest, float Largest)? HeightRange(float[][] scaling, int clan, int gender)
    {
        if (clan < 1 || clan > scaling.Length || gender is not (0 or 1))
            return null;
        var edit = Height.edits[gender];
        return (scaling[clan - 1][edit.Smallest], scaling[clan - 1][edit.Largest]);
    }

    // Glamourer's value for a size under the layer's option (percent): the size up to 100; past it, the game puts
    // Glamourer's value v at smallest + (raised - smallest) * v / 100, solved for the size and rounded up, so Shown never
    // reads under the size asked for. One step is 3% of bust size under 300% and about 1% of the tallest for height. Null
    // for a height while the clan's range is unknown.
    public int? Native(int size, int option, (float Smallest, float Largest)? range)
    {
        if (size <= CreatorMaximum)
            return Math.Max(0, size);
        float share;
        if (!scalesLargest)
            share = (float)size / option;
        else if (range is (var smallest, var largest))
            share = (largest * size / 100f - smallest) / (largest * option / 100f - smallest);
        else
            return null;
        return Math.Clamp((int)MathF.Ceiling(100f * share - 1e-3f), 0, CreatorMaximum);
    }

    // The size Glamourer's value gives under the layer's option, the way the slider shows it.
    public int? Shown(int native, int option, (float Smallest, float Largest)? range)
    {
        if (!scalesLargest)
            return (int)MathF.Round(option * native / 100f);
        if (range is not (var smallest, var largest))
            return null;
        return (int)MathF.Round(100f * (smallest + (largest * option / 100f - smallest) * native / 100f) / largest);
    }

    // The option's raised largest.
    private float Raised(float smallest, float largest, int percent)
        => scalesLargest ? largest * percent / 100f : smallest + (largest - smallest) * percent / 100f;

    // Every clan's entry from human.cmp, whose racial scaling table ends the file (16 entries in clan order).
    public float[][] ReadScaling(byte[] cmp)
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
            if (edits.Any(edit => entry[edit.Smallest] is not (>= 0.2f and <= 5f) || entry[edit.Largest] is not (>= 0.2f and <= 5f)))
                throw new InvalidDataException($"human.cmp's {GroupName.ToLowerInvariant()} scaling is not where Sorcha expects it.");
            entries[clan] = entry;
        }
        return entries;
    }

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

    private object Group(float[][] scaling) => new
    {
        Name = GroupName,
        Description = string.Empty,
        Priority = 0,
        Type = "Single",
        DefaultSettings = 0,
        Options = new[]
        {
            new
            {
                Name = OptionName(Maximum),
                Description = string.Empty,
                Files = new Dictionary<string, string>(),
                FileSwaps = new Dictionary<string, string>(),
                Manipulations = scaling.SelectMany((entry, clan) => edits.Select(edit => (object)new
                {
                    Type = "Rsp",
                    Manipulation = new
                    {
                        Entry = Raised(entry[edit.Smallest], entry[edit.Largest], Maximum),
                        SubRace = Clans[clan],
                        Attribute = edit.Attribute,
                    },
                })).ToArray(),
            },
        },
    };

    public static void SelfCheck()
    {
        if (Bust.Snap(-3) != 0 || Bust.Snap(237) != 237 || Bust.Snap(900) != 300 || Height.Snap(137) != 137 || Height.Snap(900) != 200)
            throw new InvalidOperationException("A size must stay within 0 and the boost's maximum.");
        var layer = new RecipeLayer("dir", Bust.ModName, true, Bust.Options().ToDictionary(pair => pair.Key, pair => pair.Value.ToArray()));
        if (Bust.Percent(layer) != 300 || Bust.Percent(layer with { Enabled = false }) is not null || Bust.Percent(layer with { ModName = "Other" }) is not null
            || Bust.Percent(layer with { Options = new() { [Bust.GroupName] = ["100%"] } }) is not null
            || Bust.Percent(layer with { Options = new() { [Bust.GroupName] = ["245%"] } }) != 245
            || Height.Percent(layer) is not null || LayerName(layer) != "Bust size past 100")
            throw new InvalidOperationException("Only an enabled layer of a boost's own mod with an option past 100 gives a size.");
        var height = new RecipeLayer("dir", Height.ModName, true, Height.Options().ToDictionary(pair => pair.Key, pair => pair.Value.ToArray()));
        if (Height.Percent(height) != 200 || LayerName(height) != "Height past 100" || For("Height") != Height || For("BustSize") != Bust || For("Face") is not null
            || !IsAnyLayer(height) || !IsModName(" sorcha HEIGHT ") || IsModName("Au ra height"))
            throw new InvalidOperationException("A height layer must be told apart from a bust layer and other mods.");

        var cmp = new byte[100 + Clans.Length * EntryBytes];
        for (var clan = 0; clan < Clans.Length; clan++)
            for (var index = 0; index < EntryFloats; index++)
                BitConverter.TryWriteBytes(cmp.AsSpan(100 + clan * EntryBytes + index * 4), index < 8 ? 1f : index < 11 ? 0.8f : 1.2f);
        var scaling = Bust.ReadScaling(cmp);
        if (scaling.Length != 16 || scaling[15][9] != 0.8f || scaling[0][13] != 1.2f)
            throw new InvalidOperationException("human.cmp's racial scaling must be read from the end of the file.");
        BitConverter.TryWriteBytes(cmp.AsSpan(100 + 9 * 4), float.NaN);
        try
        {
            Bust.ReadScaling(cmp);
            throw new InvalidOperationException("A bust range that is not a scale must be refused.");
        }
        catch (InvalidDataException)
        {
        }
        // The broken float is a bust one, so height still reads.
        Height.ReadScaling(cmp);

        CheckGroup(Bust, "300%", 48, "BustMaxY", 2.0f);
        CheckGroup(Height, "200%", 32, "FemaleMaxSize", 2.0f);

        // Bust under 300%: Glamourer's value is a third of the size, rounded up; an older 240% option at 100 shows 240.
        if (Bust.Native(90, 300, null) != 90 || Bust.Native(200, 300, null) != 67 || Bust.Shown(67, 300, null) != 201
            || Bust.Native(300, 300, null) != 100 || Bust.Shown(100, 240, null) != 240 || Bust.Native(240, 240, null) != 100)
            throw new InvalidOperationException("A bust size past 100 must be a share of the option's line.");
        // Xaela men (0.962 to 1.038): every height past 100 shows back as itself or just over, and the maximum is
        // Glamourer's 100; an older 135% option at 100 shows 135.
        scaling[11][0] = 0.962f;
        scaling[11][1] = 1.038f;
        if (HeightRange(scaling, 12, 0) is not (var smallest, var largest) || smallest != 0.962f || HeightRange(scaling, 17, 0) is not null
            || HeightRange(scaling, 12, 2) is not null || Height.Native(200, 200, (smallest, largest)) != 100
            || Height.Native(150, 200, null) is not null || Height.Shown(100, 135, (smallest, largest)) != 135)
            throw new InvalidOperationException("A clan's height range must come from its own entry and the maximum must be Glamourer's 100.");
        for (var size = 101; size <= Height.Maximum; size++)
            if (Height.Shown(Height.Native(size, 200, (smallest, largest)) ?? 0, 200, (smallest, largest)) is not { } shown || shown < size || shown > size + 2)
                throw new InvalidOperationException($"Height {size} past 100 must show back as itself or just over.");

        void CheckGroup(SizeBoost boost, string name, int edits, string secondAttribute, float secondAtMaximum)
        {
            using var document = JsonDocument.Parse(JsonSerializer.Serialize(boost.Group(scaling)));
            var options = document.RootElement.GetProperty("Options");
            var top = options[0].GetProperty("Manipulations");
            if (options.GetArrayLength() != 1 || options[0].GetProperty("Name").GetString() != name || top.GetArrayLength() != edits
                || top[1].GetProperty("Manipulation").GetProperty("Attribute").GetString() != secondAttribute
                || MathF.Abs(top[1].GetProperty("Manipulation").GetProperty("Entry").GetSingle() - secondAtMaximum) > 1e-4f)
                throw new InvalidOperationException($"The {boost.GroupName.ToLowerInvariant()} mod must have one {name} option raising every clan's largest.");
        }
    }
}
