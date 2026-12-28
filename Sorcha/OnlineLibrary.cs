using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using Dalamud.Plugin.Services;

namespace Sorcha;

// A listed mod with what Sorcha found on disk for it. Title is the name as the game font can draw it
// (OnlineCatalog.DisplayText); Folder is its listing's folder; Downloaded is false for a file from before the mod's last
// update (OnlineLibrary.IsOutdated), whose Package still tells which installed mod it became; ThumbnailPath is the site's preview picture, or else an image copied out of the package.
internal sealed record OnlineEntry(OnlineMod Mod, string Title, string Folder, string PackagePath, bool Downloaded, PackageReport Package, string? ThumbnailPath);

// A package ready for Penumbra's importer: the file to hand over and the mod name it will arrive under.
internal sealed record PreparedPackage(string Path, string ModName, long Bytes);

// The downloaded file holds several versions and nothing tells which one to install; the message is for the player.
internal sealed class ChooseVersionException(string message) : Exception(message);

// The files behind the online cards, under Sorcha's config folder. Each folder online\<site> holds one site's files
// (online\xma and online\gd), and every site's files are laid out the same way:
//   listing.json                   a listing on disk (OnlineCatalog): Glamour Dresser's, written from its published index
//                                  (GlamourDresserMods); online\xma has none, since XmaSearch shows its mods a search
//                                  page at a time (Entry)
//   packages\<id>\<file>           packages, as their site serves them
//   images\<id>-<hash>.<ext>       a site picture: the card's, or one of the mod page's the details panel showed
//                                  (PagePicture). The hash is of its address (PictureName), so a creator's replaced
//                                  picture is fetched again; images\<id>.<ext> and <id>-<n> from earlier builds are
//                                  left to OnlineCache.
//   cache\thumbs\<id>.<ext>        a preview image copied out of a package, for mods without a site picture
//   cache\unpacked\<id>-<identity>\<n><ext>   modpacks taken out of a bundle (OnlineFile.Identity, first 12 digits)
// A listed download (OnlineFile.Url) is fetched on the player's first click (DownloadPackageAsync), and a listed picture
// through OnlineWeb when its card is first drawn, MaxPictureFetches at a time (XMA's picture server is Cloudflare's
// cache). OnlineCache keeps packages and pictures within limits.
// Pictures reach the screen only through SorchaWindow.GetTexture, which checks their pixel size (PictureSize). Every file is untrusted; ModPackage checks each package
// before Penumbra sees it. Loading, downloading and preparing run on background threads and publish whole results.
internal sealed class OnlineLibrary
{
    private const string ListingName = "listing.json";
    // PrepareAsync reports the transfer in the first part of its range, then checks and unpacks the file.
    private const double DownloadShare = 0.6;
    // Glamour Dresser's folder from older builds that scanned its catalog on the player's PC (today's listing is in
    // online\gd): its listing, scan progress, downloaded packages and pictures. It is Sorcha's own cache and is removed at
    // the first load; mods tried from it stay installed in Penumbra
    // and in the TryoutLedger, so Remove from Penumbra still works for them.
    private const string RetiredFolder = "glamourdresser";
    // For a download or an unpacked modpack the disk refused (full, read-only, locked).
    private const string CannotSave = "Sorcha could not save the file. Check that your disk has free space.";
    // How long a picture the details panel or the hover preview asked for keeps the cards' pictures from starting.
    private const long UrgentPictureMilliseconds = 250;
    // Card pictures downloading at once; a picture the player waits for (PagePicture) may start beyond it.
    private const int MaxPictureFetches = 4;
    private readonly IPluginLog log;
    private readonly OnlineWeb web;
    private readonly XmaClient xma;
    private readonly string root;
    // Pictures found or fetched this session as paths, by listing folder and address (two strings a card already holds,
    // so the lookup every card makes every frame allocates nothing); null marks one that failed, so it is not asked for
    // again.
    private readonly ConcurrentDictionary<(string Folder, string Url), string?> pictures = new();
    // Pictures downloading now, so a picture asked for again every frame is fetched once.
    private readonly ConcurrentDictionary<(string Folder, string Url), byte> fetchingPictures = new();
    // The picture the player is waiting for (PagePicture) and until when (Environment.TickCount64); it is asked for again
    // every frame it is wanted. Frame thread only.
    private (string Folder, string Url) urgentPicture;
    private long urgentUntil;
    private int reloadRequested;
    // Mod keys whose package matched its listed SHA-256 this session.
    private readonly HashSet<string> verified = new(StringComparer.Ordinal);
    // Mod names of bundle versions already taken out of their bundle, by VariantKey; a single package's name is in its report.
    private readonly ConcurrentDictionary<string, string> variantNames = new(StringComparer.Ordinal);
    private IReadOnlyList<OnlineEntry> entries = [];
    private OnlineEntry? testEntry;
    private int loading;
    private int loaded;
    private int pruned;

