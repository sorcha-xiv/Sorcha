using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Glamourer.Api.Enums;
using static Sorcha.StudioTheme;

namespace Sorcha;

// The game's equipment on Character > Outfit as one picker row per slot, in the game's equipment order. A row names its
// slot on the left and shows the worn item's name and icon on the right; its popup holds that slot's items only, with
// their own search (SorchaWindow.PickerSearch.cs) and a paged icon grid, and stays open while items are tried, like the other picker rows
// (NativeControls.cs). The worn item's dye swatches sit right of its row (SorchaWindow.Dyes.cs). Game items stay
// secondary to mods: they live on this Character page and never share a pager with a site's.
internal sealed partial class SorchaWindow
{
    private const int GameItemsPerPage = 36;
    private const int GameItemColumns = 6;

    // The slots with the names the game's own glamour windows use.
    private static readonly (ApiEquipSlot Slot, string Name)[] OutfitSlots =
    [
        (ApiEquipSlot.Head, "Head"), (ApiEquipSlot.Body, "Body"), (ApiEquipSlot.Hands, "Hands"),
        (ApiEquipSlot.Legs, "Legs"), (ApiEquipSlot.Feet, "Feet"), (ApiEquipSlot.Ears, "Earrings"),
        (ApiEquipSlot.Neck, "Necklace"), (ApiEquipSlot.Wrists, "Bracelets"), (ApiEquipSlot.RFinger, "Right ring"),
        (ApiEquipSlot.LFinger, "Left ring"), (ApiEquipSlot.MainHand, "Main hand"), (ApiEquipSlot.OffHand, "Off hand"),
    ];

    // The slot the search and page belong to: opening another slot's row starts them again.
    private ApiEquipSlot gameItemSlot = ApiEquipSlot.Unknown;
    private string gameItemSearch = string.Empty;
    private int gameItemPage;

    private void DrawGameItems(float scale)
    {
        if (!GlamourerPreview.HasItems(CurrentCategory.Category))
            return;
        ImGui.PushID("GameItems");
        foreach (var (slot, name) in OutfitSlots)
            DrawSlotRow(slot, name, scale);
        ImGui.PopID();
    }

