using Dalamud.Bindings.ImGui;

namespace Sorcha;

// The search box at the top of a picker's popup or combo, matched by PickerFilter. It takes the keyboard when the picker
// opens, Enter chooses the one choice left and closes the picker, and Escape in it closes the picker at once (the
// studio's own Escape, CloseOnEscape, waits while a text field has the keyboard). Unpaged lists (glasses, dyes, a mod's
// gear and options, the partner's choices) share choiceSearch, shown only for a long list and cleared each time a picker
// opens; the paged item and companion pickers filter their own lists and keep their own text.
internal sealed partial class SorchaWindow
{
    private string choiceSearch = string.Empty;
    private bool choiceSearchEntered;
    private int choicesShown;
    // Set when a picker opens and cleared once its box takes the keyboard: a list still loading when the picker opens
    // (the game's glasses load on the first open) shows its box frames later, after the opening frame.
    private bool choiceSearchFocus;

    // The box in the open picker; true when its text changed. focus: the box takes the keyboard. entered: Enter was
    // pressed in it this frame.
    private static bool DrawSearchBox(ref string text, string hint, bool focus, out bool entered)
    {
        if (focus)
            ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(-1);
        var before = text;
        entered = ImGui.InputTextWithHint("##PickerSearch", hint, ref text, 100, ImGuiInputTextFlags.EnterReturnsTrue);
        if (ImGui.IsItemDeactivated() && ImGui.IsKeyPressed(ImGuiKey.Escape))
            ImGui.CloseCurrentPopup();
        return text != before;
    }

    // First in an open picker with count choices to search; a picker's fixed first choices ("None", "Keep your own")
    // are not counted and always show.
    private void BeginChoiceSearch(int count)
    {
        choicesShown = 0;
        choiceSearchEntered = false;
        if (ImGui.IsWindowAppearing())
            (choiceSearch, choiceSearchFocus) = (string.Empty, true);
        if (count <= PickerFilter.LongList)
        {
            choiceSearch = string.Empty;
            return;
        }
        DrawSearchBox(ref choiceSearch, "Search", choiceSearchFocus, out choiceSearchEntered);
        choiceSearchFocus = false;
    }

    // Whether the choice named name shows under the search.
    private bool ChoiceShows(string name)
    {
        if (!PickerFilter.Matches(name, choiceSearch))
            return false;
        choicesShown++;
        return true;
    }

    // After the choices: Enter was pressed while exactly one showed. The caller chooses it and closes the picker.
    private bool ChoiceEntered => choiceSearchEntered && choicesShown == 1;
}
