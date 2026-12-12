using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using static Sorcha.StudioTheme;

namespace Sorcha;

// Editing a saved look. Opening the studio while a look is worn edits that look: its mods are the studio's own layers
// (PenumbraPreview.ActiveLayers), Undo and Undo every change go back to it as saved, and the footer offers Save to <look>, which
// saves over it (RecipeStore.Update), beside Save as new look. Saved looks' Edit wears a look and opens the parts.
// The worn look on the character stays as saved until a save, so Exit, wearing another look or taking it off with
// unsaved changes asks first, in the footer (DrawDiscardPrompt); Escape and /sorcha go through the same question.
// Keep this look and Save as new look ask for the new look's name first, also in the footer (DrawLookNamePrompt).
internal sealed partial class SorchaWindow
{
    // What runs once the player agrees to drop the edited look's changes; null while no question is asked.
    private Action? discardThen;
    // The new look's name while the footer asks for it; null otherwise.
    private string? newLookName;
    private bool newLookNameFocus;

    private bool FooterBusy => RecipeBusy || requestedAction is not null || closeRequested || !CanEdit;

    // The saved look the studio edits: the worn one, while it is in Saved looks.
    private AppearanceRecipe? EditedLook
        => wear.WornRecipeId is { } id ? recipeStore.Recipes.FirstOrDefault(recipe => recipe.Id == id) : null;

    // Whether the studio shows something other than what the character wears: a native change, another stack than the
    // worn look's, or another butt size. An undo back to the worn look has none.
    private bool HasLookToKeep
        => glamourer.HasLookChanges || (preview.IsActive && !SameLayers(preview.ActiveLayers, preview.WornLayers)) || butt.Shown != butt.Worn;

    // Runs then at once, or asks first when it would drop changes to the edited look.
    private void ConfirmDiscard(Action then)
    {
        if (EditedLook is not null && HasLookToKeep && !closeRequested)
            discardThen = then;
        else
            then();
    }

    // Exit, Escape and /sorcha; tests and Keep this look close through Close directly.
    private void RequestExit() => ConfirmDiscard(Close);

    // The prompt's two buttons; /sorcha test edit answers through the same call.
    private void AnswerDiscard(bool discard)
    {
        var then = discardThen;
        discardThen = null;
        if (discard)
            then?.Invoke();
    }

    // Saved looks' Edit. Wearing another look waits for the next frame, like Wear, so it never runs mid-draw.
    private void EditLookClicked(AppearanceRecipe recipe)
    {
        if (wear.WornRecipeId == recipe.Id)
            EditSavedLook(recipe);
        else
            ConfirmDiscard(() => requestedAction = () => EditSavedLook(recipe));
    }

    // Saved looks' Edit: the worn look is already in the studio, so it only goes to the parts.
    private void EditSavedLook(AppearanceRecipe recipe)
    {
        if (wear.WornRecipeId != recipe.Id)
        {
            WearSavedLook(recipe);
            if (wear.WornRecipeId != recipe.Id)
                return;
        }
        selectedSection = 0;
        selectedCategory = 0;
        SelectCategory();
    }

    // The inspector's last row, under its list (SorchaWindow.Panels.cs), outside the list's disabled state so Exit and
    // the prompts' answers stay clickable while a save or an action runs.
    private void DrawFooter()
    {
        if (discardThen is not null)
            DrawDiscardPrompt();
        else if (newLookName is not null)
            DrawLookNamePrompt();
        else
            DrawFooterActions();
    }

