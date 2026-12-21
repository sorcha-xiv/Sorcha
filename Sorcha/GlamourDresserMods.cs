using System.Collections.Immutable;
using System.Text.Json;
using Dalamud.Plugin.Services;

namespace Sorcha;

// The mods behind the part list's Glamour Dresser tab (SorchaWindow.PartList.cs). The first time the tab shows after the
// plugin loads, the published index (GlamourDresserIndex) is downloaded, unless the copy on disk is younger than MaxAge,
// and written as online\gd\listing.json, which OnlineLibrary lists like any listing. Players never read Glamour Dresser's
// API or pages: the index comes from GitHub, pictures and hosted packages from the site's download server (OnlineWeb).
// A mod behind a Mega, Drive or Patreon link names no file until the link is read, so the cards of the page on screen are
// read one at a time (Check, shown as the card's checking spinner, as on XIV Mod Archive's tab), and a click on one not
// read yet reads it first (ResolveAsync). What a read finds is kept for the plugin's lifetime (Chosen): the file a click
// installs, or none, and then the card opens the mod on Glamour Dresser, and later sessions leave the mod out
// (GlamourDresserLeftOut).
internal sealed class GlamourDresserMods : IDisposable
{
    public const string LoadFailed = "Glamour Dresser's mods could not be loaded. Try again later.";
    private const string NoFile = "This mod's link holds no file Sorcha installs in one click. Its card now opens it on Glamour Dresser.";
    // The index is published daily; a hot reload or a second studio session soon after does not fetch it again.
    private static readonly TimeSpan MaxAge = TimeSpan.FromHours(6);
    private readonly OnlineWeb web;
    private readonly XmaClient clients;
    private readonly OnlineLibrary library;
    private readonly IPluginLog log;
    private readonly CancellationTokenSource stop = new();
    private readonly GlamourDresserLeftOut leftOut;
    // Link reads by mod key, started by a check or a click. A failed read stays, so checks do not ask its host again this
    // session; a click replaces it.
    private readonly Dictionary<string, Task<OnlineEntry>> reads = new(StringComparer.Ordinal);
    private ImmutableDictionary<string, OnlineEntry> chosen = ImmutableDictionary.Create<string, OnlineEntry>(StringComparer.Ordinal);
    // Frame thread only.
    private Task? fetch;
    private Task? checking;
    private volatile string problem = string.Empty;

    // clients: the holder of the Mega, Drive and Patreon clients (XmaClient), which read links whatever site lists them.
    public GlamourDresserMods(OnlineWeb web, XmaClient clients, OnlineLibrary library, IPluginLog log)
    {
        this.web = web;
        this.clients = clients;
        this.library = library;
        this.log = log;
        Folder = Path.Combine(library.Root, ModSources.GlamourDresser.Key);
        leftOut = new GlamourDresserLeftOut(Folder);
    }

    public string Folder { get; }

    public bool IsLoading => fetch is { IsCompleted: false };

    // LoadFailed when the last download of the index failed; the listing on disk, if any, still shows.
    public string Problem => problem;

    // The entries link reads replaced, by mod key; a new dictionary after each read, so the list can tell it changed.
    public ImmutableDictionary<string, OnlineEntry> Chosen => Volatile.Read(ref chosen);

    // Called each frame the tab shows: the first call downloads the index.
    public void Load() => fetch ??= Task.Run(FetchAsync);

    // The empty tab's Try again after a failed download.
    public void Retry()
    {
        if (fetch is not { IsCompleted: true })
            return;
        problem = string.Empty;
        fetch = Task.Run(FetchAsync);
    }

    // The entry as its link read left it, or as listed.
    public OnlineEntry Current(OnlineEntry entry) => Chosen.TryGetValue(entry.Mod.Key, out var read) ? read : entry;

    // Whether an earlier session's read found this version of the mod holding no file, so the tab leaves it out.
    public bool IsLeftOut(OnlineEntry entry) => leftOut.Contains(entry.Mod);

    public bool IsChecking(OnlineEntry entry)
    {
        lock (reads)
            return reads.TryGetValue(entry.Mod.Key, out var read) && !read.IsCompleted;
    }

