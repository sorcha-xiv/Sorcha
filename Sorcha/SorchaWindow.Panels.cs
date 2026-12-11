using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using static Sorcha.AppearanceNavigation;
using static Sorcha.StudioTheme;

namespace Sorcha;

// Draws the studio panels: onboarding, navigation, inspector frame and footer actions.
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
            // The close row sits on the card's bottom padding: a separator (1 px), two item gaps, then the button.
            var closeRow = 1f + 2f * ImGui.GetStyle().ItemSpacing.Y + HeightOf(ButtonHeight.Row) + ImGui.GetStyle().WindowPadding.Y;
            ImGui.SetCursorPosY(MathF.Max(ImGui.GetCursorPosY(), ImGui.GetWindowHeight() - closeRow));
            ImGui.Separator();
            ImGui.Spacing();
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
        ImGui.Separator();
        ImGui.Spacing();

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

    // The left column: the sections, then Current appearance (SorchaWindow.CurrentLook.cs). The panel is only as tall as
    // its content, measured the frame before, so the stage stays visible under it; room is the most it may take.
    private void DrawCategories(Vector2 position, Vector2 room, float scale)
    {
        var padding = PanelPadding;
        var size = new Vector2(room.X, navigationHeight > 0f ? MathF.Min(navigationHeight, room.Y) : room.Y);
        if (BeginPanel("Sorcha Categories##Sorcha", position, size))
        {
            var titleTop = ImGui.GetCursorPos();
            ImGui.TextColored(AccentGoldBright, "S O R C H A");
            var afterTitle = ImGui.GetCursorPos();
            // The account icon sits at the title's right edge, centered on its line, which keeps the title's height.
            var iconSize = HeightOf(ButtonHeight.Row);
            ImGui.SetCursorPos(new Vector2(ImGui.GetContentRegionMax().X - iconSize, titleTop.Y + (ImGui.GetTextLineHeight() - iconSize) / 2f));
            DrawXmaAccount(scale);
            ImGui.SetCursorPos(afterTitle);
            ImGui.Spacing();
            ImGui.Separator();
            ImGui.Spacing();
            for (var index = 0; index < AppearanceSections.Length; index++)
            {
                var section = AppearanceSections[index];
                // The mod sections, then Character with Saved looks: the two that list no mods.
                if (section.GameOptions)
                {
                    ImGui.Spacing();
                    ImGui.Separator();
                    ImGui.Spacing();
                }
                ImGui.PushID(index);
                if (SectionButton(section.Icon, section.Name, "##Section", selectedSection == index, scale) && selectedSection != index)
                {
                    selectedSection = index;
                    selectedCategory = 0;
                    SelectCategory();
                }
                ImGui.PopID();
            }

            if (SectionButton(FontAwesomeIcon.Bookmark, "Saved looks", "##Looks", selectedSection == LooksSection, scale))
            {
                selectedSection = LooksSection;
                resetOptionsScroll = true;
                optionsScroll.Forget();
            }

            navigationHeight = DrawCurrentMods(scale, room.Y - padding.Y) + padding.Y;
        }
        EndPanel();
    }

    // id: the button's "##" id, a constant, so the navigation builds no string per frame. iconColor: the icon's color
    // while not selected (the account entry's state, SorchaWindow.XmaAccount.cs). Icon and label sit on the grid Current
    // appearance's rows use below the sections (IconColumns).
    private static bool SectionButton(FontAwesomeIcon icon, string label, string id, bool selected, float scale, Vector4? iconColor = null)
    {
        var start = ImGui.GetCursorScreenPos();
        var size = new Vector2(ImGui.GetContentRegionAvail().X, HeightOf(ButtonHeight.Action));
        var pressed = NavigationButton(id, size.X, ButtonHeight.Action, selected, new Vector2(0f, 0.5f));
        var draw = ImGui.GetWindowDrawList();
        var color = ImGui.GetColorU32(selected ? AccentGoldBright : iconColor ?? Muted);
        var columns = IconColumns.Current();
        var textY = (size.Y - ImGui.GetFontSize()) / 2f;
        ImGui.PushFont(UiBuilder.IconFont);
        var glyph = IconText(icon);
        draw.AddText(start + new Vector2(columns.IconX(ImGui.CalcTextSize(glyph).X), textY), color, glyph);
        ImGui.PopFont();
        draw.AddText(start + new Vector2(columns.Name, textY), ImGui.GetColorU32(ImGuiCol.Text), label);
        if (selected)
        {
            var inset = StudioSpacing.Inset * scale;
            draw.AddRectFilled(start + new Vector2(0, inset), start + new Vector2(3f * scale, size.Y - inset), color, scale);
        }
        return pressed;
    }

    private void DrawCategoryTabs(float scale)
    {
        var categories = AppearanceSections[selectedSection].Children;
        if (categories.Length <= 1)
            return;
        // The tabs stay on one row; when they do not fit, a dropdown takes their place rather than a second row.
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        Span<float> widths = stackalloc float[categories.Length];
        var tabsWidth = -spacing;
        for (var index = 0; index < categories.Length; index++)
            tabsWidth += (widths[index] = FitWidth(categories[index].Name)) + spacing;
        if (tabsWidth > ImGui.GetContentRegionAvail().X || ImGui.GetWindowHeight() < 600f * scale)
        {
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##AppearanceCategory", CurrentCategory.Name))
            {
                CloseOnEscape();
                for (var index = 0; index < categories.Length; index++)
                    if (ImGui.Selectable(categories[index].Name, selectedCategory == index))
                    {
                        selectedCategory = index;
                        SelectCategory();
                    }
                ImGui.EndCombo();
            }
            ImGui.Spacing();
            return;
        }
        for (var index = 0; index < categories.Length; index++)
        {
            if (index > 0)
                ImGui.SameLine();
            ImGui.PushID(index);
            var pressed = NavigationButton(categories[index].Name, widths[index], ButtonHeight.Row, selectedCategory == index, new Vector2(0.5f));
            ImGui.PopID();
            if (!pressed)
                continue;
            selectedCategory = index;
            SelectCategory();
        }
        ImGui.Spacing();
    }

    private void DrawInspector(Vector2 position, Vector2 size, float scale)
    {
        if (BeginPanel("Sorcha Inspector##Sorcha", position, size))
        {
            DrawInspectorHeader(scale);
            ImGui.Spacing();
            ImGui.BeginDisabled(RecipeBusy || requestedAction is not null || closeRequested);
            if (selectedSection >= 0)
                DrawCategoryTabs(scale);
            ImGui.Separator();
            ImGui.Spacing();
            // Above the list, not inside it: a failure must be seen wherever the list is scrolled to (a mod previewed
            // from the second row of a long page failed out of sight). Busy states show on the footer buttons
            // ("Saving...", "Restoring..."), not here.
            if (!closeRequested && FailedActionStatus is { } failure)
            {
                WrappedText(Warning, failure);
                DrawCollectionOffer();
                ImGui.Spacing();
            }
            // A card's details open in their own panel beside this one (SorchaWindow.Selection.cs), so the list keeps the
            // whole height. A part's tabs, search, filters and pager stay above the scrolling list.
            var partList = selectedSection == LooksSection ? null : DrawPartListHeader(scale);
            // Its cards' pictures follow its width, so its scrollbar is decided by optionsScroll (StableScroll).
            if (optionsScroll.Begin("SorchaOptions"))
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
                    DrawPartList(partList, scale);
                    ImGui.EndDisabled();
                }
            }
            optionsScroll.End();
            ImGui.EndDisabled();
        }
        EndPanel();
    }

    // The title, and on a part the reset-view icon at its right: the camera has no panel of its own, since the mouse
    // moves it on the stage (SorchaWindow.Stage.cs); the icon's tooltip says how. A part that shows the body bare has
    // the outfit icon left of it (SorchaWindow.BareBody.cs). The title is the section (Head, Body), since the selected
    // tab and the part's first row already name the part.
    private void DrawInspectorHeader(float scale)
    {
        var title = selectedSection == LooksSection ? "Saved looks" : AppearanceSections[selectedSection].Name;
        var fontSize = ImGui.GetFontSize() * 1.35f;
        var top = ImGui.GetCursorPos();
        var headerHeight = MathF.Max(fontSize, ImGui.GetFrameHeight()) + StudioSpacing.Tight * scale;
        ImGui.GetWindowDrawList().AddText(ImGui.GetFont(), fontSize, ImGui.GetCursorScreenPos(), ImGui.GetColorU32(ImGuiCol.Text), title);
        if (selectedSection != LooksSection)
        {
            var size = new Vector2(ImGui.GetFrameHeight());
            var right = top.X + ImGui.GetContentRegionAvail().X - size.X;
            var iconTop = top.Y + (fontSize - size.Y) / 2f;
            ImGui.BeginDisabled(!brio.IsActive || closeRequested);
            if (CurrentCategory.ShowsBareBody)
            {
                ImGui.SetCursorPos(new Vector2(right - size.X - ImGui.GetStyle().ItemSpacing.X, iconTop));
                DrawOutfitToggle();
            }
            ImGui.SetCursorPos(new Vector2(right, iconTop));
            if (IconButton(FontAwesomeIcon.Undo, "Reset the view\n\nDrag the view to move the camera.\nRight-drag to turn your character.\nScroll to zoom."))
                ResetView();
            ImGui.EndDisabled();
            ImGui.SetCursorPos(top);
        }
        ImGui.Dummy(new Vector2(0, headerHeight));
    }

    // The part's own framing and camera height, with the character turned to face the camera again.
    private void ResetView()
    {
        if (!brio.FaceCamera())
        {
            SetAction(brio.Status, false);
            return;
        }
        brio.Frame(CurrentCategory.CameraFrame, level: true);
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
        ImGui.TextDisabled(countKnown ? $"{page + 1} / {pageCount}" : $"Page {page + 1}");
        ImGui.SameLine();
        ImGui.BeginDisabled(page + 1 >= pageCount);
        if (IconButton(FontAwesomeIcon.ChevronRight, "Next page"))
            page++;
        ImGui.EndDisabled();
        ImGui.PopID();
    }

    // At least one page, so an empty list still shows its pager's "1 / 1".
    private static int PageCount(int itemCount, int perPage = CardsPerPage)
        => Math.Max(1, (itemCount + perPage - 1) / perPage);

    private static void DrawOnboardingBackdrop(Vector2 position, Vector2 size)
    {
        var drawList = ImGui.GetBackgroundDrawList(ImGui.GetMainViewport());
        drawList.AddRectFilled(position, position + size, ImGui.GetColorU32(new Vector4(0f, 0f, 0f, 0.94f)));
    }
}
