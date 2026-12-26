using System.Numerics;
using Dalamud.Bindings.ImGui;
using static Sorcha.StudioTheme;

namespace Sorcha;

// One list per part. A Character page (AppearanceSection.GameOptions) holds the game's own options only, as compact
// rows (NativeControls.cs; on Outfit the game's equipment as one row per slot with the worn item's dyes beside it,
// GameItems.cs and Dyes.cs, then Glasses, Glasses.cs). Companions puts a game model picker above the mod list.
// Mod lists have a tab per source with the pager at their right, over one search and one paged card
// grid (on a part without tabs, the pager sits at the search's right). Each site's
// listings have a tab of their own, and installed mods are not mixed into them:
// - XIV Mod Archive, the default at each studio open: pages of XmaSearch.ListPageSize one-click mods laid out over XMA's
//   search pages (XmaSearch), with the body, race and order filters behind the filter icon at the search field's right
//   (DrawOnlineFilters); before them, any XMA listing on disk for the part (only
//   /sorcha test tryout lists one). A mod tried from XMA keeps its card here, with a preview icon. The pager shows a
//   page count only once XMA's last search page was read.
// - Glamour Dresser: its one-click mods from the published index (GlamourDresserMods), newest first, CardsPerPage to a
//   page, filtered here by the same body, body mod and race filters; its linked cards on screen are checked one at a time.
// - Installed: the part's Penumbra mods, CardsPerPage to a page. On Tattoos, only those that fit the body on screen, the
//   others behind a button under the list (SorchaWindow.TattooFit.cs).
// A site tab shows only on parts the site has mods for (HasXmaForPart, HasGlamourDresserForPart); a part neither has
// shows Installed alone, without tabs. The chosen tab stays for the session, and each tab keeps its page while another
// is shown.
// A card's click opens its details beside the list (SorchaWindow.Selection.cs); its icon installs, previews or takes off.
//
// The list behaves like a light paginated listing and never drifts, so its pages are fixed units: which local mods a
// tab shows is fixed when the part, tab, search or filters change (or a card is opened from elsewhere); a mod that
// arrives meanwhile (an arrival, a finished download) waits for the next change instead of shifting the cards under
// the player. Every card still shows its current state. The pagers stay drawn while the count arrives, so the pager
// never moves. A page is as tall as what it shows, so a sparse XMA page does not end in empty rows. The tabs, search,
// filters and pager sit above the scrolling cards (DrawPartListHeader), so the pager is on screen at any resolution
// and wherever the cards are scrolled to; a new page, filter or search starts the cards at their first row.
internal sealed partial class SorchaWindow
{
    private enum PartTab
    {
        Xma,
        GlamourDresser,
        Installed,
    }

    // The tab strips a part can have, so a frame picks one instead of building it.
    private static readonly PartTab[] AllPartTabs = [PartTab.Xma, PartTab.GlamourDresser, PartTab.Installed];
    private static readonly PartTab[] XmaPartTabs = [PartTab.Xma, PartTab.Installed];
    private static readonly PartTab[] GlamourDresserPartTabs = [PartTab.GlamourDresser, PartTab.Installed];

    // XMA is searched only once typing pauses this long, so a word does not cost it one search per letter.
    private static readonly TimeSpan SiteSearchPause = TimeSpan.FromSeconds(0.6);
    private PartTab partTab = PartTab.Xma;
    private string partSearch = string.Empty;
    // The search text the site searches use: partSearch once it has stayed unchanged for SiteSearchPause.
    private string siteSearch = string.Empty;
    private long partSearchEdited;
    // Set by a click on a section, part or list tab: the search takes the keyboard on its next draw, so the player can
    // type at once. A part opened any other way (a row of Current look) leaves the keyboard alone.
    private bool focusPartSearch;
    // The shown tab's page.
    private int partPage;
    // The page each tab was left on, by PartTab, so switching back lands there (ShowPartTab); whatever resets the list (a
    // new part, search text) clears them all (ResetPartPages).
    private readonly int[] tabPages = new int[AllPartTabs.Length];
    // The view the local mods were fixed for, and their identities; a null view fixes them again.
    private PartView? partCardsView;
    private string[] partCardKeys = [];
    // Whether they were fixed after the listings on disk had loaded; until then they follow the library.
    private bool partCardsLoaded;
    // The fixed mods' current cards, and the mod list they were taken from (Penumbra's or the listings'): the list is
    // drawn every frame but rebuilt only when the view or that list changes (rebuilding allocates up to 15 KB a frame).
    private PartCard[] partCardsMods = [];
    private object? partCardsSource;
    // What else the cards were made with: Glamour Dresser's link reads (GlamourDresserMods.Chosen), or UpdatingMod.
    private object? partCardsChosen;
    // The XIV Mod Archive search of the shown part and filters, and what it was made from.
    private (ModCategory Part, string Body, string Race, string Text, string Sort, bool Nsfw, string BodyMod)? partQueryInputs;
    private XmaSearch.Query? partQuery;
    // The cards of the XIV Mod Archive page on screen, made once per page view (XmaSearch keeps each view).
    private (IReadOnlyList<OnlineEntry> Entries, PartCard[] Cards) xmaPageCards = ([], []);