    // Starts reading the first card on screen whose link is not read yet, when no read is running. Frame thread.
    public void Check(IEnumerable<OnlineEntry> shown)
    {
        if (checking is { IsCompleted: false })
            return;
        foreach (var entry in shown)
        {
            if (!GlamourDresserIndex.IsLinked(entry.Mod) || Chosen.ContainsKey(entry.Mod.Key))
                continue;
            lock (reads)
            {
                if (reads.ContainsKey(entry.Mod.Key))
                    continue;
                reads[entry.Mod.Key] = ReadAsync(entry);
                checking = reads[entry.Mod.Key];
            }
            checking.ContinueWith(read => LogFailure(read.Exception!), CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            return;
        }
    }

    // The entry a click installs: a linked mod's chosen file, read now if no check did. Throws InvalidDataException with
    // words for the player when the link holds no installable file or its host does not answer.
    public async Task<OnlineEntry> ResolveAsync(OnlineEntry entry, CancellationToken cancellation)
    {
        if (!GlamourDresserIndex.IsLinked(entry.Mod))
            return entry;
        Task<OnlineEntry> read;
        lock (reads)
        {
            if (!reads.TryGetValue(entry.Mod.Key, out read!) || read.IsFaulted || read.IsCanceled)
                reads[entry.Mod.Key] = read = ReadAsync(entry);
        }
        OnlineEntry result;
        try
        {
            result = await read.WaitAsync(cancellation).ConfigureAwait(false);
        }
        catch (Exception exception) when (LinkedFiles.IsReadFailure(exception) && !cancellation.IsCancellationRequested)
        {
            LogFailure(exception);
            // A host's own words (Mega's download limit) say more than "did not answer".
            throw exception as InvalidDataException ?? new InvalidDataException(NotAnswering(entry.Mod.File.Url));
        }
        return result.Mod.File.IsPending ? throw new InvalidDataException(NoFile) : result;
    }

    // After a click's download: the card shows what the file holds (versions, a problem, its installed name).
    public void Refresh(OnlineEntry entry)
        => _ = Task.Run(() =>
        {
            if (Chosen.TryGetValue(entry.Mod.Key, out var read) && !read.Mod.File.IsPending)
                Keep(entry.Mod.Key, library.Entry(read.Folder, read.Mod));
        });

    // Ends the download and link reads still running; the plugin is unloading.
    public void Dispose() => stop.Cancel();

    private async Task FetchAsync()
    {
        var path = Path.Combine(Folder, "listing.json");
        // Before the tab's cards are fixed, which waits for this fetch (IsLoading).
        try
        {
            leftOut.Load();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            log.Warning("Sorcha could not read the Glamour Dresser mods it left out ({ErrorType}).", exception.GetType().Name);
        }
        try
        {
            if (File.Exists(path) && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < MaxAge)
                return;
            var json = await web.GetTextAsync(new Uri(GlamourDresserIndex.Address), GlamourDresserIndex.IsAddress, stop.Token).ConfigureAwait(false);
            var mods = GlamourDresserIndex.Parse(json, out var skipped);
            RecipeStore.WriteAtomicText(path, OnlineCatalog.Write(ModSources.GlamourDresser, mods));
            log.Information("Sorcha loaded {Count} Glamour Dresser mods ({Skipped} in the index are on no part or not one click).", mods.Count, skipped);
            library.Reload();
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidDataException or JsonException or IOException
            or UnauthorizedAccessException or OperationCanceledException)
        {
            if (stop.IsCancellationRequested)
                return;
            problem = LoadFailed;
            log.Warning("Sorcha could not load Glamour Dresser's index ({ErrorType} {Status}).", exception.GetType().Name,
                exception is HttpRequestException { StatusCode: { } status } ? (int)status : 0);
        }
    }

    // Reads the mod's link and keeps what it found. Throws what LinkedFiles.IsReadFailure accepts when the host fails.
    private Task<OnlineEntry> ReadAsync(OnlineEntry entry)
        => Task.Run(async () =>
        {
            var url = entry.Mod.File.Url;
            var pick = MegaLink.Parse(url) is { } mega ? await clients.Mega.ChooseAsync(mega, stop.Token).ConfigureAwait(false)
                : DriveLink.Parse(url) is { } drive ? await clients.Drive.ChooseAsync(drive, stop.Token).ConfigureAwait(false)
                : PatreonLink.Parse(url) is { } patreon ? await clients.Patreon.ChooseAsync(patreon, stop.Token).ConfigureAwait(false)
                : null;
            var file = pick is null ? null : LinkedFiles.FileFor(entry.Mod.Name, pick);
            var read = file is null ? OpensOnSite(entry) : library.Entry(entry.Folder, entry.Mod with { File = file });
            Keep(entry.Mod.Key, read);
            if (file is null)
                Remember(entry.Mod);
            return read;
        });

    private void Keep(string key, OnlineEntry read) => ImmutableInterlocked.Update(ref chosen, known => known.SetItem(key, read));

    private void Remember(OnlineMod mod)
    {
        try
        {
            leftOut.Remember(mod);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            log.Warning("Sorcha could not save a Glamour Dresser mod it left out ({ErrorType}).", exception.GetType().Name);
        }
    }

    // A card whose link holds nothing to install: like an XIV Mod Archive card without a file, it opens its page.
    private static OnlineEntry OpensOnSite(OnlineEntry entry)
        => entry with
        {
            Mod = entry.Mod with { File = OnlineFile.Pending },
            PackagePath = string.Empty,
            Downloaded = false,
            Package = new PackageReport(PackageKind.Unsupported, string.Empty, [], null, NoFile),
        };

    private static string NotAnswering(string url)
        => DriveLink.Parse(url) is not null ? DriveClient.NotAnswering
            : PatreonLink.Parse(url) is not null ? PatreonClient.NotAnswering
            : MegaClient.NotAnswering;

    // Never the link: a Mega link carries its key.
    private void LogFailure(Exception exception)
        => log.Warning("Sorcha could not read a Glamour Dresser mod's link ({ErrorType}).", exception.GetBaseException().GetType().Name);
}
