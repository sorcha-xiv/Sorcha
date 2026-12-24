using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using static Sorcha.AppearanceNavigation;
using static Sorcha.StudioTheme;

namespace Sorcha;

// Draws the studio panels: onboarding, navigation, and the inspector's frame with its footer row.
internal sealed partial class SorchaWindow
{
    // The navigation panel's content height on the previous frame; 0 until it has been drawn once.
    private float navigationHeight;
    // The inspector's list, under the part's tabs.
    private readonly StableScroll optionsScroll = new();

    // The use notice until the player accepts it (SorchaWindow.UseNotice.cs), then one step per required plugin that is
    // not loaded (missing, from SorchaWindow.MissingPlugin), then, when Chat 2 runs, a last step while it does not show in
    // GPose or would hide with the studio's HUD (ChatTwoHudCheck), which the player may skip with Open without chat.
    private void DrawOnboarding(
        Vector2 workPosition,
        Vector2 workSize,
        float scale,
        (RequiredPlugin Plugin, int Step, bool Installed)? missing)
    {
        var margin = 32f * scale;
        var size = new Vector2(
            MathF.Min(560f * scale, workSize.X - margin),
            MathF.Min(480f * scale, workSize.Y - margin));
        var position = workPosition + (workSize - size) / 2f;

        DrawOnboardingBackdrop(workPosition, workSize);
        if (BeginPanel("Sorcha Onboarding##Sorcha", position, size))
        {
            ImGui.TextColored(AccentGoldBright, "SORCHA");
            if (NeedsUseNotice)
                DrawUseNotice();
            else
                DrawOnboardingStep(scale, missing);
            // The close row sits on the card's bottom padding under a divider; the cursor stands ItemSpacing below the
            // item above, where the divider starts.
            var closeRow = PanelDividerHeight() + HeightOf(ButtonHeight.Row) + ImGui.GetStyle().WindowPadding.Y;
            ImGui.SetCursorPosY(MathF.Max(ImGui.GetCursorPosY(), ImGui.GetWindowHeight() - closeRow + ImGui.GetStyle().ItemSpacing.Y));
            PanelDivider();
            if (SecondaryButton("Close Sorcha", ButtonHeight.Row))
                Close();
        }
        EndPanel();
    }

    private void DrawOnboardingStep(float scale, (RequiredPlugin Plugin, int Step, bool Installed)? missing)
    {
        var steps = RequiredPlugins.Length + (UsesChatTwo ? 1 : 0);
        var step = missing?.Step ?? steps;
        ImGui.TextColored(AccentGold, $"ONBOARDING  {step:00} / {steps:00}");
        ImGui.Spacing();
        ImGui.PushStyleColor(ImGuiCol.PlotHistogram, AccentGold);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, new Vector4(AccentGold.X, AccentGold.Y, AccentGold.Z, 0.18f));
        ImGui.ProgressBar(step / (float)steps, new Vector2(-1, 3f * scale), string.Empty);
        ImGui.PopStyleColor(2);
        PanelDivider();

        if (missing is { } needed)
        {
            DrawDependencyStep(needed.Plugin, needed.Installed);
            return;
        }

