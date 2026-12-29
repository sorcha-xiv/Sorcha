using System.Text.Json;
using Dalamud.Plugin.Services;

namespace Sorcha;

// XIV Mod Archive in the part list, as a light paginated listing. A list page is ListPageSize one-click cards in the
// player's order, laid out over as many consecutive reads as it takes (Paginate, at most MaxReadsPerPage reads a page);
// a read is one XMA search page (15 mods), SFW and NSFW mods together when the player is signed in (XmaSearch.Feed.cs).
// Showing each XMA page whole would make pages uneven, since only some of a page's mods are one click. The layout
// depends only on what the pages hold, so a page never changes once shown. The page count is known only once the last
// search page was read. A list page whose reads found no one-click mod shows the mods they left out instead, each
// opening on XMA, so a search never ends on an empty page.
//
// Site facts: XMA's developer sanctioned ?json=true on any page. A search result carries everything a card shows (name,
// author, races, genders, affects, thumbnail) but not its files. Its download count counts only files XMA hosts (0 for
// a mod that links to Mega or Patreon only; a mod linking to Google Drive with a .ttmp2 also uploaded to XMA counted
// 930). It is not proof of a hosted file either: mod 126951, whose only download is its Heliosphere page, counted
// 18,897; its card is one click once its page is read. A mod nobody downloaded from XMA may still be one click through
// a link on its page: Heliosphere, which builds its package (HeliosphereLink), or a Mega or Google Drive file or folder
// (including a Mega file attached to a Trello card) or a public Patreon post, any of them also behind a short link. Such a mod shows as a card at once and its
// page is read behind it (XmaSearch.Feed.cs), so the card becomes one click or opens on XMA, and later sessions leave
// the latter out like the others. The site's two levels are kept: a card's click opens its details panel (DetailsFor),
// read from the mod's own page, and that one read also names its file (ResolveAsync, for the card's download icon):
// the primary download when XMA hosts it, else the first file XMA hosts, in a package format Sorcha installs, else the
// Heliosphere mod it links to, else what its Mega, Drive or Patreon link holds. A mod page is read at most once per
// session whichever comes first. A mod whose page has no such file keeps its card for the session, marked as opening
// on XMA, and is left out of later sessions until its creator updates it.
// What reads found is kept on disk under online\xma: files.json (resolved mods in OnlineCatalog's format, named so
// that OnlineLibrary does not list them on its own), not-one-click-7.json (mods without a one-click file, by version
// time), pictures.json (each opened mod's first page picture with its version time, for the hover preview in later
// sessions; OnlineLibrary keeps that picture itself under images\, named after its address) and installed-pictures.json
// (the XMA picture of installed mods that have none, XmaSearch.Installed.cs).
//
// Pacing: XmaClient keeps one request at a time, 1 s apart. Only the search pages the list page asked for needs are read
// (the page on screen, or page 1 while local mods are shown), then the mod pages its cards wait for (on screen only),
// then, while the player looks at an XMA page, the search pages of the next one, so paging forward is instant. The
// worker picks its next request from what the list asks for now (NextWork), so a new search or filter is read after
// the request in progress instead of after the old search's remaining work. Pages read stay for the session. A failed answer stops searching, and a failed mod page stays
// failed, until the player's Try again (or, for a mod page, a click on its card) or the next session.
// robots.txt closes /search to crawlers; these are the player's own searches, made as they browse, never in the
// background.
internal sealed partial class XmaSearch : IDisposable
{
    internal const string NoHostedFile = "XIV Mod Archive does not host a file Sorcha can install for this mod.";
    // Shown with a Try again button (Retry, RetryDetails).
    internal const string NotAnswering = "XIV Mod Archive did not answer.";
    // An unreadable search response stops the queue. A rejected mod page has its own reason (ModPageProblem).
    internal const string NotUnderstood = "Sorcha could not read XIV Mod Archive's answer.";
    internal const string TextRefused = "XIV Mod Archive did not take this search, so its mods show only without one.";
    // A page XMA answered with no mods at all, told apart from one whose mods were all left out ("none can be installed
    // in one click" would read as if a mod was found and refused).
    internal const string NoMatches = "No mods on XIV Mod Archive match this search and these filters.";
    // Shown when a list page's reads found no mod at all past the first page (XMA's pages were empty or unreadable).
    internal const string NoneHere = "XIV Mod Archive's next pages have no mod Sorcha can show.";
    // An NSFW mod's page while Sorcha does not show NSFW (XmaAccount.IncludesNsfw): a linked mod, or a sign-in that ended.
    internal const string NsfwHidden = "This mod is NSFW. Sign in to XIV Mod Archive, with NSFW Content on, to see it.";
    // One-click cards on a list page, and the placeholder cards shown while it loads. XMA's search pages hold 15 mods,
    // of which about half are one click (8 and 6 on two measured Clothes pages), so a list page takes one or two reads.
    internal const int ListPageSize = 10;
    // Search pages a list page reads at most before it shows what it found: a run of mods hosted elsewhere must not keep
    // the player waiting a second per read. Fewer cards, or the left-out mods when none, then fill that page.
    internal const int MaxReadsPerPage = 4;
    private const int MaxText = OnlineCatalog.MaxTextLength;
    private const int MaxSearchText = 100;
    // Laid out once per page read (SiteText), so a long description costs nothing per frame.
    private const int MaxDescription = 6000;
    private const int MaxTags = 20;
    // The details panel flips through this many of a page's pictures (about 1 MB each at 1920x1080 on XMA's picture
    // server), fetching only the one on screen.
    private const int MaxPictures = 8;
    // The details panel's similar mods: two rows of the panel's two-column grid. XMA's mod page lists about three.
    private const int MaxSimilar = 4;
    private const string FilesName = "files.json";
    // Renamed whenever a new kind of mod becomes one click (RetiredStateNames holds the old names), so the mods an old
    // file left out for having no one-click file are looked at again (EnsureLoaded deletes it).
    private const string StateName = "not-one-click-7.json";
    private static readonly string[] RetiredStateNames = ["state.json", "skipped.json", "unlisted.json", "left-out.json", "not-one-click.json", "not-one-click-2.json", "not-one-click-3.json", "not-one-click-4.json", "not-one-click-5.json", "not-one-click-6.json"];
    // XMA's mod type for tattoos (TypeName), the one type whose loose textures Sorcha installs (TattooBuilder).
    private const int HairType = 4;
    private const int TattooType = 10;
    private const int MinionType = 7;
    private const int MountType = 8;
    private const int VfxType = 14;
    private const int AnimationType = 15;
    // Pose files for posing tools (clientHelpers.js "Pose"; 11 is "Legacy Pose", which its search no longer offers).
    private const int PoseType = 13;
    private const string PicturesName = "pictures.json";
    private static readonly ModSource Source = ModSources.XivModArchive;
    private static readonly JsonSerializerOptions StateOptions = new() { WriteIndented = true };

