using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Sorcha;

// Bust sizes past the character creator's 100, up to 300 (150 through Glamourer alone barely shows; past 300 the shape
// looks off). The game scales a bust between its clan's smallest and largest (human.cmp's racial scaling; every clan has
// X 0.92 to 1.08, Y 0.80 to 1.20, Z 0.816 to 1.184), and Penumbra's RspBustHook extends that line past 100
// with no cap, but Glamourer keeps bust size in one byte. So past 100 Glamourer stays at 100 and Sorcha's generated mod
// raises every clan's largest bust (Penumbra RSP edits) to where the slider's value lands:
// largest' = smallest + (largest - smallest) * value / 100. The mod is one single-choice group with an option per 10%
// step, so the value is an ordinary layer: previews, undo, saved looks, wearing, and Lightless, which sends Penumbra's
// meta edits to pairs. The game applies bust scaling to female bodies only, and an RSP edit reaches every character drawn
// with the collection that enables it; wearing allows only the player's own collection (RecipeWear).
internal static class BustBoost
{
    public const string ModName = "Sorcha bust size";
    public const string GroupName = "Bust size";
    public const int CreatorMaximum = 100;
    public const int Maximum = 300;
    private const int Step = 10;
    // Penumbra.GameData's SubRace names in enum order, which is also human.cmp's racial scaling order (CmpData.GetScale
    // reads entry SubRace - 1).
    private static readonly string[] Clans =
    [
        "Midlander", "Highlander", "Wildwood", "Duskwight", "Plainsfolk", "Dunesfolk", "SeekerOfTheSun", "KeeperOfTheMoon",
        "Seawolf", "Hellsguard", "Raen", "Xaela", "Helion", "Lost", "Rava", "Veena",
    ];
    // One clan's entry (Penumbra's RspData): 14 floats, the bust's smallest X, Y, Z from the ninth, then its largest.
    private const int EntryBytes = 56;
    private const int BustMinimumFloat = 8;
    private static readonly string[] Axes = ["X", "Y", "Z"];

    internal readonly record struct BustRange(float[] Smallest, float[] Largest);

    // A slider value as it is applied: up to 100 as it is, past 100 on the nearest option.
    public static int Snap(int value)
        => value <= CreatorMaximum ? Math.Max(0, value) : Math.Clamp((value + Step / 2) / Step * Step, CreatorMaximum, Maximum);

    public static bool IsLayer(RecipeLayer layer) => layer.ModName.Trim().Equals(ModName, StringComparison.OrdinalIgnoreCase);

    // The bust size a layer of the mod gives, or null for another mod's layer or an option name that is not a 10% step.
    // No upper bound: older looks may hold sizes up to 500, and a mod installed by an older version still has those
    // options (it is only made when missing), so the slider shows that value the way NativeSliderMaximum shows older
    // Glamourer values past 100.
    public static int? Percent(RecipeLayer layer)
        => layer.Enabled && IsLayer(layer) && layer.Options.TryGetValue(GroupName, out var chosen) && chosen is [var option]
            && option.EndsWith('%') && int.TryParse(option[..^1], NumberStyles.None, CultureInfo.InvariantCulture, out var percent)
            && percent > CreatorMaximum && percent % Step == 0
            ? percent
            : null;

    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Options(int percent)
        => new Dictionary<string, IReadOnlyList<string>> { [GroupName] = [OptionName(percent)] };

    private static string OptionName(int percent) => percent.ToString(CultureInfo.InvariantCulture) + "%";

    // Every clan's bust range from human.cmp, whose racial scaling table ends the file (16 entries in clan order).
    public static BustRange[] ReadRanges(byte[] cmp)
    {
        var start = cmp.Length - Clans.Length * EntryBytes;
        if (start < 0)
            throw new InvalidDataException("human.cmp is too short for its racial scaling table.");
        var ranges = new BustRange[Clans.Length];
        for (var clan = 0; clan < Clans.Length; clan++)
        {
            float Read(int index) => BitConverter.ToSingle(cmp, start + clan * EntryBytes + (BustMinimumFloat + index) * 4);
            var range = new BustRange([Read(0), Read(1), Read(2)], [Read(3), Read(4), Read(5)]);
            // A changed file layout would read other numbers; a bust scale stays well within these.
            if (range.Smallest.Concat(range.Largest).Any(value => !float.IsFinite(value) || value is < 0.2f or > 5f))
                throw new InvalidDataException("human.cmp's bust scaling is not where Sorcha expects it.");
            ranges[clan] = range;
        }
        return ranges;
    }

    public static float Stretched(float smallest, float largest, int percent) => smallest + (largest - smallest) * percent / 100f;