    public OnlineLibrary(string configDirectory, OnlineWeb web, XmaClient xma, IPluginLog log)
    {
        this.log = log;
        this.web = web;
        this.xma = xma;
        root = Path.Combine(configDirectory, "online");
    }

    public string Root => root;

    public IReadOnlyList<OnlineEntry> Entries
        => Volatile.Read(ref testEntry) is { } test ? [.. Volatile.Read(ref entries), test] : Volatile.Read(ref entries);

    public bool IsLoading => Volatile.Read(ref loading) != 0;

    // True once the listings on disk were read, so the part list knows its first view is complete.
    public bool HasLoaded => Volatile.Read(ref loaded) != 0;

    // The names the entry's mods arrive under in Penumbra, as far as known: a single package's name, or the names of
    // the bundle versions taken out so far (this session or an earlier one, from the cache).
    public IEnumerable<string> KnownNames(OnlineEntry entry)
    {
        if (entry.Package.CanInstall)
        {
            yield return entry.Package.ModName;
            yield break;
        }
        foreach (var variant in entry.Package.Variants)
            if (variantNames.TryGetValue(VariantKey(entry, variant), out var name))
                yield return name;
    }

    public string? KnownName(OnlineEntry entry, PackageVariant? variant)
        => variant is null ? entry.Package.CanInstall ? entry.Package.ModName : null
            : variantNames.GetValueOrDefault(VariantKey(entry, variant));

    // /sorcha test tryout lists one generated entry after the real ones and removes it again; null removes it.
    public void SetTestEntry(OnlineEntry? entry)
    {
        if (entry is not null)
            lock (verified)
                verified.Remove(entry.Mod.Key);
        Volatile.Write(ref testEntry, entry);
    }

    // A mod listed as a tattoo may come as loose textures, which Sorcha builds into a modpack (TattooBuilder).
    public static bool TakesLooseTextures(OnlineMod mod) => (mod.Parts & ModCategory.Tattoos) != 0;

    // A mod listed as a pose comes as pose files, which Brio loads and Penumbra never sees (PosePack).
    public static bool TakesPoses(OnlineMod mod) => (mod.Parts & ModCategory.Poses) != 0;

    public static string UnpackedFolder(OnlineEntry entry)
        => Path.Combine(entry.Folder, "cache", "unpacked", $"{entry.Mod.Id}-{entry.Mod.File.Identity[..12]}");

    // Starts a background reload. Reading the listings and every package directory takes tens of milliseconds, plus
    // the first thumbnail copies, so it never runs on the framework thread. A request made while a reload runs
    // (a listing grew, a download finished) is served by one more reload after it, never dropped.
    public void Reload()
    {
        Volatile.Write(ref reloadRequested, 1);
        if (Interlocked.Exchange(ref loading, 1) != 0)
            return;
        _ = Task.Run(() =>
        {
            try
            {
                while (Interlocked.Exchange(ref reloadRequested, 0) != 0)
                    Volatile.Write(ref entries, Load());
                Volatile.Write(ref loaded, 1);
            }
            catch (Exception exception)
            {
                log.Warning("Sorcha could not read the online listing ({ErrorType}).", exception.GetType().Name);
                Volatile.Write(ref entries, []);
            }
            finally
            {
                Volatile.Write(ref loading, 0);
                if (Volatile.Read(ref reloadRequested) != 0)
                    Reload();
            }
        });
    }