    // What decides which local mods a tab shows.
    private readonly record struct PartView(int Section, int Category, PartTab Tab, string Search, string Body, string Race, string BodyMod, int TattooFit);

    // Exactly one of the two is set. A class, not a struct: the list builds it through LINQ every frame, and .NET compiles
    // generic code separately for each struct type on its first call, which CodeWarmup cannot do ahead. As a struct, the
    // first draw of a part's list compiled about 20 such methods in one frame (about 10 ms); a class shares the code
    // already compiled for every reference type.
    private sealed record PartCard(ModChoice? Installed, OnlineEntry? Online);

    // The tab's pages: its local mods, then XmaPages list pages of the XIV Mod Archive search Xma (null on the other tabs,
    // or when XMA has no mod type for the part). XmaPages counts the pages laid out plus one while more may follow
    // (XmaSearch.ListPages), so it is 1 while the first is loading or failed; CountKnown once no more can.
    private readonly record struct PartCards(IReadOnlyList<PartCard> Mods, XmaSearch.Query? Xma, int XmaPages, bool CountKnown)
    {
        public int LocalPages => (Mods.Count + CardsPerPage - 1) / CardsPerPage;

        public int PageCount => Math.Max(1, LocalPages + XmaPages);

        // The XMA search page (from 1) that list page shows, or 0 for a page of local mods.
        public int XmaPage(int page) => Xma is not null && page >= LocalPages && page - LocalPages < XmaPages ? page - LocalPages + 1 : 0;

        public PartCard[] Page(int page) => Mods.Skip(page * CardsPerPage).Take(CardsPerPage).ToArray();
    }

    // The tab on screen: the player's, unless the part has no such tab, or nothing but XIV Mod Archive's (OnlineOnly). A
    // site tab the part lacks gives way to the other site's, then to Installed.
    private PartTab ShownPartTab
    {
        get
        {
            var xma = HasXmaForPart();
            var glamourDresserTab = HasGlamourDresserForPart();
            if (CurrentCategory.OnlineOnly && xma)
                return PartTab.Xma;
            return partTab switch
            {
                PartTab.Installed => PartTab.Installed,
                PartTab.GlamourDresser when glamourDresserTab => PartTab.GlamourDresser,
                _ when xma => PartTab.Xma,
                _ when glamourDresserTab => PartTab.GlamourDresser,
                _ => PartTab.Installed,
            };
        }
    }

    // The tabs over the part's list; empty when it shows one list alone.
    private PartTab[] PartTabs()
    {
        if (selectedSection < 0 || CurrentCategory.OnlineOnly)
            return [];
        var xma = HasXmaForPart();
        var glamourDresserTab = HasGlamourDresserForPart();
        return xma && glamourDresserTab ? AllPartTabs : xma ? XmaPartTabs : glamourDresserTab ? GlamourDresserPartTabs : [];
    }

    // What the header worked out this frame for the cards under it.
    private readonly record struct PartListPage(PartCards Cards, int XmaPage, XmaSearch.PageView? XmaView);

