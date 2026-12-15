using System.Numerics;
using Dalamud.Bindings.ImGui;
using static Sorcha.StudioTheme;

namespace Sorcha;

// One list per part. A Character page (AppearanceSection.GameOptions) holds the game's own options only, as compact
// rows (NativeControls.cs; on Outfit the game's equipment as one row per slot with the worn item's dyes beside it,
// GameItems.cs and Dyes.cs, then Glasses, Glasses.cs). Companions puts a game model picker above the mod list.
// Mod lists have two tabs with the pager at their right, over one search and one paged card
// grid (on a part without tabs, the pager sits at the search's right). XIV Mod Archive's
// listings come first, and installed mods are not mixed into them:
// - XIV Mod Archive, the default at each studio open: pages of XmaSearch.ListPageSize one-click mods laid out over XMA's
//   search pages (XmaSearch), with the body, race and order filters behind the filter icon at the search field's right
//   (DrawOnlineFilters); before them, any listing on disk for the part (only
//   /sorcha test tryout lists one). A mod tried from XMA keeps its card here, with a preview icon. The pager shows a
//   page count only once XMA's last search page was read.
// - Installed: the part's Penumbra mods, CardsPerPage to a page. On Tattoos, only those that fit the body on screen, the
//   others behind a button under the list (SorchaWindow.TattooFit.cs).
// A part XIV Mod Archive has no mod type for shows Installed alone, without tabs. The chosen tab stays for the session, and each tab keeps its page while the other is shown.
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
        Online,
        Installed,
    }

    // XMA is searched only once typing pauses this long, so a word does not cost it one search per letter.
    private static readonly TimeSpan SiteSearchPause = TimeSpan.FromSeconds(0.6);
    private PartTab partTab = PartTab.Online;
    private string partSearch = string.Empty;
    // The search text the site searches use: partSearch once it has stayed unchanged for SiteSearchPause.
    private string siteSearch = string.Empty;
    private long partSearchEdited;
    // Set by a click on a section, part or list tab: the search takes the keyboard on its next draw, so the player can
    // type at once. A part opened any other way (a card from Current appearance) leaves the keyboard alone.
    private bool focusPartSearch;
    private int partPage;
    // The page the other tab was left on, so switching back lands there. ShowPartTab swaps it with partPage; whatever
    // resets the list (a new part, search text) clears both.
    private int otherTabPage;
    // The view the local mods were fixed for, and their identities; a null view fixes them again.
    private PartView? partCardsView;
    private string[] partCardKeys = [];
    // Whether they were fixed after the listings on disk had loaded; until then they follow the library.
    private bool partCardsLoaded;
    // The fixed mods' current cards, and the mod list they were taken from (Penumbra's or the listings'): the list is
    // drawn every frame but rebuilt only when the view or that list changes (rebuilding allocates up to 15 KB a frame).
    private PartCard[] partCardsMods = [];
    private object? partCardsSource;
    // The XIV Mod Archive search of the shown part and filters, and what it was made from.
    private (ModCategory Part, string Body, string Race, string Text, string Sort, bool Nsfw, string BodyMod)? partQueryInputs;
    private XmaSearch.Query? partQuery;
    // The cards of the XIV Mod Archive page on screen, made once per page view (XmaSearch keeps each view).
    private (IReadOnlyList<OnlineEntry> Entries, PartCard[] Cards) xmaPageCards = ([], []);

    // What decides which local mods a tab shows.
    private readonly record struct PartView(int Section, int Category, PartTab Tab, string Search, string Body, string Race, int TattooFit);

    // Exactly one of the two is set. A class, not a struct: the list builds it through LINQ every frame, and .NET compiles
    // generic code separately for each struct type on its first call, which CodeWarmup cannot do ahead. As a struct, the
    // first draw of a part's list compiled about 20 such methods in one frame (about 10 ms); a class shares the code
    // already compiled for every reference type.
    private sealed record PartCard(ModChoice? Installed, OnlineEntry? Online);

    // The tab's pages: its local mods, then XmaPages list pages of the XIV Mod Archive search Xma (null on Installed, or
    // when XMA has no mod type for the part). XmaPages counts the pages laid out plus one while more may follow
    // (XmaSearch.ListPages), so it is 1 while the first is loading or failed; CountKnown once no more can.
    private readonly record struct PartCards(IReadOnlyList<PartCard> Mods, XmaSearch.Query? Xma, int XmaPages, bool CountKnown)
    {
        public int LocalPages => (Mods.Count + CardsPerPage - 1) / CardsPerPage;

        public int PageCount => Math.Max(1, LocalPages + XmaPages);

        // The XMA search page (from 1) that list page shows, or 0 for a page of local mods.
        public int XmaPage(int page) => Xma is not null && page >= LocalPages && page - LocalPages < XmaPages ? page - LocalPages + 1 : 0;

        public PartCard[] Page(int page) => Mods.Skip(page * CardsPerPage).Take(CardsPerPage).ToArray();
    }

    // The tab on screen: the player's, unless the part has no online mods or nothing but them (OnlineOnly).
    private PartTab ShownPartTab => !HasOnlineForPart() ? PartTab.Installed : CurrentCategory.OnlineOnly ? PartTab.Online : partTab;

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
        var tabs = HasOnlineForPart() && !CurrentCategory.OnlineOnly;
        if (tabs)
        {
            DrawPartTabs(ShownPartTab, ImGui.GetContentRegionAvail().X - pagerRoom);
            ImGui.SameLine();
            DrawPartPager();
        }
        var filters = ShownPartTab == PartTab.Online;
        if (focusPartSearch)
        {
            ImGui.SetKeyboardFocusHere();
            focusPartSearch = false;
        }
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X - (filters ? HeightOf(ButtonHeight.Row) + spacing : 0f) - (tabs ? 0f : pagerRoom));
        if (ImGui.InputTextWithHint("##SorchaPartSearch", "Search", ref partSearch, 100))
        {
            partPage = otherTabPage = 0;
            partSearchEdited = System.Diagnostics.Stopwatch.GetTimestamp();
            resetOptionsScroll = true;
        }
        if (siteSearch != partSearch && (partSearch.Length == 0 || System.Diagnostics.Stopwatch.GetElapsedTime(partSearchEdited) >= SiteSearchPause))
            siteSearch = partSearch;
        if (filters)
        {
            ImGui.SameLine();
            if (DrawOnlineFilters(scale))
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
            if (tab == PartTab.Online && online.IsLoading)
                WorkingText("Loading online mods");
            else
                ImGui.TextDisabled(partSearch.Trim().Length > 0 ? "Nothing matches this search."
                : tab == PartTab.Installed && otherBodyTattooCount > 0 ? "No installed tattoos fit this body."
                : tab == PartTab.Installed ? "No installed mods for this part."
                : "No mods for this part yet.");
            DrawOtherBodyTattoos();
            DrawPartListStatus();
            return;
        }

        var cardsStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        if (xmaPage > 0)
            DrawXmaPage(xmaView!, scale);
        else
            DrawPartCards(cards.Page(partPage), scale);
        SlowStep.Report(log, "draw.part-cards", cardsStarted);
        DrawOtherBodyTattoos();
        DrawPartListStatus();
        // The next XMA page's pictures, after the cards on screen asked for theirs (they take OnlineLibrary's fetch slots first), so
        // turning the page shows them at once. XmaSearch reads that page while the player looks at this one.
        if (cards.Xma is { } shown && xmaPage > 0)
            foreach (var entry in xmaSearch.ReadEntries(shown, xmaPage + 1))
                online.Picture(entry);
    }

    private void ShowPartTab(PartTab value)
    {
        if (partTab == value)
            return;
        partTab = value;
        (partPage, otherTabPage) = (otherTabPage, partPage);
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

    // The list's two sources, sharing width; the shown one keeps the selection background, like the part tabs. Where
    // XIV Mod Archive's whole name does not fit its half, the tab reads XMA, with the name in its tooltip.
    private void DrawPartTabs(PartTab tab, float width)
    {
        var half = (width - ImGui.GetStyle().ItemSpacing.X) / 2f;
        var whole = half >= FitWidth("XIV Mod Archive");
        DrawPartTab(PartTab.Online, whole ? "XIV Mod Archive" : "XMA", tab, half);
        if (!whole && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("XIV Mod Archive");
        ImGui.SameLine();
        DrawPartTab(PartTab.Installed, "Installed", tab, half);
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
        if (ShownPartTab != PartTab.Online || xmaSearch.Status is not { Length: > 0 } check)
            return;
        WrappedText(Muted, check);
    }

    // The shown tab's pages: the local mods fixed for the view, in that order, as cards of the mod list's current
    // entries, then the part's XIV Mod Archive search.
    private PartCards CurrentPartCards()
    {
        if (selectedSection < 0)
            return new PartCards([], null, 0, true);
        var tab = ShownPartTab;
        var view = new PartView(selectedSection, selectedCategory, tab, partSearch, onlineBody, onlineRace, tattooFitVersion);
        object source = tab == PartTab.Installed ? preview.Mods : online.Entries;
        var refix = partCardsView != view || !partCardsLoaded;
        if (refix || !ReferenceEquals(source, partCardsSource))
        {
            var fresh = tab == PartTab.Installed ? InstalledPartCards() : OnlineMatches().Select(entry => new PartCard(null, entry)).ToList();
            if (refix)
            {
                partCardsView = view;
                partCardsLoaded = online.HasLoaded;
                partCardKeys = fresh.Select(PartCardKey).ToArray();
            }
            var byKey = fresh.ToDictionary(PartCardKey, StringComparer.Ordinal);
            partCardsMods = partCardKeys.Select(key => byKey.GetValueOrDefault(key)).OfType<PartCard>().ToArray();
            partCardsSource = source;
        }
        // robots.txt closes XMA's /search to automated agents: only the player's own browsing searches it, never a test.
        var query = tab == PartTab.Installed || IsTestRunning ? null : PartQuery();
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
        var matches = preview.Mods.Where(MatchesCategory).Where(MatchesSearch)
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