    // The card's picture: the one found on disk, or else one fetched now from the listed address. Called for the cards
    // on screen only, so pictures are fetched a page at a time, MaxPictureFetches at once; null until it arrives.
    public string? Picture(OnlineEntry entry)
        => entry.ThumbnailPath is not null || entry.Mod.ImageUrl.Length == 0 ? entry.ThumbnailPath
            : SitePictureAt(entry, entry.Mod.ImageUrl);

    // One of a mod page's pictures (index from 0) for the details panel or the hover preview, fetched the same way when
    // first shown and kept on disk for later sessions. The player is looking at its frame, so it is fetched before the
    // cards' pictures, not behind a page turn's thumbnails.
    public string? PagePicture(OnlineEntry entry, string url)
        => SitePictureAt(entry, url, urgent: true);

    // True while the card's picture (Picture) is still on its way: the site lists one and its fetch has neither finished
    // nor failed. The card shows its loading spinner meanwhile, and its part's icon only when there will be no picture.
    public bool PictureComing(OnlineEntry entry)
        => entry.ThumbnailPath is null && entry.Mod.ImageUrl.Length > 0 && PictureComing(entry, entry.Mod.ImageUrl);

    // The same for one of the page's pictures (PagePicture).
    public bool PictureComing(OnlineEntry entry, string url) => !pictures.ContainsKey((entry.Folder, url));

    // Where the card's picture fetch stands, in words for the log (SorchaWindow.SlowPictures.cs). Frame thread only.
    public string FetchStage(OnlineEntry entry)
    {
        if (entry.ThumbnailPath is not null || entry.Mod.ImageUrl.Length == 0)
            return "on disk at listing";
        var key = (entry.Folder, entry.Mod.ImageUrl);
        if (pictures.TryGetValue(key, out var path))
            return path is null ? "failed" : "fetched";
        if (fetchingPictures.ContainsKey(key))
            return "downloading";
        if (Environment.TickCount64 < urgentUntil && !pictures.ContainsKey(urgentPicture))
            return "held for a details picture";
        return $"not started ({fetchingPictures.Count} of {MaxPictureFetches} fetch slots busy)";
    }

    private string? SitePictureAt(OnlineEntry entry, string url, bool urgent = false)
    {
        var key = (entry.Folder, url);
        if (pictures.TryGetValue(key, out var fetched))
            return fetched;
        var now = Environment.TickCount64;
        if (urgent)
        {
            urgentPicture = key;
            urgentUntil = now + UrgentPictureMilliseconds;
        }
        else if (now < urgentUntil && !pictures.ContainsKey(urgentPicture))
        {
            return null;
        }
        if (fetchingPictures.ContainsKey(key) || (!urgent && fetchingPictures.Count >= MaxPictureFetches))
            return null;
        // Named before the slot is taken: an address that is no URI would otherwise hold its slot for the session.
        string target;
        try
        {
            target = Path.Combine(entry.Folder, "images", PictureName(entry.Mod.Id, url));
        }
        catch (UriFormatException)
        {
            pictures[key] = null;
            log.Warning("Sorcha did not fetch a mod picture whose address it could not read.");
            return null;
        }
        if (!fetchingPictures.TryAdd(key, 0))
            return null;
        _ = Task.Run(async () =>
        {
            try
            {
                // A picture fetched in an earlier session is on disk already; the check stays off the draw thread.
                if (!File.Exists(target) || new FileInfo(target).Length is 0 or > ModPackage.MaxImageBytes)
                    await web.DownloadAsync(entry.Mod.Source, url, target, ModPackage.MaxImageBytes, null, CancellationToken.None).ConfigureAwait(false);
                pictures[key] = target;
            }
            // Every failure ends the fetch: one left unrecorded would keep its card's spinner and fetch again every frame.
            catch (Exception exception)
            {
                pictures[key] = null;
                log.Warning("Sorcha could not fetch a mod picture ({ErrorType}).", exception.GetType().Name);
            }
            finally
            {
                fetchingPictures.TryRemove(key, out _);
            }
        });
        return null;
    }