    private readonly XmaClient client;
    private readonly OnlineLibrary library;
    private readonly IPluginLog log;
    private readonly string folder;
    // Guards the session state below; file reads and writes take fileSync instead, so the draw thread never waits on disk.
    private readonly object sync = new();
    private readonly object fileSync = new();
    // Searches read this session, by Query.Key, and each opened mod's similar mods, by id.
    private readonly Dictionary<string, Search> searches = new(StringComparer.Ordinal);
    private readonly Dictionary<string, OnlineEntry[]> similarCards = new(StringComparer.Ordinal);
    // Version times seen in search results, so a mod found without a one-click file is skipped only at that version.
    private readonly Dictionary<string, long> versionTimes = new(StringComparer.Ordinal);
    // Mod pages read or being read this session, by id; a failed read stays until the player retries (ModPageAsync).
    private readonly Dictionary<string, Task<ModPage>> modPages = new(StringComparer.Ordinal);
    private Want? wanted;
    // Why searching stopped (shown with Try again), or null while it runs.
    private string? failure;
    private bool working;
    private CancellationTokenSource? running;
    // Names the current worker; Stop moves it on, so a worker of a closed session publishes nothing.
    private int generation;
    // Loaded on first use on a background thread, then kept: resolved mods by id, and ids without a one-click file.
    private Dictionary<string, OnlineMod>? resolved;
    private Dictionary<string, long>? skipped;
    // Opened mods' first page picture, by id, with the version time it was read at (0 when unknown).
    private Dictionary<string, PagePicture>? pagePictures;
    // The account's Version this session's reads were made under (XmaAccount.Version). Guarded by sync.
    private int accountVersion;

    internal sealed record PagePicture(long Time, string Picture);

    public XmaSearch(XmaClient client, OnlineLibrary library, string onlineFolder, IPluginLog log)
    {
        this.client = client;
        this.library = library;
        this.log = log;
        folder = Path.Combine(onlineFolder, "xma");
        MigrateListing();
    }

    // The list's orders, as XMA's own sortby values: the home page's rows (/?json=true) are searches sorted by
    // followers, views_today ("Today's Most Viewed Mods") and time_edited ("New and Updated"). The first is the default.
    internal static readonly (string Label, string Key, string Tooltip)[] Sorts =
    [
        ("Popular", "followers", "Most followed first"),
        ("Trending", "views_today", "Most viewed today first"),
        ("Newest", "time_edited", "Newest and recently updated first"),
    ];

