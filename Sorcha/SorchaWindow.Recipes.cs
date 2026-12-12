using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Textures.TextureWraps;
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
    // About 5 s: a keep whose actor never settles (Glamourer refused to show the outfit, the model stays hidden) saves
    // what is loaded then, with no picture.
    private const ulong KeepLookLimitFrames = 300;

    // A Keep this look click waiting for the actor to settle (AdvanceKeepLook): Over is the look to save over, or null for
    // a new look named Name (null for NewLookName); Since is when its current step began. Clothed holds the files
    // recorded with the outfit shown, and the picture taken then, once the keep moves on to the outfit hidden.
    private sealed record PendingKeep(AppearanceRecipe? Over, string? Name, ulong Since, LookFiles? Clothed = null, Task<IDalamudTextureWrap>? Capture = null);

    private PendingKeep? pendingKeep;

    private bool RecipeBusy => pendingKeep is not null || pendingRecipeSave is not null || pendingRecipeIo is not null;

    // over: the saved look to save over (Save to <look>), or null for a new look named name. The files a look keeps for the studio's
    // partner are the ones Penumbra serves the actor, and only what is loaded is served: right after a change the look's
    // mods may not be loaded yet, with the outfit hidden its gear mods load none, and with it shown the body under it
    // loads none (a body mod's models). So the keep waits until the actor has settled with its outfit shown
    // (WantsBareBody is false meanwhile), records those files and takes the look's picture
    // (SorchaWindow.LookPictures.cs), then hides the outfit, waits again and adds the bare body's files, so a partner in
    // the look is right either way. The look itself always keeps its outfit (GlamourerPreview.WithLookGear). All of it
    // happens behind the black cover (keepCoverFrame), which stays on through the close.
    private void QueueKeepLook(AppearanceRecipe? over, string? name = null)
    {
        if (RecipeBusy)
        {
            SetAction("Wait for the current save to finish.", false);
            return;
        }
        pendingKeep = new PendingKeep(over, name, pluginInterface.UiBuilder.FrameCount);
        keepCoverFrame = pendingKeep.Since;
    }

    // Each studio frame: moves a waiting keep on once the actor has settled, or at KeepLookLimitFrames for each step.
    private void AdvanceKeepLook()
    {
        if (pendingKeep is not { } keep)
            return;
        var frame = pluginInterface.UiBuilder.FrameCount;
        if (keep.Clothed is null)
        {
            if (!LookFrameSettled && frame < keep.Since + KeepLookLimitFrames)
                return;
            var capture = CaptureLookFrame();
            if (CopyActorFiles() is { } clothed && glamourer.CanBare)
            {
                pendingKeep = keep with { Since = frame, Clothed = clothed, Capture = capture };
                return;
            }
            pendingKeep = null;
            SaveKeptLook(keep, null, capture);
            return;
        }
        if (!(glamourer.IsBare && ActorSettled) && frame < keep.Since + KeepLookLimitFrames)
            return;
        pendingKeep = null;
        SaveKeptLook(keep, PartnerLook.Merge(keep.Clothed, glamourer.IsBare ? CopyActorFiles() : null), keep.Capture);
    }

    private void DropPendingKeep()
    {
        DropCapture(pendingKeep?.Capture);
        pendingKeep = null;
    }

    private void SaveKeptLook(PendingKeep keep, LookFiles? partner, Task<IDalamudTextureWrap>? capture)
    {
        if (QueueLookSave(KeepSavedLook, keep.Over, partner, keep.Name))
            keptLookCapture = capture;
        else
        {
            DropCapture(capture);
            keepCoverFrame = 0;
        }
    }

    // What Penumbra serves the actor now, so the look can also dress the studio's partner (PartnerLook.Saved).
    private LookFiles? CopyActorFiles()
        => brio.Actor is { } actor && preview.CopyLook(actor.ObjectIndex) is { } copied ? new LookFiles(copied.Files, copied.Meta) : null;

    // Captures the studio's look and saves it in the background, as a new look or over the given one; AdvanceRecipeIo
    // hands the saved recipe to afterSave. Keep this look wears it; the recipe test only checks it, so it never shows on
    // the real character. A new look needs a change, except while a look is edited, where it copies that look; saving over
    // a look needs one too, unless it lacks the partner's body (PartnerLook.LacksBody). partner: the files the look keeps
    // for the partner, or null for what the actor is served now. name: a new look's name, or null for NewLookName.
    private bool QueueLookSave(Action<AppearanceRecipe> afterSave, AppearanceRecipe? over = null, LookFiles? partner = null, string? name = null)
    {
        if (RecipeBusy)
        {
            SetAction("Wait for the current save to finish.", false);
            return false;
        }
        if (!HasLookToKeep && (over is null ? EditedLook is null : !PartnerLook.LacksBody(over)))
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
        name ??= NewLookName(layers);
        partner ??= CopyActorFiles();
        afterRecipeSave = afterSave;
        pendingRecipeSave = over is { Id: var id }
            ? Task.Run(() => recipeStore.Update(id, state, layers, buttPercent, partner))
            : Task.Run(() => recipeStore.Save(name, state, layers, buttPercent, partner));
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
            keepCoverFrame = 0;
            return;
        }
        Trace("look.keep", true, "Look saved and worn on the character; leaving the studio.");
        Close();
    }

    // The name a new look gets unless the player gives another: "<look> copy" while a look is edited, else LookName.
    private string NewLookName(IReadOnlyList<RecipeLayer> layers)
        => EditedLook is { } edited ? CopyName(edited.Name) : LookName(layers);

    // Named after its top mods, so the Saved looks list says what each look is; RecipeStore dates an unnamed one. The
    // bust size and height mods are a slider's value, not a mod the player picked, so they name nothing.
    internal static string LookName(IReadOnlyList<RecipeLayer> layers)
    {
        var names = layers.Where(layer => layer.Enabled && !SizeBoost.IsAnyLayer(layer)).Select(layer => layer.ModName.Trim()).Where(name => name.Length > 0).ToArray();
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
                keepCoverFrame = 0;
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
    // Edit, Wear or Take off, a rename icon that turns the name into a text field, the copy icon for the look's chat
    // command (DrawLookCommand), and a delete icon that asks once more before deleting. A row is as tall as its picture
    // and that line is centered in it; a partner look says so under its name instead of the copy icon. A look with
    // missing mods shows in the warning color; its tooltip names what is missing. The player's target can be saved as a
    // partner look above the list (DrawSaveTargetLook).
    private void DrawSavedLooks()
    {
        DrawSaveTargetLook();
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
        // Three rows tall, so a picture still shows whose look it is at a glance; at two rows races are hard to tell apart.
        var lookHeight = 3f * rowHeight + 2f * RowGap;
        var picture = new Vector2(lookHeight * LookPicture.Width / LookPicture.Height, lookHeight);
        var lift = (lookHeight - rowHeight) / 2f;
        var textLeft = LookTextLeft(picture.X);
        var wearWidth = FitWidth("Take off", "Wear");
        var editWidth = FitWidth("Edit");
        var commands = WearCommandRowsFor(looks);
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
            var nameWidth = MathF.Max(1f, ImGui.GetContentRegionAvail().X - editWidth - wearWidth - 3f * rowHeight - 5f * spacing);
            var renaming = renamingLookId == recipe.Id;
            if (renaming)
            {
                DrawLookPicture(recipe.Id, ImGui.GetCursorScreenPos(), picture);
                ImGui.SetCursorPos(rowStart + new Vector2(picture.X + spacing, lift));
                DrawLookRename(recipe, MathF.Max(1f, nameWidth - picture.X - spacing));
            }
            else if (DrawLookHandle(recipe, new Vector2(nameWidth, lookHeight), picture, lift + (rowHeight - ImGui.GetFontSize()) / 2f, worn, problems))
                dragged = index;

            ImGui.SetCursorPos(rowStart + new Vector2(nameWidth + spacing, lift));
            // A partner look is a copied character, often a friend's: it is never worn on the player (RecipeWear.Wear).
            ImGui.BeginDisabled(problems.Length > 0 || recipe.PartnerOnly);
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
                ImGui.BeginDisabled(problems.Length > 0 || recipe.PartnerOnly);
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
            // A partner look has no command: it is never worn on the player.
            if (recipe.PartnerOnly)
                ImGui.Dummy(new Vector2(rowHeight));
            else
                DrawLookCommand(commands[index]);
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
            if (recipe.PartnerOnly)
                DrawLookNote("For a partner", rowStart + new Vector2(textLeft, lift + rowHeight));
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
    }

    // Muted text in place of a look's command, drawn like it over the drag handle. at is relative to the window.
    private void DrawLookNote(string note, Vector2 at)
    {
        ImGui.SetCursorPos(at);
        var screen = ImGui.GetCursorScreenPos() + new Vector2(0f, (HeightOf(ButtonHeight.Row) - ImGui.GetFontSize()) / 2f);
        ImGui.GetWindowDrawList().AddText(screen, ImGui.GetColorU32(Muted), note);
    }

    // Where a look's name starts, after its picture and grip, so its command lines up under it.
    private static float LookTextLeft(float pictureWidth)
    {
        ImGui.PushFont(UiBuilder.IconFont);
        var gripWidth = ImGui.CalcTextSize(IconText(FontAwesomeIcon.GripVertical)).X;
        ImGui.PopFont();
        return pictureWidth + 2f * StudioSpacing.Inset * ImGuiHelpers.GlobalScale + gripWidth;
    }

    // The grip and the name: one invisible button the player drags to move the row. Returns whether it is held.
    // nameTop is the name's text top within the row.
    private bool DrawLookHandle(AppearanceRecipe recipe, Vector2 size, Vector2 picture, float nameTop, bool worn, string[] problems)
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
        var y = start.Y + nameTop;
        ImGui.PushFont(UiBuilder.IconFont);
        draw.AddText(new Vector2(start.X + picture.X + inset, y), ImGui.GetColorU32(Muted), IconText(FontAwesomeIcon.GripVertical));
        ImGui.PopFont();
        var textX = start.X + LookTextLeft(picture.X);
        var name = FitText(recipe.Name, start.X + size.X - inset - textX);
        var color = problems.Length > 0 ? ImGui.GetColorU32(Warning) : worn ? ImGui.GetColorU32(Success) : ImGui.GetColorU32(ImGuiCol.Text);
        draw.AddText(new Vector2(textX, y), color, name);

        if (hovered && draggedLookId is null)
        {
            var tooltip = string.Join("\n", new[]
            {
                name == recipe.Name ? null : recipe.Name,
                worn ? "Worn on your character." : null,
                recipe.PartnerOnly ? "A partner look: pick it under Partner looks like in a couple emote's details." : null,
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
