using System.Text.Json;

namespace Sorcha;

// The XIV Mod Archive mod a shared look's mod without a usable page came from (SharedModRoute.XmaByName): one search for
// its name over every mod type a Sorcha part lists, kept only when exactly one result's title is its name (SameTitle),
// like an installed mod's picture lookup. Get <name>'s mods asks for these one at a time, after the player's click, so
// they are the player's own searches, paced by XmaClient like any other read. Each name is searched once a session; a
// failed search is asked again only by the player's next click.
internal sealed partial class XmaSearch
{
    // Every XMA mod type QueryFor searches for some part: gear, body, face, hair, minions, mounts, tattoos, scaling,
    // poses and animations.
    private static readonly int[] SharedTypes = [1, 2, 3, 4, MinionType, MountType, TattooType, 12, PoseType, AnimationType];

    // Guarded by sync, cleared by Stop: this session's name searches by search text.
    private readonly Dictionary<string, Task<string?>> nameSearches = new(StringComparer.OrdinalIgnoreCase);

    // The XMA id of the one mod titled name, or null when the search found none or several. The task fails with an
    // InvalidDataException holding the player's message when XMA did not answer. Called after AccountReady.
    internal Task<string?> IdForName(string name)
    {
        var account = client.Account;
        var text = ModCatalog.WithoutCreatorTags(name).Trim();
        var query = new Query(SharedTypes, 0, 0, text.Length <= MaxSearchText ? text : text[..MaxSearchText], Sorts[0].Key, account.IncludesNsfw);
        lock (sync)
        {
            if (!nameSearches.TryGetValue(query.Key, out var search) || search.IsFaulted)
            {
                var cancellation = SessionToken();
                nameSearches[query.Key] = search = Task.Run(() => IdForNameAsync(query, name, cancellation));
            }
            return search;
        }
    }

    private async Task<string?> IdForNameAsync(Query query, string name, CancellationToken cancellation)
    {
        try
        {
            var json = await client.GetJsonAsync(query.Path(1), cancellation).ConfigureAwait(false);
            var (items, _, echoed) = ReadSearch(json, query.Nsfw);
            // A text XMA did not run lists other mods, which a title could still match by chance.
            return string.Equals(echoed?.Trim(), query.Text, StringComparison.OrdinalIgnoreCase) && SameTitle(items, name) is { } match ? match.Id : null;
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