    // One XMA search: the mod types for a part, one race bit of XMA's bitmask (clientHelpers.js; OnlineCatalog.Races
    // holds the same names in the same order) or 0 for any race, a gender (0 any, 1 male, 2 female), the search text,
    // one of Sorts' keys (rank for a shared mod's lookup, XmaSearch.Shared.cs) and a body mod's tag (BodyMods; empty
    // for any). Any race sends races=511, every bit (a mod tagged
    // for any one race matches it): a signed-in search without races gets the account's Dashboard default
    // (searchSettings.races) instead, while genders=0 is kept as sent. No dt_compat is sent, so XMA's default minimum
    // compatibility applies: only mods marked fully Dawntrail+ compatible (0) or compatible via TexTools (1) are listed,
    // and partially compatible (2) or outdated (3) ones are not (mod 104670, marked 2, shows only with dt_compat=2). Nsfw:
    // the player is signed in with NSFW
    // Content on (XmaAccount.IncludesNsfw), so the search sends no nsfw and XMA mixes NSFW mods with the others
    // (XmaSearch.Feed.cs); otherwise it sends nsfw=false.
    internal sealed record Query(int[] Types, int Races, int Genders, string Text, string Sort, bool Nsfw = false, string Tag = "")
    {
        private const int AllRaces = 511;

        // Built once: the part list looks its search up by it several times a frame. Nothing makes a Query with `with`,
        // which would copy it unchanged.
        public string Key { get; } = $"{string.Join(',', Types)}|{Races}|{Genders}|{Text}|{Sort}" + (Nsfw ? "|nsfw" : string.Empty)
            + (Tag.Length > 0 ? $"|tag:{Tag}" : string.Empty);

        // One XMA search page (from 1).
        public string Path(int page)
            => $"/search?types={string.Join("%2C", Types)}&races={(Races > 0 ? Races : AllRaces)}"
                + $"&genders={Genders}" + (Nsfw ? string.Empty : "&nsfw=false") + $"&sortby={Sort}&sortorder=desc&page={page}"
                + (Text.Length > 0 ? $"&basic_text={Uri.EscapeDataString(Text)}" : string.Empty)
                + (Tag.Length > 0 ? $"&tags={Uri.EscapeDataString(Tag)}" : string.Empty) + "&json=true";
    }

    // One list page as the part list shows it. Loading: not laid out yet. Problem: why the page shows no cards, or empty;
    // CanRetry: the read failed and Retry asks again. Elsewhere: the page found no one-click mod, and Entries are the
    // mods its reads left out, each opening on XMA. The search's page count is ListPages.
    internal sealed record PageView(bool Loading, IReadOnlyList<OnlineEntry> Entries, string Problem, bool CanRetry = false, bool Elsewhere = false);

    // Hosted: XMA counts downloads of a file it hosts (see the header), so a mod without any is not offered as one click.
    internal readonly record struct SearchItem(OnlineMod Mod, long VersionTime, bool Hosted = true);

    // A list page: the one-click cards [Start, End) of the search's cards in order, laid out over its reads (0-based XMA
    // search pages) FirstRead to LastRead. Start == End when those reads found none.
    internal readonly record struct ListPage(int Start, int End, int FirstRead, int LastRead);

    // What the details panel shows beyond the card: the creator's description, the page's tags, its pictures (on XMA's
    // picture server), the mods its description links to (ids, XmaSearch.Linked.cs) and those of them it calls required,
    // and the page's similar mods (search results, read with the page at no extra request). Text is the description laid
    // out once for drawing every frame.
    // The page's download and follower counts are not shown: the Popular order already ranks by followers.
    internal sealed record Details(string Description, string[] Tags, string[] Pictures, SearchItem[] Similar, string[] Linked, string[] Required)
    {
        internal static readonly Details Empty = new(string.Empty, [], [], [], [], []);

        public SiteText.Block[] Text { get; } = SiteText.Parse(Description);
    }

    // A mod page: the mod with its file (null when it has no one-click file), its details, and its card: one click with
    // the file, else one that opens on XMA; null when the mod is under no Sorcha part or hidden (Hidden).
    internal sealed record ModPage(OnlineMod? Mod, Details Details, OnlineEntry? Card);

    // The details panel's state for a card. Problem says why its details did not load. Similar holds the page's similar
    // mods as cards, current like a search page's (a click's file, a finished download).
    internal sealed record DetailsView(bool Loading, Details? Details, string Problem, IReadOnlyList<OnlineEntry> Similar);

    // One XMA search page read: its one-click cards, the mods it left out (as cards that open on XMA), XMA's page count
    // and TextRefused when XMA did not run the search's text.
    private sealed record Page(OnlineEntry[] Entries, OnlineEntry[] LeftOut, int TotalPages, string Problem);

