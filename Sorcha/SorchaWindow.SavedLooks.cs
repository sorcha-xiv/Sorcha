using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using static Sorcha.StudioTheme;

namespace Sorcha;

// The Saved looks page. Two tabs, shown once there is a partner look or a target to save as one: My looks, the player's
// own, and Partners, copied characters saved for the studio's partner (SorchaWindow.PartnerLookSave.cs). A partner look
// is often a friend's face and holds no layers, only the files Penumbra served that character, so it is never worn or
// edited (RecipeWear.Wear refuses it); its row offers what it is for instead, Use for partner, checked while it is the
// partner's look; its shared mods' download shows under its name, and its menu lists those still missing
// (SorchaWindow.PartnerLookRows.cs).
// One row per look: its picture, a grip and its name, which the player drags to reorder the tab (LookOrder.Within keeps
// the other tab's places), then the row's buttons and a menu icon. A row is as tall as its picture and its line is
// centered in it. The whole row highlights on hover, since everything on it acts on that look, and keeps a tint while
// its look is worn or is the partner's. The menu, also opened by a right-click anywhere on the row, holds Rename (the
// name becomes a text field), Copy macro command (SorchaWindow.WearCommand.cs), Use for partner on an own look that
// kept its files, and Delete, which asks once more. An own look with missing mods shows its name in the warning color
// with a warning icon; its tooltip names what is missing. Above the tabs, the choice to share looks
// (SorchaWindow.LookSharing.cs).
internal sealed partial class SorchaWindow
{
    private enum LooksTab
    {
        Mine,
        Partners,
    }

    private sealed record LookTabs(AppearanceRecipe[] Mine, AppearanceRecipe[] Partners);

    // How many frames a rename's text field may take to get the keyboard before the rename is dropped.
    private const int RenameFocusFrames = 10;
    private const string LookMenu = "LookMenu";
    private const string UseForPartnerLabel = "Use for partner";
    // The pick lasts until the studio closes, like one under Partner options.
    private const string UseForPartnerTooltip = "Your partner wears this look";

    private LooksTab looksTab;
    // Split again only when the looks list is replaced (RecipeStore.Recipes, or the order shown during a drag or rename).
    private IReadOnlyList<AppearanceRecipe>? lookTabsSource;
    private LookTabs lookTabs = new([], []);

    private LookTabs LookTabsOf(IReadOnlyList<AppearanceRecipe> looks)
    {
        if (!ReferenceEquals(lookTabsSource, looks))
        {
            lookTabsSource = looks;
            lookTabs = new LookTabs([.. looks.Where(look => !look.PartnerOnly)], [.. looks.Where(look => look.PartnerOnly)]);
        }
        return lookTabs;
    }

