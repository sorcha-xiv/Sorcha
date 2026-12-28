using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Utility;
using static Sorcha.AppearanceNavigation;
using static Sorcha.StudioTheme;

namespace Sorcha;

// A card's details, in their own panel just left of the inspector (StudioLayout.Details), so the list keeps its full
// height. A click on a card opens it; its close icon, a second click on the same card or a change of part closes it.
// It is as tall as its content within the column, and its body scrolls beyond. It follows the selection, not the page,
// so it stays while the player pages, searches or switches tabs, and a row of Current look opens it beside that page. An
// online card's panel shows the site's pictures, description and tags and its main action, then its installed mod's
// settings; an installed card's its picture, Preview and settings, with the same page parts when the mod came from XIV
// Mod Archive.
internal sealed partial class SorchaWindow
{
    private bool detailsOpen;
    // The body's content height measured on the previous frame; ImGui sizes a child before its content is drawn.
    private float detailsBodyHeight;
    private readonly StableScroll detailsScroll = new();
    // Which selection the panel last showed, so a new one starts scrolled to the top on its first picture.
    private string detailsKey = string.Empty;
    private int detailsPicture;
    // Whether an installed online card's Description fold is open (SorchaWindow.Online.cs); a new selection folds it.
    private bool descriptionOpen;
    // The last frame the panel was drawn; /sorcha test arrival requires it.
    private ulong detailsDrawnFrame;

    // Exactly one of Online and Installed is set.
    private sealed record Selection(string Key, string Title, OnlineEntry? Online, ModChoice? Installed);

    private Selection? CurrentSelection()
    {
        if (selectedSection == LooksSection)
            return null;
        if (selectedOnlineKey.Length > 0 && OnlineEntryByKey(selectedOnlineKey) is { } entry)
            return new($"Online{entry.Mod.Key}", entry.Title, entry, null);
        return selectedModDirectory.Length > 0 && (FindInstalled(selectedModDirectory)
            ?? (UpdatingMod is { } updating && IsSelectedMod(selectedModDirectory, updating.Directory) ? updating : null)) is { } mod
            ? new(mod.Directory, mod.Name, null, mod)
            : null;
    }

    // A card's click: select runs, then the panel opens, or closes when it already showed this card (key, a
    // Selection.Key).
    private void ToggleDetails(string key, Action select)
    {
        var showing = detailsOpen && CurrentSelection()?.Key == key;
        select();
        detailsOpen = !showing;
    }

    // The selection the details panel shows this frame, or null when it is closed or hidden.
    private Selection? ShownDetails()
        => !detailsOpen || closeRequested ? null : CurrentSelection();

    private void DrawDetailsPanel(StudioPanel area, float scale)
    {
        if (ShownDetails() is not { } selection)
            return;
        var padding = PanelPadding;
        var chrome = 2f * padding.Y + HeightOf(ButtonHeight.Row) + ImGui.GetStyle().ItemSpacing.Y;
        var bodyLimit = MathF.Max(ImGui.GetTextLineHeight(), area.Size.Y - chrome);
        // With its scrollbar the body takes the whole column, since content just short of it would get a scrollbar with
        // nothing to scroll. A new selection has not been measured yet, and taking the whole column for that frame
        // flashes full height on every open. So a panel that was on screen keeps its last height for that frame, and a
        // panel that just opened is laid out but not drawn for it, the way ImGui measures a new window (its Hidden flag;
        // style alpha would not hide its pictures, which are drawn with their own color, and off screen it would become
        // a separate OS window, since viewports are on).
        var measured = selection.Key == detailsKey;
        var wasShown = detailsDrawnFrame + 1 >= pluginInterface.UiBuilder.FrameCount;
        var body = detailsScroll.Shown ? bodyLimit
            : measured || wasShown ? Math.Clamp(detailsBodyHeight, ImGui.GetTextLineHeight(), bodyLimit)
            : bodyLimit;
        if (BeginPanel("Sorcha Details##Sorcha", area.Position, new Vector2(area.Size.X, chrome + body)))
        {
            if (!measured && !wasShown)
                ImGuiP.GetCurrentWindow().Hidden = true;
            detailsDrawnFrame = pluginInterface.UiBuilder.FrameCount;
            var rowStart = ImGui.GetCursorPosX();
            // The body (StableScroll) takes the panel's whole content width, so the close icon ends where its buttons end.
            var titleWidth = ImGui.GetContentRegionAvail().X - HeightOf(ButtonHeight.Row) - ImGui.GetStyle().ItemSpacing.X;
            var title = FitText(selection.Title, titleWidth);
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(AccentGoldBright, title);
            if (title != selection.Title && ImGui.IsItemHovered())
                ImGui.SetTooltip(selection.Title);
            ImGui.SameLine(rowStart + titleWidth + ImGui.GetStyle().ItemSpacing.X);
            if (IconButton(FontAwesomeIcon.Times, "Close (Esc)"))
                CloseSelection();

            ImGui.BeginDisabled(RecipeBusy || requestedAction is not null);
            if (detailsScroll.Begin("SorchaDetailsBody"))
            {
                if (selection.Key != detailsKey)
                {
                    ImGui.SetScrollY(0);
                    detailsKey = selection.Key;
                    detailsPicture = 0;
                    descriptionOpen = false;
                }
                // An installed mod being updated is out of Penumbra for a moment, so nothing of it can be changed.
                ImGui.BeginDisabled(!CanEdit || selection.Installed is { } shown && IsUpdating(shown));
                if (selection.Online is { } entry)
                    DrawOnlineDetail(entry, scale);
                else
                    DrawInstalledDetail(selection.Installed!, scale);
                ImGui.EndDisabled();
            }
            detailsBodyHeight = detailsScroll.End(bodyLimit);
            ImGui.EndDisabled();
        }
        EndPanel();
    }