    // A search's pages read this session, in XMA's order, and the list pages laid out over them. The part list asks for
    // the page on screen and the next one every frame, so each list page's view is built once and kept until a read is
    // added or a card replaced (Add, Update).
    private sealed class Search
    {
        private readonly List<Page> reads = [];
        private readonly Dictionary<int, PageView> shown = [];

        public IReadOnlyList<Page> Reads => reads;

        public IReadOnlyList<ListPage> Pages { get; private set; } = [];

        public bool Exhausted => reads.Count >= reads[^1].TotalPages;

        public void Add(Page page)
        {
            reads.Add(page);
            Pages = Paginate([.. reads.Select(read => read.Entries.Length)], Exhausted);
            shown.Clear();
        }

        public void Update(int index, Page page)
        {
            reads[index] = page;
            shown.Clear();
        }

        // List page number from 1, at most Pages.Count. A page without one-click cards shows the mods its reads left out.
        public PageView Shown(int number)
        {
            if (shown.TryGetValue(number, out var view))
                return view;
            var page = Pages[number - 1];
            var cards = reads.SelectMany(read => read.Entries).Skip(page.Start).Take(page.End - page.Start).ToArray();
            var elsewhere = cards.Length > 0 ? []
                : reads.Skip(page.FirstRead).Take(page.LastRead - page.FirstRead + 1).SelectMany(read => read.LeftOut).ToArray();
            view = cards.Length > 0 ? new PageView(false, cards, string.Empty)
                : elsewhere.Length > 0 ? new PageView(false, elsewhere, string.Empty, Elsewhere: true)
                : new PageView(false, [], Pages.Count == 1 && Exhausted ? NoMatches : NoneHere);
            shown[number] = view;
            return view;
        }
    }

    // The list page the part list needs (from 1), and whether it is on screen.
    private sealed record Want(Query Query, int Page, bool OnScreen);

    // A line for the part list while XMA's check or the sign-in waits for the player, or why a sign-in failed; empty
    // otherwise.
    public string Status
        => client.ChallengeShown ? "XIV Mod Archive asks for a quick check in the window Sorcha opened." : client.Account.Status;

    // The XMA search for a part with the Online filters, the list's search text and order (a Sorts key; anything else is
    // the default), or null when XMA has no mod type for the part. nsfw: XmaAccount.IncludesNsfw. bodyMod: a BodyMods
    // label, used only for the parts it applies to.
    public static Query? QueryFor(ModCategory part, string body, string race, string text, string sort, bool nsfw = false, string bodyMod = "")
    {
        int[] types = part switch
        {
            ModCategory.Hair => [HairType],
            ModCatalog.FaceParts => [3],
            // Body Replacement (shapes and skins alike) and Character Scaling.
            ModCatalog.BodyParts => [2, 12],
            // XMA's search knows gear but not its slot, so Clothes lists every kind of gear and its cards name their slots
            // (GearSlots). Piercings searches gear for the word (below).
            ModCategory.Clothing or ModCategory.Piercings => [1],
            ModCategory.Tattoos => [10],
            // Animation (clientHelpers.js). It also holds skill, idle and movement animations; once
            // installed, only a mod whose files Penumbra names as an emote's is filed and played as an emote.
            ModCategory.Emotes => [AnimationType],
            ModCategory.Poses => [PoseType],
            ModCategory.Minions => [MinionType],
            ModCategory.Mounts => [MountType],
            _ => [],
        };
        if (types.Length == 0)
            return null;
        if ((part & ModCatalog.Companions) != 0)
            body = race = string.Empty;
        var raceIndex = Array.IndexOf(OnlineCatalog.Races, race);
        text = text.Trim();
        // XMA files piercings under Gear. Its text search is full text (its results carry Postgres tsvectors), so the word
        // finds "piercing" and "piercings" alike and narrows the player's own words.
        if (part == ModCategory.Piercings)
            text = $"piercing {text}".Trim();
        return new Query(types, raceIndex >= 0 ? 1 << raceIndex : 0, body switch { "Male" => 1, "Female" => 2, _ => 0 },
            text.Length <= MaxSearchText ? text : text[..MaxSearchText],
            Sorts.Any(known => known.Key == sort) ? sort : Sorts[0].Key, nsfw, BodyMods.AppliesTo(part) ? BodyMods.TagFor(bodyMod) : string.Empty);
    }

