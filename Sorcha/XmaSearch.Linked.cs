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
// XMA has no field for the mods a mod needs, so the ones its description calls required are read from its words
// (RequiredIds); the details panel's main button installs those with the mod (SorchaWindow.RequiredMods.cs).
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
    // A body mod's own package is one too, under its label (SorchaWindow.BodyFitSource.cs).
    public OnlineEntry OriginalEntry(HeliosphereLink link, string name = "the original mod") => library.Entry(folder, OriginalMod(link, name));

    internal static OnlineMod OriginalMod(HeliosphereLink link, string name = "the original mod")
    {
        var shortId = link.PageUrl[(link.PageUrl.LastIndexOf('/') + 1)..];
        // The package cache is keyed by mod id. Keep variant text out of both paths and URLs.
        var suffix = link.Variant is null ? string.Empty : "-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(link.Variant)))[..20];
        var file = new OnlineFile($"{shortId}.pmp", 0, string.Empty, link.PageUrl) { HeliosphereVariant = link.Variant };
        return new OnlineMod(Source, $"heliosphere-{shortId}{suffix}", link.PageUrl, name, string.Empty, string.Empty, string.Empty, string.Empty,
            [], string.Empty, DateOnly.MinValue, ModCategory.None, file);
    }

    // A mod page by id, read as a card's click reads it; /sorcha test xma opens Happy Crimmas Sweaters with it.
    internal Task<ModPage> PageFor(string id, bool retryFailed = false) => ModPageAsync(id, null, retryFailed);

    // XMA mod ids in a description's links, in order, without the mod's own and repeats.
    internal static string[] LinkedIds(string description, string? ownId)
        => [.. ModLink().Matches(description)
            .Select(match => long.TryParse(match.Groups["id"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0
                ? value.ToString(CultureInfo.InvariantCulture) : null)
            .OfType<string>()
            .Where(id => id != ownId)
            .Distinct(StringComparer.Ordinal)
            .Take(MaxLinked)];

    // The linked ids (in their order) the description calls required: a link whose own line, before it, says so
    // ("Requires: <link>", "Recolor of <link>"), or that sits under a heading saying so ("Required mods:" then one link per
    // line). A line's own words win over its heading's, and words saying the link is optional or only suggested win over
    // words of need, so "Not required, but recommended: <link>" is left out. A heading lasts across blank lines until the
    // links under it end with a blank line or another heading (a line without a link that ends with a colon or names a
    // need); a mod's name on its own line under a heading keeps that heading.
    internal static string[] RequiredIds(string description, IReadOnlyList<string> linked)
    {
        var required = new HashSet<string>(StringComparer.Ordinal);
        bool? heading = null;
        var headingUsed = false;
        foreach (var raw in description.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.Trim(RuleCharacters).Length == 0)
            {
                if (headingUsed)
                    (heading, headingUsed) = (null, false);
                continue;
            }
            var first = ModLink().Match(line);
            if (!first.Success)
            {
                if (Says(line) is { } says)
                    (heading, headingUsed) = (says, false);
                else if (line.EndsWith(':'))
                    (heading, headingUsed) = (null, false);
                continue;
            }
            headingUsed = true;
            if ((Says(line[..first.Index]) ?? heading) != true)
                continue;
            foreach (Match link in ModLink().Matches(line))
                required.Add(link.Groups["id"].Value.TrimStart('0'));
        }
        return [.. linked.Where(required.Contains)];
    }

    // The one mod a description calls required, else empty: of several, which are often alternatives, none can be told.
    internal static string OnlyRequiredId(string description, string? ownId)
        => RequiredIds(description, LinkedIds(description, ownId)) is [var only] ? only : string.Empty;

    // Lines of rule characters between headings (SiteText's rule lines) are no text.
    private const string RuleCharacters = "=-_*~#";

    // true when the words say a mod is needed, false when they say it is optional or only suggested, null when neither.
    private static bool? Says(string words)
        => Optional().IsMatch(words) ? false : Needed().IsMatch(words) ? true : null;

    [GeneratedRegex(@"\b(requir(e|es|ed|ement|ements)|needs?|needed|dependenc(y|ies)|prerequisites?|base(\s+mods?)?|recolou?r(ed|s)?\s+(of|for)|retextures?\s+(of|for)|edit\s+of|made\s+(over|on\s+top\s+of)|you('ll|\s+will)\s+need|must\s+(have|install|use))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Needed();

    [GeneratedRegex(@"\b(not|no|optional(ly)?|recommend(s|ed|ations?)?|suggest(s|ed|ions?)?|alternatives?|instead)\b|n't\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Optional();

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
        if (!details.Linked.SequenceEqual(["7"]) || !details.Required.SequenceEqual(["7"]))
            throw new InvalidOperationException("A mod page's details must list the mods its description links to, and those it needs.");
        RequiredSelfCheck();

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

    private static void RequiredSelfCheck()
    {
        static string Link(int id) => $"https://www.xivmodarchive.com/modid/{id}";
        var description = $"""
            My first recolor! Requires: {Link(1)}
            Recolor of [Base Top]({Link(2)})
            Not required, but recommended: {Link(3)}
            Matching skirt {Link(4)}

            ==========
            Required mods
            ==========

            Basic Top by Someone
            - {Link(5)}
            - {Link(06)}

            {Link(7)} goes well with it

            Check out my other mods:
            {Link(8)}
            Optional, you'll need it only for the hands: {Link(9)}
            """;
        var linked = Enumerable.Range(1, 9).Select(id => id.ToString(CultureInfo.InvariantCulture)).ToArray();
        if (RequiredIds(description, linked) is var required && !required.SequenceEqual(["1", "2", "5", "6"]))
            throw new InvalidOperationException($"A description's required links must be the ones its words or heading call needed, not {string.Join(',', required)}.");
        if (RequiredIds(description, ["5", "1"]) is not ["5", "1"] || RequiredIds(string.Empty, linked).Length != 0)
            throw new InvalidOperationException("Required links must keep the linked order and come only from the linked ids.");
        // Jessie for Bimbo+ needs one original; Happy Crimmas Sweaters goes over any of several.
        if (OnlyRequiredId($"This is a model only upscale. You will need to update and install the original mod on a lower priority than this upscale:\r\n{Link(29942)}\r\n\r\nComes in the following sizes:", null) != "29942"
            || OnlyRequiredId($"You will need the original mod in your body size!\n{Link(173399)}\n{Link(92138)}", null).Length != 0
            || OnlyRequiredId($"Requires {Link(7)}", "7").Length != 0)
            throw new InvalidOperationException("Only a description that calls one other mod required names the mod to get.");
    }
#endif
}