    // An installed card's details: its picture when the mod has one, Preview or Take it off, the mods a recolor needs
    // (SorchaWindow.Requirements.cs), then its settings. A mod that came from XIV Mod Archive (XmaSearch.InstalledFrom)
    // also shows its page's parts as its XMA card does: the page's pictures, the page's link beside Preview, its creator
    // line, its description folded, and its linked and similar mods under the settings. Its page is read when its details
    // open, once a session, as an XMA card's is. Its Preview stays the installed mod's own, since Sorcha knows which XMA
    // card installed a mod only for its own tryouts. A mod without a picture looks for its XIV Mod Archive one
    // (XmaSearch.LookUp, searched in the open part when it lists the mod), with the spinner in its place meanwhile; one
    // whose Website names its XMA page reads that page whether it has a picture or not.
    private void DrawInstalledDetail(ModChoice mod, float scale)
    {
        var own = InstalledPicture(mod);
        var source = xmaSearch.InstalledFrom(mod.XmaId, mod.Name);
        // The lookup can search XMA, which only the player's own browsing may do, never a test (CurrentPartCards).
        var lookingUp = source is null && !IsTestRunning && (own is null || mod.XmaId.Length > 0)
            && xmaSearch.LookUp(mod.XmaId, mod.Name, own is null && MatchesCategory(mod) ? CurrentCategory.Category : ModCategory.None);
        // The page's own card once its page was read (with its creator), else the card the installed mod's picture came from.
        var page = source is null ? null : xmaSearch.Find(source.Mod.Key) ?? source;
        var view = page is null ? null : xmaSearch.DetailsFor(page);
        var ownComing = own is null && (InstalledPictureComing(mod) || lookingUp);
        var (picture, coming, pictures) = page is null ? (own, ownComing, 0) : PagePicture(page, view, own, ownComing);
        if (picture is not null || coming || pictures > 0)
        {
            DrawDetailsPicture(new CardLook(mod.Name, picture, mod.Categories, false, false, string.Empty, null, PictureComing: coming), scale, pictures);
            ImGui.Spacing();
        }
        var label = IsPreviewed(mod) ? "Take it off" : "Preview on your character";
        var working = UpdateProgress(mod) is { } progress ? new Working(TryoutStageText, $"{progress * 100:0}%") : null;
        if (page is null ? PrimaryButton(label, ButtonHeight.Row, working: working)
                : PrimaryButton(label, ButtonHeight.Row, ImGui.GetContentRegionAvail().X - HeightOf(ButtonHeight.Row) - ImGui.GetStyle().ItemSpacing.X, working))
            ToggleInstalled(mod);
        if (page is not null)
        {
            ImGui.SameLine();
            if (IconButton(FontAwesomeIcon.ExternalLinkAlt, $"Open on {page.Mod.Source.Name}"))
                Util.OpenLink(page.Mod.PageUrl);
        }
        DrawRequirement(mod);
        // A card known only by its picture has no creator until its page is read.
        if (page is { Mod.Author.Length: > 0 })
            DrawOnlineByline(page.Mod);
        if (view is not null)
            DrawDescriptionFold(page!, view);
        DrawModDetail(mod, []);
        if (view is not null)
            DrawPageMods(page!, view, scale);
    }

