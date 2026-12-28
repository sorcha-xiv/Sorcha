using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using static Sorcha.StudioTheme;

namespace Sorcha;

// Editing a saved look. Opening the studio while a look is worn edits that look: its mods are the studio's own layers
// (PenumbraPreview.ActiveLayers), Undo and Undo every change go back to it as saved, and the footer offers Save to <look>, which
// saves over it (RecipeStore.Update), beside Save as new look. Saved looks' Edit wears a look and opens the parts.
// The worn look on the character stays as saved until a save, so Exit, wearing another look or taking it off with
// unsaved changes asks first, in the footer (DrawDiscardPrompt); Escape and /sorcha go through the same question. A new
// look asks the same way, since nothing else keeps it once the studio closes.
// Keep this look and Save as new look ask for the new look's name first, also in the footer (DrawLookNamePrompt).
// Ctrl+S presses the footer's main button, or the name prompt's Save; a text field does not stop it, since Ctrl+S edits
// no text.
internal sealed partial class SorchaWindow
{
    // What runs once the player agrees to drop the edited look's changes; null while no question is asked.
    private Action? discardThen;
    // The new look's name while the footer asks for it; null otherwise.
    private string? newLookName;
    private bool newLookNameFocus;

    private static readonly Working Saving = new("Saving");
    private static readonly Working SavingAfterFit = new("Saving once the fit is done");
    private static readonly Working Restoring = new("Restoring your session");

    private bool FooterBusy => RecipeBusy || keepAfterFit is not null || requestedAction is not null || closeRequested || !CanEdit;

    // The saved look the studio edits: the one the character has on, while it is in Saved looks.
    private AppearanceRecipe? EditedLook
        => wear.WornNowId is { } id ? recipeStore.Recipes.FirstOrDefault(recipe => recipe.Id == id) : null;

    // Whether the studio shows something other than what the character wears: a native change, another stack than the
    // worn look's, or another butt size. An undo back to the worn look has none.
    private bool HasLookToKeep
        => glamourer.HasLookChanges || (preview.IsActive && !SameLayers(preview.ActiveLayers, preview.WornLayers)) || butt.Shown != butt.Worn;

    // Runs then at once, or asks first when it would drop the studio's look: changes to the edited look, or a new look.
    private void ConfirmDiscard(Action then)
    {
        if (HasLookToKeep && !closeRequested)
            discardThen = then;
        else
            then();
    }