    // One slot's row, then the two dye swatches of what the slot shows, Nothing included, as in Glamourer. The game's dye
    // count is not asked: mods dye what vanilla does not, such as a body mod's nails through Nothing on Hands or Feet,
    // or a mod's undyeable item. Room for the swatches stays while the slot's item is unknown, so every row's picker is
    // as wide and the swatches line up.
    private void DrawSlotRow(ApiEquipSlot slot, string name, float scale)
    {
        ImGui.PushID(name);
        var item = glamourer.WornItem(slot);
        var height = HeightOf(ButtonHeight.Row);
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var rowWidth = ImGui.GetContentRegionAvail().X;
        var width = rowWidth - 2f * (height + spacing);
        var start = ImGui.GetCursorScreenPos();
        if (SurfaceButton("##Slot", new Vector2(width, height)))
        {
            if (gameItemSlot != slot)
                (gameItemSlot, gameItemSearch, gameItemPage) = (slot, string.Empty, 0);
            ImGui.OpenPopup("Items");
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(item?.Name ?? "Nothing worn");

        var draw = ImGui.GetWindowDrawList();
        var padding = ImGui.GetStyle().FramePadding;
        draw.AddText(start + padding, ImGui.GetColorU32(ImGuiCol.Text), name);
        var tight = StudioSpacing.Tight * scale;
        var icon = new Vector2(height - 2f * tight);
        var iconStart = start + new Vector2(width - padding.X - icon.X, tight);
        if (item is not null && GetGameTexture(item.IconId)?.GetWrapOrDefault() is { } wrap)
            draw.AddImage(wrap.Handle, iconStart, iconStart + icon);
        var room = iconStart.X - spacing - (start.X + padding.X + ImGui.CalcTextSize(name).X + spacing);
        var label = FitText(item?.Name ?? "Nothing", room);
        draw.AddText(new Vector2(iconStart.X - spacing - ImGui.CalcTextSize(label).X, start.Y + padding.Y), ImGui.GetColorU32(Muted), label);

        // The popup takes the whole row's width, swatches included, so its grid keeps GameItemColumns readable icons.
        PlacePickerPopup(start, rowWidth, height, 520f, scale);
        if (ImGui.BeginPopup("Items"))
        {
            CloseOnEscape();
            DrawSlotItems(slot);
            ImGui.EndPopup();
        }

        ImGui.SameLine();
        if ((item ?? WornNothing(slot)) is { } dyed)
            DrawDyeSwatches(dyed, 2, height, scale, null);
        else
            ImGui.Dummy(new Vector2(height));
        ImGui.PopID();
    }

    private NativeItem? WornNothing(ApiEquipSlot slot)
        => GlamourerPreview.NothingFor(slot) is { } nothing && glamourer.IsSelected(nothing) ? nothing : null;

    // The slot's items, Nothing first on armor and accessory slots (GlamourerPreview.NothingFor): a search and a paged
    // grid of their icons; a click puts the item on, and a click on the item already on, or Enter with one item found,
    // closes the popup.
    private void DrawSlotItems(ApiEquipSlot slot)
    {
        if (DrawSearchBox(ref gameItemSearch, "Search the game's items", ImGui.IsWindowAppearing(), out var entered))
            gameItemPage = 0;
        var items = glamourer.ItemsFor(slot, gameItemSearch);
        if (entered && items is [var only])
        {
            if (!glamourer.IsSelected(only))
                PreviewNative(only);
            ImGui.CloseCurrentPopup();
        }
        var pages = PageCount(items.Count, GameItemsPerPage);
        gameItemPage = Math.Clamp(gameItemPage, 0, pages - 1);
        if (items.Count == 0)
            ImGui.TextDisabled("Nothing matches this search.");
        DrawPagination(ref gameItemPage, pages, "GameItemPages");
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var cell = (ImGui.GetContentRegionAvail().X - (GameItemColumns - 1) * spacing) / GameItemColumns;
        var first = gameItemPage * GameItemsPerPage;
        var count = Math.Min(GameItemsPerPage, items.Count - first);
        for (var index = 0; index < count; index++)
        {
            var item = items[first + index];
            if (DrawGameItem(item, cell))
            {
                if (glamourer.IsSelected(item))
                    ImGui.CloseCurrentPopup();
                else
                    PreviewNative(item);
            }
            if ((index + 1) % GameItemColumns != 0 && index + 1 < count)
                ImGui.SameLine();
        }
    }

    // A full-width row named label, with a chevron, that opens popup under it (PlacePickerPopup). The caller's
    // BeginPopup(popup) must follow at once. The Glasses row (SorchaWindow.Glasses.cs) uses it.
    private static void DrawPopupRow(string label, string tooltip, string popup, float maxHeight, float scale)
    {
        var width = ImGui.GetContentRegionAvail().X;
        var height = HeightOf(ButtonHeight.Row);
        var start = ImGui.GetCursorScreenPos();
        if (SurfaceButton("##Picker", new Vector2(width, height)))
            ImGui.OpenPopup(popup);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(tooltip);
        var draw = ImGui.GetWindowDrawList();
        var padding = ImGui.GetStyle().FramePadding;
        draw.AddText(start + padding, ImGui.GetColorU32(ImGuiCol.Text), label);
        // In a row-high square at the right, like a Current appearance header's chevron.
        DrawIconCentered(draw, FontAwesomeIcon.ChevronDown, start + new Vector2(width - height / 2f, height / 2f), ImGui.GetColorU32(Muted));
        PlacePickerPopup(start, width, height, maxHeight, scale);
    }

    // A picker row's popup goes under the row at width and at most maxHeight (unscaled) tall, or above the row when the
    // screen has more room there, so a low row's popup does not run past the screen's bottom. The
    // caller's BeginPopup must follow at once: it takes the position, and clears it while the popup is closed.
    private static void PlacePickerPopup(Vector2 rowStart, float width, float rowHeight, float maxHeight, float scale)
    {
        var gap = StudioSpacing.Hairline * scale;
        var viewport = ImGui.GetMainViewport();
        var below = viewport.WorkPos.Y + viewport.WorkSize.Y - (rowStart.Y + rowHeight + gap);
        var above = rowStart.Y - gap - viewport.WorkPos.Y;
        var height = maxHeight * scale;
        var opensAbove = below < height && above > below;
        if (opensAbove)
            ImGui.SetNextWindowPos(rowStart - new Vector2(0f, gap), ImGuiCond.Always, new Vector2(0f, 1f));
        else
            ImGui.SetNextWindowPos(rowStart + new Vector2(0f, rowHeight + gap));
        ImGui.SetNextWindowSizeConstraints(new Vector2(width, 0f), new Vector2(width, MathF.Min(height, opensAbove ? above : below)));
    }

    // One item's icon, or for Nothing (no icon) the crossed-out cell Glasses' "None" uses; the one on the character is
    // outlined.
    private bool DrawGameItem(NativeItem item, float size)
    {
        ImGui.PushID($"{item.Slot}:{item.Id}");
        var start = ImGui.GetCursorScreenPos();
        var clicked = GetGameTexture(item.IconId)?.GetWrapOrDefault() is { } icon
            ? ImGui.ImageButton(icon.Handle, new Vector2(size - 2f), Vector2.Zero, Vector2.One, 1, Vector4.Zero, Vector4.One)
            : SurfaceButton("##Item", new Vector2(size));
        if (item.IconId == 0)
            DrawNoneMark(start, size);
        if (ImGui.IsItemHovered())
            PickerChoiceTooltip(item.Name);
        if (glamourer.IsSelected(item))
            DrawChosenOutline(start, new Vector2(size));
        ImGui.PopID();
        return clicked;
    }
}