    // The tabs, search, filters and pager, drawn above the scrolling cards (DrawInspector) so they never scroll out of
    // sight (on smaller screens every page change would need a scroll back up to the pager).
    // Null on a Character page, whose rows all scroll.
    private PartListPage? DrawPartListHeader(float scale)
    {
        if (ShowsGameOptions)
        {
            focusPartSearch = false;
            return null;
        }

        ImGui.BeginDisabled(!CanEdit);
        if (CompanionPart != ModCategory.None)
            DrawCompanionPicker(scale);
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        // The pager shares the first row, so it takes no row of its own: the tabs' row, else the search's.
        var before = CurrentPartCards();
        var pagerRoom = PagerWidth(PagerLabel(Math.Clamp(partPage, 0, before.PageCount - 1), before.PageCount, before.CountKnown)) + spacing;
        var partTabs = PartTabs();
        var tabs = partTabs.Length > 0;
        if (tabs)
        {
            DrawPartTabs(partTabs, ShownPartTab, ImGui.GetContentRegionAvail().X - pagerRoom);
            ImGui.SameLine();
            DrawPartPager();
        }
        var shownTab = ShownPartTab;
        if (shownTab == PartTab.GlamourDresser)
            glamourDresser.Load();
        // Glamour Dresser's list has no order to choose, so a companion part, which takes no body or race filter, has
        // nothing behind the icon there.
        var filters = shownTab == PartTab.Xma || shownTab == PartTab.GlamourDresser && (CurrentCategory.Category & ModCatalog.Companions) == 0;
        if (focusPartSearch)
        {
            ImGui.SetKeyboardFocusHere();
            focusPartSearch = false;
        }
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X - (filters ? HeightOf(ButtonHeight.Row) + spacing : 0f) - (tabs ? 0f : pagerRoom));
        if (ImGui.InputTextWithHint("##SorchaPartSearch", "Search", ref partSearch, 100))
        {
            ResetPartPages();
            partSearchEdited = System.Diagnostics.Stopwatch.GetTimestamp();
            resetOptionsScroll = true;
        }
        if (siteSearch != partSearch && (partSearch.Length == 0 || System.Diagnostics.Stopwatch.GetElapsedTime(partSearchEdited) >= SiteSearchPause))
            siteSearch = partSearch;
        if (filters)
        {
            ImGui.SameLine();
            if (DrawOnlineFilters(scale, withSort: shownTab == PartTab.Xma))
            {
                partPage = 0;
                resetOptionsScroll = true;
            }
        }

        if (!tabs)
        {
            ImGui.SameLine();
            DrawPartPager();
        }
        ImGui.EndDisabled();

