using System.Text.Json;

namespace Sorcha;

// A shared mod without a usable page gets one player-requested search at most. Cache the results
// so several packages sharing a shortened query can each match their own page.
internal sealed partial class XmaSearch
{
    private static readonly int[] SharedTypes = [1, 2, 3, HairType, MinionType, MountType, TattooType, 12, PoseType, VfxType, AnimationType];
    // XMA's order of best match to the text. The list's most followed first leaves a little-followed page past the
    // one page read.
    private const string SharedSort = "rank";

    // Guarded by sync, cleared by Stop.
    private readonly Dictionary<string, Task<SearchItem[]>> nameSearches = new(StringComparer.OrdinalIgnoreCase);

    // Like a Heliosphere original, a post has its own entry in the package cache but no XMA listing.
    internal Task<OnlineEntry> SharedPost(SharedMod mod)
    {
        lock (sync)
        {
            var cancellation = SessionToken();
            return Task.Run(async () =>
            {
                var post = SharedPages.CreatorPost(mod.Website.Trim(), mod.Name)
                    ?? throw new InvalidDataException("No matching public post.");
                LinkedPick? pick;
                try
                {
                    pick = await client.Patreon.ChooseAsync(post, cancellation).ConfigureAwait(false);
                }
                catch (Exception exception) when (LinkedFiles.IsReadFailure(exception) && !cancellation.IsCancellationRequested)
                {
                    throw new InvalidDataException(PatreonClient.NotAnswering);
                }
                cancellation.ThrowIfCancellationRequested();
                var package = SharedPages.PostMod(post, mod.Name.Trim(), pick)
                    ?? throw new InvalidDataException("The public Patreon post has no matching modpack.");
                return library.Entry(folder, package);
            }, cancellation);
        }
    }

    // Called after AccountReady. A catalog hit only identifies the page. The ordinary page read still checks
    // current visibility, the package name and the download host before the queue can install anything.
    internal Task<string?> IdForName(SharedMod mod)
    {
        lock (sync)
        {
            var cancellation = SessionToken();
            return Task.Run(() => IdForNameAsync(mod, cancellation), cancellation);
        }
    }

    private async Task<string?> IdForNameAsync(SharedMod shared, CancellationToken cancellation)
    {
        var name = shared.Name.Trim();
        EnsureLoaded();
        OnlineMod[] catalog;
        lock (sync)
            catalog = [.. resolved!.Values.Where(mod => !skipped!.ContainsKey(mod.Id))];
        var known = SharedModMatch.Candidate(catalog, name, allowRelated: false);
        cancellation.ThrowIfCancellationRequested();
        if (known.Id is not null || known.Ambiguous)
        {
            log.Information("Shared XMA lookup: {Result}.", known.Ambiguous ? "ambiguous catalog match" : "catalog match");
            return known.Id;
        }

        var query = SharedQuery(name, client.Account.IncludesNsfw);
        Task<SearchItem[]> search;
        lock (sync)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!nameSearches.TryGetValue(query.Key, out search!) || search.IsFaulted)
                nameSearches[query.Key] = search = SearchSharedAsync(query, cancellation);
        }
        var items = await search.ConfigureAwait(false);
        var found = SharedModMatch.Candidate(items.Select(item => item.Mod), name, allowRelated: true, SharedBundle.NumberedFace(shared));
        if (items.Length == 0)
            log.Information("Shared XMA lookup: no results.");
        else if (found.Id is null)
            log.Information("Shared XMA lookup: {Count} results, {Result}. First page IDs: {Ids}.", items.Length,
                found.Ambiguous ? "ambiguous" : "no match", string.Join(", ", items.Take(5).Select(item => item.Mod.Id)));
        else
            log.Information("Shared XMA lookup: checking page {Id}.", found.Id);
        return found.Id;
    }

    internal static Query SharedQuery(string name, bool nsfw)
    {
        var text = SharedModMatch.SearchText(name);
        // Keep explicit hair hints as a type filter even when the package label is stripped from the title.
        var types = name.Contains("(Hair Mod)", StringComparison.OrdinalIgnoreCase) ? new[] { HairType } : SharedTypes;
        return new Query(types, 0, 0, text.Length <= MaxSearchText ? text : text[..MaxSearchText], SharedSort, nsfw);
    }

    private async Task<SearchItem[]> SearchSharedAsync(Query query, CancellationToken cancellation)
    {
        try
        {
            var json = await client.GetJsonAsync(query.Path(1), cancellation).ConfigureAwait(false);
            var (items, _, echoed) = ReadSearch(json, query.Nsfw);
            if (string.Equals(echoed?.Trim(), query.Text, StringComparison.OrdinalIgnoreCase))
                return items;
            log.Information("Shared XMA lookup: search text was not echoed.");
            return [];
        }
        catch (Exception exception) when (XmaClient.IsReadFailure(exception) && !cancellation.IsCancellationRequested)
        {
            log.Warning("Sorcha could not search XIV Mod Archive for a shared mod ({ErrorType}).", exception.GetType().Name);
            throw new InvalidDataException(ProblemOf(exception));
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            log.Warning("Sorcha did not understand an XIV Mod Archive search for a shared mod.");
            throw new InvalidDataException(NotUnderstood);
        }
    }
}
