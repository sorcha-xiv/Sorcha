using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sorcha;

// The mods a page's description links to, as cards under it in the details panel (a recolor's base mods may be only
// links in its description, as with Happy Crimmas Sweaters). A link holds nothing but an id, so
// each linked mod's page is read like a clicked card's (ModPageAsync, kept for the session), one page at a time in the
// description's order and only while those details are on screen: XmaClient's pacing makes six links about six
// seconds. A linked mod with a one-click file gets a one-click card; one hosted elsewhere gets a card that opens on XMA;
// one under no Sorcha part, or hidden (XmaSearch.Hidden), gets none.
internal sealed partial class XmaSearch
{
    // Three rows of the panel's two-column grid. Happy Crimmas Sweaters links six mods.
    private const int MaxLinked = 6;

    // Each mod page's own card, by id, kept current by Replace so Find (a linked card's click) and the card's state work.
    // Guarded by sync.
    private readonly Dictionary<string, OnlineEntry> pageCards = new(StringComparer.Ordinal);
    // Moves on with every page read and card change, so the linked cards are made again only then. Guarded by sync.
    private int pageVersion;
    // The linked cards last made, for the mod whose details show them, once all their pages were read.
    private (string Id, int Version, OnlineEntry[] Cards)? linkedShown;

    // The linked cards of a mod whose page is read (details), reading the next linked page when the last one is done.
    // Asked every frame while the details show; allocates only until every linked page has been read.
    public IReadOnlyList<OnlineEntry> LinkedFor(OnlineEntry entry, Details details)
    {
        if (details.Linked.Length == 0)
            return [];
        lock (sync)
        {
            if (linkedShown is { } shown && shown.Id == entry.Mod.Id && shown.Version == pageVersion)
                return shown.Cards;
        }
        var cards = new List<OnlineEntry>();
        var done = true;
        foreach (var id in details.Linked)
        {
            var read = ModPageAsync(id, null);
            if (!read.IsCompleted)
            {
                done = false;
                break;
            }
            if (read.IsCompletedSuccessfully && read.Result.Card is { } card)
                cards.Add(Find(card.Mod.Key) ?? card);
        }
        var result = cards.ToArray();
        if (done)
        {
            lock (sync)
                linkedShown = (entry.Mod.Id, pageVersion, result);
        }
        return result;
    }

    // Whether every linked page has been read (or failed). Starts nothing; /sorcha test xma waits on it.
    public bool LinkedRead(Details details)
    {
        lock (sync)
            return details.Linked.All(id => modPages.TryGetValue(id, out var read) && read.IsCompleted);
    }

    // The original a model-only mod's description links to on Heliosphere, as an entry a tryout installs
    // (SorchaWindow.Requirements.cs). It is no card and has no XMA page: XMA's source only carries its Heliosphere build
    // (ModSource.OwnsPackage). Heliosphere names no file, and the mod's name is known once its package is built.
    public OnlineEntry OriginalEntry(HeliosphereLink link) => library.Entry(folder, OriginalMod(link));

    internal static OnlineMod OriginalMod(HeliosphereLink link)
    {
        var shortId = link.PageUrl[(link.PageUrl.LastIndexOf('/') + 1)..];
        // The package cache is keyed by mod id. Keep variant text out of both paths and URLs.
        var suffix = link.Variant is null ? string.Empty : "-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(link.Variant)))[..20];
        var file = new OnlineFile($"{shortId}.pmp", 0, string.Empty, link.PageUrl) { HeliosphereVariant = link.Variant };
        return new OnlineMod(Source, $"heliosphere-{shortId}{suffix}", link.PageUrl, "the original mod", string.Empty, string.Empty, string.Empty, string.Empty,
            [], string.Empty, DateOnly.MinValue, ModCategory.None, file);
    }

    // A mod page by id, read as a card's click reads it; /sorcha test xma opens Happy Crimmas Sweaters with it.
    internal Task<ModPage> PageFor(string id) => ModPageAsync(id, null);

