using System.Text.Json;

namespace Sorcha;

// The XIV Mod Archive picture of an installed mod whose package has none. Its card shows the thumbnail of the XMA mod it
// came from (InstalledFrom): among the mods whose page was read (files.json), by its meta.json Website's id or exact name,
// else what an earlier lookup found (installed-pictures.json). Opening its details while it has no picture looks it up
// once a session (LookUp): the page its Website names (one mod page read, ModPageAsync), else one XMA search for its name
// in the open part's mod types, kept only when exactly one result's title is its name (SameTitle). Both are the player's
// own browsing, one request paced by XmaClient like any other read; cards never start one.
internal sealed partial class XmaSearch
{
    private const string InstalledPicturesName = "installed-pictures.json";

    // Guarded by sync: whether StartLoad started the load, resolved mods' ids by name, its cards by id, what lookups
    // found by installed mod name (loaded with files.json), and this session's lookups by installed mod name.
    private bool loadStarted;
    private int namesIndexed = -1;
    private readonly Dictionary<string, string> idsByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, OnlineEntry> installedCards = new(StringComparer.Ordinal);
    private Dictionary<string, OnlineMod>? foundPictures;
    private readonly Dictionary<string, Task> lookups = new(StringComparer.OrdinalIgnoreCase);

    // installed-pictures.json: { installed mod name: { "Id": xma id, "Picture": url on XMA's picture server } }.
    internal sealed record FoundPicture(string Id, string Picture);

    // The XIV Mod Archive card of the mod an installed mod came from, for its thumbnail. It reads nothing from XMA. Null
    // until files.json is loaded, which the first call starts off the frame thread. Frame thread, every installed card:
    // three lookups, the name index rebuilt only when a read adds a mod.
    public OnlineEntry? InstalledFrom(string xmaId, string name)
    {
        lock (sync)
        {
            if (!StartLoad() || KnownSource(xmaId, name) is not { } found)
                return null;
            if (!installedCards.TryGetValue(found.Id, out var card) || !ReferenceEquals(card.Mod, found))
                installedCards[found.Id] = card = new OnlineEntry(found, OnlineCatalog.DisplayText(found.Name), folder, string.Empty, false,
                    new PackageReport(PackageKind.Unsupported, string.Empty, [], null, string.Empty), null);
            return card;
        }
    }

    // The title of a mod whose page was read, this session or an earlier one, else null, like InstalledFrom's card.
    public string? TitleOf(string xmaId)
    {
        lock (sync)
            return StartLoad() ? resolved!.GetValueOrDefault(xmaId)?.Name : null;
    }

    // Guarded by sync: whether files.json is loaded, which the first call starts off the frame thread.
    private bool StartLoad()
    {
        if (resolved is null && !loadStarted)
        {
            loadStarted = true;
            _ = Task.Run(EnsureLoaded);
        }
        return resolved is not null;
    }

    // Called every frame by an installed mod's details panel while it shows no picture; part: the open part when the mod
    // is listed under it, else None (no search). Starts the mod's lookup once a session. True while a lookup runs or
    // files.json is loading, for the panel's spinner.
    public bool LookUp(string xmaId, string name, ModCategory part)
    {
        var account = client.Account;
        account.EnsureChecked();
        name = name.Trim();
        lock (sync)
        {
            if (lookups.TryGetValue(name, out var running))
                return !running.IsCompleted;
            if (resolved is null)
                return true;
            // Known already (its picture may still be on its way), or the sign-in check decides whether NSFW mods show.
            if (KnownSource(xmaId, name) is not null || account.State == XmaSignIn.Checking)
                return false;
            Query? query = null;
            if (xmaId.Length == 0)
            {
                query = QueryFor(part, string.Empty, string.Empty, ModCatalog.WithoutCreatorTags(name), string.Empty, account.IncludesNsfw);
                if (query is null || TitleKey(name).Length == 0)
                    return false;
            }
            var cancellation = SessionToken();
            lookups[name] = Task.Run(() => LookUpAsync(xmaId, name, query, cancellation));
            return true;
        }
    }

    // Guarded by sync, with resolved loaded.
    private OnlineMod? KnownSource(string xmaId, string name)
    {
        // By count, not idsByName's own: two mods of one name leave it a key short.
        if (namesIndexed != resolved!.Count)
        {
            namesIndexed = resolved.Count;
            idsByName.Clear();
            foreach (var mod in resolved.Values)
                idsByName.TryAdd(mod.Name.Trim(), mod.Id);
        }
        var id = xmaId.Length > 0 && resolved.ContainsKey(xmaId) ? xmaId : idsByName.GetValueOrDefault(name.Trim());
        return id is not null && resolved[id] is { ImageUrl.Length: > 0 } found ? found : foundPictures!.GetValueOrDefault(name.Trim());
    }

