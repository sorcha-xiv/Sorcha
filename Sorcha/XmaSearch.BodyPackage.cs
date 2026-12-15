namespace Sorcha;

// The XIV Mod Archive page of a body mod's own package, for a fit whose source body is not installed
// (SorchaWindow.BodyFitSource.cs). XMA has no body field, so its Body Replacement mods are searched for the body's tag,
// most followed first, and the first whose title starts with the body's name is its package (BodyPage): "yab" lists
// Bibo+ (tagged yab) above Yet Another Body+, and "eve" finds Eve - Glow Up Update. Most body packages are NSFW, so only
// a player signed in with NSFW Content on finds them. A body is searched once a session, like a shared mod's name.
internal sealed partial class XmaSearch
{
    private const int BodyType = 2;

    // Called after AccountReady. Null when no result is the body's own package. The page read still checks the file.
    internal Task<string?> IdForBody(BodyMods.BodyMod body)
    {
        lock (sync)
        {
            var cancellation = SessionToken();
            return Task.Run(() => IdForBodyAsync(body, cancellation), cancellation);
        }
    }

    private async Task<string?> IdForBodyAsync(BodyMods.BodyMod body, CancellationToken cancellation)
    {
        var query = new Query([BodyType], 0, body.Gender == "Male" ? 1 : 2, body.Tag, Sorts[0].Key, client.Account.IncludesNsfw);
        Task<SearchItem[]> search;
        lock (sync)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!nameSearches.TryGetValue(query.Key, out search!) || search.IsFaulted)
                nameSearches[query.Key] = search = SearchSharedAsync(query, cancellation);
        }
        var items = await search.ConfigureAwait(false);
        var found = BodyPage([.. items.Select(item => item.Mod.Name)], body);
        log.Information("Body package lookup: {Result}.", found < 0 ? $"none of {items.Length} results" : $"page {items[found].Mod.Id}");
        return found < 0 ? null : items[found].Mod.Id;
    }

    // The first title (creator tags off) that starts with the body's name, else -1.
    internal static int BodyPage(IReadOnlyList<string> titles, BodyMods.BodyMod body)
    {
        for (var index = 0; index < titles.Count; index++)
        {
            if (BodyMods.OfTitle(ModCatalog.WithoutCreatorTags(titles[index])) == body)
                return index;
        }
        return -1;
    }

#if DEBUG
    private static void BodyPackageSelfCheck()
    {
        BodyMods.BodyMod Body(string label) => BodyMods.All.First(body => body.Label == label);
        // The first results of XMA's "yab" and "eve" Body Replacement searches, most followed first.
        string[] yab = ["Bibo+ (DT Update)", "Yet Another Body+", "LavaBod+", "Yet Another Tiddy+"];
        string[] eve = ["Eve - Glow Up Update", "[Cry] AB Body [Body][Gen3]", "[Gen3] RiderTHiCC Gen3 Bodies"];
        if (BodyPage(yab, Body("YAB")) != 1 || BodyPage(yab, Body("Lavabod")) != 2 || BodyPage(eve, Body("Eve")) != 0
            || BodyPage(eve, Body("Gen3")) != -1 || BodyPage(["Christmas Eve Dress"], Body("Eve")) != -1
            || BodyPage(["[YAS] Tre 5.3.3"], Body("Tre")) != 0 || BodyPage([], Body("Eve")) != -1)
            throw new InvalidOperationException("A body's package must be the first result whose title starts with the body's name.");
    }
#endif
}