    // A shared download can be the first request after sign-in verification. Adopt that account version before
    // starting it so opening the list later does not discard the queue's in-flight read.
    internal bool AccountReady()
    {
        var account = client.Account;
        account.EnsureChecked();
        lock (sync)
        {
            // A sign-in or sign-out changed what XMA shows: pages read under the other state are forgotten.
            if (account.Version != accountVersion)
            {
                Stop();
                accountVersion = account.Version;
            }
            return account.State != XmaSignIn.Checking;
        }
    }

    // Called every frame with the list page the part list needs (from 1): the one on screen (onScreen), or page 1 while
    // local mods are shown. Starts reading the search pages it needs.
    public PageView View(Query query, int page, bool onScreen)
    {
        if (!AccountReady())
            return new PageView(true, [], string.Empty);
        lock (sync)
        {
            wanted = new Want(query, page, onScreen);
            StartWorker();
            if (searches.TryGetValue(query.Key, out var search))
            {
                if (search.Reads[0].Problem.Length > 0)
                    return new PageView(false, [], search.Reads[0].Problem);
                if (page <= search.Pages.Count)
                    return search.Shown(page);
            }
            return new PageView(failure is null, [], failure ?? string.Empty, failure is not null);
        }
    }

    // The cards of a list page laid out this session, else none. Reads nothing: the part list asks for the next page's
    // cards so their pictures arrive before the player turns to it.
    public IReadOnlyList<OnlineEntry> ReadEntries(Query query, int page)
    {
        lock (sync)
            return searches.TryGetValue(query.Key, out var search) && page <= search.Pages.Count
                ? search.Shown(page).Entries : [];
    }

    // The search's list pages laid out so far, and whether more may follow (its last search page is not read yet):
    // (0, true) before its first read. Reads nothing.
    public (int Known, bool More) ListPages(Query query)
    {
        lock (sync)
            return searches.TryGetValue(query.Key, out var search) ? (search.Pages.Count, !search.Exhausted) : (0, true);
    }

    // The card of this key on a page read this session, or null.
    public OnlineEntry? Find(string key)
    {
        lock (sync)
            return AllCards().FirstOrDefault(entry => entry.Mod.Key == key);
    }

    // Guarded by sync.
    private IEnumerable<OnlineEntry> AllCards()
        => searches.Values.SelectMany(search => search.Reads).SelectMany(read => read.Entries.Concat(read.LeftOut))
            .Concat(similarCards.Values.SelectMany(cards => cards))
            .Concat(pageCards.Values);

    // The list pages over reads holding counts[i] one-click cards each, in order. A page closes once it holds
    // ListPageSize cards (cards past it start the next page), or after MaxReadsPerPage reads with whatever they found;
    // once the last search page was read (exhausted), the cards left make a last page, as does an empty first one.
    internal static List<ListPage> Paginate(IReadOnlyList<int> counts, bool exhausted)
    {
        var pages = new List<ListPage>();
        var start = 0;
        var total = 0;
        var first = 0;
        for (var read = 0; read < counts.Count; read++)
        {
            total += counts[read];
            while (total - start >= ListPageSize)
            {
                pages.Add(new ListPage(start, start + ListPageSize, first, read));
                start += ListPageSize;
                first = total > start ? read : read + 1;
            }
            if (read - first + 1 >= MaxReadsPerPage)
            {
                pages.Add(new ListPage(start, total, first, read));
                start = total;
                first = read + 1;
            }
        }
        if (exhausted && (total > start || pages.Count == 0))
            pages.Add(new ListPage(start, total, Math.Min(first, counts.Count - 1), counts.Count - 1));
        return pages;
    }

    // The selected card's details for the details panel; the first call starts reading its mod page.
    public DetailsView DetailsFor(OnlineEntry entry)
    {
        // XMA's ids are numbers; a live test's generated card has no page to read.
        if (!entry.Mod.Id.All(char.IsAsciiDigit))
            return new DetailsView(false, Details.Empty, string.Empty, []);
        var read = ModPageAsync(entry);
        if (!read.IsCompleted)
            return new DetailsView(true, null, string.Empty, []);
        if (!read.IsCompletedSuccessfully)
            return new DetailsView(false, null, read.Exception?.GetBaseException() is InvalidDataException problem ? problem.Message : NotAnswering, []);
        lock (sync)
            return new DetailsView(false, read.Result.Details, string.Empty, similarCards.GetValueOrDefault(entry.Mod.Id) ?? []);
    }

    // The first page picture of a card the player opened, this session or an earlier one at the version the search
    // shows now, else null. Reads nothing: the hover preview shows it instead of the thumbnail.
    public string? KnownPicture(OnlineEntry entry)
    {
        lock (sync)
        {
            if (modPages.TryGetValue(entry.Mod.Id, out var read) && read.IsCompletedSuccessfully)
                return read.Result.Details.Pictures.FirstOrDefault();
            return pagePictures?.GetValueOrDefault(entry.Mod.Id) is { } saved
                && (saved.Time == 0 || !versionTimes.TryGetValue(entry.Mod.Id, out var time) || time == saved.Time)
                ? saved.Picture : null;
        }
    }

