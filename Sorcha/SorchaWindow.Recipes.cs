using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using static Sorcha.StudioTheme;

namespace Sorcha;

// Saved looks (recipes on disk): Keep this look, the Saved looks page, and the background file work they need.
// Keep this look saves the studio's look, wears it on the real character (RecipeWear, where sync pairs see it) and
// leaves the studio; while a worn look is edited it saves over that look instead (SorchaWindow.LookEditing.cs). The
// studio never holds a saved look itself: Exit always returns the GPose actor to how it was, so there is no activation
// state to record or recover.
internal sealed partial class SorchaWindow
{
    // How many frames a rename's text field may take to get the keyboard before the rename is dropped.
    private const int RenameFocusFrames = 10;

    private bool RecipeBusy => pendingRecipeSave is not null || pendingRecipeIo is not null;

    // The look's picture is taken at the click, with the screen as the player sees it (SorchaWindow.LookPictures.cs).
    // over: the saved look to save over (Save to <look>), or null for a new look.
    private void QueueKeepLook(AppearanceRecipe? over)
    {
        var capture = CaptureLookFrame();
        if (QueueLookSave(KeepSavedLook, over))
            keptLookCapture = capture;
        else
            DropCapture(capture);
    }

    // Captures the studio's look and saves it in the background, as a new look or over the given one; AdvanceRecipeIo
    // hands the saved recipe to afterSave. Keep this look wears it; the recipe test only checks it, so it never shows on
    // the real character. A new look needs a change, except while a look is edited, where it copies that look.
    private bool QueueLookSave(Action<AppearanceRecipe> afterSave, AppearanceRecipe? over = null)
    {
        if (RecipeBusy)
        {
            SetAction("Wait for the current save to finish.", false);
            return false;
        }
        if (!HasLookToKeep && (over is not null || EditedLook is null))
        {
            SetAction("Preview a change before keeping a look.", false);
            return false;
        }
        if (!glamourer.TryCaptureState(out var state))
        {
            SetAction(glamourer.Status, false);
            return false;
        }

        var layers = preview.ActiveLayers.ToArray();
        var buttPercent = butt.Shown;
        var name = over is null && EditedLook is { } edited ? CopyName(edited.Name) : LookName(layers);
        afterRecipeSave = afterSave;
        pendingRecipeSave = over is { Id: var id }
            ? Task.Run(() => recipeStore.Update(id, state, layers, buttPercent))
            : Task.Run(() => recipeStore.Save(name, state, layers, buttPercent));
        return true;
    }

    private void KeepSavedLook(AppearanceRecipe recipe)
    {
        // A look saved over lost its old picture (RecipeStore.Update); the studio must not keep drawing it.
        drawablePictures.Forget(recipeStore.PicturePath(recipe.Id));
        SaveLookPicture(keptLookCapture, recipe.Id);
        keptLookCapture = null;
        if (closeRequested)
            return;
        if (!ChangeWorn(() => wear.Wear(recipe)))
        {
            // The save itself succeeded; without this the player keeps clicking Keep this look and saves it again.
            SetAction($"{wear.Status} Your look is saved: wear it from Saved looks.", false);
            OfferCollection(recipe, leavesStudio: true);
            return;
        }
        Trace("look.keep", true, "Look saved and worn on the character; leaving the studio.");
        Close();
    }

    // Named after its top mods, so the Saved looks list says what each look is; RecipeStore dates an unnamed one. The
    // bust size mod is a slider's value, not a mod the player picked, so it names nothing.
    internal static string LookName(IReadOnlyList<RecipeLayer> layers)
    {
        var names = layers.Where(layer => layer.Enabled && !BustBoost.IsLayer(layer)).Select(layer => layer.ModName.Trim()).Where(name => name.Length > 0).ToArray();
        return names.Length switch
        {
            0 => string.Empty,
            1 => names[0],
            2 => $"{names[0]} + {names[1]}",
            _ => $"{names[0]} + {names.Length - 1} more",
        };
    }

    // Save as new look while a look is edited: "<look> copy", with the look's name cut so the suffix survives
    // RecipeStore's name limit.
    internal static string CopyName(string lookName)
    {
        const string suffix = " copy";
        var name = lookName.Trim();
        var room = RecipeStore.MaxNameLength - suffix.Length;
        return (name.Length > room ? name[..room].TrimEnd() : name) + suffix;
    }

    private void AdvanceRecipeIo()
    {
        if (pendingRecipeSave is { IsCompleted: true } save)
        {
            pendingRecipeSave = null;
            var afterSave = afterRecipeSave;
            afterRecipeSave = null;
            try
            {
                var recipe = save.GetAwaiter().GetResult();
                if (preview.IsReady)
                    RefreshRecipeHealth();
                afterSave?.Invoke(recipe);
            }
            catch (Exception exception)
            {
                DropCapture(keptLookCapture);
                keptLookCapture = null;
                SetAction("Sorcha could not save the look.", false);
                log.Warning("Sorcha recipe save failed ({ErrorType}).", exception.GetType().Name);
            }
        }

        if (pendingRecipeIo is not { IsCompleted: true } io)
            return;

        pendingRecipeIo = null;
        try
        {
            io.GetAwaiter().GetResult();
            if (preview.IsReady)
                RefreshRecipeHealth();
            SetAction(recipeStore.Status, true);
        }
        catch (Exception exception)
        {
            SetAction("Sorcha could not update its saved looks.", false);
            log.Warning("Sorcha recipe file operation failed ({ErrorType}).", exception.GetType().Name);
        }
    }