    // XMA mod ids in a description's links, in order, without the mod's own and repeats.
    internal static string[] LinkedIds(string description, string? ownId)
        => [.. ModLink().Matches(description)
            .Select(match => long.TryParse(match.Groups["id"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0
                ? value.ToString(CultureInfo.InvariantCulture) : null)
            .OfType<string>()
            .Where(id => id != ownId)
            .Distinct(StringComparer.Ordinal)
            .Take(MaxLinked)];

    // A mod page as a card without its file, for a mod XMA does not host a one-click file of; null when it is hidden
    // or under no Sorcha part, as a search result would be.
    private static OnlineMod? ReadPageCard(string json, string id, bool nsfw = false)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var mod = document.RootElement.GetProperty("mod");
            return Hidden(mod, nsfw) || IdText(mod) != id ? null : Describe(mod, id, OnlineFile.Pending, string.Empty);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"xivmodarchive\.com/modid/(?<id>\d{1,12})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ModLink();

#if DEBUG
    private static void LinkedSelfCheck()
    {
        // Happy Crimmas Sweaters' description, trimmed: its own link, a repeat, a padded id, another site.
        const string description = """
            Compatible mods: https://www.xivmodarchive.com/modid/173399
            [Samiexiv] Winter Sweaters https://XIVModArchive.com/modid/92138/ and again https://www.xivmodarchive.com/modid/173399
            Itself: https://www.xivmodarchive.com/modid/173526 Padded: xivmodarchive.com/modid/0151925 Zero: xivmodarchive.com/modid/0
            Elsewhere: https://www.nexusmods.com/modid/5 https://ko-fi.com/shupurr
            """;
        if (!LinkedIds(description, "173526").SequenceEqual(["173399", "92138", "151925"])
            || LinkedIds(string.Join(' ', Enumerable.Range(1, 10).Select(id => $"xivmodarchive.com/modid/{id}")), null).Length != MaxLinked)
            throw new InvalidOperationException("A description's XMA links must give distinct plain ids, without the mod's own, at most MaxLinked.");
        var details = ReadDetails("""{ "mod": { "id": 9, "comments": "Needs https://www.xivmodarchive.com/modid/7 and https://www.xivmodarchive.com/modid/9" } }""");
        if (!details.Linked.SequenceEqual(["7"]))
            throw new InvalidOperationException("A mod page's details must list the mods its description links to.");

        const string page = """
            { "mod": { "id": 5, "type": 1, "name": "Cropped Turtleneck", "nsfw": false, "primary_download": { "link": "https://www.patreon.com/x" } } }
            """;
        if (ReadPageCard(page, "5") is not { Key: "xma/5", Parts: ModCategory.Clothing, File.IsPending: true }
            || ReadPageCard(page, "6") is not null
            || ReadPageCard(page.Replace("\"nsfw\": false", "\"nsfw\": true", StringComparison.Ordinal), "5") is not null
            || ReadPageCard(page.Replace("\"type\": 1", "\"type\": 7", StringComparison.Ordinal), "5") is not { Parts: ModCategory.Minions }
            || ReadPageCard(page.Replace("\"type\": 1", "\"type\": 11", StringComparison.Ordinal), "5") is not null
            || ReadPageCard("[]", "5") is not null)
            throw new InvalidOperationException("A linked mod hosted elsewhere must become a card only when it is SFW and under a Sorcha part.");
        var original = OriginalMod(HeliosphereLink.Parse("https://heliosphere.app/mod/m56exewres66v770qpdq1ywm2w")!);
        if (original is not { Key: "xma/heliosphere-m56exewres66v770qpdq1ywm2w", FileSite: HeliosphereLink.Name, File.Name: "m56exewres66v770qpdq1ywm2w.pmp" }
            || !OnlineCatalog.IsSafeId(original.Id) || !Source.OwnsPackage(original.File.Url))
            throw new InvalidOperationException("A description's Heliosphere original must be built from Heliosphere under its own safe id.");
    }
#endif
}