    private void DrawSavedLooks()
    {
        if (!RecipeBusy && draggedLookId is null)
            shownLooks = null;
        var all = shownLooks ?? recipeStore.Recipes;
        var tabs = LookTabsOf(all);
        DrawLookSharing();
        var partners = (tabs.Partners.Length > 0 || targetLook is not null || SharedDownloadBusy) && DrawLooksTabs() == LooksTab.Partners;
        if (partners)
            DrawSaveTargetLook();
        var looks = partners ? tabs.Partners : tabs.Mine;
        if (looks.Length == 0)
        {
            // An empty Partners tab has its save button above, which says what goes there.
            if (partners)
                return;
            ImGui.TextDisabled("No saved looks yet.");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Keep this look saves what you preview.");
            return;
        }

        var scale = ImGuiHelpers.GlobalScale;
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var rowHeight = HeightOf(ButtonHeight.Row);
        // Three rows tall, so a picture still shows whose look it is at a glance; at two rows races are hard to tell apart.
        var lookHeight = 3f * rowHeight + 2f * RowGap;
        var picture = new Vector2(lookHeight * LookPicture.Width / LookPicture.Height, lookHeight);
        var lift = (lookHeight - rowHeight) / 2f;
        var wearWidth = FitWidth("Take off", "Wear");
        var editWidth = FitWidth("Edit");
        var useWidth = FitWidth(UseForPartnerLabel) + PickMarkWidth;
        // Right of the name: Edit and Wear or Take off, or Use for partner; then the menu icon.
        var buttonsWidth = (partners ? useWidth : editWidth + spacing + wearWidth) + spacing + rowHeight;
        var commands = WearCommandRowsFor(all);
        var top = ImGui.GetCursorScreenPos().Y;
        int? dragged = null;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(spacing, RowGap));
        for (var index = 0; index < looks.Length; index++)
        {
            var recipe = looks[index];
            ImGui.PushID(recipe.Id);
            var worn = wear.WornRecipeId == recipe.Id;
            var active = worn || IsPartnerPick(recipe);
            // A partner look's missing mods are listed in its menu (SorchaWindow.PartnerLookRows.cs), not warned about.
            string[] problems = partners ? [] : recipeProblems.GetValueOrDefault(recipe.Id) ?? [];
            var rowStart = ImGui.GetCursorPos();
            var rowWidth = ImGui.GetContentRegionAvail().X;
            var rightClicked = DrawLookRowBackground(new Vector2(rowWidth, lookHeight), active, draggedLookId == recipe.Id);
            // ImGui asserts on a zero-size button.
            var nameWidth = MathF.Max(1f, rowWidth - buttonsWidth - spacing);
            var renaming = renamingLookId == recipe.Id;
            if (renaming)
            {
                DrawLookPicture(recipe.Id, ImGui.GetCursorScreenPos(), picture);
                ImGui.SetCursorPos(rowStart + new Vector2(picture.X + spacing, lift));
                DrawLookRename(recipe, MathF.Max(1f, nameWidth - picture.X - spacing));
            }
            else if (DrawLookHandle(recipe, new Vector2(nameWidth, lookHeight), picture, lift, active, problems))
                dragged = index;

            ImGui.SetCursorPos(rowStart + new Vector2(nameWidth + spacing, lift));
            if (partners)
                DrawPartnerPickButton(recipe, useWidth);
            else
                DrawOwnLookButtons(recipe, worn, problems.Length > 0, editWidth, wearWidth, spacing);

            ImGui.SameLine(0, spacing);
            Vector2? menuBelow = null;
            // Pressing the check ends the text field's edit, which saves the name (DrawLookRename).
            if (renaming)
                IconButton(FontAwesomeIcon.Check, "Save the name", AccentGold);
            else if (IconButton(FontAwesomeIcon.EllipsisV, "More"))
                menuBelow = new Vector2(ImGui.GetItemRectMax().X, ImGui.GetItemRectMax().Y + StudioSpacing.Hairline * scale);
            if (rightClicked && !renaming)
                ImGui.OpenPopup(LookMenu);
            else if (menuBelow is { } below)
            {
                ImGui.OpenPopup(LookMenu);
                ImGui.SetNextWindowPos(below, ImGuiCond.Always, new Vector2(1f, 0f));
            }
            DrawLookMenu(recipe, worn, partners ? null : commands.GetValueOrDefault(recipe.Id));
            // The row's full height, so the next row starts below the picture whatever was drawn last.
            ImGui.SetCursorPos(rowStart);
            ImGui.Dummy(new Vector2(1f, lookHeight));
            ImGui.PopID();
        }
        ImGui.PopStyleVar();