    // The panel's picture: the whole row wide, 16:9 like the cards. With several pictures (pictureCount), arrows on its
    // edges flip through them (detailsPicture, wrapping around) and dots along its bottom show which one is on screen.
    private void DrawDetailsPicture(CardLook look, float scale, int pictureCount = 1)
    {
        var start = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var size = new Vector2(width, width * 9f / 16f);
        var draw = ImGui.GetWindowDrawList();
        DrawCardPicture(draw, look, start, size, scale);
        if (pictureCount > 1)
            DrawPictureControls(draw, start, size, pictureCount, scale);
        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(size);
    }

    private void DrawPictureControls(ImDrawListPtr draw, Vector2 start, Vector2 size, int count, float scale)
    {
        var button = HeightOf(ButtonHeight.Row);
        var inset = StudioSpacing.Inset * scale;
        var middle = start.Y + (size.Y - button) / 2f;
        ImGui.SetCursorScreenPos(new Vector2(start.X + inset, middle));
        if (PictureIconButton(FontAwesomeIcon.ChevronLeft, "Previous picture"))
            detailsPicture = (detailsPicture + count - 1) % count;
        ImGui.SetCursorScreenPos(new Vector2(start.X + size.X - inset - button, middle));
        if (PictureIconButton(FontAwesomeIcon.ChevronRight, "Next picture"))
            detailsPicture = (detailsPicture + 1) % count;

        // The dots' backing stands an inset above the picture's bottom edge, clear of the download bar there.
        var radius = 3f * scale;
        var gap = StudioSpacing.Gap * scale;
        var margin = new Vector2(radius + inset, radius + StudioSpacing.Tight * scale);
        var first = new Vector2(start.X + (size.X - (count - 1) * gap) / 2f, start.Y + size.Y - inset - margin.Y);
        draw.AddRectFilled(first - margin, first + new Vector2((count - 1) * gap, 0f) + margin, ImGui.GetColorU32(PictureBacking), margin.Y);
        for (var index = 0; index < count; index++)
            draw.AddCircleFilled(first + new Vector2(index * gap, 0f), radius,
                ImGui.GetColorU32(index == detailsPicture ? AccentGoldBright : new Vector4(1f, 1f, 1f, 0.6f)));
    }

    private void CloseSelection()
    {
        ClearSelectedMod();
        selectedOnlineKey = string.Empty;
        detailsOpen = false;
    }

    // Opens the mod's own part on the Installed tab, on the page that holds its card, and opens its details. Staying in
    // the same part keeps its search.
    private void OpenModCard(ModChoice mod)
    {
        var place = Locate(mod.Categories);
        if (selectedSection != place.Section || selectedCategory != place.Category)
        {
            (selectedSection, selectedCategory) = place;
            SelectCategory();
        }
        if (ShownPartTab != PartTab.Installed)
            ShowPartTab(PartTab.Installed);
        // Selected before the list fixes its mods, so a tattoo for another body is listed (SorchaWindow.TattooFit.cs).
        if (selectedOnlineKey.Length > 0)
            ClearSelectedMod();
        selectedOnlineKey = string.Empty;
        SelectMod(mod);
        // A mod that arrived since the list fixed its mods is taken in now.
        partCardsView = null;
        var cards = CurrentPartCards().Mods;
        var index = cards
            .TakeWhile(card => card.Installed is not { } shown || !IsSelectedMod(shown.Directory, mod.Directory))
            .Count();
        if (index < cards.Count && partPage != index / CardsPerPage)
        {
            partPage = index / CardsPerPage;
            resetOptionsScroll = true;
        }
        detailsOpen = true;
    }
}