        if (chatTwoHudCheck.Outcome == ChatTwoHudCheck.Result.HidesWithHud)
        {
            DrawChatTwoHudStep();
        }
        else
        {
            ImGui.Text("Connecting Chat 2");
            ImGui.Spacing();
            ImGui.TextWrapped("Sorcha keeps Chat 2 visible inside GPose without changing its saved configuration.");
            ImGui.Spacing();
            WrappedText(Warning, chatTwo.Status);
            ImGui.Spacing();
            if (PrimaryButton("Retry Chat 2", ButtonHeight.Action))
                chatTwo.Retry();
        }
        // Chat 2 is optional, so its card never keeps the studio closed.
        ImGui.Spacing();
        if (SecondaryButton("Open without chat", ButtonHeight.Row))
            DeclineChatTwo();
    }

    // The left column: the sections, with how many of the look's mods each holds, then the pages without parts. The panel
    // is only as tall as its content, measured the frame before, so the stage stays visible under it; room is the most it
    // may take.
    private void DrawCategories(Vector2 position, Vector2 room, float scale)
    {
        var padding = PanelPadding;
        var size = new Vector2(room.X, navigationHeight > 0f ? MathF.Min(navigationHeight, room.Y) : room.Y);
        if (BeginPanel("Sorcha Categories##Sorcha", position, size))
        {
            var titleTop = ImGui.GetCursorPos();
            ImGui.TextColored(AccentGoldBright, "S O R C H A");
            var afterTitle = ImGui.GetCursorPos();
            // The report and account icons sit at the title's right edge, centered on its line, which keeps its height.
            var iconSize = HeightOf(ButtonHeight.Row);
            var iconTop = titleTop.Y + (ImGui.GetTextLineHeight() - iconSize) / 2f;
            ImGui.SetCursorPos(new Vector2(ImGui.GetContentRegionMax().X - 2f * iconSize, iconTop));
            DrawReportButton(scale);
            ImGui.SetCursorPos(new Vector2(ImGui.GetContentRegionMax().X - iconSize, iconTop));
            DrawXmaAccount(scale);
            ImGui.SetCursorPos(afterTitle);
            PanelDivider();
            var stack = CurrentStackNow();
            for (var index = 0; index < AppearanceSections.Length; index++)
            {
                var section = AppearanceSections[index];
                // The mod sections, then the pages about the whole character: Character, Current look and Saved looks.
                if (section.GameOptions)
                    PanelDivider();
                ImGui.PushID(index);
                if (SectionButton(section.Icon, section.Name, "##Section", selectedSection == index, scale, stack.SectionCounts[index]) && selectedSection != index)
                {
                    selectedSection = index;
                    selectedCategory = 0;
                    SelectCategory();
                    focusPartSearch = true;
                }
                ImGui.PopID();
            }

            var onCurrentLook = selectedSection == CurrentLookSection;
            if (SectionButton(FontAwesomeIcon.LayerGroup, "Current look", "##CurrentLook", onCurrentLook, scale, stack.Count, HasLookToKeep) && !onCurrentLook)
                OpenCurrentLook();

            if (SectionButton(FontAwesomeIcon.Bookmark, "Saved looks", "##Looks", selectedSection == LooksSection, scale))
            {
                LeaveCompanion();
                selectedSection = LooksSection;
                resetOptionsScroll = true;
                optionsScroll.Forget();
            }

            navigationHeight = ImGui.GetCursorPosY() - ImGui.GetStyle().ItemSpacing.Y + padding.Y;
        }
        EndPanel();
    }

    // id: the button's "##" id, a constant, so the navigation builds no string per frame. count: how many of the look's
    // mods it holds, at the right end, or null for none. unsaved: a gold dot after the label.
    private static bool SectionButton(FontAwesomeIcon icon, string label, string id, bool selected, float scale, string? count = null, bool unsaved = false)
    {
        var start = ImGui.GetCursorScreenPos();
        var size = new Vector2(ImGui.GetContentRegionAvail().X, HeightOf(ButtonHeight.Action));
        var pressed = NavigationButton(id, size.X, ButtonHeight.Action, selected, new Vector2(0f, 0.5f));
        var draw = ImGui.GetWindowDrawList();
        var color = ImGui.GetColorU32(selected ? AccentGoldBright : Muted);
        var columns = IconColumns.Current();
        var textY = (size.Y - ImGui.GetFontSize()) / 2f;
        DrawIconCentered(draw, icon, start + new Vector2(columns.IconCenter, size.Y / 2f), color);
        draw.AddText(start + new Vector2(columns.Name, textY), ImGui.GetColorU32(ImGuiCol.Text), label);
        if (count is not null)
            draw.AddText(start + new Vector2(size.X - columns.Inset - ImGui.CalcTextSize(count).X, textY), ImGui.GetColorU32(Muted), count);
        if (unsaved)
            DrawUnsavedDot(start + new Vector2(columns.Name + ImGui.CalcTextSize(label).X, size.Y / 2f));
        if (selected)
        {
            var inset = StudioSpacing.Inset * scale;
            draw.AddRectFilled(start + new Vector2(0, inset), start + new Vector2(3f * scale, size.Y - inset), color, scale);
        }
        return pressed;
    }

    // The section's part tabs side by side.
    private float CategoryTabsWidth()
    {
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var width = -spacing;
        foreach (var category in AppearanceSections[selectedSection].Children)
            width += FitWidth(category.Name) + spacing;
        return width;
    }

    // The section's parts as tabs on one row, or as a dropdown of the given width when combo is set: the tabs never wrap
    // to a second row.
    private void DrawCategoryTabs(bool combo, float width)
    {
        var categories = AppearanceSections[selectedSection].Children;
        if (combo)
        {
            ImGui.SetNextItemWidth(width);
            if (ImGui.BeginCombo("##AppearanceCategory", CurrentCategory.Name))
            {
                CloseOnEscape();
                for (var index = 0; index < categories.Length; index++)
                    if (ImGui.Selectable(categories[index].Name, selectedCategory == index))
                    {
                        selectedCategory = index;
                        SelectCategory();
                        focusPartSearch = true;
                    }
                ImGui.EndCombo();
            }
            return;
        }
        for (var index = 0; index < categories.Length; index++)
        {
            if (index > 0)
                ImGui.SameLine();
            ImGui.PushID(index);
            var pressed = NavigationButton(categories[index].Name, FitWidth(categories[index].Name), ButtonHeight.Row, selectedCategory == index, new Vector2(0.5f));
            ImGui.PopID();
            if (!pressed)
                continue;
            selectedCategory = index;
            SelectCategory();
            focusPartSearch = true;
        }
    }

    // The space around the inspector's two dividers: smaller than a panel's padding, so the list keeps the height of a
    // full page of cards on a common screen.
    private const float InspectorDividerSpace = StudioSpacing.Gap;

    // The footer row's height under the list: a divider, then one Action button.
    private static float FooterHeight => PanelDividerHeight(InspectorDividerSpace) + HeightOf(ButtonHeight.Action);

    // The header, the list, then the footer row (SorchaWindow.LookEditing.cs) at the panel's bottom under a divider, in
    // one panel so no panel padding or gap separates the list from its actions.
    private void DrawInspector(Vector2 position, Vector2 size, float scale)
    {
        if (BeginPanel("Sorcha Inspector##Sorcha", position, size))
        {
            DrawInspectorHeader(scale);
            ImGui.BeginDisabled(RecipeBusy || requestedAction is not null || closeRequested);
            PanelDivider(InspectorDividerSpace);
            // Above the list, not inside it: a failure must be seen wherever the list is scrolled to (a mod previewed
            // from the second row of a long page failed out of sight). Busy states show on the footer buttons (Keep this
            // look and Exit turn into the working mark), not here.
            if (!closeRequested && FailedActionStatus is { } failure)
            {
                WrappedText(Warning, failure);
                DrawCollectionOffer();
                ImGui.Spacing();
            }
            // A card's details open in their own panel beside this one (SorchaWindow.Selection.cs), so the list keeps the
            // whole height. A part's tabs, search, filters and pager stay above the scrolling list.
            var partList = OnPart ? DrawPartListHeader(scale) : null;
            audit.Lap("list-header");
            // Its cards' pictures follow its width, so its scrollbar is decided by optionsScroll (StableScroll).
            if (optionsScroll.Begin("SorchaOptions", FooterHeight))
            {
                if (resetOptionsScroll)
                {
                    ImGui.SetScrollY(0);
                    resetOptionsScroll = false;
                }
                if (!glamourer.IsReady) ImGui.TextWrapped(glamourer.Status);
                if (!preview.IsReady) ImGui.TextWrapped(preview.Status);
                if (selectedSection == LooksSection)
                    DrawSavedLooks();
                else
                {
                    ImGui.BeginDisabled(!CanEdit);
                    if (OnPart)
                        DrawPartList(partList, scale);
                    else
                        DrawCurrentLook(scale);
                    ImGui.EndDisabled();
                }
            }
            optionsScroll.End();
            audit.Lap("list");
            ImGui.EndDisabled();
            PanelDivider(InspectorDividerSpace);
            DrawFooter();
        }
        EndPanel();
    }

    // One row: the part's tabs when they fit beside the icons, else the section's name (as for a section of one part and
    // the pages without parts) with the tabs on their own row under it; then the view's icons at the right, the same on
    // every page: hide the panels for screenshots (SorchaWindow.HiddenPanels.cs), the outfit (SorchaWindow.BareBody.cs), and reset the
    // view: the camera has no panel of its own, since the mouse moves it on the stage (SorchaWindow.Stage.cs); that
    // icon's tooltip says how. The navigation already highlights the section, so tabs in the header need no title. On a
    // short window the tabs are a dropdown in the header row.
    private void DrawInspectorHeader(float scale)
    {
        var top = ImGui.GetCursorPos();
        var size = HeightOf(ButtonHeight.Row);
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var iconsLeft = top.X + ImGui.GetContentRegionAvail().X - 3f * size - 2f * spacing;
        var room = iconsLeft - top.X - spacing;
        var parts = OnPart && AppearanceSections[selectedSection].Children.Length > 1;
        // About a 720 px tall screen at this UI scale.
        var shortWindow = ImGui.GetWindowHeight() < 700f * scale;
        var tabsWidth = parts ? CategoryTabsWidth() : 0f;
        var tabsHere = parts && (shortWindow || tabsWidth <= room);
        if (tabsHere)
        {
            ImGui.BeginDisabled(RecipeBusy || requestedAction is not null || closeRequested);
            DrawCategoryTabs(shortWindow, room);
            ImGui.EndDisabled();
        }
        else
        {
            ImGui.AlignTextToFramePadding();
            if (selectedSection == CurrentLookSection)
                DrawCurrentTitle(room);
            else
                ImGui.TextUnformatted(selectedSection == LooksSection ? "Saved looks" : AppearanceSections[selectedSection].Name);
        }
        ImGui.SameLine();
        ImGui.SetCursorPos(new Vector2(iconsLeft, top.Y));
        ImGui.BeginDisabled(!brio.IsActive || closeRequested);
        if (IconButton(FontAwesomeIcon.Camera, "Hide panels for screenshots (Ctrl+H)"))
            HidePanels();
        ImGui.SameLine();
        DrawOutfitToggle();
        ImGui.SameLine();
        if (IconButton(FontAwesomeIcon.Undo, "Reset the view"))
            ResetView();
        ImGui.EndDisabled();
        if (parts && !tabsHere)
        {
            ImGui.BeginDisabled(RecipeBusy || requestedAction is not null || closeRequested);
            DrawCategoryTabs(tabsWidth > ImGui.GetContentRegionAvail().X, FillWidth);
            ImGui.EndDisabled();
        }
    }

    // The part's own framing and camera height (full body on the pages without parts), with the character turned to face
    // the camera again.
    private void ResetView()
    {
        if (!brio.FaceCamera())
        {
            SetAction(brio.Status, false);
            return;
        }
        brio.Frame(OnPart ? CurrentCategory.CameraFrame : CameraFrame.FullBody, level: true);
    }

    // Chat 2 hides with the game's HUD, which the studio hides. The HUD is visible while this card shows (the check put it
    // back), so Chat 2's settings window can draw; Retry runs the check again.
    private void DrawChatTwoHudStep()
    {
        ImGui.Text("Keep your chat in the studio");
        ImGui.Spacing();
        ImGui.TextWrapped("Chat 2 hides with the game's HUD, and the studio hides the HUD.");
        ImGui.Spacing();
        ImGui.TextWrapped("In Chat 2's settings, under Display, turn off \"Hide when game UI is hidden\" and save. Then press Retry.");
        ImGui.Spacing();
        if (PrimaryButton("Open Chat 2 settings", ButtonHeight.Action) && !chatTwo.ToggleSettings())
            log.Warning("Chat 2 did not take its settings command.");
        ImGui.Spacing();
        if (SecondaryButton("Retry", ButtonHeight.Row))
            chatTwoHudCheck.Reset();
    }

    private void DrawDependencyStep(RequiredPlugin plugin, bool installed)
    {
        var name = plugin.Name;
        ImGui.Text(name);
        ImGui.Spacing();
        ImGui.TextWrapped(plugin.Reason);
        ImGui.Spacing();
        ImGui.TextColored(
            Warning,
            installed ? $"{name} is installed but not running." : $"{name} is not installed.");
        ImGui.TextWrapped("Install or enable it in Dalamud's plugin installer, then return here. Sorcha unlocks automatically.");
        ImGui.Spacing();

        if (PrimaryButton(installed ? $"Enable {name}" : $"Install {name}", ButtonHeight.Action))
            pluginInterface.OpenPluginInstallerTo(PluginInstallerOpenKind.AllPlugins, name);
        // Dalamud's own repository does not carry it: without the repository below, the installer's search is empty
        // and the step cannot be finished.
        if (installed)
            return;
        ImGui.Spacing();
        WrappedText(Muted, $"If the installer does not list {name}, add the Sea of Stars repository to Dalamud first.");
        if (SecondaryButton("How to add Sea of Stars", ButtonHeight.Row))
            Dalamud.Utility.Util.OpenLink(SeaOfStarsPage);
    }

    // always: drawn even with one page, where a page count that arrives later (a site's) must not push the list down.
    // countKnown: false while more pages may follow the last one counted (XIV Mod Archive's), shown as "Page N".
    private void DrawPagination(ref int page, int pageCount, string id, bool always = false, bool countKnown = true)
    {
        if (pageCount <= 1 && !always)
            return;

        ImGui.PushID(id);
        ImGui.BeginDisabled(page == 0);
        if (IconButton(FontAwesomeIcon.ChevronLeft, "Previous page"))
            page--;
        ImGui.EndDisabled();
        ImGui.SameLine();
        var label = PagerLabel(page, pageCount, countKnown);
        var left = ImGui.GetCursorPosX();
        var box = PagerLabelWidth(label);
        ImGui.SetCursorPosX(left + (box - ImGui.CalcTextSize(label).X) / 2f);
        ImGui.TextDisabled(label);
        ImGui.SameLine();
        ImGui.SetCursorPosX(left + box + ImGui.GetStyle().ItemSpacing.X);
        ImGui.BeginDisabled(page + 1 >= pageCount);
        if (IconButton(FontAwesomeIcon.ChevronRight, "Next page"))
            page++;
        ImGui.EndDisabled();
        ImGui.PopID();
    }

    private static string PagerLabel(int page, int pageCount, bool countKnown)
        => countKnown ? $"{page + 1} / {pageCount}" : $"Page {page + 1}";

    // The label sits centered in a box at least as wide as two-digit pages, so paging does not move what sits beside
    // the pager.
    private static float PagerLabelWidth(string label)
        => MathF.Max(ImGui.CalcTextSize(label).X, MathF.Max(ImGui.CalcTextSize("00 / 00").X, ImGui.CalcTextSize("Page 00").X));

    // The whole pager: its two arrows and its label's box, with the spacing between them.
    private static float PagerWidth(string label)
        => 2f * HeightOf(ButtonHeight.Row) + 2f * ImGui.GetStyle().ItemSpacing.X + PagerLabelWidth(label);

    // At least one page, so an empty list still shows its pager's "1 / 1".
    private static int PageCount(int itemCount, int perPage = CardsPerPage)
        => Math.Max(1, (itemCount + perPage - 1) / perPage);

    private static void DrawOnboardingBackdrop(Vector2 position, Vector2 size)
    {
        var drawList = ImGui.GetBackgroundDrawList(ImGui.GetMainViewport());
        drawList.AddRectFilled(position, position + size, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.94f)));
    }
}
