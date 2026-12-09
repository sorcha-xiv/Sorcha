using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using static Sorcha.StudioTheme;

namespace Sorcha;

// Editing a saved look. Opening the studio while a look is worn edits that look: its mods are the studio's own layers
// (PenumbraPreview.ActiveLayers), Reset and Undo go back to it as saved, and the footer offers Save to <look>, which
// saves over it (RecipeStore.Update), beside Save as new look. Saved looks' Edit wears a look and opens the parts.
// The worn look on the character stays as saved until a save, so Exit, wearing another look or taking it off with
// unsaved changes asks first, in the footer (DrawDiscardPrompt); Escape and /sorcha go through the same question.
internal sealed partial class SorchaWindow
{
    // What runs once the player agrees to drop the edited look's changes; null while no question is asked.
    private Action? discardThen;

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

    private void DrawFooter(Vector2 position, Vector2 size, float scale)
    {
        if (BeginPanel("Sorcha Actions##Sorcha", position, size, new Vector2(PanelHorizontalPadding, 14f) * scale))
        {
            if (discardThen is not null)
                DrawDiscardPrompt();
            else
                DrawFooterActions(scale);
        }
        EndPanel();
    }

    // Keep this look and Reset, then Undo and Exit. While a look is edited the first button saves over it, and Save as
    // new look joins the second row; it also works without a change, which copies the look.
    private void DrawFooterActions(float scale)
    {
        var compact = ImGui.GetContentRegionAvail().X < 340f * scale;
        var edited = EditedLook;
        var changed = HasLookToKeep;
        var busy = RecipeBusy || requestedAction is not null || closeRequested || !CanEdit;
        ImGui.BeginDisabled(busy || !changed);
        var keepWidth = ShareWidth(0.6f);
        var keepLabel = RecipeBusy ? "Saving..."
            : edited is not null ? FitText($"Save to {edited.Name}", keepWidth - 2f * ImGui.GetStyle().FramePadding.X)
            : compact ? "Keep" : "Keep this look";
        if (PrimaryButton($"{keepLabel}###Keep", ButtonHeight.Action, keepWidth))
            QueueKeepLook(edited);
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(edited is null
                ? changed ? "Save this look and wear it on your character, where sync pairs see it.\nThe studio then closes." : "Preview a change first."
                : changed ? $"Save your changes to {edited.Name} and wear it.\nThe studio then closes." : $"Change something to save it to {edited.Name}.");
        ImGui.SameLine();
        if (SecondaryButton("Reset", ButtonHeight.Action))
        {
            var restored = RestorePreview();
            SetAction(restored ? "Original appearance restored." : "Restoration failed. Retry Exit.", restored);
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(edited is null ? "Undo every preview." : $"Go back to {edited.Name} as it was saved.");
        ImGui.EndDisabled();

        ImGui.BeginDisabled(!CanUndo);
        if (IconButton(FontAwesomeIcon.Reply, "Undo the last change (Ctrl+Z)"))
            UndoLastStep();
        ImGui.EndDisabled();
        if (edited is not null)
        {
            ImGui.SameLine();
            ImGui.BeginDisabled(busy);
            if (SecondaryButton(compact ? "Save as new" : "Save as new look", ButtonHeight.Row, ShareWidth(0.6f)))
                QueueKeepLook(null);
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip($"Save this as a new look and wear it; {edited.Name} stays as it was saved.\nThe studio then closes.");
        }
        ImGui.SameLine();
        ImGui.BeginDisabled(closeRequested);
        if (SecondaryButton(closeRequested ? "Restoring..." : "Exit", ButtonHeight.Row))
            RequestExit();
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(edited is null
                ? "Leave the studio. Previews you did not keep are undone."
                : $"Leave the studio. {edited.Name} stays as it was saved.");
    }

    // In place of the footer's buttons, so nothing else can be clicked in between: Escape answers Keep editing.
    private void DrawDiscardPrompt()
    {
        var top = ImGui.GetCursorPosY();
        var rowHeight = HeightOf(ButtonHeight.Action);
        ImGui.SetCursorPosY(top + (rowHeight - ImGui.GetTextLineHeight()) / 2f);
        ImGui.TextUnformatted(FitText($"Discard your changes to {EditedLook?.Name ?? "this look"}?", ImGui.GetContentRegionAvail().X));
        ImGui.SetCursorPosY(top + rowHeight + ImGui.GetStyle().ItemSpacing.Y);
        if (SecondaryButton("Discard", ButtonHeight.Row, ShareWidth(0.5f)))
            AnswerDiscard(true);
        ImGui.SameLine();
        if (PrimaryButton("Keep editing", ButtonHeight.Row))
            AnswerDiscard(false);
    }
}