    // Exit, Escape and /sorcha; tests close through Close directly. Leaving on purpose drops the
    // unsaved look (SorchaWindow.Draft.cs); a close the player did not ask for, such as GPose ending, keeps it.
    private void RequestExit() => ConfirmDiscard(() =>
    {
        ForgetDraft();
        Close();
    });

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
        if (wear.WornNowId == recipe.Id)
            EditSavedLook(recipe);
        else
            ConfirmDiscard(() => requestedAction = () => EditSavedLook(recipe));
    }

    // Saved looks' Edit: the worn look is already in the studio, so it only goes to the parts.
    private void EditSavedLook(AppearanceRecipe recipe)
    {
        if (wear.WornNowId != recipe.Id)
        {
            WearSavedLook(recipe);
            if (wear.WornNowId != recipe.Id)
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
        else if (DraftOffer is not null)
            DrawDraftPrompt();
        else
            DrawFooterActions();
    }

    // One row, so the footer takes one button's height (FooterHeight): Undo and Undo every change, Keep this look, Save as
    // new look while a look is edited, then Exit. While a look is edited the main button saves over it; Save as new look
    // also works without a change, which copies the look.
    private void DrawFooterActions()
    {
        var edited = EditedLook;
        var changed = HasLookToKeep;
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
        ImGui.BeginDisabled(busy || (!changed && brio.ShownCompanion is null));
        if (IconButton(FontAwesomeIcon.History, "Undo every change"))
        {
            var restored = RestorePreview();
            SetAction(restored ? "Original appearance restored." : "Restoration failed. Retry Exit.", restored);
        }
        ImGui.EndDisabled();

        ImGui.SameLine();
        ImGui.SetCursorPosY(rowTop);
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var keepWidth = ImGui.GetContentRegionAvail().X - FitWidth("Exit") - spacing;
        var newLabel = "Save as new look";
        if (edited is not null)
        {
            // The long label only while the main button keeps its whole label beside it.
            if (keepWidth - FitWidth(newLabel) - spacing < FitWidth($"Save to {edited.Name}"))
                newLabel = "Save as new";
            keepWidth -= FitWidth(newLabel) + spacing;
        }
        var canKeep = !busy && changed;
        ImGui.BeginDisabled(!canKeep);
        var keepLabel = FitText(edited is not null ? $"Save to {edited.Name}" : "Keep this look", keepWidth - 2f * ImGui.GetStyle().FramePadding.X);
        // Saving shows the working mark alone, the player having just clicked it; its tooltip says whether it waits for a fit.
        var keepWorking = keepAfterFit is not null ? SavingAfterFit : KeepRunning ? Saving : null;
        if (PrimaryButton($"{keepLabel}###Keep", ButtonHeight.Action, keepWidth, keepWorking) || canKeep && SaveShortcutPressed())
        {
            if (edited is null)
                AskLookName();
            else
                QueueKeepLook(edited);
        }
        ImGui.EndDisabled();
        if (keepWorking is null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(changed ? "Save and wear (Ctrl+S)" : edited is null ? "Preview a change first" : "Change something first");
        if (edited is not null)
        {
            ImGui.SameLine();
            ImGui.SetCursorPosY(rowTop);
            ImGui.BeginDisabled(busy);
            if (SecondaryButton(newLabel, ButtonHeight.Action, FitWidth(newLabel)))
                AskLookName();
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip($"{edited.Name} stays unchanged");
        }
        ImGui.SameLine();
        ImGui.SetCursorPosY(rowTop);
        ImGui.BeginDisabled(closeRequested);
        if (SecondaryButton("Exit", ButtonHeight.Action, working: closeRequested ? Restoring : null))
            RequestExit();
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered())
            // With details open, Escape closes them first.
            ImGui.SetTooltip((edited is null ? "Undo previews and leave" : "Leave without saving") + (ShownDetails() is null ? " (Esc)" : string.Empty));
    }

    // In place of the footer's buttons, on the same single row, so nothing else can be clicked in between: Escape
    // answers Keep editing.
    private void DrawDiscardPrompt()
    {
        var question = EditedLook is { } edited ? $"Discard changes to {edited.Name}?" : "Discard this look?";
        if (DrawFooterQuestion(question, "Discard", "Keep editing", primaryTooltip: "Back to your look (Esc)") is { } keep)
            AnswerDiscard(!keep);
    }

    // A question on the footer's single row, its answers on the right: true for the primary answer, false for the
    // secondary one, null while unanswered.
    private static bool? DrawFooterQuestion(string question, string secondary, string primary, bool primaryEnabled = true, string? primaryTooltip = null)
    {
        var top = ImGui.GetCursorPosY();
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var secondaryWidth = FitWidth(secondary);
        var primaryWidth = FitWidth(primary);
        var buttonsX = ImGui.GetContentRegionMax().X - secondaryWidth - spacing - primaryWidth;
        ImGui.SetCursorPosY(top + (HeightOf(ButtonHeight.Action) - ImGui.GetTextLineHeight()) / 2f);
        ImGui.TextUnformatted(FitText(question, buttonsX - ImGui.GetCursorPosX() - spacing));
        ImGui.SameLine();
        ImGui.SetCursorPos(new Vector2(buttonsX, top));
        bool? answer = null;
        if (SecondaryButton(secondary, ButtonHeight.Action, secondaryWidth))
            answer = false;
        ImGui.SameLine();
        // SameLine would put it at the question's height, the line's first item.
        ImGui.SetCursorPosY(top);
        ImGui.BeginDisabled(!primaryEnabled);
        if (PrimaryButton(primary, ButtonHeight.Action, primaryWidth))
            answer = true;
        ImGui.EndDisabled();
        if (primaryTooltip is not null && ImGui.IsItemHovered())
            ImGui.SetTooltip(primaryTooltip);
        return answer;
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
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("Save and wear (Enter)");
        ImGui.SameLine();
        ImGui.SetCursorPosY(top);
        var back = SecondaryButton("Cancel", ButtonHeight.Action, cancelWidth);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Back without saving (Esc)");
        if (back || cancelled)
            newLookName = null;
        else if (saved || (entered || SaveShortcutPressed()) && !busy)
            SaveNamedLook();
    }

    private bool SaveShortcutPressed() => ShortcutPressed(ImGuiKey.S, keys.SavePressed);

    // A Ctrl shortcut that also works inside a text field. Only on the press itself, so holding the keys acts once. ImGui
    // sees the key only while a text field has the keyboard; elsewhere it comes from the game's key buffer (StudioKeys),
    // which also keeps it from GPose.
    private static bool ShortcutPressed(ImGuiKey key, bool pressedOutsideText)
    {
        var io = ImGui.GetIO();
        return io.WantTextInput ? io.KeyCtrl && ImGui.IsKeyPressed(key, false) : pressedOutsideText;
    }
}