    private void RefreshRecipeHealth()
    {
        recipeProblems.Clear();
        foreach (var recipe in recipeStore.Recipes)
            recipeProblems[recipe.Id] = preview.MissingParts(recipe).ToArray();
    }

    private bool QueueRecipeIo(Action operation)
    {
        if (RecipeBusy)
        {
            SetAction("Wait for the current save to finish.", false);
            return false;
        }
        pendingRecipeIo = Task.Run(operation);
        return true;
    }

    // One row per look: its picture, a grip and its name, which the player drags to reorder the list (LookOrder), then
    // Wear or Take off, a rename icon that turns the name into a text field, and a delete icon that asks once more before
    // deleting. A row is as tall as its picture and the rest is centered in it. A look with missing mods shows in the
    // warning color; its tooltip names what is missing. Each look's chat command follows the list (DrawWearCommands).
    private void DrawSavedLooks()
    {
        if (!RecipeBusy && draggedLookId is null)
            shownLooks = null;
        var looks = shownLooks ?? recipeStore.Recipes;
        if (looks.Count == 0)
        {
            ImGui.TextDisabled("No saved looks yet.");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Keep this look saves the look you preview and wears it on your character.");
            return;
        }

        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var rowHeight = HeightOf(ButtonHeight.Row);
        // Four rows tall, so a picture shows whose look it is at a glance; at two rows races are hard to tell apart.
        // About half the saved picture's 256 px.
        var lookHeight = 4f * rowHeight + 3f * RowGap;
        var picture = new Vector2(lookHeight * LookPicture.Width / LookPicture.Height, lookHeight);
        var lift = (lookHeight - rowHeight) / 2f;
        var wearWidth = FitWidth("Take off", "Wear");
        var editWidth = FitWidth("Edit");
        var top = ImGui.GetCursorScreenPos().Y;
        int? dragged = null;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(spacing, RowGap));
        for (var index = 0; index < looks.Count; index++)
        {
            var recipe = looks[index];
            ImGui.PushID(recipe.Id);
            var worn = wear.WornRecipeId == recipe.Id;
            var problems = recipeProblems.GetValueOrDefault(recipe.Id) ?? [];
            var rowStart = ImGui.GetCursorPos();
            // ImGui asserts on a zero-size button.
            var nameWidth = MathF.Max(1f, ImGui.GetContentRegionAvail().X - editWidth - wearWidth - 2f * rowHeight - 4f * spacing);
            var renaming = renamingLookId == recipe.Id;
            if (renaming)
            {
                DrawLookPicture(recipe.Id, ImGui.GetCursorScreenPos(), picture);
                ImGui.SetCursorPos(rowStart + new Vector2(picture.X + spacing, lift));
                DrawLookRename(recipe, MathF.Max(1f, nameWidth - picture.X - spacing));
            }
            else if (DrawLookHandle(recipe, new Vector2(nameWidth, lookHeight), picture, worn, problems))
                dragged = index;

            ImGui.SetCursorPos(rowStart + new Vector2(nameWidth + spacing, lift));
            ImGui.BeginDisabled(problems.Length > 0);
            if (SecondaryButton("Edit", ButtonHeight.Row, editWidth))
                EditLookClicked(recipe);
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(worn ? "Change this look in the studio." : "Wear this look and change it in the studio.");
            ImGui.SameLine(0, spacing);
            if (worn)
            {
                if (SecondaryButton("Take off", ButtonHeight.Row, wearWidth))
                    ConfirmDiscard(() => requestedAction = TakeOffWornLook);
            }
            else
            {
                ImGui.BeginDisabled(problems.Length > 0);
                if (SecondaryButton("Wear", ButtonHeight.Row, wearWidth))
                    ConfirmDiscard(() => requestedAction = () => WearSavedLook(recipe));
                ImGui.EndDisabled();
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Wear this look on your character, where sync pairs see it.");
            }

            ImGui.SameLine(0, spacing);
            // Pressing the check ends the text field's edit, which saves the name (DrawLookRename).
            if (renaming)
                IconButton(FontAwesomeIcon.Check, "Save the name", AccentGold);
            else if (IconButton(FontAwesomeIcon.Pen, "Rename"))
                StartLookRename(recipe);

            ImGui.SameLine(0, spacing);
            ImGui.BeginDisabled(worn);
            if (deleteRecipeId == recipe.Id)
            {
                if (IconButton(FontAwesomeIcon.Check, "Click again to delete this look.", Warning))
                {
                    deleteRecipeId = null;
                    QueueRecipeIo(() => recipeStore.Delete(recipe.Id));
                }
            }
            else if (IconButton(FontAwesomeIcon.Trash, worn ? "Take it off before deleting it." : "Delete"))
            {
                deleteRecipeId = recipe.Id;
            }
            ImGui.EndDisabled();
            // The row's full height, so the next row starts below the picture whatever was drawn last.
            ImGui.SetCursorPos(rowStart);
            ImGui.Dummy(new Vector2(1f, lookHeight));
            ImGui.PopID();
        }
        ImGui.PopStyleVar();