    // The card's download icon: its mod page names the file, and the card comes back with it, ready for
    // OnlineLibrary's download. Throws InvalidDataException with a message for the player when there is no one-click
    // file or XMA did not answer; the card then says it opens on XMA. A click is the player asking again, so a read
    // that failed earlier is retried.
    public async Task<OnlineEntry> ResolveAsync(OnlineEntry entry, CancellationToken cancellation)
    {
        var page = await ModPageAsync(entry, retryFailed: true).WaitAsync(cancellation).ConfigureAwait(false);
        if (page.Mod is null)
            throw new InvalidDataException($"{NoHostedFile} Its card now opens it there.");
        return Find(entry.Mod.Key) is { Mod.File.IsPending: false } shown ? shown : library.Entry(folder, page.Mod);
    }

    // The details panel's Try again after XIV Mod Archive did not answer.
    public void RetryDetails(OnlineEntry entry) => ModPageAsync(entry, retryFailed: true);

    // The search's Try again: a failed page stops searching (one failure must not become a request a second) until the
    // player asks again or the next session.
    public void Retry()
    {
        lock (sync)
        {
            failure = null;
            checksStopped = false;
            StartWorker();
        }
    }

    // What the player reads after a failed read: a browser that cannot start says so, since trying again cannot help.
    private static string ProblemOf(Exception exception)
        => exception is XmaBrowserStartException start ? start.PlayerMessage : NotAnswering;

    // Guarded by sync. The studio and its shared download use the same session. Stop cancels its remaining reads
    // before closing the browser so a late request cannot start it again.
    private CancellationToken SessionToken() => (running ??= new CancellationTokenSource()).Token;

    // A failed read stays failed, so the details panel, which asks every frame, does not send XMA a request a second
    // while it shows the failure; only the player's retry (retryFailed) reads the page again.
    private Task<ModPage> ModPageAsync(OnlineEntry entry, bool retryFailed = false) => ModPageAsync(entry.Mod.Id, entry, retryFailed);

    // entry: the card that asked, or null for a mod known only by its id (a description's link).
    private Task<ModPage> ModPageAsync(string id, OnlineEntry? entry, bool retryFailed = false)
    {
        lock (sync)
        {
            if (!modPages.TryGetValue(id, out var read) || retryFailed && read.IsFaulted)
            {
                var cancellation = SessionToken();
                modPages[id] = read = Task.Run(() => ReadModPageAsync(id, entry, cancellation));
            }
            return read;
        }
    }

