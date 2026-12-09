using System.Numerics;
using Dalamud.Bindings.ImGui;
using static Sorcha.StudioTheme;

namespace Sorcha;

// The game's glasses (GlamourerPreview.Glasses.cs) as a Glasses row under the slot rows on Character > Outfit. Its popup is
// one grid of the glasses' icons, "None" first; a click puts them on at once and the popup stays open, like a slot's items.
internal sealed partial class SorchaWindow
{
    private void DrawGlasses(float scale)
    {
        if ((CurrentCategory.Category & ModCategory.Clothing) == 0 || !glamourer.CanSetGlasses)
            return;
        ImGui.PushID("Glasses");
        DrawPopupRow("Glasses", "Put on or take off glasses", "GlassesGrid", 520f, scale);
        if (ImGui.BeginPopup("GlassesGrid"))
        {
            CloseOnEscape();
            var all = glamourer.AllGlasses;
            if (all.Count == 0)
                ImGui.TextDisabled("Loading the game's glasses...");
            var spacing = ImGui.GetStyle().ItemSpacing.X;
            var cell = (ImGui.GetContentRegionAvail().X - (GameItemColumns - 1) * spacing) / GameItemColumns;
            var worn = glamourer.GlassesWorn;
            if (DrawGlassesCell(null, worn == 0, cell, scale))
                RunPreview(() => glamourer.SetGlasses(null), () => glamourer.Status);
            for (var index = 0; index < all.Count; index++)
            {
                // "None" holds the first cell, so each glasses' cell is index + 1.
                if ((index + 1) % GameItemColumns != 0)
                    ImGui.SameLine();
                var glasses = all[index];
                if (DrawGlassesCell(glasses, worn == glasses.Id, cell, scale))
                    RunPreview(() => glamourer.SetGlasses(glasses), () => glamourer.Status);
            }
            ImGui.EndPopup();
        }
        ImGui.PopID();
    }

    // One pair's icon, or the crossed-out "None" cell for null; the pair worn is outlined.
    private bool DrawGlassesCell(NativeGlasses? glasses, bool worn, float size, float scale)
    {
        ImGui.PushID(glasses?.Id ?? 0);
        var start = ImGui.GetCursorScreenPos();
        var clicked = glasses is not null && GetGameTexture(glasses.IconId)?.GetWrapOrDefault() is { } icon
            ? ImGui.ImageButton(icon.Handle, new Vector2(size - 2f), Vector2.Zero, Vector2.One, 1, Vector4.Zero, Vector4.One)
            : SurfaceButton("##Glasses", new Vector2(size));
        if (glasses is null)
        {
            var inset = size * 0.3f;
            ImGui.GetWindowDrawList().AddLine(start + new Vector2(size - inset, inset), start + new Vector2(inset, size - inset), ImGui.GetColorU32(Muted), 1.5f * scale);
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(glasses?.Name ?? "No glasses");
        if (worn)
            ImGui.GetWindowDrawList().AddRect(start, start + new Vector2(size), ImGui.GetColorU32(AccentGold), 3f * scale, ImDrawFlags.None, 2f * scale);
        ImGui.PopID();
        return clicked;
    }
}