        if (dragged is { } from)
            DragLook(looks, from, top, lookHeight + RowGap);
        else if (draggedLookId is not null)
            DropLook();
        DrawWearCommands(looks);
    }

    // The grip and the name: one invisible button the player drags to move the row. Returns whether it is held.
    private bool DrawLookHandle(AppearanceRecipe recipe, Vector2 size, Vector2 picture, bool worn, string[] problems)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var start = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("##Look", size);
        var held = ImGui.IsItemActive();
        var hovered = ImGui.IsItemHovered();
        var draw = ImGui.GetWindowDrawList();
        if (hovered || held)
        {
            draw.AddRectFilled(start, start + size, ImGui.GetColorU32(held ? SelectionBackground : SelectionHovered), ThemeRounding * scale);
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeNs);
        }
        DrawLookPicture(recipe.Id, start, picture);

        var inset = StudioSpacing.Inset * scale;
        var y = start.Y + (size.Y - ImGui.GetFontSize()) / 2f;
        ImGui.PushFont(UiBuilder.IconFont);
        var grip = IconText(FontAwesomeIcon.GripVertical);
        var gripWidth = ImGui.CalcTextSize(grip).X;
        var gripX = start.X + picture.X + inset;
        draw.AddText(new Vector2(gripX, y), ImGui.GetColorU32(Muted), grip);
        ImGui.PopFont();
        var textX = gripX + inset + gripWidth;
        var name = FitText(recipe.Name, start.X + size.X - inset - textX);
        var color = problems.Length > 0 ? ImGui.GetColorU32(Warning) : worn ? ImGui.GetColorU32(Success) : ImGui.GetColorU32(ImGuiCol.Text);
        draw.AddText(new Vector2(textX, y), color, name);

        if (hovered && draggedLookId is null)
        {
            var tooltip = string.Join("\n", new[]
            {
                name == recipe.Name ? null : recipe.Name,
                worn ? "Worn on your character." : null,
                problems.Length > 0 ? $"Missing: {string.Join("; ", problems)}" : null,
            }.OfType<string>());
            // ImGui draws an empty tooltip as a bare box over the row.
            if (tooltip.Length > 0)
                ImGui.SetTooltip(tooltip);
        }
        return held;
    }

    // Moves the held row to the row under the pointer, on screen only; DropLook saves the order on release.
    private void DragLook(IReadOnlyList<AppearanceRecipe> looks, int from, float top, float pitch)
    {
        draggedLookId = looks[from].Id;
        var to = LookOrder.RowAt(ImGui.GetMousePos().Y, top, pitch, looks.Count);
        if (to != from)
            shownLooks = LookOrder.Move(looks, from, to);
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

    private void RunWearAction(Func<bool> action)
        => SetAction(wear.Status, ChangeWorn(action));

    private void TakeOffWornLook()
    {
        EndLookEdit();
        RunWearAction(wear.TakeOff);
    }

    // Wearing or taking off a look in the studio ends the edit of the look worn before (its changes were confirmed
    // dropped, ConfirmDiscard), so the studio then edits the new look as it was saved. Keep this look does not: it wears
    // the very look on screen.
    private void EndLookEdit()
    {
        if (isOpen && !RestorePreview())
            log.Warning("Sorcha could not fully restore the studio before changing the worn look.");
    }

    // Runs a wear or take-off. Either changes the real character's Glamourer state, which the studio's actor shares, so
    // the studio then starts from that state (GlamourerPreview.AdoptCurrentState) and Exit no longer undoes it, nor
    // does Undo: its steps were taken over the look worn before.
    private bool ChangeWorn(Func<bool> action)
    {
        var changes = wear.NativeChanges;
        var succeeded = action();
        if (isOpen)
        {
            ClearUndo();
            NoteActorChanged();
            // The new look's mods are not the player's new previews: they stay folded in Current appearance.
            FoldAllParts();
        }
        if (isOpen && wear.NativeChanges != changes)
            glamourer.AdoptCurrentState();
        return succeeded;
    }

    // /sorcha takeoff: works without opening the studio.
    public void TakeOffWornRecipe()
    {
        if (wear.WornRecipeId is null && !wear.HasUnreadableRecord)
        {
            chatGui.Print("[Sorcha] No look is worn.");
            return;
        }
        EndLookEdit();
        var succeeded = ChangeWorn(wear.TakeOff);
        chatGui.Print($"[Sorcha] {wear.Status}");
        Trace("wear.takeoff", succeeded, succeeded ? "Worn recipe taken off by command." : "Take off failed.");
    }
}