    // Downloads a listed download first, or checks a placed file against the listing's SHA-256; then takes the
    // chosen modpack out of a bundle (when the player has not chosen: the only one, else the one BundleVersion picks for a
    // card's click or SharedBundle for sharedName) and checks the package that will go to Penumbra.
    // Progress runs from 0 to 1. Throws InvalidDataException with a message for the player when the package cannot be
    // installed, or ChooseVersionException when only the player can tell which version to install.
    // tattoo: what a package of loose textures is built with; null when the click could not offer it.
    // sharedName: the package a shared look asks for, which names its version of a bundle; null for a card's click.
    public Task<PreparedPackage> PrepareAsync(OnlineEntry entry, PackageVariant? variant, Action<double> progress, CancellationToken cancellation,
        TattooRequest? tattoo = null, string bodyMod = "", string? sharedName = null)
        => Task.Run(async () =>
        {
            var report = entry.Package;
            var share = DownloadShare;
            if (!entry.Downloaded)
            {
                if (!entry.Mod.File.IsDownload)
                    throw new InvalidDataException("This mod is not downloaded yet.");
                await DownloadPackageAsync(entry, value => progress(value * share), cancellation).ConfigureAwait(false);
                report = ModPackage.Inspect(entry.PackagePath, TakesLooseTextures(entry.Mod), TakesPoses(entry.Mod));
                // The card shows what the downloaded file holds (versions, a problem) from now on.
                Reload();
            }
            else if (!entry.Mod.File.IsDownload)
            {
                share = report.Kind is PackageKind.Bundle or PackageKind.Textures ? 0.6 : 1.0;
                lock (verified)
                {
                    if (!verified.Contains(entry.Mod.Key))
                    {
                        if (!HashMatches(entry.PackagePath, entry.Mod.File.Sha256, value => progress(value * share), cancellation))
                            throw new InvalidDataException("The downloaded file does not match the one the site listed. Download it again.");
                        verified.Add(entry.Mod.Key);
                    }
                }
            }
            progress(share);

            var path = entry.PackagePath;
            if (report.Kind is PackageKind.Bundle or PackageKind.Textures)
            {
                if (variant is null)
                {
                    var fitting = report.Variants.Count == 1 ? 0
                        : sharedName is null ? BundleVersion.Pick(entry.Mod.Name, report.Variants, bodyMod)
                        : SharedBundle.Version(path, report, sharedName, bodyMod, cancellation);
                    if (fitting >= 0)
                        variant = report.Variants[fitting];
                }
                if (variant is null && report.Variants.Count > 1)
                    throw new ChooseVersionException($"{entry.Title} comes in {report.Variants.Count} versions. Choose one in its details.");
                if (variant is null || !report.Variants.Contains(variant))
                    throw new InvalidDataException("Choose a version of this mod first.");
                // A texture on its own is the downloaded file; one in an archive is taken out like a bundle's modpack.
                if (variant.Entry.Length > 0 || report.Kind == PackageKind.Bundle)
                {
                    var limit = report.Kind == PackageKind.Textures ? ModPackage.MaxTextureBytes : ModPackage.MaxPackageBytes;
                    var last = report.Kind == PackageKind.Textures ? 0.7 : 1.0;
                    path = UnpackedPath(entry, report, variant);
                    if (!IsUnpacked(path, report, variant))
                        Unpack(entry, report, variant, path, limit, value => progress(share + value * (last - share)), cancellation);
                    share = last;
                }
                if (report.Kind == PackageKind.Textures)
                {
                    if (tattoo is null || tattoo.Skin.Count == 0)
                        throw new InvalidDataException(TattooBuilder.NoSkin);
                    var pack = TattooPath(entry, report, variant);
                    var name = TattooBuilder.ModName(entry.Title, report.Variants.Count > 1 ? variant.Label : null);
                    tattoo.Building();
                    await tattoo.Builder.BuildAsync(path, pack, name, entry.Mod.PageUrl, tattoo.Skin, value => progress(share + value * (1 - share)), cancellation).ConfigureAwait(false);
                    path = pack;
                }
            }
            else if (!report.CanInstall)
            {
                throw new InvalidDataException(report.Problem);
            }

            var package = ModPackage.Inspect(path);
            if (!package.CanInstall)
                throw new InvalidDataException(package.Problem);
            if (variant is not null)
                variantNames[VariantKey(entry, variant)] = package.ModName;
            progress(1);
            return new PreparedPackage(path, package.ModName, new FileInfo(path).Length);
        }, cancellation);

