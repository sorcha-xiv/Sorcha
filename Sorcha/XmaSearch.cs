using System.Globalization;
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
// or a public Patreon post, which Sorcha reads itself (ReadLinkedModAsync). Such a mod shows as a card at once and its
// page is read behind it (XmaSearch.Feed.cs), so the card becomes one click or opens on XMA, and later sessions leave
// the latter out like the others. The site's two levels are kept: a card's click opens its details panel (DetailsFor),
// read from the mod's own page, and that one read also names its file (ResolveAsync, for the card's download icon):
// the primary download when XMA hosts it, else the first file XMA hosts, in a package format Sorcha installs, else the
// Heliosphere mod it links to, else what its Mega, Drive or Patreon link holds. A mod page is read at most once per
// session whichever comes first. A mod whose page has no such file keeps its card for the session, marked as opening
// on XMA, and is left out of later sessions until its creator updates it.
// What reads found is kept on disk under online\xma: files.json (resolved mods in OnlineCatalog's format, named so
// that OnlineLibrary does not list them on its own), not-one-click-3.json (mods without a one-click file, by version
// time) and pictures.json (each opened mod's first page picture with its version time, for the hover preview in later
// sessions; OnlineLibrary keeps that picture itself under images\, named after its address).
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
    // An answer that is not the page asked for (an error body, a layout Sorcha does not know).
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
    private const string StateName = "not-one-click-3.json";
    private static readonly string[] RetiredStateNames = ["state.json", "skipped.json", "unlisted.json", "left-out.json", "not-one-click.json", "not-one-click-2.json"];
    // XMA's mod type for tattoos (TypeName), the one type whose loose textures Sorcha installs (TattooBuilder).
    private const int TattooType = 10;
    private const int AnimationType = 15;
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
    // one of Sorts' keys and a body mod's tag (BodyMods; empty for any). Any race sends races=511, every bit (a mod tagged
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
    // picture server), the mods its description links to (ids, XmaSearch.Linked.cs) and the page's similar mods (search
    // results, read with the page at no extra request). Text is the description laid out once for drawing every frame.
    // The page's download and follower counts are not shown: the Popular order already ranks by followers.
    internal sealed record Details(string Description, string[] Tags, string[] Pictures, SearchItem[] Similar, string[] Linked)
    {
        internal static readonly Details Empty = new(string.Empty, [], [], [], []);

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
            ModCategory.Hair => [4],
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
            _ => [],
        };
        if (types.Length == 0)
            return null;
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

    // Called every frame with the list page the part list needs (from 1): the one on screen (onScreen), or page 1 while
    // local mods are shown. Starts reading the search pages it needs.
    public PageView View(Query query, int page, bool onScreen)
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
            // A player who signed in before waits for this session's check, or the search would ask without NSFW and
            // then again with it.
            if (account.State == XmaSignIn.Checking)
                return new PageView(true, [], string.Empty);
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

    // Guarded by sync. Cancelled by Stop, so no read outlives the session that asked for it (a mod page read that ran on
    // after the studio closed started the browser again).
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
            log.Warning("Sorcha could not read an XIV Mod Archive mod page ({ErrorType}).", exception.GetType().Name);
            throw new InvalidDataException(ProblemOf(exception));
        }
        // Only this mod's own page may say it has no one-click file: that is kept on disk and leaves the mod out of later
        // sessions, which an error body or a changed layout must never do.
        if (!IsModPage(json, id))
        {
            log.Warning("Sorcha did not understand an XIV Mod Archive mod page.");
            throw new InvalidDataException(NotUnderstood);
        }
        // Not recorded as having no one-click file: the mod is only hidden while NSFW is not shown.
        if (!nsfw && IsNsfwPage(json))
            throw new InvalidDataException(NsfwHidden);
        var mod = ReadMod(json, nsfw) is { } read && read.Id == id ? read : null;
        if (mod is null)
        {
            try
            {
                mod = await ReadLinkedModAsync(json, nsfw, client.Mega, client.Drive, client.Patreon, cancellation).ConfigureAwait(false) is { } linked && linked.Id == id ? linked : null;
            }
            // Not recorded as having no one-click file: Mega, Drive or Patreon may answer next time. The check of other cards
            // goes on (CheckAsync), since XMA itself answered.
            catch (Exception exception) when (LinkedFiles.IsReadFailure(exception) && !cancellation.IsCancellationRequested)
            {
                var (site, notAnswering) = LinkedSiteOf(LinkedOf(json) ?? string.Empty);
                log.Warning("Sorcha could not read a {Site} link of an XIV Mod Archive mod ({ErrorType}).", site, exception.GetType().Name);
                throw new InvalidDataException(notAnswering);
            }
        }
        var details = ReadDetails(json, nsfw);
        var similar = Entries(details.Similar, listing: false).Shown;
        var card = mod is not null ? library.Entry(folder, mod)
            : ReadPageCard(json, id, nsfw) is { } elsewhere && library.Entry(folder, elsewhere) is var shown
                ? shown with { Package = shown.Package with { Problem = NoHostedFile } } : null;
        string files;
        string state;
        string pictures;
        lock (sync)
        {
            // Kept like a search page's cards, so Find and Replace keep them current; not when the studio closed meanwhile.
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

    // The studio closed: stop reading (a page in progress stops at its next request) and forget the session's pages.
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
            // The studio closed.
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

    // Whether a mod page (IsModPage) is marked NSFW.
    internal static bool IsNsfwPage(string json)
    {
        using var document = JsonDocument.Parse(json);
        return Flag(document.RootElement.GetProperty("mod"), "nsfw");
    }

    // A mod Sorcha does not show: NSFW unless the player is signed in with NSFW Content on (nsfw), and NSFL (gore and
    // the like, which XMA rates apart from NSFW) always.
    private static bool Hidden(JsonElement mod, bool nsfw) => Flag(mod, "nsfl") || !nsfw && Flag(mod, "nsfw");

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

    // The shown mods (Hidden) under a Sorcha part on a search page (searchResults), each saying whether XMA hosts its
    // file, the search's page count (searchSettings.results.total_pages) and the text XMA searched for
    // (searchSettings.basic_text).
    internal static (SearchItem[] Items, int TotalPages, string? Text) ReadSearch(string json, bool nsfw = false)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var items = new List<SearchItem>();
        foreach (var element in root.GetProperty("searchResults").EnumerateArray())
            if (element.ValueKind == JsonValueKind.Object && SearchMod(element, nsfw) is { } item)
                items.Add(item);
        var hasSettings = root.TryGetProperty("searchSettings", out var settings) && settings.ValueKind == JsonValueKind.Object;
        var totalPages = hasSettings && settings.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Object
            && Number(results, "total_pages") is { } count ? (int)Math.Clamp(count, 0, int.MaxValue) : 0;
        var text = hasSettings && settings.TryGetProperty("basic_text", out var echoed) && echoed.ValueKind == JsonValueKind.String ? echoed.GetString() : null;
        return (items.ToArray(), totalPages, text);
    }

    // A search result as a card whose file is read on click: shown (Hidden), a plain id and a part; Hosted with downloads
    // from XMA.
    private static SearchItem? SearchMod(JsonElement element, bool nsfw)
    {
        if (Hidden(element, nsfw) || IdText(element) is not { } id || !OnlineCatalog.IsSafeId(id))
            return null;
        try
        {
            return Describe(element, id, OnlineFile.Pending, string.Empty) is { } mod
                ? new SearchItem(mod, Number(element, "time_version_updated") ?? 0, (Number(element, "downloads") ?? 0) > 0)
                : null;
        }
        catch (Exception exception) when (exception is KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    // A mod page (/modid/<id>?json=true) as a card with its file, or null when it is not a one-click shown mod (Hidden)
    // under a Sorcha part: XMA must host a file of this mod in a package format Sorcha installs, or the page must link
    // to the mod on Heliosphere, or elsewhere is the file a Mega, Drive or Patreon link on the page holds
    // (ReadLinkedModAsync).
    internal static OnlineMod? ReadMod(string json, bool nsfw = false, OnlineFile? elsewhere = null)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var mod = document.RootElement.GetProperty("mod");
            if (Hidden(mod, nsfw) || IdText(mod) is not { } id || !OnlineCatalog.IsSafeId(id)
                || (HostedFile(mod, id, Number(mod, "type") == TattooType) ?? HeliosphereFile(mod) ?? elsewhere) is not { } file)
                return null;
            var version = mod.TryGetProperty("version", out var value) && value.ValueKind == JsonValueKind.String ? Clip(value.GetString()) : string.Empty;
            return Describe(mod, id, file, version);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    // Whether the answer is this mod's own page with the fields every card needs.
    internal static bool IsModPage(string json, string id)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("mod", out var mod) && mod.ValueKind == JsonValueKind.Object
                && IdText(mod) == id
                && mod.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String
                && mod.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.Number;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    // A mod page's details; empty ones when the page has none. The description is the creator's text, cut to
    // MaxDescription; pictures are the page's own, in its order, on XMA's picture server only; similar mods pass the
    // search's rules (SearchMod) and leave out the mod itself.
    internal static Details ReadDetails(string json, bool nsfw = false)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var mod = document.RootElement.GetProperty("mod");
            var id = IdText(mod);
            var similar = document.RootElement.TryGetProperty("similar_mods", out var similarMods) && similarMods.ValueKind == JsonValueKind.Array
                ? similarMods.EnumerateArray().Where(element => element.ValueKind == JsonValueKind.Object).Select(element => SearchMod(element, nsfw))
                    .OfType<SearchItem>().Where(item => item.Hosted && item.Mod.Id != id).DistinctBy(item => item.Mod.Id).Take(MaxSimilar).ToArray()
                : [];
            var description = mod.TryGetProperty("comments", out var comments) && comments.ValueKind == JsonValueKind.String
                ? comments.GetString()!.Trim() : string.Empty;
            var linked = LinkedIds(description, id);
            if (description.Length > MaxDescription)
                description = description[..MaxDescription].TrimEnd() + "...";
            var tags = mod.TryGetProperty("tags", out var tagList) && tagList.ValueKind == JsonValueKind.Array
                ? tagList.EnumerateArray().Where(tag => tag.ValueKind == JsonValueKind.String).Select(tag => Clip(tag.GetString()))
                    .Where(tag => tag.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxTags).ToArray()
                : [];
            var pictures = mod.TryGetProperty("images", out var images) && images.ValueKind == JsonValueKind.Object
                ? images.EnumerateObject().Select(image => image.Value)
                    .Where(image => image.ValueKind == JsonValueKind.Object && image.TryGetProperty("url", out var url) && url.ValueKind == JsonValueKind.String)
                    .OrderBy(image => Number(image, "order") ?? long.MaxValue)
                    .Select(image => image.GetProperty("url").GetString()!)
                    .Where(url => OnlineCatalog.IsSitePicture(Source, url))
                    .Take(MaxPictures).ToArray()
                : [];
            return new Details(description, tags, pictures, similar, linked);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return Details.Empty;
        }
    }

    // The fields a search result and a mod page share, as a card; null when it is under no Sorcha part.
    private static OnlineMod? Describe(JsonElement mod, string id, OnlineFile file, string version)
    {
        var name = Clip(mod.GetProperty("name").GetString());
        var affects = Clip(mod.TryGetProperty("affects", out var affected) && affected.ValueKind == JsonValueKind.String
            ? affected.GetString()!.Replace('_', ' ') : string.Empty);
        var type = mod.GetProperty("type").GetInt32();
        var parts = Parts(type, $"{name} {affects}");
        if (parts == ModCategory.None || name.Length == 0)
            return null;
        var author = mod.TryGetProperty("author", out var person) && person.ValueKind == JsonValueKind.Object
            && person.TryGetProperty("display_name", out var display) ? Clip(display.GetString()) : string.Empty;
        var thumbnail = mod.TryGetProperty("thumbnail", out var picture) && picture.ValueKind == JsonValueKind.String ? picture.GetString()! : string.Empty;
        return new OnlineMod(
            Source,
            id,
            $"https://{Source.Host}/modid/{id}",
            name,
            author.Length > 0 ? author : "Unknown",
            version,
            TypeName(type),
            affects,
            Races(mod),
            (Number(mod, "genders") ?? 0) switch { 1 => "Male", 2 => "Female", _ => "Unisex" },
            Day(Number(mod, "time_version_updated") ?? Number(mod, "time_published") ?? 0),
            parts,
            file,
            OnlineCatalog.IsSitePicture(Source, thumbnail) && !thumbnail.Contains("-default.", StringComparison.Ordinal) ? thumbnail : string.Empty);
    }

    // The primary download when XMA hosts it as a package, else the first other file XMA hosts as one (in the page's
    // order; XMA marks its own uploads with an upload_id and serves them under /modid/<id>/files/). looseTextures: a
    // texture on its own (.png, .dds, .tex) counts too, for a tattoo.
    private static OnlineFile? HostedFile(JsonElement mod, string id, bool looseTextures)
    {
        foreach (var link in Links(mod, uploadsOnly: true))
        {
            if (!link.StartsWith($"/modid/{id}/files/", StringComparison.Ordinal))
                continue;
            var url = $"https://{Source.Host}{link}";
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !Source.OwnsPackage(url))
                continue;
            var fileName = SafeFileName(Uri.UnescapeDataString(uri.Segments[^1]));
            if (OnlineCatalog.IsBareFileName(fileName) && (ModPackage.IsInstallable(fileName) || looseTextures && ModPackage.IsTextureName(fileName)))
                return new OnlineFile(fileName, 0, string.Empty, url);
        }
        return null;
    }

    // The first of the page's download links (the primary download, then the others in order) that is a mod page on
    // Heliosphere, as the package Sorcha builds from it. Heliosphere names no file, so it is named after the mod.
    private static OnlineFile? HeliosphereFile(JsonElement mod)
    {
        if (Links(mod, uploadsOnly: false).Select(HeliosphereLink.Parse).FirstOrDefault(link => link is not null) is not { } found)
            return null;
        var fileName = SafeFileName(Clip(mod.GetProperty("name").GetString())).TrimEnd('.', ' ') + ".pmp";
        return OnlineCatalog.IsBareFileName(fileName) ? new OnlineFile(fileName, 0, string.Empty, found.PageUrl) : null;
    }

    // A mod page that ReadMod finds no file for but whose download links (primary first) include a Mega, Google Drive or
    // Patreon post link: the mod with what the first such link holds (MegaClient.ChooseAsync: one API call;
    // DriveClient.ChooseAsync: a folder listing and one probe of the chosen file; PatreonClient.ChooseAsync: one read of
    // the post), named as the host names the file, or the mod's name as a .zip for a folder's or post's modpacks packed
    // into a bundle. Null when the page has no such link, the mod would not be shown anyway (the host is then not asked),
    // or the link holds nothing Sorcha installs (a members-only post included). Throws what LinkedFiles.IsReadFailure
    // accepts when the host does not answer.
    internal static async Task<OnlineMod?> ReadLinkedModAsync(string json, bool nsfw, MegaClient mega, DriveClient drive, PatreonClient patreon,
        CancellationToken cancellation)
    {
        var url = LinkedOf(json);
        var onMega = url is null ? null : MegaLink.Parse(url);
        var onDrive = url is null || onMega is not null ? null : DriveLink.Parse(url);
        var onPatreon = url is null || onMega is not null || onDrive is not null ? null : PatreonLink.Parse(url);
        var address = onMega?.Address ?? onDrive?.Address ?? onPatreon?.Address;
        // The card first with a stand-in file, so a mod that would not be shown costs no request to the host.
        if (address is null || ReadMod(json, nsfw, new OnlineFile("linked.pmp", 0, string.Empty, address)) is not { } mod)
            return null;
        var pick = onMega is not null ? await mega.ChooseAsync(onMega, cancellation).ConfigureAwait(false)
            : onDrive is not null ? await drive.ChooseAsync(onDrive, cancellation).ConfigureAwait(false)
            : await patreon.ChooseAsync(onPatreon!, cancellation).ConfigureAwait(false);
        if (pick is null)
            return null;
        var name = pick.IsBundle ? SafeFileName(mod.Name).TrimEnd('.', ' ') + ".zip" : SafeFileName(pick.Name);
        return OnlineCatalog.IsBareFileName(name) && name.Length <= MaxText && pick.Url.Length <= MaxText
            ? mod with { File = new OnlineFile(name, pick.Bytes, string.Empty, pick.Url) }
            : null;
    }

    // The site of a link LinkedOf found, and what the player is told when it does not answer.
    private static (string Site, string NotAnswering) LinkedSiteOf(string url)
        => DriveLink.Parse(url) is not null ? (DriveLink.Name, DriveClient.NotAnswering)
            : PatreonLink.Parse(url) is not null ? (PatreonLink.Name, PatreonClient.NotAnswering)
            : (MegaLink.Name, MegaClient.NotAnswering);

    // The first Mega, Google Drive or Patreon post link among a page's download links (the primary download, then the
    // others in order).
    internal static string? LinkedOf(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return Links(document.RootElement.GetProperty("mod"), uploadsOnly: false)
                .FirstOrDefault(link => MegaLink.Parse(link) is not null || DriveLink.Parse(link) is not null || PatreonLink.Parse(link) is not null);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    // The addresses of a page's primary download, then of its other links in the page's order (uploadsOnly: those XMA
    // marks as its own uploads, with an upload_id).
    private static IEnumerable<string> Links(JsonElement mod, bool uploadsOnly)
    {
        var candidates = new List<JsonElement>();
        if (mod.TryGetProperty("primary_download", out var primary) && primary.ValueKind == JsonValueKind.Object)
            candidates.Add(primary);
        if (mod.TryGetProperty("links", out var links) && links.ValueKind == JsonValueKind.Object)
            candidates.AddRange(links.EnumerateObject().Select(link => link.Value)
                .Where(link => link.ValueKind == JsonValueKind.Object
                    && (!uploadsOnly || link.TryGetProperty("upload_id", out var upload) && upload.ValueKind == JsonValueKind.Number))
                .OrderBy(link => Number(link, "order") ?? long.MaxValue));
        foreach (var candidate in candidates)
            if (candidate.TryGetProperty("link", out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: <= MaxText } link)
                yield return link;
    }

    // A name that becomes a file under Sorcha's folder. Characters Windows refuses (XMA keeps "5:15" or a slash a
    // creator typed) become '_', which also leaves no path separator.
    private static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string([.. name.Select(character => invalid.Contains(character) ? '_' : character)]).Trim();
    }

    // XMA's mod types (clientHelpers.js) as Sorcha parts. Face and gear mods are placed by the words in their name and
    // affected items, with the rules installed mods use (ModCatalog): a sculpt is a Face mod that also reshapes every
    // face part; anything else on the face is a HeadDetails mod. All of them list under Face (ModCatalog.FaceParts).
    internal static ModCategory Parts(int type, string text)
    {
        switch (type)
        {
            case 4:
                return ModCategory.Hair;
            case 3:
                if (ModCatalog.IsFaceSculpt(text))
                    return ModCategory.Face | ModCategory.Nose | ModCategory.Lips | ModCategory.Cheeks | ModCategory.Chin | ModCategory.HeadDetails;
                var face = ModCatalog.Classify(text, null);
                return face is ModCategory.Eyebrows or ModCategory.Eyes or ModCategory.Nose or ModCategory.Lips or ModCategory.Ears
                    or ModCategory.Cheeks or ModCategory.Chin or ModCategory.Skin ? face : ModCategory.HeadDetails;
            case 1:
                if (ModCatalog.ContainsAny(text, "piercing"))
                    return ModCategory.Piercings;
                var gear = ModCatalog.Classify(text, null);
                return gear.HasFlag(ModCategory.Clothing) ? gear : ModCategory.Clothing;
            case 2:
                return ModCatalog.ContainsAny(text, "skin", "texture", "scales") ? ModCategory.Skin : ModCategory.Body;
            case 12:
                return ModCategory.Body;
            case 10:
                return ModCategory.Tattoos;
            case AnimationType:
                return ModCategory.Emotes;
            default:
                return ModCategory.None;
        }
    }

    private static string TypeName(int type)
        => type switch
        {
            1 => "Gear",
            2 => "Body Replacement",
            3 => "Face",
            4 => "Hair",
            10 => "Tattoo",
            12 => "Character Scaling",
            AnimationType => "Animation",
            _ => "Other",
        };

    // XMA's race names, matched without spaces or case (one search answer had "A u Ra").
    private static string[] Races(JsonElement mod)
    {
        if (!mod.TryGetProperty("races", out var races) || races.ValueKind != JsonValueKind.Array)
            return [];
        static string Plain(string text) => new([.. text.Where(char.IsLetter).Select(char.ToLowerInvariant)]);
        var known = OnlineCatalog.Races.ToDictionary(Plain);
        return races.EnumerateArray()
            .Select(race => race.ValueKind == JsonValueKind.String && known.TryGetValue(Plain(race.GetString()!), out var name) ? name : null)
            .OfType<string>()
            .Distinct()
            .ToArray();
    }

    // XMA writes ids and times as numbers on mod pages and as strings in search results. An id becomes a folder and file
    // name and part of a page address, so only a positive number passes, in its plain form ("0123" gives "123").
    private static string? IdText(JsonElement element)
        => element.TryGetProperty("id", out var id) ? id.ValueKind switch
        {
            JsonValueKind.Number when id.TryGetInt64(out var value) && value > 0 => value.ToString(CultureInfo.InvariantCulture),
            JsonValueKind.String when long.TryParse(id.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0
                => value.ToString(CultureInfo.InvariantCulture),
            _ => null,
        } : null;

    // An id as IdText gives it, for the ids Sorcha's own files keep.
    internal static bool IsXmaId(string id)
        => long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0
            && value.ToString(CultureInfo.InvariantCulture) == id;

    private static long? Number(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) ? value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt64(out var number) => number,
            JsonValueKind.String when long.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) => number,
            _ => null,
        } : null;

    private static bool Flag(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static DateOnly Day(long milliseconds)
        => DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeMilliseconds(Math.Clamp(milliseconds, 0, 253402300799999)).UtcDateTime);

    private static string Clip(string? text)
    {
        text = (text ?? string.Empty).Trim();
        return text.Length <= MaxText ? text : text[..MaxText].TrimEnd();
    }

    // Older builds kept every checked mod in online\xma\listing.json, which OnlineLibrary lists as a local listing;
    // those mods are the resolved files now. Runs at load, before the library first reads its folders.
    private void MigrateListing()
    {
        var listing = Path.Combine(folder, "listing.json");
        try
        {
            if (!File.Exists(listing))
                return;
            if (File.Exists(Path.Combine(folder, FilesName)))
                File.Delete(listing);
            else
                File.Move(listing, Path.Combine(folder, FilesName));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            log.Warning("Sorcha could not move XIV Mod Archive's old listing ({ErrorType}).", exception.GetType().Name);
        }
    }

    // The ids of mods left out for having no one-click file (not-one-click-3.json), for /sorcha test hosts. Reads the disk on
    // first use, so not on the framework thread.
    internal string[] LeftOutIds()
    {
        EnsureLoaded();
        lock (sync)
            return [.. skipped!.Keys];
    }

    private void EnsureLoaded()
    {
        lock (fileSync)
        {
            lock (sync)
            {
                if (resolved is not null)
                    return;
            }
            var mods = new Dictionary<string, OnlineMod>(StringComparer.Ordinal);
            try
            {
                var path = Path.Combine(folder, FilesName);
                if (File.Exists(path))
                    foreach (var mod in OnlineCatalog.Parse(File.ReadAllText(path), out _))
                        mods[mod.Id] = mod;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                // Unreadable: clicks find the files again.
                log.Warning("Sorcha could not read {File} ({ErrorType}); it starts again.", FilesName, exception.GetType().Name);
            }
            var left = new Dictionary<string, long>(StringComparer.Ordinal);
            try
            {
                foreach (var retired in RetiredStateNames)
                    File.Delete(Path.Combine(folder, retired));
                var path = Path.Combine(folder, StateName);
                if (File.Exists(path))
                    left = ReadState(File.ReadAllText(path));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                // Unreadable: clicks find the mods without a one-click file again.
                log.Warning("Sorcha could not read {File} ({ErrorType}); it starts again.", StateName, exception.GetType().Name);
            }
            var seen = new Dictionary<string, PagePicture>(StringComparer.Ordinal);
            try
            {
                var path = Path.Combine(folder, PicturesName);
                if (File.Exists(path))
                    seen = ReadPictures(File.ReadAllText(path));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                // Unreadable: opening the cards again finds them.
                log.Warning("Sorcha could not read {File} ({ErrorType}); it starts again.", PicturesName, exception.GetType().Name);
            }
            lock (sync)
            {
                resolved = mods;
                skipped = left;
                pagePictures = seen;
            }
        }
    }

    // not-one-click-3.json: { id: version time } of mods without a one-click file. Older builds wrapped it as
    // { "Skipped": { ... } }.
    private static Dictionary<string, long> ReadState(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("Skipped", out var wrapped) && wrapped.ValueKind == JsonValueKind.Object)
            root = wrapped;
        var left = new Dictionary<string, long>(StringComparer.Ordinal);
        if (root.ValueKind == JsonValueKind.Object)
            foreach (var entry in root.EnumerateObject())
                if (IsXmaId(entry.Name) && entry.Value.ValueKind == JsonValueKind.Number && entry.Value.TryGetInt64(out var time))
                    left[entry.Name] = time;
        return left;
    }

    // pictures.json as written by Save: { id: { "Time": n, "Picture": url } }. Only plain ids and pictures on XMA's
    // picture server are kept, like a mod page's own (ReadDetails).
    internal static Dictionary<string, PagePicture> ReadPictures(string json)
    {
        using var document = JsonDocument.Parse(json);
        var pictures = new Dictionary<string, PagePicture>(StringComparer.Ordinal);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            return pictures;
        foreach (var entry in document.RootElement.EnumerateObject())
        {
            if (!IsXmaId(entry.Name) || entry.Value.ValueKind != JsonValueKind.Object
                || !entry.Value.TryGetProperty("Picture", out var picture) || picture.ValueKind != JsonValueKind.String
                || picture.GetString() is not { } url || !OnlineCatalog.IsSitePicture(Source, url))
                continue;
            pictures[entry.Name] = new PagePicture(Number(entry.Value, "Time") ?? 0, url);
        }
        return pictures;
    }

    private void Save(string files, string state, string pictures)
    {
        lock (fileSync)
        {
            try
            {
                RecipeStore.WriteAtomicText(Path.Combine(folder, FilesName), files);
                RecipeStore.WriteAtomicText(Path.Combine(folder, StateName), state);
                RecipeStore.WriteAtomicText(Path.Combine(folder, PicturesName), pictures);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                log.Warning("Sorcha could not save what it found on XIV Mod Archive ({ErrorType}).", exception.GetType().Name);
            }
        }
    }