    // The Penumbra package (format 3, like the ones Penumbra imports from TexTools and the site): no files, one group.
    public static void WritePackage(string path, BustRange[] ranges)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        Write("meta.json", new
        {
            FileVersion = 3,
            Name = ModName,
            Author = "Sorcha",
            Description = "Made by Sorcha for its bust size slider past 100. Sorcha turns it on for your character only; leave it off in your collections.",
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
        Write("group_001_bust size.json", Group(ranges));

        void Write(string entry, object value)
        {
            using var writer = new StreamWriter(archive.CreateEntry(entry).Open(), new UTF8Encoding(false));
            writer.Write(JsonSerializer.Serialize(value));
        }
    }

    private static object Group(BustRange[] ranges) => new
    {
        Name = GroupName,
        Description = string.Empty,
        Priority = 0,
        Type = "Single",
        DefaultSettings = 0,
        Options = Enumerable.Range(CreatorMaximum / Step + 1, (Maximum - CreatorMaximum) / Step)
            .Select(step => step * Step)
            .Select(percent => new
            {
                Name = OptionName(percent),
                Description = string.Empty,
                Files = new Dictionary<string, string>(),
                FileSwaps = new Dictionary<string, string>(),
                Manipulations = Manipulations(ranges, percent),
            })
            .ToArray(),
    };

    private static object[] Manipulations(BustRange[] ranges, int percent)
        => ranges.SelectMany((range, clan) => Axes.Select((axis, index) => (object)new
        {
            Type = "Rsp",
            Manipulation = new
            {
                Entry = Stretched(range.Smallest[index], range.Largest[index], percent),
                SubRace = Clans[clan],
                Attribute = $"BustMax{axis}",
            },
        })).ToArray();

    public static void SelfCheck()
    {
        if (Snap(-3) != 0 || Snap(100) != 100 || Snap(104) != 100 || Snap(105) != 110 || Snap(237) != 240 || Snap(900) != Maximum)
            throw new InvalidOperationException("Bust size must snap past 100 to its 10% options and stop at 300.");
        var layer = new RecipeLayer("dir", ModName, true, Options(240).ToDictionary(pair => pair.Key, pair => pair.Value.ToArray()));
        if (Percent(layer) != 240 || Percent(layer with { Enabled = false }) is not null || Percent(layer with { ModName = "Other" }) is not null
            || Percent(layer with { Options = new() { [GroupName] = ["245%"] } }) is not null
            || Percent(layer with { Options = new() { [GroupName] = ["500%"] } }) != 500)
            throw new InvalidOperationException("Only an enabled bust layer with one of its options gives a bust size.");
        if (MathF.Abs(Stretched(0.8f, 1.2f, 300) - 2.0f) > 1e-5f || MathF.Abs(Stretched(0.8f, 1.2f, 100) - 1.2f) > 1e-5f)
            throw new InvalidOperationException("A bust size past 100 must continue the clan's own range.");

        var cmp = new byte[100 + Clans.Length * EntryBytes];
        for (var clan = 0; clan < Clans.Length; clan++)
            for (var index = 0; index < 14; index++)
                BitConverter.TryWriteBytes(cmp.AsSpan(100 + clan * EntryBytes + index * 4), index < BustMinimumFloat ? 1f : index < 11 ? 0.8f : 1.2f);
        var ranges = ReadRanges(cmp);
        if (ranges.Length != 16 || ranges[15].Smallest[1] != 0.8f || ranges[0].Largest[2] != 1.2f)
            throw new InvalidOperationException("human.cmp's bust ranges must be read from the end of the file.");
        BitConverter.TryWriteBytes(cmp.AsSpan(100 + BustMinimumFloat * 4), float.NaN);
        try
        {
            ReadRanges(cmp);
            throw new InvalidOperationException("A bust range that is not a scale must be refused.");
        }
        catch (InvalidDataException)
        {
        }

        var json = JsonSerializer.Serialize(Group(ranges));
        using var document = JsonDocument.Parse(json);
        var options = document.RootElement.GetProperty("Options");
        var last = options[options.GetArrayLength() - 1];
        if (options.GetArrayLength() != 20 || options[0].GetProperty("Name").GetString() != "110%" || last.GetProperty("Name").GetString() != "300%"
            || last.GetProperty("Manipulations").GetArrayLength() != 48
            || last.GetProperty("Manipulations")[1].GetProperty("Manipulation").GetProperty("Attribute").GetString() != "BustMaxY"
            || MathF.Abs(last.GetProperty("Manipulations")[1].GetProperty("Manipulation").GetProperty("Entry").GetSingle() - 2.0f) > 1e-4f)
            throw new InvalidOperationException("The bust size mod must have an option per 10% from 110% to 300%, each raising every clan's largest bust.");
    }
}