        // Again, since a tab, the search or a filter may have changed the list this frame.
        var cards = CurrentPartCards();
        partPage = Math.Clamp(partPage, 0, cards.PageCount - 1);
        var xmaPage = cards.XmaPage(partPage);
        // The XMA page on screen, or page 1 while local mods are shown, so its page count is known before the player
        // pages there.
        var xmaView = cards.Xma is not { } query ? null
            : closeRequested ? new XmaSearch.PageView(true, [], string.Empty)
            : xmaSearch.View(query, Math.Max(1, xmaPage), xmaPage > 0);
        return new PartListPage(cards, xmaPage, xmaView);
    }

    // The scrolling part under DrawPartListHeader: the page's cards, or a Character page's rows when header is null.
    private void DrawPartList(PartListPage? header, float scale)
    {
        if (header is not { } page)
        {
            DrawNativeControls(scale);
            DrawGameItems(scale);
            DrawGlasses(scale);
            return;
        }

        var (cards, xmaPage, xmaView) = page;
        var tab = ShownPartTab;
        if (cards.Mods.Count == 0 && cards.XmaPages == 0)
        {
            if (tab == PartTab.GlamourDresser && (glamourDresser.IsLoading || online.IsLoading))
                WorkingText("Loading Glamour Dresser");
            else if (tab == PartTab.Xma && online.IsLoading)
                WorkingText("Loading online mods");
            else if (tab == PartTab.GlamourDresser && glamourDresser.Problem is { Length: > 0 } problem)
            {
                WrappedText(Muted, problem);
                if (SecondaryButton("Try again##GlamourDresser", ButtonHeight.Row, FitWidth("Try again")))
                    glamourDresser.Retry();
            }
            else
                ImGui.TextDisabled(partSearch.Trim().Length > 0 ? "Nothing matches this search."
                : tab == PartTab.Installed && otherBodyTattooCount > 0 ? "No installed tattoos fit this body."
                : tab == PartTab.Installed ? "No installed mods for this part."
                : "No mods for this part yet.");
            DrawOtherBodyTattoos();
            if (tab != PartTab.GlamourDresser)
                DrawPartListStatus();
            return;
        }

        var cardsStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        var pageCards = xmaPage > 0 ? null : cards.Page(partPage);
        if (pageCards is null)
            DrawXmaPage(xmaView!, scale);
        else
            DrawPartCards(pageCards, scale);
        SlowStep.Report(log, "draw.part-cards", cardsStarted);
        DrawOtherBodyTattoos();
        DrawPartListStatus();
        // The next page's pictures, after the cards on screen asked for theirs (they take OnlineLibrary's fetch slots
        // first), so turning the page shows them at once. XmaSearch reads XMA's next page while the player looks at this
        // one; Glamour Dresser's next page is in its listing already.
        if (cards.Xma is { } shown && xmaPage > 0)
            foreach (var entry in xmaSearch.ReadEntries(shown, xmaPage + 1))
                online.Picture(entry);
        if (tab == PartTab.GlamourDresser && pageCards is not null)
        {
            glamourDresser.Check(pageCards.Select(card => card.Online!));
            foreach (var card in cards.Page(partPage + 1))
                online.Picture(card.Online!);
        }
    }

    private void ShowPartTab(PartTab value)
    {
        var shown = ShownPartTab;
        tabPages[(int)shown] = partPage;
        partTab = value;
        partPage = tabPages[(int)ShownPartTab];
    }

    private void ResetPartPages()
    {
        partPage = 0;
        Array.Clear(tabPages);
    }

    // Always drawn, "1 / 1" on an empty list, so the tabs or the search beside it keep their width. It reads the list
    // itself, after the tabs on its row, so a tab chosen this frame pages the new tab's list.
    private void DrawPartPager()
    {
        var cards = CurrentPartCards();
        partPage = Math.Clamp(partPage, 0, cards.PageCount - 1);
        var shown = partPage;
        DrawPagination(ref partPage, cards.PageCount, "PartPages", always: true, countKnown: cards.CountKnown);
        // Nothing above the cards moves, so a new page can start at its first row.
        if (partPage != shown)
            resetOptionsScroll = true;
    }

    // The list's sources, sharing width; the shown one keeps the selection background, like the part tabs. Where a site's
    // whole name does not fit its share, the site tabs read XMA and GD, with the name in their tooltip.
    private void DrawPartTabs(PartTab[] tabs, PartTab shown, float width)
    {
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var share = (width - spacing * (tabs.Length - 1)) / tabs.Length;
        var whole = share >= FitWidth("XIV Mod Archive", "Glamour Dresser");
        for (var index = 0; index < tabs.Length; index++)
        {
            if (index > 0)
                ImGui.SameLine();
            var (name, initials) = tabs[index] switch
            {
                PartTab.Xma => ("XIV Mod Archive", "XMA"),
                PartTab.GlamourDresser => ("Glamour Dresser", "GD"),
                _ => ("Installed", "Installed"),
            };
            DrawPartTab(tabs[index], whole ? name : initials, shown, share);
            if (!whole && name != initials && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(name);
        }
    }

    private void DrawPartTab(PartTab value, string label, PartTab shown, float width)
    {
        // ### keeps the id when the label is shortened.
        if (NavigationButton($"{label}###PartTab{value}", width, ButtonHeight.Row, shown == value, new Vector2(0.5f)) && partTab != value)
        {
            ShowPartTab(value);
            resetOptionsScroll = true;
            focusPartSearch = true;
        }
    }

    private void DrawPartCards(IReadOnlyList<PartCard> cards, float scale)
        => DrawCardGrid(cards, scale, DrawPartCard, ClickPartCard);

    private void DrawXmaPage(XmaSearch.PageView view, float scale)
    {
        if (view.Loading)
        {
            DrawCardGrid(Enumerable.Range(0, XmaSearch.ListPageSize).ToArray(), scale, DrawPlaceholderCard, _ => { });
            return;
        }
        // The placeholders' shared wait, so the next page's spinners wait WorkingDelaySeconds again.
        ClearPictureWait();
        if (view.Problem.Length > 0 || view.Entries.Count == 0)
        {
            WrappedText(Muted, view.Problem.Length > 0 ? view.Problem : XmaSearch.NoMatches);
            if (view.CanRetry && SecondaryButton("Try again##XmaPage", ButtonHeight.Row, FitWidth("Try again")))
                xmaSearch.Retry();
            return;
        }
        // Mods hosted elsewhere, shown only where no one-click mod was found, so a search never ends on an empty page.
        // Their cards' external-link icon opens their page on XMA.
        if (view.Elsewhere)
            WrappedText(Muted, "None of these install in one click. Each opens on XIV Mod Archive.");
        if (!ReferenceEquals(xmaPageCards.Entries, view.Entries))
            xmaPageCards = (view.Entries, view.Entries.Select(entry => new PartCard(null, entry)).ToArray());
        DrawPartCards(xmaPageCards.Cards, scale);
    }

    // A card's frame while its page loads, the size of a card: its picture frame's loading spinner, no text, no click.
    // The placeholders push no ID, so they share one wait and their spinners fade in together.
    private static bool DrawPlaceholderCard(int index, float width, float imageHeight, float scale)
    {
        var size = new Vector2(width, CardHeight(imageHeight, scale));
        var start = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        var pictureSize = new Vector2(width, imageHeight);
        draw.AddRectFilled(start, start + pictureSize, ImGui.GetColorU32(Surface), CardPictureRounding * scale);
        DrawPictureSpinner(draw, start, pictureSize, scale);
        ImGui.Dummy(size);
        return false;
    }

    // Below the list, so a line that comes and goes never moves the cards. Only a line that asks the player to act
    // belongs here; background work shows nothing.
    private void DrawPartListStatus()
    {
        var status = ShownPartTab switch
        {
            PartTab.Xma => xmaSearch.Status,
            // The listing from an earlier download still shows.
            PartTab.GlamourDresser => glamourDresser.Problem,
            _ => null,
        };
        if (status is { Length: > 0 })
            WrappedText(Muted, status);
    }

    // The shown tab's pages: the local mods fixed for the view, in that order, as cards of the mod list's current
    // entries, then on XIV Mod Archive's tab the part's search.
    private PartCards CurrentPartCards()
    {
        if (selectedSection < 0)
            return new PartCards([], null, 0, true);
        var tab = ShownPartTab;
        var view = new PartView(selectedSection, selectedCategory, tab, partSearch, onlineBody, onlineRace, onlineBodyMod, tattooFitVersion);
        object source = tab == PartTab.Installed ? preview.Mods : online.Entries;
        object? chosen = tab == PartTab.GlamourDresser ? glamourDresser.Chosen : tab == PartTab.Installed ? UpdatingMod : null;
        var refix = partCardsView != view || !partCardsLoaded;
        if (refix || !ReferenceEquals(source, partCardsSource) || !ReferenceEquals(chosen, partCardsChosen))
        {
            var fresh = tab == PartTab.Installed ? InstalledPartCards()
                : OnlineMatches(tab == PartTab.GlamourDresser).Select(entry => new PartCard(null, entry)).ToList();
            if (refix)
            {
                partCardsView = view;
                // Glamour Dresser's mods are complete once its index is downloaded and listed, which happens while the
                // tab is already on screen the first time.
                partCardsLoaded = online.HasLoaded && (tab != PartTab.GlamourDresser || !glamourDresser.IsLoading && !online.IsLoading);
                partCardKeys = fresh.Select(PartCardKey).ToArray();
            }
            var byKey = fresh.ToDictionary(PartCardKey, StringComparer.Ordinal);
            partCardsMods = partCardKeys.Select(key => byKey.GetValueOrDefault(key)).OfType<PartCard>().ToArray();
            partCardsSource = source;
            partCardsChosen = chosen;
        }
        // robots.txt closes XMA's /search to automated agents: only the player's own browsing searches it, never a test.
        var query = tab != PartTab.Xma || IsTestRunning ? null : PartQuery();
        if (query is null)
            return new PartCards(partCardsMods, null, 0, true);
        var (known, more) = xmaSearch.ListPages(query);
        return new PartCards(partCardsMods, query, known + (more ? 1 : 0), !more);
    }

    private XmaSearch.Query? PartQuery()
    {
        var inputs = (CurrentCategory.Category, onlineBody, onlineRace, siteSearch, onlineSort, Nsfw: xma.Account.IncludesNsfw, onlineBodyMod);
        if (partQueryInputs != inputs)
        {
            partQueryInputs = inputs;
            partQuery = XmaSearch.QueryFor(inputs.Category, inputs.onlineBody, inputs.onlineRace, CompanionQuery(inputs.siteSearch), inputs.onlineSort, inputs.Nsfw, inputs.onlineBodyMod);
        }
        return partQuery;
    }

    private static string PartCardKey(PartCard card)
        => card.Installed is { } mod ? $"installed:{mod.Directory}" : $"online:{card.Online!.Mod.Key}";

    private List<PartCard> InstalledPartCards()
    {
        var mods = UpdatingMod is { } updating && FindInstalled(updating.Directory) is null ? preview.Mods.Append(updating) : preview.Mods;
        var matches = mods.Where(MatchesCategory).Where(MatchesSearch)
            .Where(mod => companionFilter is null || mod.Companions.Contains(companionFilter)).ToList();
        otherBodyTattooCount = matches.Count(IsOtherBodyTattoo);
        return matches.Where(mod => !HidesTattoo(mod)).Select(mod => new PartCard(mod, null)).ToList();
    }

    private bool DrawPartCard(PartCard card, float width, float imageHeight, float scale)
        => card.Installed is { } mod ? DrawModCard(mod, width, imageHeight, scale) : DrawOnlineCard(card.Online!, width, imageHeight, scale);

    private void ClickPartCard(PartCard card)
    {
        if (card.Online is { } entry)
        {
            SelectOnline(entry);
            return;
        }
        var mod = card.Installed!;
        ToggleDetails(mod.Directory, () =>
        {
            selectedOnlineKey = string.Empty;
            SelectMod(mod);
        });
    }
}