    // A pose card's poses: its file downloaded first when it is not on disk, then read (PosePack). Progress runs from 0
    // to 1. Throws InvalidDataException with a message for the player.
    public Task<PosePack> ReadPosesAsync(OnlineEntry entry, Action<double> progress, CancellationToken cancellation)
        => Task.Run(async () =>
        {
            if (!entry.Downloaded)
            {
                if (!entry.Mod.File.IsDownload)
                    throw new InvalidDataException("This mod is not downloaded yet.");
                await DownloadPackageAsync(entry, value => progress(value * 0.9), cancellation).ConfigureAwait(false);
                // The card shows what the downloaded file holds from now on.
                Reload();
            }
            var pack = PosePack.Read(entry.PackagePath);
            progress(1);
            return pack;
        }, cancellation);

    // Takes one modpack out of a bundle (or one texture out of an archive of them), an old TexTools pack rewritten on the
    // way, with words for the player when the archive or the disk refuses.
    private void Unpack(OnlineEntry entry, PackageReport report, PackageVariant variant, string destination, long maxBytes, Action<double> progress, CancellationToken cancellation)
    {
        var bundle = entry.PackagePath;
        try
        {
            if (!IsLegacy(report, variant))
            {
                PackageArchive.CopyEntry(bundle, variant.Entry, destination, maxBytes, progress, cancellation);
            }
            else if (variant.Entry.Length == 0)
            {
                LegacyTexToolsPack.Convert(bundle, destination, BundleVersion.ModName(entry.Title, variant.Label), maxBytes, cancellation);
            }
            else
            {
                var old = destination + ".old";
                try
                {
                    PackageArchive.CopyEntry(bundle, variant.Entry, old, maxBytes, progress, cancellation);
                    LegacyTexToolsPack.Convert(old, destination, BundleVersion.ModName(entry.Title, variant.Label), maxBytes, cancellation);
                }
                finally
                {
                    File.Delete(old);
                }
            }
        }
        catch (InvalidDataException)
        {
            log.Warning("Sorcha could not take a modpack out of a downloaded bundle (damaged archive).");
            throw new InvalidDataException("This mod's file is damaged, so Sorcha cannot install it.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            log.Warning("Sorcha could not take a modpack out of a downloaded bundle ({ErrorType}).", exception.GetType().Name);
            throw new InvalidDataException(CannotSave);
        }
    }

    public static int DownloadPercent(double preparation)
        => (int)(Math.Clamp(preparation / DownloadShare, 0, 1) * 100);

    // A package downloaded before the day its mod was last updated on its site is an earlier version.
    private static bool IsOutdated(OnlineMod mod, DateTime writtenUtc)
        => mod.File.IsDownload && DateOnly.FromDateTime(writtenUtc) < mod.Updated;

    private async Task DownloadPackageAsync(OnlineEntry entry, Action<double> progress, CancellationToken cancellation)
    {
        try
        {
            // XMA's mods, and any site's package behind a Heliosphere, Mega, Drive or Patreon link, whose clients XmaClient
            // holds; a file on another site's own download server comes through OnlineWeb.
            if (entry.Mod.Source == ModSources.XivModArchive || ModSource.IsLinkElsewhere(entry.Mod.File.Url))
                await xma.DownloadAsync(entry.Mod.File, entry.PackagePath, ModPackage.MaxPackageBytes, progress, cancellation).ConfigureAwait(false);
            else
                await web.DownloadAsync(entry.Mod.Source, entry.Mod.File.Url, entry.PackagePath, ModPackage.MaxPackageBytes, progress, cancellation).ConfigureAwait(false);
            // What was taken out of an earlier version of the file.
            if (Directory.Exists(UnpackedFolder(entry)))
                Directory.Delete(UnpackedFolder(entry), true);
        }
        catch (TimeoutException)
        {
            log.Warning("Sorcha could not download a mod (timeout).");
            throw new InvalidDataException($"{entry.Mod.FileSite} did not send the file in time. Try again later.");
        }
        catch (XmaBrowserStartException exception)
        {
            throw new InvalidDataException(exception.PlayerMessage);
        }
        catch (HttpRequestException exception)
        {
            log.Warning("Sorcha could not download a mod ({Status}).", exception.StatusCode is { } status ? (int)status : 0);
            throw new InvalidDataException(exception.StatusCode is { } code
                ? $"{entry.Mod.FileSite} did not send the file (it answered {(int)code}). Try again later, or open it on the site."
                : $"{entry.Mod.FileSite} could not be reached. Check your connection and try again.");
        }
        catch (TransferCutException)
        {
            log.Warning("Sorcha could not download a mod (the transfer was cut).");
            throw new InvalidDataException("The download stopped before the whole file arrived. Try again.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            log.Warning("Sorcha could not save a downloaded mod ({ErrorType}).", exception.GetType().Name);
            throw new InvalidDataException(CannotSave);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new InvalidDataException($"{entry.Mod.FileSite} stopped sending the file. Try again later.");
        }
    }

    // Every listing folder's mods in one list, newest first as the sites list them. An unreadable listing is skipped
    // and logged without hiding the others; a mod listed twice (same source and id) keeps its first entry.
    private IReadOnlyList<OnlineEntry> Load()
    {
        RemoveRetiredFolder();
        if (Interlocked.Exchange(ref pruned, 1) == 0)
            Prune();
        var listings = Directory.Exists(root)
            ? Directory.EnumerateDirectories(root).Where(folder => File.Exists(Path.Combine(folder, ListingName))).Order(StringComparer.OrdinalIgnoreCase).ToArray()
            : [];

        var loaded = new List<OnlineEntry>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var folder in listings)
        {
            IReadOnlyList<OnlineMod> mods;
            try
            {
                mods = OnlineCatalog.Parse(File.ReadAllText(Path.Combine(folder, ListingName)), out var skipped);
                if (skipped > 0)
                    log.Warning("Sorcha skipped {Count} malformed entries in an online listing.", skipped);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                log.Warning("Sorcha could not read an online listing ({ErrorType}).", exception.GetType().Name);
                continue;
            }
            loaded.AddRange(mods.Where(mod => keys.Add(mod.Key)).Select(mod => Entry(folder, mod)));
        }
        return loaded.OrderByDescending(entry => entry.Mod.Updated).ToArray();
    }

    // Once per plugin load: old packages and pictures beyond OnlineCache's limits go (see there).
    private void Prune()
    {
        var result = OnlineCache.Prune(root);
        if (result.Removed > 0)
            log.Information("Sorcha removed {Count} old downloads and pictures ({Size}).", result.Removed, OnlineCatalog.Size(result.Freed));
        if (result.Failed > 0)
            log.Warning("Sorcha could not remove {Count} old downloads or pictures ({ErrorType}).", result.Failed, result.FailureType ?? "unknown");
    }

    private void RemoveRetiredFolder()
    {
        var folder = Path.Combine(root, RetiredFolder);
        if (!Directory.Exists(folder))
            return;
        try
        {
            Directory.Delete(folder, true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            log.Warning("Sorcha could not remove a retired site's files ({ErrorType}).", exception.GetType().Name);
        }
    }

    // A mod with what is on disk for it under its site's folder. Inspects a downloaded package, so it runs on a
    // background thread (Load, or XmaSearch building a search page). A pending card has no file yet and no problem.
    public OnlineEntry Entry(string folder, OnlineMod mod)
    {
        if (mod.File.IsPending)
            return new OnlineEntry(mod, OnlineCatalog.DisplayText(mod.Name), folder, string.Empty, false,
                new PackageReport(PackageKind.Unsupported, string.Empty, [], null, string.Empty), SitePicture(folder, mod));
        var path = Path.Combine(folder, "packages", mod.Id, mod.File.Name);
        var onDisk = File.Exists(path);
        var downloaded = onDisk && !IsOutdated(mod, File.GetLastWriteTimeUtc(path));
        var package = onDisk ? ModPackage.Inspect(path, TakesLooseTextures(mod), TakesPoses(mod)) : new PackageReport(PackageKind.Unsupported, string.Empty, [], null, "Not downloaded yet.");
        var thumbnail = SitePicture(folder, mod) ?? (onDisk ? PackageThumbnail(folder, mod, path, package) : null);
        var entry = new OnlineEntry(mod, OnlineCatalog.DisplayText(mod.Name), folder, path, downloaded, package, thumbnail);
        RememberUnpackedNames(entry);
        return entry;
    }

    // A bundle version taken out in an earlier session, or a tattoo pack built in one, is still in the cache; its name
    // says which installed mod it became.
    private void RememberUnpackedNames(OnlineEntry entry)
    {
        if (entry.Package.Kind is not (PackageKind.Bundle or PackageKind.Textures))
            return;
        var built = entry.Package.Kind == PackageKind.Textures;
        foreach (var variant in entry.Package.Variants)
        {
            var path = built ? TattooPath(entry, entry.Package, variant) : UnpackedPath(entry, entry.Package, variant);
            if (built ? !File.Exists(path) : !IsUnpacked(path, entry.Package, variant))
                continue;
            var package = ModPackage.Inspect(path);
            if (package.CanInstall)
                variantNames[VariantKey(entry, variant)] = package.ModName;
        }
    }

    private static string UnpackedPath(OnlineEntry entry, PackageReport report, PackageVariant variant)
        => Path.Combine(UnpackedFolder(entry), report.Variants.ToList().IndexOf(variant)
            + (IsLegacy(report, variant) ? ".ttmp2" : Path.GetExtension(variant.Entry).ToLowerInvariant()));

    // A bundle's version that is an old TexTools pack, in an archive or (without an entry) the downloaded file itself.
    private static bool IsLegacy(PackageReport report, PackageVariant variant)
        => report.Kind == PackageKind.Bundle && (variant.Entry.Length == 0 || LegacyTexToolsPack.IsName(variant.Entry));

    // Whether the version was taken out before. A rewritten one has a size of its own, and is only ever there whole.
    private static bool IsUnpacked(string path, PackageReport report, PackageVariant variant)
        => File.Exists(path) && (IsLegacy(report, variant) || new FileInfo(path).Length == variant.Bytes);

    // The modpack Sorcha builds from a texture variant, beside the textures taken out of the archive.
    private static string TattooPath(OnlineEntry entry, PackageReport report, PackageVariant variant)
        => Path.Combine(UnpackedFolder(entry), $"tattoo-{report.Variants.ToList().IndexOf(variant)}.pmp");

    private static string VariantKey(OnlineEntry entry, PackageVariant variant) => $"{entry.Mod.Key}/{entry.Mod.File.Identity}/{variant.Entry}";

    // The site shows its own picture on every card, so it comes before one a creator packed into the mod. The file
    // is untrusted like a package; the size limit is the one package images get.
    private static string? SitePicture(string folder, OnlineMod mod)
    {
        if (mod.ImageUrl.Length == 0)
            return null;
        var path = Path.Combine(folder, "images", PictureName(mod.Id, mod.ImageUrl));
        return ModPackage.ImageExtensions.Contains(Path.GetExtension(path))
            && File.Exists(path) && new FileInfo(path).Length is > 0 and <= ModPackage.MaxImageBytes
            ? path
            : null;
    }

    // A site picture's file name under images\: the mod's id and the first 8 hex digits of its address's SHA-256, so a
    // picture the creator replaced (a new address) is a new file, and the address's own extension in lower case.
    internal static string PictureName(string modId, string url)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(url)))[..8];
        return $"{modId}-{hash}{Path.GetExtension(new Uri(url).AbsolutePath).ToLowerInvariant()}";
    }

    // The mod id in a picture's file name: PictureName's, or one without the address ("7.jpg", "7-2.jpg").
    internal static string PictureOwner(string fileName)
        => System.Text.RegularExpressions.Regex.Replace(Path.GetFileNameWithoutExtension(fileName), "-(?:[0-9a-f]{8}|[0-9]{1,2})$", string.Empty);

