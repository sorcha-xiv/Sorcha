using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace Sorcha;

// Sorcha's menu standard, for a popup of actions opened from a row's menu icon or by right-clicking the row (Saved
// looks). Items are ImGui Selectables or MenuItems, whose highlight reaches half the ItemSpacing past their text on every
// side, so the menu sets ItemSpacing to twice the theme's FramePadding:
// - each item is one Row high, like the buttons beside the menu icon, its text FramePadding inside its highlight, and
//   the highlights of stacked items touch;
// - the highlights span the menu less a Tight inset on every side, and MenuSeparator's line spans them a Tight step
//   from the items above and below.
// A menu is drawn inside a panel, so without its own style it would take the panel's padding (StudioSpacing.Panel)
// around items packed by the list's RowGap.
internal static partial class StudioTheme
{
    // One pixel at every scale, like ImGui's own separators.
    private const float MenuLine = 1f;

    // The menu's popup, closed by Escape (CloseOnEscape). Draw its items only when this returns true, then call
    // EndMenuPopup.
    internal static bool BeginMenuPopup(string id)
    {
        var frame = ImGui.GetStyle().FramePadding;
        var inset = StudioSpacing.Tight * ImGuiHelpers.GlobalScale;
        // Both before the popup begins: a window takes its padding and its menu columns' spacing there.
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, 2f * frame);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, frame + new Vector2(inset));
        var open = ImGui.BeginPopup(id);
        // Tooltips over the items keep the studio's padding.
        ImGui.PopStyleVar();
        if (!open)
        {
            ImGui.PopStyleVar();
            return false;
        }
        // ImGui 1.88 (Dalamud's) clips a window's content half its padding inside its edges, which would cut the
        // highlights short of the Tight inset; EndMenuPopup pops this.
        var start = ImGui.GetWindowPos();
        ImGui.PushClipRect(start, start + ImGui.GetWindowSize(), false);
        CloseOnEscape();
        return true;
    }

    internal static void EndMenuPopup()
    {
        ImGui.PopClipRect();
        ImGui.EndPopup();
        ImGui.PopStyleVar();
    }

    // A line between groups of a menu's items, as wide as their highlights.
    internal static void MenuSeparator()
    {
        var spacing = ImGui.GetStyle().ItemSpacing;
        var gap = StudioSpacing.Tight * ImGuiHelpers.GlobalScale;
        var cursor = ImGui.GetCursorScreenPos();
        // The edges of a Selectable's highlight: the cursor is the rounded-down half of ItemSpacing below the item
        // above's highlight, and the highlight takes that half on the left and the rest on the right.
        var half = new Vector2(MathF.Floor(spacing.X / 2f), MathF.Floor(spacing.Y / 2f));
        var top = cursor.Y - half.Y + gap;
        var left = cursor.X - half.X;
        var right = cursor.X + ImGui.GetContentRegionAvail().X + spacing.X - half.X;
        ImGui.GetWindowDrawList().AddRectFilled(new Vector2(left, top), new Vector2(right, top + MenuLine), ImGui.GetColorU32(ImGuiCol.Separator));
        // The next item's highlight starts a gap below the line.
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, spacing with { Y = 0f });
        ImGui.Dummy(new Vector2(1f, 2f * gap + MenuLine));
        ImGui.PopStyleVar();
    }
}