    // query: the name search, or null to read the page of xmaId. A failure is logged and kept for the session.
    private async Task LookUpAsync(string xmaId, string name, Query? query, CancellationToken cancellation)
    {
        FoundPicture? found;
        try
        {
            if (query is null)
            {
                var page = await ModPageAsync(xmaId, null).WaitAsync(cancellation).ConfigureAwait(false);
                var picture = page.Card?.Mod.ImageUrl is { Length: > 0 } thumbnail ? thumbnail : page.Details.Pictures.FirstOrDefault();
                found = picture is null ? null : new FoundPicture(xmaId, picture);
            }
            else
            {
                var json = await client.GetJsonAsync(query.Path(1), cancellation).ConfigureAwait(false);
                var (items, _, echoed) = ReadSearch(json, query.Nsfw);
                // A text XMA did not run lists other mods, which a title could still match by chance.
                found = string.Equals(echoed?.Trim(), query.Text, StringComparison.OrdinalIgnoreCase)
                    && SameTitle(items, name) is { } match ? new FoundPicture(match.Id, match.ImageUrl) : null;
            }
        }
        catch (Exception exception) when (XmaClient.IsReadFailure(exception) || exception is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            if (!cancellation.IsCancellationRequested)
                log.Warning("Sorcha could not find an installed mod's picture on XIV Mod Archive ({ErrorType}).", exception.GetType().Name);
            return;
        }
        if (found is null)
            return;
        lock (fileSync)
        {
            string json;
            lock (sync)
            {
                foundPictures![name] = PictureSource(found, name);
                json = JsonSerializer.Serialize(
                    foundPictures.ToDictionary(entry => entry.Key, entry => new FoundPicture(entry.Value.Id, entry.Value.ImageUrl)), StateOptions);
            }
            try
            {
                RecipeStore.WriteAtomicText(Path.Combine(folder, InstalledPicturesName), json);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                log.Warning("Sorcha could not save an installed mod's picture ({ErrorType}).", exception.GetType().Name);
            }
        }
    }

    // The one result whose title is the installed mod's (TitleKey) and has a thumbnail, else null: a second mod of that
    // title leaves no way to tell which one it came from.
    internal static OnlineMod? SameTitle(IEnumerable<SearchItem> items, string name)
    {
        var key = TitleKey(name);
        var matches = items.Select(item => item.Mod).Where(mod => mod.ImageUrl.Length > 0 && TitleKey(mod.Name) == key)
            .DistinctBy(mod => mod.Id).Take(2).ToArray();
        return key.Length > 0 && matches.Length == 1 ? matches[0] : null;
    }

    // A title as compared across Penumbra and XMA: creator tags off, letters and digits only, lowercase, so "[alee] Sloppy
    // Fiend- Rue SML" is XMA's "Sloppy Fiend - Rue SML".
    internal static string TitleKey(string name)
        => string.Concat(ModCatalog.WithoutCreatorTags(name).Where(char.IsLetterOrDigit)).ToLowerInvariant();

    // A found picture as a card's mod, enough for OnlineLibrary's picture fetch.
    private static OnlineMod PictureSource(FoundPicture found, string name)
        => new(Source, found.Id, PageAddress(found.Id), name, string.Empty, string.Empty, string.Empty, string.Empty, [],
            string.Empty, DateOnly.MinValue, ModCategory.None, OnlineFile.Pending, found.Picture);

    // installed-pictures.json as LookUpAsync writes it. Only plain ids, names of at most MaxText and pictures on XMA's
    // picture server are kept.
    internal static Dictionary<string, OnlineMod> ReadFoundPictures(string json)
    {
        using var document = JsonDocument.Parse(json);
        var found = new Dictionary<string, OnlineMod>(StringComparer.OrdinalIgnoreCase);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            return found;
        foreach (var entry in document.RootElement.EnumerateObject())
        {
            var name = entry.Name.Trim();
            if (name.Length == 0 || name.Length > MaxText || entry.Value.ValueKind != JsonValueKind.Object
                || !entry.Value.TryGetProperty("Id", out var id) || id.ValueKind != JsonValueKind.String || !IsXmaId(id.GetString()!)
                || !entry.Value.TryGetProperty("Picture", out var picture) || picture.ValueKind != JsonValueKind.String
                || !OnlineCatalog.IsSitePicture(Source, picture.GetString()!))
                continue;
            found[name] = PictureSource(new FoundPicture(id.GetString()!, picture.GetString()!), name);
        }
        return found;
    }
}