#if DEBUG
    public static void SelfCheck()
    {
        if (DownloadPercent(0) != 0 || DownloadPercent(DownloadShare / 2) != 50 || DownloadPercent(DownloadShare) != 100 || DownloadPercent(1) != 100)
            throw new InvalidOperationException("Download progress must finish before package checks and unpacking.");
        var card = PictureName("7", "https://static.xivmodarchive.com/mod-thumbnails/a.JPG");
        if (card != PictureName("7", "https://static.xivmodarchive.com/mod-thumbnails/a.JPG")
            || !System.Text.RegularExpressions.Regex.IsMatch(card, "^7-[0-9a-f]{8}\\.jpg$")
            || card == PictureName("7", "https://static.xivmodarchive.com/mod-thumbnails/b.jpg")
            || card == PictureName("8", "https://static.xivmodarchive.com/mod-thumbnails/a.JPG"))
            throw new InvalidOperationException("Site picture names must follow the mod and its address.");
        if (PictureOwner(card) != "7" || PictureOwner("7.jpg") != "7" || PictureOwner("7-2.png") != "7" || PictureOwner("90028-77b38ba2.jpg") != "90028")
            throw new InvalidOperationException("A site picture's name must give back its mod.");
        var listed = new OnlineMod(ModSources.XivModArchive, "7", string.Empty, "Mod", string.Empty, string.Empty, string.Empty, string.Empty, [], string.Empty,
            new DateOnly(2026, 12, 10), ModCategory.None, new OnlineFile("a.pmp", 0, string.Empty, "https://www.xivmodarchive.com/a.pmp"));
        var updated = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc);
        if (!IsOutdated(listed, updated.AddSeconds(-1)) || IsOutdated(listed, updated)
            || IsOutdated(listed with { File = new OnlineFile("a.pmp", 1, "00") }, updated.AddDays(-9)))
            throw new InvalidOperationException("Only a download from before the mod's last update is fetched again.");
    }
#endif

    private string? PackageThumbnail(string folder, OnlineMod mod, string packagePath, PackageReport package)
    {
        if (package.ImageEntry is not { } image)
            return null;
        var path = Path.Combine(folder, "cache", "thumbs", mod.Id + Path.GetExtension(image).ToLowerInvariant());
        if (File.Exists(path))
            return path;
        try
        {
            PackageArchive.CopyEntry(packagePath, image, path, ModPackage.MaxImageBytes, null, CancellationToken.None);
            return path;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            log.Warning("Sorcha could not copy a mod preview image ({ErrorType}).", exception.GetType().Name);
            return null;
        }
    }

    private static bool HashMatches(string path, string expected, Action<double> progress, CancellationToken cancellation)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1 << 20];
        long done = 0;
        int read;
        while ((read = stream.Read(buffer)) > 0)
        {
            cancellation.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
            done += read;
            progress(stream.Length > 0 ? (double)done / stream.Length : 1);
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset()) == expected;
    }
}
