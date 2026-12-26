using System.Globalization;
using System.Text.Json;

namespace Sorcha;

// The Glamour Dresser mods whose link a read found holding no file Sorcha installs (GlamourDresserMods), kept in
// online\gd\not-one-click-3.json as { id: the mod's updated date }. Later sessions leave them out of the tab, as XIV Mod
// Archive's tab leaves out its mods without a one-click file (XmaSearch); the session that found one keeps its card in
// place, opening the mod on Glamour Dresser, so the page does not drift. A mod the site updates since is listed and
// read again. Only an answer counts: a host that did not answer is not recorded. When link reads learn to install more,
// the file takes a new name (retiring the old one), so every left-out mod is read once more.
internal sealed class GlamourDresserLeftOut(string folder)
{
    // Earlier lists can include posts whose Mega subfolders or old TexTools packs are now installable.
    private const string FileName = "not-one-click-3.json";
    private const int MaxIdLength = 12;
    private readonly object sync = new();
    // Every mod left out so far, read from the disk on first use; null until then.
    private Dictionary<string, DateOnly>? saved;
    // The mods earlier sessions left out, fixed when the file is read.
    private volatile IReadOnlyDictionary<string, DateOnly> earlier = new Dictionary<string, DateOnly>();

    // Reads the file, once. Off the frame thread. Throws IOException or UnauthorizedAccessException; an unreadable file
    // counts as empty and is written anew by the next Remember.
    public void Load()
    {
        lock (sync)
            Read();
    }

    // Whether an earlier session found this version of the mod holding no file.
    public bool Contains(OnlineMod mod) => earlier.TryGetValue(mod.Id, out var updated) && updated == mod.Updated;

    // Records a read that found no file. Off the frame thread. Throws IOException or UnauthorizedAccessException.
    public void Remember(OnlineMod mod)
    {
        lock (sync)
        {
            var all = Read();
            all[mod.Id] = mod.Updated;
            RecipeStore.WriteAtomicText(Path.Combine(folder, FileName), Write(all));
        }
    }

    private Dictionary<string, DateOnly> Read()
    {
        if (saved is not null)
            return saved;
        var path = Path.Combine(folder, FileName);
        Dictionary<string, DateOnly> read;
        try
        {
            read = File.Exists(path) ? Parse(File.ReadAllText(path)) : new(StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            read = new(StringComparer.Ordinal);
        }
        earlier = new Dictionary<string, DateOnly>(read, StringComparer.Ordinal);
        return saved = read;
    }

    // Only plain ids with a yyyy-MM-dd date are kept.
    internal static Dictionary<string, DateOnly> Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var left = new Dictionary<string, DateOnly>(StringComparer.Ordinal);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            return left;
        foreach (var entry in document.RootElement.EnumerateObject())
            if (entry.Name.Length is > 0 and <= MaxIdLength && entry.Name.All(char.IsAsciiDigit) && entry.Value.ValueKind == JsonValueKind.String
                && DateOnly.TryParseExact(entry.Value.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var updated))
                left[entry.Name] = updated;
        return left;
    }

    internal static string Write(IReadOnlyDictionary<string, DateOnly> left)
        => JsonSerializer.Serialize(left.OrderBy(entry => entry.Key, StringComparer.Ordinal)
            .ToDictionary(entry => entry.Key, entry => entry.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));

#if DEBUG
    public static void SelfCheck()
    {
        var written = Write(new Dictionary<string, DateOnly> { ["79901"] = new(2026, 12, 13), ["120732"] = new(2025, 1, 2) });
        if (written != """{"120732":"2025-01-02","79901":"2026-12-13"}"""
            || Parse(written) is not { Count: 2 } read || read["79901"] != new DateOnly(2026, 12, 13)
            || Parse("""{ "../x": "2026-12-13", "1": "13/12/2026", "2": 5, "3": "2026-12-13" }""") is not { Count: 1 } kept || !kept.ContainsKey("3")
            || Parse("[]").Count != 0)
            throw new InvalidOperationException("Glamour Dresser's left-out mods must keep only plain ids with their updated date.");
    }
#endif
}