        if (dragged is { } from)
            DragLook(all, looks, from, top, lookHeight + RowGap);
        else if (draggedLookId is not null)
            DropLook();
    }

    // The tabs share the row's width, like a part's list sources (SorchaWindow.PartList.cs); returns the one shown.
    private LooksTab DrawLooksTabs()
    {
        var half = (ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ItemSpacing.X) / 2f;
        DrawLooksTab(LooksTab.Mine, "My looks", half);
        ImGui.SameLine();
        DrawLooksTab(LooksTab.Partners, "Partners", half);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Copied characters, for couple emotes and poses");
        ImGui.Spacing();
        return looksTab;
    }

    private void DrawLooksTab(LooksTab value, string label, float width)
    {
        if (!NavigationButton($"{label}###LooksTab{value}", width, ButtonHeight.Row, looksTab == value, new Vector2(0.5f)) || looksTab == value)
            return;
        looksTab = value;
        // A rename or a delete waiting for its second click belongs to a row of the tab left.
        renamingLookId = null;
        deleteRecipeId = null;
        resetOptionsScroll = true;
    }

    // The row's background under everything drawn on it: hovered (or its menu open), held while dragged, or tinted while
    // its look is worn or the partner's. Returns whether the row was right-clicked. A popup or a drag elsewhere keeps the
    // window from being hovered, so only one row lights up.
    private static bool DrawLookRowBackground(Vector2 size, bool active, bool held)
    {
        var start = ImGui.GetCursorScreenPos();
        var hovered = ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(start, start + size);
        Vector4? color = held ? SelectionActive
            : hovered || ImGui.IsPopupOpen(LookMenu) ? SelectionHovered
            : active ? SelectionBackground
            : null;
        if (color is { } fill)
            ImGui.GetWindowDrawList().AddRectFilled(start, start + size, ImGui.GetColorU32(fill), ThemeRounding * ImGuiHelpers.GlobalScale);
        return hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Right);
    }

    // Where a look's name starts, after its picture and grip.
    private static float LookTextLeft(float pictureWidth)
    {
        ImGui.PushFont(UiBuilder.IconFont);
        var gripWidth = ImGui.CalcTextSize(IconText(FontAwesomeIcon.GripVertical)).X;
        ImGui.PopFont();
        return pictureWidth + 2f * StudioSpacing.Inset * ImGuiHelpers.GlobalScale + gripWidth;
    }

    // The picture, grip and name: one invisible button the player drags to move the row. Returns whether it is held.
    // lineTop: the top of the row's line (its buttons') within the row, where the warning icon is centered. The name is
    // always centered in the row, level with its buttons; a partner look's download line hangs below it in the row's
    // lower part, so the name never moves when the line comes, goes or gains its bar.
    private bool DrawLookHandle(AppearanceRecipe recipe, Vector2 size, Vector2 picture, float lineTop, bool active, string[] problems)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var start = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##Look", size);
        var held = ImGui.IsItemActive();
        var hovered = ImGui.IsItemHovered();
        if (hovered || held)
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeNs);
        var draw = ImGui.GetWindowDrawList();
        DrawLookPicture(recipe.Id, start, picture);

        var rowHeight = HeightOf(ButtonHeight.Row);
        var inset = StudioSpacing.Inset * scale;
        var font = ImGui.GetFontSize();
        var line = recipe.PartnerOnly ? SharedRowLine(recipe) : null;
        var lineGap = StudioSpacing.Tight * scale;
        var y = start.Y + (size.Y - font) / 2f;
        ImGui.PushFont(UiBuilder.IconFont);
        draw.AddText(new Vector2(start.X + picture.X + inset, y), ImGui.GetColorU32(Muted), IconText(FontAwesomeIcon.GripVertical));
        ImGui.PopFont();
        var textX = start.X + LookTextLeft(picture.X);
        var right = start.X + size.X - inset;
        if (problems.Length > 0)
        {
            DrawIconCentered(draw, FontAwesomeIcon.ExclamationTriangle, new Vector2(right - rowHeight / 2f, start.Y + lineTop + rowHeight / 2f), ImGui.GetColorU32(Warning));
            right -= rowHeight;
        }
        var name = FitText(recipe.Name, right - textX);
        var color = problems.Length > 0 ? ImGui.GetColorU32(Warning) : active ? ImGui.GetColorU32(Success) : ImGui.GetColorU32(ImGuiCol.Text);
        draw.AddText(new Vector2(textX, y), color, name);
        // The line's mark hangs in the grip's column, so its text starts under the name.
        if (line is not null)
            DrawSharedLine(draw, line, new Vector2(textX - WorkingMarkWidth, y + font + lineGap), right - textX + WorkingMarkWidth);

        if (hovered && draggedLookId is null)
        {
            var tooltip = string.Join("\n", new[]
            {
                name == recipe.Name ? null : recipe.Name,
                wear.WornRecipeId == recipe.Id ? "Worn" : null,
                IsPartnerPick(recipe) ? "Your partner's look" : null,
                line?.Tooltip,
                problems.Length switch
                {
                    0 => null,
                    1 => $"Missing: {problems[0]}",
                    _ => $"Missing:\n{string.Join("\n", problems)}",
                },
            }.OfType<string>());
            // ImGui draws an empty tooltip as a bare box over the row.
            if (tooltip.Length > 0)
                ImGui.SetTooltip(tooltip);
        }
        return held;
    }

    private void DrawOwnLookButtons(AppearanceRecipe recipe, bool worn, bool missing, float editWidth, float wearWidth, float spacing)
    {
        ImGui.BeginDisabled(missing);
        if (SecondaryButton("Edit", ButtonHeight.Row, editWidth))
            EditLookClicked(recipe);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(worn ? "Change this look" : "Wear and change this look");
        ImGui.SameLine(0, spacing);
        if (worn)
        {
            if (SecondaryButton("Take off", ButtonHeight.Row, wearWidth))
                ConfirmDiscard(() => requestedAction = TakeOffWornLook);
            return;
        }
        ImGui.BeginDisabled(missing);
        if (SecondaryButton("Wear", ButtonHeight.Row, wearWidth))
            ConfirmDiscard(() => requestedAction = () => WearSavedLook(recipe));
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Wear this look. Sync pairs see it.");
    }

    // Use for partner's check and the gap after it: the button fits its label with the check, so its width stays.
    private static float PickMarkWidth => ImGui.GetFontSize() + ImGui.GetStyle().ItemInnerSpacing.X;

    // A partner look's one action: make it the look the studio's partner comes in. Its label stays, centered like any
    // button's; while it is, the label takes the worn color with a check before it, the two centered together, and a
    // click goes back to the other gender.
    private void DrawPartnerPickButton(AppearanceRecipe recipe, float width)
    {
        var picked = IsPartnerPick(recipe);
        if (picked)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Success);
            // The label at the right of the padding leaves the check exactly PickMarkWidth at its left.
            ImGui.PushStyleVar(ImGuiStyleVar.ButtonTextAlign, new Vector2(1f, 0.5f));
        }
        var clicked = SecondaryButton($"{UseForPartnerLabel}###UseForPartner", ButtonHeight.Row, width);
        if (picked)
        {
            ImGui.PopStyleVar();
            var min = ImGui.GetItemRectMin();
            var center = new Vector2(min.X + ImGui.GetStyle().FramePadding.X + ImGui.GetFontSize() / 2f, (min.Y + ImGui.GetItemRectMax().Y) / 2f);
            DrawIconCentered(ImGui.GetWindowDrawList(), FontAwesomeIcon.Check, center, ImGui.GetColorU32(Success));
            ImGui.PopStyleColor();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(picked ? "Your partner's look. Click to undo." : UseForPartnerTooltip);
        if (clicked)
            TogglePartnerPick(recipe);
    }

    // The look picked under Partner options > Partner looks like (SorchaWindow.PartnerChoices.cs). Opening Saved looks
    // ends the emote or pose, and its partner with it, so a pick here only says how the next partner comes.
    private bool IsPartnerPick(AppearanceRecipe look)
        => partnerLookChoice == PartnerLookChoice.Saved && partnerSavedLookId == look.Id;

    private void TogglePartnerPick(AppearanceRecipe look)
    {
        var picked = IsPartnerPick(look);
        PickPartnerLook(picked ? PartnerLookChoice.OtherGender : PartnerLookChoice.Saved, picked ? null : look.Id);
    }

    // The row's menu (the menu standard, StudioTheme.Menus.cs), at the menu icon or the pointer. command: the look's
    // macro command, or null for a partner look.
    private void DrawLookMenu(AppearanceRecipe recipe, bool worn, WearCommandRow? command)
    {
        if (!BeginMenuPopup(LookMenu))
        {
            if (deleteRecipeId == recipe.Id)
                deleteRecipeId = null;
            return;
        }
        if (ImGui.Selectable("Rename"))
            StartLookRename(recipe);
        if (command is not null)
            DrawLookCommandItem(command);
        // An own look kept before looks recorded their files cannot dress the partner; wearing it in the studio adds them
        // (AdvanceLookFiles).
        if (!recipe.PartnerOnly && recipe.Partner is not null)
        {
            if (ImGui.MenuItem(UseForPartnerLabel, IsPartnerPick(recipe)))
                TogglePartnerPick(recipe);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(UseForPartnerTooltip);
        }
        if (recipe.PartnerOnly)
            DrawSharedLookMenuItems(recipe);
        MenuSeparator();
        DrawLookDeleteItem(recipe, worn);
        EndMenuPopup();
    }

    // Delete keeps the menu open and asks once more; the worn look cannot be deleted.
    private void DrawLookDeleteItem(AppearanceRecipe recipe, bool worn)
    {
        var confirming = deleteRecipeId == recipe.Id;
        ImGui.BeginDisabled(worn);
        if (confirming)
            ImGui.PushStyleColor(ImGuiCol.Text, Warning);
        // ### keeps one id while the label changes.
        var clicked = ImGui.Selectable(confirming ? "Click again to delete###Delete" : "Delete###Delete", false, ImGuiSelectableFlags.DontClosePopups);
        if (confirming)
            ImGui.PopStyleColor();
        ImGui.EndDisabled();
        if (worn && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Take it off first");
        if (!clicked)
            return;
        if (!confirming)
        {
            deleteRecipeId = recipe.Id;
            return;
        }
        deleteRecipeId = null;
        ImGui.CloseCurrentPopup();
        if (!QueueRecipeIo(() => recipeStore.Delete(recipe.Id)))
            return;
        ForgetSharedLook(recipe.Id);
        // A partner would otherwise come as "That saved look is gone." until another pick.
        if (IsPartnerPick(recipe))
            TogglePartnerPick(recipe);
    }

    // Moves the held row to the row under the pointer, on screen only; DropLook saves the order on release. looks: the
    // tab's rows, in all.
    private void DragLook(IReadOnlyList<AppearanceRecipe> all, IReadOnlyList<AppearanceRecipe> looks, int from, float top, float pitch)
    {
        draggedLookId = looks[from].Id;
        var to = LookOrder.RowAt(ImGui.GetMousePos().Y, top, pitch, looks.Count);
        if (to != from)
            shownLooks = LookOrder.Within(all, LookOrder.Move(looks, from, to));
    }

    private void DropLook()
    {
        draggedLookId = null;
        if (shownLooks is not { } order || order.Select(look => look.Id).SequenceEqual(recipeStore.Recipes.Select(look => look.Id)))
            return;
        var ids = order.Select(look => look.Id).ToArray();
        if (!QueueRecipeIo(() => recipeStore.Arrange(ids)))
            shownLooks = null;
    }

    private void StartLookRename(AppearanceRecipe recipe)
    {
        renamingLookId = recipe.Id;
        renameText = recipe.Name;
        renameWasActive = false;
        renameFocusFrames = RenameFocusFrames;
        deleteRecipeId = null;
    }

    // The name as a text field with the keyboard: Enter or a click elsewhere saves it, Escape keeps the old one (the
    // studio's own Escape waits while a text field has the keyboard), and an empty name changes nothing.
    private void DrawLookRename(AppearanceRecipe recipe, float width)
    {
        // Asked once: asking again while the field has the keyboard would select its text again every frame.
        if (renameFocusFrames == RenameFocusFrames)
        {
            ImGui.SetKeyboardFocusHere();
            renameFocusFrames--;
        }
        ImGui.SetNextItemWidth(width);
        ImGui.InputText("##Rename", ref renameText, 256, ImGuiInputTextFlags.AutoSelectAll);
        if (ImGui.IsItemActive())
        {
            renameWasActive = true;
            return;
        }
        if (!renameWasActive)
        {
            if (--renameFocusFrames <= 0)
                renamingLookId = null;
            return;
        }

        renamingLookId = null;
        if (ImGui.IsKeyPressed(ImGuiKey.Escape) || renameText.Trim().Length == 0)
            return;
        var name = RecipeStore.CleanName(renameText);
        if (name == recipe.Name)
            return;
        shownLooks = (shownLooks ?? recipeStore.Recipes).Select(look => look.Id == recipe.Id ? look with { Name = name } : look).ToArray();
        if (!QueueRecipeIo(() => recipeStore.Rename(recipe.Id, name)))
            shownLooks = null;
    }
}