    // One row, so the footer takes one button's height (FooterHeight): Undo and Undo every change, Keep this look, Save as
    // new look while a look is edited, then Exit. While a look is edited the main button saves over it; Save as new look
    // also works without a change, which copies the look, and so does Save to <look> for a look a partner wears without
    // its body (PartnerLook.LacksBody), which records it.
    private void DrawFooterActions()
    {
        var edited = EditedLook;
        var changed = HasLookToKeep;
        var refresh = !changed && edited is not null && PartnerLook.LacksBody(edited);
        var busy = FooterBusy;
        var rowTop = ImGui.GetCursorPosY();
        // The icons are one Row high, centered on the row's Action buttons. SameLine puts the next item at the line's
        // first item's height, the icons' here, so every button after them is moved back up to rowTop.
        ImGui.SetCursorPosY(rowTop + (HeightOf(ButtonHeight.Action) - HeightOf(ButtonHeight.Row)) / 2f);
        ImGui.BeginDisabled(!CanUndo);
        if (IconButton(FontAwesomeIcon.Reply, "Undo the last change (Ctrl+Z)"))
            UndoLastStep();
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.BeginDisabled(busy || !changed);
        if (IconButton(FontAwesomeIcon.History, "Undo every change\n\nBack to your character as it looks outside the studio."))
        {
            var restored = RestorePreview();
            SetAction(restored ? "Original appearance restored." : "Restoration failed. Retry Exit.", restored);
        }
        ImGui.EndDisabled();

        ImGui.SameLine();
        ImGui.SetCursorPosY(rowTop);
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var keepWidth = ImGui.GetContentRegionAvail().X - FitWidth("Exit", "Restoring...") - spacing;
        var newLabel = "Save as new look";
        if (edited is not null)
        {
            // The long label only while the main button keeps its whole label beside it.
            if (keepWidth - FitWidth(newLabel) - spacing < FitWidth($"Save to {edited.Name}"))
                newLabel = "Save as new";
            keepWidth -= FitWidth(newLabel) + spacing;
        }
        ImGui.BeginDisabled(busy || !changed && !refresh);
        var keepLabel = RecipeBusy ? "Saving..."
            : FitText(edited is not null ? $"Save to {edited.Name}" : "Keep this look", keepWidth - 2f * ImGui.GetStyle().FramePadding.X);
        if (PrimaryButton($"{keepLabel}###Keep", ButtonHeight.Action, keepWidth))
        {
            if (edited is null)
                AskLookName();
            else
                QueueKeepLook(edited);
        }
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(edited is null
                ? changed ? "Save this look and wear it on your character, where sync pairs see it.\nThe studio then closes." : "Preview a change first."
                : changed ? $"Save your changes to {edited.Name} and wear it.\nThe studio then closes."
                : refresh ? $"Save {edited.Name} again so a partner in it shows your body mod under its outfit.\nThe studio then closes."
                : $"Change something to save it to {edited.Name}.");
        if (edited is not null)
        {
            ImGui.SameLine();
            ImGui.SetCursorPosY(rowTop);
            ImGui.BeginDisabled(busy);
            if (SecondaryButton(newLabel, ButtonHeight.Action, FitWidth(newLabel)))
                AskLookName();
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip($"Save this as a new look and wear it; {edited.Name} stays as it was saved.\nThe studio then closes.");
        }
        ImGui.SameLine();
        ImGui.SetCursorPosY(rowTop);
        ImGui.BeginDisabled(closeRequested);
        if (SecondaryButton(closeRequested ? "Restoring..." : "Exit", ButtonHeight.Action))
            RequestExit();
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(edited is null
                ? "Leave the studio. Previews you did not keep are undone."
                : $"Leave the studio. {edited.Name} stays as it was saved.");
    }

    // In place of the footer's buttons, on the same single row, so nothing else can be clicked in between: Escape
    // answers Keep editing.
    private void DrawDiscardPrompt()
    {
        var top = ImGui.GetCursorPosY();
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var discardWidth = FitWidth("Discard");
        var keepWidth = FitWidth("Keep editing");
        var buttonsX = ImGui.GetContentRegionMax().X - discardWidth - spacing - keepWidth;
        ImGui.SetCursorPosY(top + (HeightOf(ButtonHeight.Action) - ImGui.GetTextLineHeight()) / 2f);
        ImGui.TextUnformatted(FitText($"Discard changes to {EditedLook?.Name ?? "this look"}?", buttonsX - ImGui.GetCursorPosX() - spacing));
        ImGui.SameLine();
        ImGui.SetCursorPos(new Vector2(buttonsX, top));
        if (SecondaryButton("Discard", ButtonHeight.Action, discardWidth))
            AnswerDiscard(true);
        ImGui.SameLine();
        // SameLine would put it at the question's height, the line's first item.
        ImGui.SetCursorPosY(top);
        if (PrimaryButton("Keep editing", ButtonHeight.Action, keepWidth))
            AnswerDiscard(false);
    }

    // Keep this look and Save as new look: the footer asks for the name, filled in with the one Sorcha would give.
    private void AskLookName()
    {
        newLookName = NewLookName(preview.ActiveLayers);
        newLookNameFocus = true;
    }

    // The name prompt's Save; /sorcha test edit saves through it too. An emptied name gets RecipeStore's dated one.
    private void SaveNamedLook()
    {
        var name = newLookName;
        newLookName = null;
        QueueKeepLook(null, name);
    }

    // In place of the footer's buttons, on the same single row, like the discard question: Enter or Save keeps the look
    // under the name, Escape or Cancel goes back to the footer.
    private void DrawLookNamePrompt()
    {
        var top = ImGui.GetCursorPosY();
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var saveWidth = FitWidth("Save");
        var cancelWidth = FitWidth("Cancel");
        var busy = FooterBusy;
        ImGui.SetCursorPosY(top + (HeightOf(ButtonHeight.Action) - ImGui.GetFrameHeight()) / 2f);
        // Asked once: asking again while the field has the keyboard would select its text again every frame.
        if (newLookNameFocus)
        {
            ImGui.SetKeyboardFocusHere();
            newLookNameFocus = false;
        }
        var name = newLookName ?? string.Empty;
        ImGui.SetNextItemWidth(MathF.Max(1f, ImGui.GetContentRegionAvail().X - saveWidth - cancelWidth - 2f * spacing));
        var entered = ImGui.InputTextWithHint("##LookName", "Look name", ref name, 256,
            ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll);
        newLookName = name;
        // The studio's own Escape waits while the field has the keyboard, so the field's Escape is answered here.
        var cancelled = ImGui.IsItemDeactivated() && ImGui.IsKeyPressed(ImGuiKey.Escape);
        ImGui.SameLine();
        ImGui.SetCursorPosY(top);
        ImGui.BeginDisabled(busy);
        var saved = PrimaryButton("Save", ButtonHeight.Action, saveWidth);
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.SetCursorPosY(top);
        if (SecondaryButton("Cancel", ButtonHeight.Action, cancelWidth) || cancelled)
            newLookName = null;
        else if (saved || entered && !busy)
            SaveNamedLook();
    }
}