    // Reads a mod page once and records what it found: the file in files.json and on the card, or the mod as having no
    // one-click file.
    private async Task<ModPage> ReadModPageAsync(string id, OnlineEntry? entry, CancellationToken cancellation)
    {
        EnsureLoaded();
        var nsfw = client.Account.IncludesNsfw;
        string json;
        try
        {
            json = await client.GetJsonAsync($"/modid/{id}?json=true", cancellation).ConfigureAwait(false);
        }
        catch (Exception exception) when (XmaClient.IsReadFailure(exception) && !cancellation.IsCancellationRequested)
        {
            var reason = ModPageReadProblem(exception);
            log.Warning("XIV Mod Archive page {Id} failed ({ErrorType}): {Reason}", id, exception.GetType().Name, reason);
            throw new InvalidDataException(reason);
        }
        // Only this mod's own page may say it has no one-click file: that is kept on disk and leaves the mod out of later
        // sessions, which an error body or a changed layout must never do.
        if (ModPageProblem(json, id) is { } problem)
        {
            log.Warning("XIV Mod Archive page {Id} rejected: {Reason}", id, problem);
            throw new InvalidDataException(problem);
        }
        // Not recorded as having no one-click file: the mod is only hidden while NSFW is not shown.
        if (!nsfw && IsNsfwPage(json))
            throw new InvalidDataException(NsfwHidden);
        var mod = ReadMod(json, nsfw) is { } read && read.Id == id ? read : null;
        if (mod is null)
        {
            try
            {
                mod = await ReadLinkedModAsync(json, nsfw, client, cancellation).ConfigureAwait(false) is { } linked && linked.Id == id ? linked : null;
            }
            // Not recorded as having no one-click file: the external host may answer next time. The check of other cards
            // goes on (CheckAsync), since XMA itself answered.
            catch (Exception exception) when (LinkedFiles.IsReadFailure(exception) && !cancellation.IsCancellationRequested)
            {
                var (site, notAnswering) = LinkedSiteOf(LinkedOf(json) ?? string.Empty);
                log.Warning("Sorcha could not read a {Site} link of an XIV Mod Archive mod ({ErrorType}).", site, exception.GetType().Name);
                throw new InvalidDataException(notAnswering);
            }
        }
        var details = ReadDetails(json, nsfw);
        // Kept with the mod, so its fit knows the body in a later session too (SorchaWindow.BodyFitMadeFor.cs).
        if (mod is not null)
            mod = mod with { Bodies = BodyFit.PageBodies(mod.Name, details.Tags, details.Description) };
        var similar = Entries(details.Similar, listing: false).Shown;
        var card = mod is not null ? library.Entry(folder, mod)
            : ReadPageCard(json, id, nsfw) is { } elsewhere && library.Entry(folder, elsewhere) is var shown
                ? shown with { Package = shown.Package with { Problem = NoHostedFile } } : null;
        string files;
        string state;
        string pictures;
        lock (sync)
        {
            // Kept like a search page's cards so Find and Replace keep them current until the session ends.
            if (modPages.ContainsKey(id))
            {
                similarCards[id] = similar;
                if (card is not null)
                    pageCards[id] = card;
                pageVersion++;
            }
            if (details.Pictures.Length > 0)
                pagePictures![id] = new PagePicture(versionTimes.GetValueOrDefault(id), details.Pictures[0]);
            else
                pagePictures!.Remove(id);
            pictures = JsonSerializer.Serialize(pagePictures, StateOptions);
            if (mod is not null)
            {
                resolved![mod.Id] = mod;
                skipped!.Remove(mod.Id);
            }
            else
            {
                // Without a version time seen this session it is checked again next session.
                skipped![id] = versionTimes.GetValueOrDefault(id);
            }
            files = OnlineCatalog.Write(Source, resolved!.Values);
            state = JsonSerializer.Serialize(skipped, StateOptions);
        }
        Save(files, state, pictures);
        // A listed card (a live test's) keeps its own file; only a search page's card takes what the page names. A page
        // read for a link updates the copies of its card too (a linked mod is often another linked page's similar mod).
        if (entry is { Mod.File.IsPending: true })
            Replace(mod is not null ? library.Entry(folder, mod) : entry with { Package = entry.Package with { Problem = NoHostedFile } });
        else if (entry is null && card is not null)
            Replace(card);
        return new ModPage(mod, details, card);
    }

    // After a click's download: the card shows what the file holds (versions, a problem, its installed name).
    public void Refresh(OnlineEntry entry)
        => _ = Task.Run(() =>
        {
            OnlineMod? mod;
            lock (sync)
                mod = resolved?.GetValueOrDefault(entry.Mod.Id);
            if (mod is not null)
                Replace(library.Entry(folder, mod));
        });

    // Let an in-flight list read finish, but schedule no more pages or checks while a shared queue uses the session.
    public void StopBrowsing()
    {
        lock (sync)
            wanted = null;
    }

    // Both the studio and the shared queue are done, or the account changed. Forget the session's pages.
    public void Stop()
    {
        lock (sync)
        {
            running?.Cancel();
            running = null;
            working = false;
            generation++;
            wanted = null;
            failure = null;
            searches.Clear();
            similarCards.Clear();
            pageCards.Clear();
            linkedShown = null;
            modPages.Clear();
            lookups.Clear();
            nameSearches.Clear();
            toCheck.Clear();
            checksStopped = false;
        }
    }

    public void Dispose() => Stop();

    // The worker's next request: a search page (Page from 1), or a card's check (Check).
    private readonly record struct Work(Query Query, int Page, OnlineEntry? Check = null);

    // Guarded by sync. In order: the next search page while the list page asked for is not laid out yet, the next card on
    // it waiting for its check (on screen only), then the next search page while the player looks at XMA's pages and the
    // next list page is not laid out yet.
    private Work? NextWork()
    {
        if (wanted is not { } want)
            return null;
        var search = searches.GetValueOrDefault(want.Query.Key);
        var laidOut = search?.Pages.Count ?? 0;
        var nextRead = (search?.Reads.Count ?? 0) + 1;
        if (search is { Exhausted: true } && want.Page > laidOut)
            return null;
        if (want.Page > laidOut)
            return new Work(want.Query, nextRead);
        if (!want.OnScreen)
            return null;
        // A laid-out page means the search exists.
        if (NextCheck(search!.Shown(want.Page).Entries) is { } card)
            return new Work(want.Query, 0, card);
        return !search!.Exhausted && laidOut < want.Page + 1 ? new Work(want.Query, nextRead) : null;
    }