#if DEBUG
    public static void SelfCheck()
    {
        var (items, pages, text) = ReadSearch("""
            { "searchResults": [
                { "id": "35723", "type": 4, "name": "Steam Mist", "downloads": 0, "nsfw": false },
                { "id": "66298", "type": 4, "name": "Aladdin Sane - Hair", "author": { "display_name": "DVNO" }, "affects": "hair_163_hair_178",
                  "races": ["Midlander", "A u Ra"], "genders": 3, "downloads": 28776, "nsfw": false, "time_version_updated": "1725378884252",
                  "thumbnail": "https://static.xivmodarchive.com/mod-thumbnails/a.jpg" },
                { "id": "2", "type": 4, "name": "Adult", "downloads": 5, "nsfw": true },
                { "id": "../3", "type": 4, "name": "Escape", "downloads": 5 },
                { "id": "con", "type": 4, "name": "Device name", "downloads": 5 },
                { "id": "-5", "type": 4, "name": "Negative", "downloads": 5 },
                { "id": "4", "type": 7, "name": "Minion", "downloads": 5 } ],
              "searchSettings": { "basic_text": "sane", "results": { "page": 2, "pages": 0, "total_pages": 280 } } }
            """);
        if (pages != 280 || text != "sane" || items.Length != 2 || items[0] is not { Hosted: false, Mod.Key: "xma/35723" }
            || items[1] is not { Hosted: true, VersionTime: 1725378884252 }
            || items[1].Mod is not { Key: "xma/66298", Parts: ModCategory.Hair, Author: "DVNO", Affects: "hair 163 hair 178", BaseModel: "Unisex", Version.Length: 0 } listed
            || !listed.File.IsPending || listed.Updated != new DateOnly(2024, 9, 3) || !listed.Races.SequenceEqual(["Midlander", "Au Ra"])
            || listed.ImageUrl != "https://static.xivmodarchive.com/mod-thumbnails/a.jpg")
            throw new InvalidOperationException("An XMA search page must list only SFW mods under a part, without their files yet, marking those with no downloads from XMA.");
        const string mixed = """
            { "searchResults": [
                { "id": "1", "type": 2, "name": "Plain", "downloads": 5, "nsfw": false },
                { "id": "2", "type": 2, "name": "Adult", "downloads": 5, "nsfw": true },
                { "id": "3", "type": 2, "name": "Gore", "downloads": 5, "nsfw": true, "nsfl": true } ] }
            """;
        if (ReadSearch(mixed).Items.Length != 1 || ReadSearch(mixed, nsfw: true).Items.Select(item => item.Mod.Id).SequenceEqual(["1", "2"]) is false)
            throw new InvalidOperationException("NSFW mods must show only with the sign-in's NSFW, and NSFL mods never.");

        // Two measured Clothes pages kept 8 and 6 one-click mods of 15.
        static bool Laid(int[] counts, bool exhausted, ListPage[] expected) => Paginate(counts, exhausted).SequenceEqual(expected);
        if (!Laid([8, 6], true, [new(0, 10, 0, 1), new(10, 14, 1, 1)])
            || !Laid([8, 6], false, [new(0, 10, 0, 1)])
            || !Laid([15], false, [new(0, 10, 0, 0)])
            || !Laid([30], false, [new(0, 10, 0, 0), new(10, 20, 0, 0), new(20, 30, 0, 0)])
            || !Laid([10, 3], true, [new(0, 10, 0, 0), new(10, 13, 1, 1)])
            || !Laid([3, 3, 3, 3], false, [new(0, 10, 0, 3)])
            || !Laid([2, 2, 2, 2, 2], false, [new(0, 8, 0, 3)])
            || !Laid([0, 0, 0, 0, 5], false, [new(0, 0, 0, 3)])
            || !Laid([0], true, [new(0, 0, 0, 0)])
            || !Laid([10], true, [new(0, 10, 0, 0)])
            || !Laid([], false, []))
            throw new InvalidOperationException("XMA's list pages must hold ListPageSize one-click cards, read at most MaxReadsPerPage search pages each, and end with the cards left.");
        if (!IsXmaId("122609") || IsXmaId("0123") || IsXmaId("0") || IsXmaId("saori-2_b") || IsXmaId("con") || IsXmaId("+5") || IsXmaId(string.Empty))
            throw new InvalidOperationException("An XMA id must be a positive number in its plain form.");

        static string Page(int id, int type, string name, string primary, string links = "{}")
            => $$"""
                { "mod": { "id": {{id}}, "type": {{type}}, "name": "{{name}}", "author": { "display_name": "DVNO" }, "affects": "hair_193",
                  "version": "1.0", "races": ["Midlander", "A u Ra", "Unknown"], "genders": 2, "nsfw": false,
                  "time_version_updated": "1759708800000", "thumbnail": "https://static.xivmodarchive.com/mod-thumbnails/a.jpg",
                  "primary_download": { "link": "{{primary}}" }, "links": {{links}} } }
                """;
        var hair = ReadMod(Page(170286, 4, "5:15 - Hair", "/modid/170286/files/%5BDVNO%5D%205%3A15.pmp"));
        if (hair is null || hair.Key != "xma/170286" || hair.PageUrl != "https://www.xivmodarchive.com/modid/170286" || hair.Parts != ModCategory.Hair
            || hair.File.Name != "[DVNO] 5_15.pmp" || hair.File.Url != "https://www.xivmodarchive.com/modid/170286/files/%5BDVNO%5D%205%3A15.pmp"
            || !hair.Races.SequenceEqual(["Midlander", "Au Ra"]) || hair.BaseModel != "Female" || hair.Affects != "hair 193" || hair.Author != "DVNO"
            || hair.Version != "1.0" || hair.Updated != new DateOnly(2025, 10, 6) || hair.ImageUrl != "https://static.xivmodarchive.com/mod-thumbnails/a.jpg" || hair.Type != "Hair")
            throw new InvalidOperationException("An XMA mod page must map onto the listing's fields.");
        // Mod 23477's shape: the primary download is on Google Drive, a .ttmp2 is uploaded to XMA as well.
        const string uploads = """
            { "https://drive.google.com/x": { "link": "https://drive.google.com/x", "order": 0, "upload_id": null },
              "/modid/1/files/b.png": { "link": "/modid/1/files/b.png", "order": 3, "upload_id": 7 },
              "/modid/1/files/c.ttmp2": { "link": "/modid/1/files/c.ttmp2", "order": 4, "upload_id": 9 },
              "/modid/1/files/a.pmp": { "link": "/modid/1/files/a.pmp", "order": 5, "upload_id": 8 } }
            """;
        if (ReadMod(Page(1, 4, "Drive", "https://drive.google.com/x", uploads))?.File.Url != "https://www.xivmodarchive.com/modid/1/files/c.ttmp2")
            throw new InvalidOperationException("An XMA mod whose primary download is elsewhere must use the first package XMA hosts.");
        // Mod 126951's shape: the primary download is the mod's page on Heliosphere; a file XMA hosts comes first.
        const string heliosphere = "https://heliosphere.app/mod/n8sqxvkt3s5t5evn9p74npvpp0";
        if (ReadMod(Page(1, AnimationType, "Orchestral: Serenity.", heliosphere)) is not
            { Parts: ModCategory.Emotes, File: { Name: "Orchestral_ Serenity.pmp", Url: heliosphere, Bytes: 0 }, FileSite: HeliosphereLink.Name }
            || ReadMod(Page(1, 4, "Linked", "https://mega.nz/x", $$"""{ "h": { "link": "{{heliosphere}}/variant/2", "order": 1, "upload_id": null } }"""))?.File.Url != heliosphere
            || ReadMod(Page(1, 4, "Both", heliosphere, uploads))?.File.Url != "https://www.xivmodarchive.com/modid/1/files/c.ttmp2"
            || ReadMod(Page(1, 4, "Look-alike", "https://heliosphere.app.example.org/mod/n8sqxvkt3s5t5evn9p74npvpp0")) is not null
            || ReadMod(Page(1, 4, "Author page", "https://heliosphere.app/user/n8sqxvkt3s5t5evn9p74npvpp0")) is not null)
            throw new InvalidOperationException("An XMA mod linking to its Heliosphere page must come with that page as its package, after any file XMA hosts.");
        // Mod 133526's shape: the primary download is a Mega folder; what it holds comes from Mega (ReadLinkedModAsync).
        const string mega = "https://mega.nz/folder/BbsXkRRD#_hsF-gsqWhDxhHloIlzCSA";
        var megaFile = new OnlineFile("Delicate.zip", 3_248_806, string.Empty, mega);
        if (LinkedOf(Page(1, 3, "Delicate", mega)) != mega
            || LinkedOf(Page(1, 3, "Delicate", "https://payhip.com/x", $$"""{ "m": { "link": "{{mega}}", "order": 1, "upload_id": null } }""")) != mega
            || LinkedOf(Page(1, 3, "Delicate", "https://mega.nz.example.org/folder/BbsXkRRD#_hsF-gsqWhDxhHloIlzCSA")) is not null
            || ReadMod(Page(1, 3, "Delicate", mega)) is not null
            || ReadMod(Page(1, 3, "Delicate", mega), elsewhere: megaFile) is not { FileSite: MegaLink.Name, File.Bytes: 3_248_806 } onMega
            || OnlineCatalog.Parse(OnlineCatalog.Write(Source, [onMega]), out _) is not [{ File.Url: mega, File.Name: "Delicate.zip" }]
            || ReadMod(Page(1, 4, "Both", mega, uploads), elsewhere: megaFile)?.File.Url != "https://www.xivmodarchive.com/modid/1/files/c.ttmp2"
            || ReadMod(Page(1, 7, "Minion", mega), elsewhere: megaFile) is not null)
            throw new InvalidOperationException("An XMA mod linking to Mega must take what the link holds, after any file XMA hosts, and only when it is shown.");
        // Mod 20415's shape: the primary download is a Drive folder; a Mega link before it in the page's order wins.
        const string drive = "https://drive.google.com/drive/folders/1uZlSocvNOGbryPESvzeLlTmVtUL2XfYG";
        var driveFile = new OnlineFile("Asymmetrical Eyes Framework 2.0.2.pmp", 27_849_408, string.Empty, drive);
        if (LinkedOf(Page(1, 3, "Framework", $"{drive}?usp=sharing")) != $"{drive}?usp=sharing"
            || LinkedOf(Page(1, 3, "Both", mega, $$"""{ "d": { "link": "{{drive}}", "order": 1, "upload_id": null } }""")) != mega
            || LinkedOf(Page(1, 3, "Look-alike", "https://drive.google.com.example.org/drive/folders/1uZlSocvNOGbryPESvzeLlTmVtUL2XfYG")) is not null
            || ReadMod(Page(1, 3, "Framework", drive)) is not null
            || ReadMod(Page(1, 3, "Framework", drive), elsewhere: driveFile) is not { FileSite: DriveLink.Name } onDrive
            || OnlineCatalog.Parse(OnlineCatalog.Write(Source, [onDrive]), out _) is not [{ File.Url: drive, FileSite: DriveLink.Name }])
            throw new InvalidOperationException("An XMA mod linking to Google Drive must take what the link holds, and its listing must keep the link.");
        // Mod 100992's shape: the primary download is a Patreon post with one public .pmp attachment.
        const string patreon = "https://www.patreon.com/posts/holo-douce-lune-86856657";
        const string patreonPick = "https://www.patreon.com/posts/86856657#media-335842800";
        var patreonFile = new OnlineFile("[Holo] DT - Douce Lune - Panties.pmp", 7_552_481, string.Empty, patreonPick);
        if (LinkedOf(Page(1, 4, "Douce Lune", patreon)) != patreon
            || LinkedOf(Page(1, 4, "Both", patreon, $$"""{ "d": { "link": "{{drive}}", "order": 1, "upload_id": null } }""")) != patreon
            || LinkedOf(Page(1, 4, "Creator page", "https://www.patreon.com/holowolfy")) is not null
            || LinkedSiteOf(patreon) != (PatreonLink.Name, PatreonClient.NotAnswering) || LinkedSiteOf(drive).Site != DriveLink.Name || LinkedSiteOf(mega).Site != MegaLink.Name
            || ReadMod(Page(1, 4, "Douce Lune", patreon)) is not null
            || ReadMod(Page(1, 4, "Douce Lune", patreon), elsewhere: patreonFile) is not { FileSite: PatreonLink.Name } onPatreon
            || OnlineCatalog.Parse(OnlineCatalog.Write(Source, [onPatreon]), out _) is not [{ File.Url: patreonPick, FileSite: PatreonLink.Name }])
            throw new InvalidOperationException("An XMA mod linking to a Patreon post must take what the post holds, and its listing must keep the link.");
        if (ReadMod(Page(1, 4, "Elsewhere", "https://www.patreon.com/a.pmp")) is not null
            || ReadMod(Page(1, 4, "Other mod's file", "/modid/2/files/a.pmp")) is not null
            || ReadMod(Page(1, 4, "Picture", "/modid/1/files/a.png")) is not null
            || ReadMod(Page(1, 10, "Tattoo", "/modid/1/files/Tattoo%20Overlay.png")) is not { Parts: ModCategory.Tattoos, File.Name: "Tattoo Overlay.png" }
            || ReadMod(Page(1, 10, "Tattoo", "/modid/1/files/Tattoo.psd")) is not null
            || ReadMod(Page(1, 4, "Unmarked", "https://mega.nz/x", """{ "/modid/1/files/a.pmp": { "link": "/modid/1/files/a.pmp", "upload_id": null } }""")) is not null
            || ReadMod(Page(1, 7, "Minion", "/modid/1/files/a.pmp")) is not null
            || ReadMod(Page(1, 4, "Adult", "/modid/1/files/a.pmp").Replace("\"nsfw\": false", "\"nsfw\": true", StringComparison.Ordinal)) is not null
            || ReadMod("""{ "mod": { "id": 1 } }""") is not null || ReadMod("[]") is not null)
            throw new InvalidOperationException("Only a one-click SFW mod under a Sorcha part may come from XMA.");
        var adult = Page(1, 2, "Adult body", "/modid/1/files/a.pmp").Replace("\"nsfw\": false", "\"nsfw\": true", StringComparison.Ordinal);
        if (ReadMod(adult, nsfw: true) is not { Key: "xma/1" } || !IsNsfwPage(adult) || IsNsfwPage(Page(1, 2, "Plain body", "/modid/1/files/a.pmp"))
            || ReadMod(adult.Replace("\"nsfw\": true", "\"nsfw\": true, \"nsfl\": true", StringComparison.Ordinal), nsfw: true) is not null)
            throw new InvalidOperationException("A signed-in player's NSFW mod page must come from XMA like any other, never an NSFL one.");
        if (!IsModPage(Page(1, 4, "Elsewhere", "https://www.patreon.com/a.pmp"), "1") || IsModPage(Page(1, 4, "Another mod", "/modid/1/files/a.pmp"), "2")
            || IsModPage("""{ "mod": { "id": 1 } }""", "1") || IsModPage("""{ "error": "Too many requests" }""", "1")
            || IsModPage("[]", "1") || IsModPage("<html>", "1"))
            throw new InvalidOperationException("Only a mod's own page may say that it has no one-click file.");
        if (ReadMod(Page(1, 4, "Escape", "/modid/1/files/..%2F..%5Ca.pmp"))?.File.Name != ".._.._a.pmp")
            throw new InvalidOperationException("An XMA file name must not leave Sorcha's folder.");
        if (ReadMod(Page(1, 4, "Default picture", "/modid/1/files/a.pmp").Replace("mod-thumbnails/a.jpg", "images/thumbnail-default.jpg", StringComparison.Ordinal)) is not { ImageUrl.Length: 0 })
            throw new InvalidOperationException("XMA's placeholder picture must not become a card picture.");
        if (OnlineCatalog.Parse(OnlineCatalog.Write(Source, [hair]), out var skippedCount) is not { Count: 1 } written || skippedCount != 0 || written[0] with { Races = hair.Races } != hair)
            throw new InvalidOperationException("A resolved XMA mod must pass the listing's own checks.");
        var details = ReadDetails("""
            { "mod": { "id": 9, "comments": " Hat compatible. ", "tags": ["hair", "Hair", "long hair", 3],
              "images": { "b": { "order": 1, "url": "https://static.xivmodarchive.com/mod-images/b.jpg" },
                          "a": { "order": 0, "url": "https://static.xivmodarchive.com/mod-images/a.jpg" },
                          "c": { "order": 2, "url": "https://example.com/c.jpg" } } },
              "similar_mods": [
                { "id": "9", "type": 4, "name": "Itself", "downloads": 5 },
                { "id": "77", "type": 4, "name": "Elsewhere", "downloads": 0 },
                { "id": "135869", "type": 12, "name": "Individual Height Modifiers", "downloads": 4548, "time_version_updated": "1745764433704" },
                { "id": "135869", "type": 12, "name": "Twice", "downloads": 4548 },
                { "id": "2", "type": 4, "name": "Adult", "downloads": 5, "nsfw": true },
                "text" ] }
            """);
        if (details.Description != "Hat compatible." || !details.Tags.SequenceEqual(["hair", "long hair"])
            || !details.Pictures.SequenceEqual(["https://static.xivmodarchive.com/mod-images/a.jpg", "https://static.xivmodarchive.com/mod-images/b.jpg"])
            || details.Similar is not [{ Mod: { Key: "xma/135869", Parts: ModCategory.Body, File.IsPending: true }, VersionTime: 1745764433704 }]
            || ReadDetails("[]") is not { Description.Length: 0, Tags.Length: 0, Pictures.Length: 0, Similar.Length: 0 })
            throw new InvalidOperationException("An XMA mod page's details must keep its text, distinct tags, own pictures in order and similar mods.");
        LinkedSelfCheck();
        if (!ReadState("""{ "Skipped": { "6581": 5, "../x": 1 } }""").SequenceEqual([new KeyValuePair<string, long>("6581", 5)])
            || ReadState("""{ "7": 9 }""")["7"] != 9)
            throw new InvalidOperationException("XMA's state must read both of its layouts and keep only plain ids.");
        var savedPictures = new Dictionary<string, PagePicture>
        {
            ["7"] = new(5, "https://static.xivmodarchive.com/mod-images/a.jpg"),
            ["../8"] = new(5, "https://static.xivmodarchive.com/mod-images/b.jpg"),
            ["9"] = new(5, "https://example.com/c.jpg"),
        };
        if (ReadPictures(JsonSerializer.Serialize(savedPictures, StateOptions)) is not { Count: 1 } readPictures
            || readPictures["7"] != savedPictures["7"] || ReadPictures("[]").Count != 0)
            throw new InvalidOperationException("XMA's saved page pictures must round-trip and keep only plain ids and its own pictures.");

        const ModCategory sculpt = ModCategory.Face | ModCategory.Nose | ModCategory.Lips | ModCategory.Cheeks | ModCategory.Chin | ModCategory.HeadDetails;
        if (Parts(3, "Darkened Eyebrows (Dawntrail)") != ModCategory.Eyebrows || Parts(3, "Eye Shader Collection") != ModCategory.Eyes
            || Parts(3, "Remnant of Sin Sculpt 1.2.0") != sculpt || Parts(3, "Head Hound female midlander face 1") != sculpt
            || Parts(3, "Juli Freckles (fcpaint 26)") != ModCategory.HeadDetails
            || Parts(1, "Bear Bucket Hat DT") != (ModCategory.Clothing | ModCategory.Headwear) || Parts(1, "Wintertide Sweater top") != (ModCategory.Clothing | ModCategory.Chest)
            || Parts(1, "Sorg 2.0 piercing set") != ModCategory.Piercings || Parts(1, "New World Set") != ModCategory.Clothing
            || Parts(2, "[DT] Monochrome Scales") != ModCategory.Skin || Parts(2, "TBSE") != ModCategory.Body || Parts(12, "Height") != ModCategory.Body
            || Parts(10, "Deathly Arms") != ModCategory.Tattoos || Parts(7, "Minion") != ModCategory.None
            || Parts(15, "Hips Don't Lie (Fortnite dance)") != ModCategory.Emotes || TypeName(15) != "Animation")
            throw new InvalidOperationException("XMA mod types must map onto Sorcha's parts.");

        if (QueryFor(ModCategory.Hair, string.Empty, string.Empty, " ", string.Empty) is not { } any || any.Key != "4|0|0||followers"
            || any.Path(2) != "/search?types=4&races=511&genders=0&nsfw=false&sortby=followers&sortorder=desc&page=2&json=true"
            || QueryFor(ModCategory.Hair, string.Empty, string.Empty, " lost ark&x ", "time_edited")?.Path(1) != "/search?types=4&races=511&genders=0&nsfw=false&sortby=time_edited&sortorder=desc&page=1&basic_text=lost%20ark%26x&json=true"
            || QueryFor(ModCategory.Tattoos, "Male", "Au Ra", string.Empty, string.Empty)?.Path(1) != "/search?types=10&races=64&genders=1&nsfw=false&sortby=followers&sortorder=desc&page=1&json=true"
            || QueryFor(ModCategory.Hair, string.Empty, string.Empty, string.Empty, "views_today&x=1")?.Sort != "followers"
            || QueryFor(ModCatalog.BodyParts, "Male", "Au Ra", string.Empty, "views_today")?.Key != "2,12|64|1||views_today"
            || QueryFor(ModCategory.Skin, string.Empty, string.Empty, string.Empty, string.Empty) is not null
            || QueryFor(ModCatalog.FaceParts, "Female", "Midlander", string.Empty, string.Empty)?.Key != "3|1|2||followers"
            || QueryFor(ModCategory.Chin, string.Empty, string.Empty, string.Empty, string.Empty) is not null
            || QueryFor(ModCategory.Clothing, string.Empty, "Hrothgar", string.Empty, string.Empty)?.Key != "1|256|0||followers"
            || QueryFor(ModCategory.Emotes, string.Empty, string.Empty, string.Empty, string.Empty)?.Key != "15|0|0||followers"
            || QueryFor(ModCategory.Hands, string.Empty, string.Empty, string.Empty, string.Empty) is not null
            || QueryFor(ModCategory.Piercings, string.Empty, string.Empty, string.Empty, string.Empty)?.Key != "1|0|0|piercing|followers"
            || QueryFor(ModCategory.Piercings, string.Empty, string.Empty, " hoop ", string.Empty)?.Text != "piercing hoop"
            || QueryFor(ModCategory.Other, string.Empty, string.Empty, string.Empty, string.Empty) is not null)
            throw new InvalidOperationException("A part's XMA search must ask for its mod types, race bit, gender, text and a known order.");
        if ((1 << OnlineCatalog.Races.Length) - 1 != 511
            || QueryFor(ModCategory.Clothing, "Female", string.Empty, string.Empty, string.Empty, bodyMod: "RUE+") is not { } tagged
            || tagged.Key != "1|0|2||followers|tag:rue"
            || tagged.Path(1) != "/search?types=1&races=511&genders=2&nsfw=false&sortby=followers&sortorder=desc&page=1&tags=rue&json=true"
            || QueryFor(ModCatalog.BodyParts, "Female", string.Empty, string.Empty, string.Empty, bodyMod: "RUE+")?.Key != "2,12|0|2||followers")
            throw new InvalidOperationException("A body mod filter must send its tag on per-body parts only, and any race every race bit.");
        if (QueryFor(ModCatalog.BodyParts, "Female", string.Empty, "rue+", string.Empty, nsfw: true) is not { } signedIn
            || signedIn.Key != "2,12|0|2|rue+|followers|nsfw"
            || signedIn.Path(2) != "/search?types=2%2C12&races=511&genders=2&sortby=followers&sortorder=desc&page=2&basic_text=rue%2B&json=true")
            throw new InvalidOperationException("A signed-in search must ask XMA for SFW and NSFW mods together (no nsfw), under its own key.");
    }
#endif
}
