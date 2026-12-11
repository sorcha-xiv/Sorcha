using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace Sorcha;

// The studio's slider row, shared by the Character page's sliders and a pose's partner placement. It is laid out like a
// picker row, the name on the left and the value on the right, in one frame drawn here. The slider is only the row's
// middle, from nameColumn to valueRoom before the end, with a transparent frame, so its grab never covers the name or
// the value.
internal static partial class StudioTheme
{
    // Draws the row's frame and name, then places and sizes the slider. Call the ImGui slider labeled id next, then
    // EndSliderRow with the returned point. The slider stays the last item, for IsItemActive and the like.
    internal static Vector2 BeginSliderRow(string id, string name, float nameColumn, float valueRoom)
    {
        var style = ImGui.GetStyle();
        var padding = style.FramePadding;
        var start = ImGui.GetCursorScreenPos();
        var size = new Vector2(ImGui.GetContentRegionAvail().X, ImGui.GetFrameHeight());
        var draw = ImGui.GetWindowDrawList();
        var frame = ImGuiP.GetActiveID() == ImGui.GetID(id) ? ImGuiCol.FrameBgActive
            : ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(start, start + size) ? ImGuiCol.FrameBgHovered
            : ImGuiCol.FrameBg;
        draw.AddRectFilled(start, start + size, ImGui.GetColorU32(frame), style.FrameRounding);
        if (style.FrameBorderSize > 0f)
            draw.AddRect(start, start + size, ImGui.GetColorU32(ImGuiCol.Border), style.FrameRounding, ImDrawFlags.None, style.FrameBorderSize);
        var textY = start.Y + (size.Y - ImGui.GetTextLineHeight()) / 2f;
        draw.AddText(new Vector2(start.X + padding.X, textY), ImGui.GetColorU32(ImGuiCol.Text), name);

        var trackStart = nameColumn + 2f * padding.X;
        ImGui.SetCursorScreenPos(start with { X = start.X + trackStart });
        ImGui.SetNextItemWidth(MathF.Max(1f, size.X - trackStart - valueRoom));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 0f);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive, Vector4.Zero);
        return new Vector2(start.X + size.X - padding.X, textY);
    }

    // Ends the row: the value, right-aligned at the point BeginSliderRow returned.
    internal static void EndSliderRow(Vector2 valueEnd, string value)
    {
        ImGui.PopStyleColor(3);
        ImGui.PopStyleVar();
        ImGui.GetWindowDrawList().AddText(valueEnd with { X = valueEnd.X - ImGui.CalcTextSize(value).X }, ImGui.GetColorU32(Muted), value);
    }
}