    // Guarded by sync.
    private void StartWorker()
    {
        if (failure is not null || working || NextWork() is null)
            return;
        var cancellation = SessionToken();
        var current = ++generation;
        working = true;
        _ = Task.Run(() => RunAsync(current, cancellation));
    }

    private async Task RunAsync(int current, CancellationToken cancellation)
    {
        try
        {
            EnsureLoaded();
            while (true)
            {
                Work next;
                lock (sync)
                {
                    if (cancellation.IsCancellationRequested || generation != current || NextWork() is not { } work)
                        break;
                    next = work;
                }
                if (next.Check is { } card)
                {
                    await CheckAsync(card, cancellation).ConfigureAwait(false);
                    continue;
                }
                var page = await ReadPageAsync(next.Query, next.Page, cancellation).ConfigureAwait(false);
                lock (sync)
                {
                    if (generation != current)
                        break;
                    // A search holds at least one read from its creation on (Search.Exhausted reads the last one).
                    var search = searches.GetValueOrDefault(next.Query.Key);
                    if (next.Page == (search?.Reads.Count ?? 0) + 1)
                    {
                        if (search is null)
                            searches[next.Query.Key] = search = new Search();
                        search.Add(page);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // The search session ended.
        }
        catch (Exception exception)
        {
            // Whatever failed: the list asks every frame, so an error that did not stop the search here would start the
            // worker again each time and send XMA a request a second.
            var code = (exception as HttpRequestException)?.StatusCode is { } statusCode ? (int)statusCode : 0;
            log.Warning("Sorcha stopped searching XIV Mod Archive until the player tries again ({ErrorType} {Status}).", exception.GetType().Name, code);
            lock (sync)
            {
                if (generation == current)
                    failure = exception is JsonException or KeyNotFoundException or InvalidOperationException ? NotUnderstood : ProblemOf(exception);
            }
        }
        finally
        {
            lock (sync)
            {
                if (generation == current)
                    working = false;
            }
        }
    }

    // Search results as cards: one resolved at this version comes with its file; one a read found without a one-click
    // file at this version is left out, as a card that opens on XMA. A mod without downloads from XMA that no read decided
    // is shown and waits for its check when listing (a list page's read, XmaSearch.Feed.cs), and is left out otherwise
    // (a mod page's similar mods, which nothing checks).
    private (OnlineEntry[] Shown, OnlineEntry[] LeftOut) Entries(IEnumerable<SearchItem> items, bool listing)
    {
        var entries = new List<OnlineEntry>();
        var elsewhere = new List<OnlineEntry>();
        foreach (var item in items)
        {
            OnlineMod? known;
            bool leftOut;
            lock (sync)
            {
                versionTimes[item.Mod.Id] = item.VersionTime;
                known = resolved!.GetValueOrDefault(item.Mod.Id);
                leftOut = skipped!.TryGetValue(item.Mod.Id, out var time) && time == item.VersionTime;
            }
            if (known is not null && known.Updated >= item.Mod.Updated)
                entries.Add(library.Entry(folder, known));
            else if (!leftOut && (item.Hosted || listing) && library.Entry(folder, item.Mod) is var shown)
            {
                entries.Add(shown);
                if (!item.Hosted)
                    lock (sync)
                        toCheck.Add(shown.Mod.Key);
            }
            else if (library.Entry(folder, item.Mod) is var card)
                elsewhere.Add(card with { Package = card.Package with { Problem = NoHostedFile } });
        }
        return (entries.ToArray(), elsewhere.ToArray());
    }

    // A card's new state everywhere it shows. Arrays are replaced one card for one, so list pages keep their layout; a
    // read without the card is left as it is, so its list pages keep their views (and the part list its cards).
    private void Replace(OnlineEntry entry)
    {
        lock (sync)
        {
            OnlineEntry[] With(OnlineEntry[] cards)
                => cards.Any(shown => shown.Mod.Key == entry.Mod.Key)
                    ? [.. cards.Select(shown => shown.Mod.Key == entry.Mod.Key ? entry : shown)] : cards;
            foreach (var search in searches.Values)
                for (var index = 0; index < search.Reads.Count; index++)
                {
                    var read = search.Reads[index];
                    var (entries, leftOut) = (With(read.Entries), With(read.LeftOut));
                    if (!ReferenceEquals(entries, read.Entries) || !ReferenceEquals(leftOut, read.LeftOut))
                        search.Update(index, read with { Entries = entries, LeftOut = leftOut });
                }
            foreach (var (id, cards) in similarCards.ToArray())
                similarCards[id] = With(cards);
            if (pageCards.TryGetValue(entry.Mod.Id, out var pageCard) && pageCard.Mod.Key == entry.Mod.Key)
                pageCards[entry.Mod.Id] = entry;
            pageVersion++;
        }
    }
}
