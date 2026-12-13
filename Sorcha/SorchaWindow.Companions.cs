using System.Numerics;
using Dalamud.Bindings.ImGui;
using static Sorcha.StudioTheme;

namespace Sorcha;

// The game picker drives both lists. Penumbra knows the exact models. XMA offers full-text search,
// so only an explicit pick adds the name to the query. Trying a card never starts another search.
internal sealed partial class SorchaWindow
{
    private const int CompanionsPerPage = 10;
    private CompanionChoice? companionFilter;
    private string companionSearch = string.Empty;
    private int companionPage;
    private IReadOnlyList<CompanionChoice>? companionRows;
    private IReadOnlyList<RecipeLayer>? companionLayers;
    private ulong companionRedrawFrame;
    private ulong companionDrawDeadline;

    private ModCategory CompanionPart => selectedSection < 0 ? ModCategory.None : CurrentCategory.Category & ModCatalog.Companions;

    private void DrawCompanionPicker(float scale)
    {
        var part = CompanionPart;
        var mounts = part == ModCategory.Mounts;
        var shown = brio.ShownCompanion;
        var label = shown?.Name ?? (mounts ? "Try a mount" : "Try a minion");
        var room = ImGui.GetContentRegionAvail().X - HeightOf(ButtonHeight.Row) - 2 * ImGui.GetStyle().FramePadding.X;
        DrawPopupRow(FitText(label, room), brio.CanShowCompanion
            ? "Preview a game model and find mods for it. XIV Mod Archive searches by name."
            : brio.CompanionUnavailable,
            "CompanionPicker", 450f, scale);
        if (!ImGui.BeginPopup("CompanionPicker"))
            return;
        CloseOnEscape();
        if (ImGui.IsWindowAppearing())
            ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(-1);
        if (ImGui.InputTextWithHint("##CompanionSearch", mounts ? "Find a mount" : "Find a minion", ref companionSearch, 100))
        {
            companionPage = 0;
            companionRows = null;
        }
        var rows = companionRows ??= preview.Companions.Search(part, companionSearch);
        DrawPagination(ref companionPage, PageCount(rows.Count, CompanionsPerPage), "CompanionPages");
        if (ImGui.Selectable(mounts ? "All mounts" : "All minions", shown is null))
            PickCompanion(null);
        if (rows.Count == 0)
            ImGui.TextDisabled("Nothing matches this search.");
        var first = companionPage * CompanionsPerPage;
        var size = new Vector2(ImGui.GetTextLineHeight());
        for (var index = first; index < Math.Min(first + CompanionsPerPage, rows.Count); index++)
        {
            var choice = rows[index];
            ImGui.PushID(choice.Id);
            if (GetGameTexture(choice.Icon)?.GetWrapOrDefault() is { } icon)
                ImGui.Image(icon.Handle, size);
            else
                ImGui.Dummy(size);
            ImGui.SameLine();
            if (ImGui.Selectable(FitText(choice.Name, ImGui.GetContentRegionAvail().X), choice == shown))
                PickCompanion(choice);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"{choice.Name} (#{choice.Number})");
            ImGui.PopID();
        }
        ImGui.EndPopup();
    }

    private void PickCompanion(CompanionChoice? choice)
    {
        if (choice == brio.ShownCompanion && choice == companionFilter)
            return;
        if (choice is not null && !brio.CanShowCompanion)
        {
            SetAction(brio.CompanionUnavailable, false);
            return;
        }
        if (!RunPreview(() => ChangeCompanion(choice), () => brio.Status))
            return;
        ResetModSelection();
        companionFilter = choice;
        SetAction(string.Empty, true);
    }

    private string CompanionQuery(string search)
        => companionFilter is { } choice ? (search.Length == 0 ? choice.Name : $"{choice.Name} {search}") : search;

    private void LeaveCompanion()
    {
        if (brio.ShownCompanion is not null && !ChangeCompanion(null))
            SetAction(brio.Status, false);
    }

    private bool ChangeCompanion(CompanionChoice? choice)
    {
        var changed = choice is null ? brio.RestoreCompanion() : brio.ShowCompanion(choice);
        if (!changed)
            return false;
        if (companionFilter is not null && companionFilter != choice)
        {
            companionFilter = null;
            partQueryInputs = null;
            partCardsView = null;
        }
        companionLayers = choice is null ? null : preview.ActiveLayers;
        companionRedrawFrame = 0;
        companionDrawDeadline = choice is null ? 0 : pluginInterface.UiBuilder.FrameCount + VisibleFilesDrawnLimitFrames;
        preview.InvalidateVisibleFiles();
        return true;
    }

    // Switching options, taking off a layer or undoing it changes the collection. Once the rider's
    // redraw settles, recreate the child under the new settings, even when its row did not change.
    private void AdvanceCompanion()
    {
        if (brio.ShownCompanion is not { } choice || choice.Part != CompanionPart)
            return;
        var frame = pluginInterface.UiBuilder.FrameCount;
        if (!ReferenceEquals(companionLayers, preview.ActiveLayers))
        {
            companionLayers = preview.ActiveLayers;
            companionRedrawFrame = frame + EmoteRedrawStartFrames;
        }
        if (companionRedrawFrame != 0 && frame >= companionRedrawFrame && brio.IsModelDrawn)
        {
            companionRedrawFrame = 0;
            if (!ChangeCompanion(choice))
                SetAction(brio.Status, false);
        }
        brio.KeepMinionBesideActor();
        if (companionDrawDeadline == 0)
            return;
        if (brio.CompanionIndex.HasValue)
        {
            companionDrawDeadline = 0;
            preview.InvalidateVisibleFiles();
        }
        else if (frame >= companionDrawDeadline)
        {
            var restored = ChangeCompanion(null);
            companionDrawDeadline = 0;
            SetAction(restored ? "The game did not draw this companion." : brio.Status, false);
        }
    }
}
