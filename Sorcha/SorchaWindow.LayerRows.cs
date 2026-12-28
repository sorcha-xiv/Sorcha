using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using static Sorcha.StudioTheme;

namespace Sorcha;

// The Current look page's rows (SorchaWindow.CurrentLook.cs): a mod's picture, a grip and its name, then its remove icon.
// A click opens the mod's settings (OpenLayer); a drag moves the row within its part, and the top mod wins wherever two
// replace the same file. The rows follow the pointer and Penumbra gets the new order once, on release, as one undo step. A
// row that stands alone in its part has nothing to trade places with there, so it has no grip. The order on screen is
// always one the studio applies (PenumbraPreview.StudioOrder), so a base never passes above its recolor.
// A line under the name says why the mod does not show as made: "Hidden by" is file-level (the last measurement found none
// of the layer's files on the actor), a built tattoo laid over another skin than the one shown is flagged
// (SorchaWindow.StaleTattoos.cs), and a body fit names what it was fitted to. Emote mods and the bust size mod are never
// marked hidden: an emote's animation files load only while it plays, and the bust mod has no files, only shape edits.
// A body mod on in the Penumbra collection has a row without a grip or a remove icon (DrawCollectionBody), since Sorcha
// does not change the collection.
internal sealed partial class SorchaWindow
{
    // A row being dragged: the studio's layers when the drag began, and the order on screen now.
    private sealed record LayerDrag(IReadOnlyList<RecipeLayer> From, IReadOnlyList<RecipeLayer> Order);

    private LayerDrag? layerDrag;

    // Half again a row: a picture that shows which mod it is, and room for two lines of text.
    private static float LayerRowHeight => MathF.Round(1.5f * HeightOf(ButtonHeight.Row));

    private static float LayerPictureWidth => LayerRowHeight * 16f / 9f;

    // One part's rows; returns whether one of them is being dragged.
    private bool DrawPartLayers(CurrentStack stack, int[] members, float scale)
    {
        var top = ImGui.GetCursorScreenPos().Y;
        int? dragged = null;
        for (var row = 0; row < members.Length; row++)
        {
            if (DrawLayerRow(stack, members[row], members.Length > 1, scale))
                dragged = row;
        }
        if (dragged is not { } from)
            return false;
        DragLayer(stack, members, from, LookOrder.RowAt(ImGui.GetMousePos().Y, top, LayerRowHeight + RowGap, members.Length));
        return true;
    }

    // Returns whether the row is being dragged.
    private bool DrawLayerRow(CurrentStack stack, int index, bool movable, float scale)
    {
        var layer = stack.Layers[index];
        var mod = stack.Choices[index];
        var rowHeight = HeightOf(ButtonHeight.Row);
        var start = ImGui.GetCursorScreenPos();
        // ImGui asserts on a zero-size button.
        var size = new Vector2(MathF.Max(rowHeight + 1f, ImGui.GetContentRegionAvail().X), LayerRowHeight);
        ImGui.PushID(layer.ModDirectory);
        var clicked = ImGui.InvisibleButton("##Layer", size with { X = size.X - rowHeight });
        var hovered = ImGui.IsItemHovered() && layerDrag is null;
        // A press becomes a drag once the pointer has moved past ImGui's threshold, so a click still opens the mod.
        var dragging = ImGui.IsItemActive() && (layerDrag is not null || movable && ImGui.IsMouseDragging(ImGuiMouseButton.Left));
        // The release that ends a drag also counts as the button's click.
        if (clicked && layerDrag is null)
            OpenLayer(layer);

        var rowHovered = layerDrag is null && ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem) && ImGui.IsMouseHoveringRect(start, start + size);
        var look = new CardLook(stack.Names[index], mod is null ? null : InstalledPicture(mod),
            mod?.Categories ?? (SizeBoost.IsAnyLayer(layer) ? ModCategory.Body : ModCategory.None), false, false, string.Empty, null,
            PictureComing: mod is not null && InstalledPictureComing(mod));
        var (line, warns) = LayerLine(stack, index);
        var (nameCut, lineCut) = DrawRowFace(start, size, look, RowFill(layer.ModDirectory, rowHovered, dragging), movable, line, warns, scale);

        if (dragging)
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeNs);
        else if (hovered && movable && ImGui.GetMousePos().X - start.X is var x && x >= LayerPictureWidth && x < LookTextLeft(LayerPictureWidth))
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeNs);
            ImGui.SetTooltip("Drag to reorder. The top mod wins.");
        }
        else if (hovered)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            HoverLayer(stack, index, look, nameCut, lineCut ? line : null, start.Y, scale);
        }

        ImGui.SetCursorScreenPos(start + new Vector2(size.X - rowHeight, (size.Y - rowHeight) / 2f));
        if (IconButton(FontAwesomeIcon.Times, "Remove from the preview"))
            RemoveMod(layer.ModDirectory);
        // The row's full height, so the next row starts below the picture whatever was drawn last.
        ImGui.SetCursorScreenPos(start);
        ImGui.Dummy(new Vector2(1f, size.Y));
        ImGui.PopID();
        return dragging;
    }

    // A body mod on in the Penumbra collection. Its details offer Preview, which adds it to the look, so a player with
    // several bodies on can settle it there.
    private void DrawCollectionBody(ModChoice mod, float scale)
    {
        var settled = CurrentBody.Label.Length > 0;
        var start = ImGui.GetCursorScreenPos();
        // ImGui asserts on a zero-size button.
        var size = new Vector2(MathF.Max(1f, ImGui.GetContentRegionAvail().X), LayerRowHeight);
        if (ImGui.InvisibleButton($"##Body{mod.Directory}", size) && layerDrag is null)
            OpenRowMod(mod.Directory, mod.Name);
        var hovered = ImGui.IsItemHovered() && layerDrag is null;
        var line = settled ? "On in Penumbra" : "One of several bodies on";
        var look = new CardLook(mod.Name, InstalledPicture(mod), mod.Categories, false, false,
            settled ? "Clothes are matched to this body." : "Preview the body you wear to match clothes to it.", null, PictureComing: InstalledPictureComing(mod));
        var (nameCut, _) = DrawRowFace(start, size, look, RowFill(mod.Directory, hovered, false), false, line, !settled, scale);
        if (!hovered)
            return;
        ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        if (ShownDetails() is null)
            HoverCard($"layer:{mod.Directory}", look, start.Y, scale);
        else
            ImGui.SetTooltip(nameCut ? $"{mod.Name}\n{look.Summary}" : look.Summary);
    }

    // Behind a row: held, under the pointer, or the mod whose details show.
    private Vector4? RowFill(string directory, bool hovered, bool dragging)
        => dragging ? SelectionActive
            : hovered ? SelectionHovered
            : selectedOnlineKey.Length == 0 && IsSelectedMod(selectedModDirectory, directory) && ShownDetails() is not null ? SelectionBackground : null;

    // A row's fill, picture, grip, name and line under it. The remove icon's column stays free of text and the grip's is
    // empty on a row that cannot move, so every name starts and ends at the same place. Returns which texts were cut.
    private (bool Name, bool Line) DrawRowFace(Vector2 start, Vector2 size, CardLook look, Vector4? fill, bool movable, string? line, bool warns, float scale)
    {
        var draw = ImGui.GetWindowDrawList();
        if (fill is { } color)
            draw.AddRectFilled(start, start + size, ImGui.GetColorU32(color), ThemeRounding * scale);
        DrawCardPicture(draw, look, start, new Vector2(LayerPictureWidth, size.Y), scale);

        var textLeft = LookTextLeft(LayerPictureWidth);
        if (movable)
            DrawIconCentered(draw, FontAwesomeIcon.GripVertical, start + new Vector2((LayerPictureWidth + textLeft) / 2f, size.Y / 2f), ImGui.GetColorU32(Muted));

        var textWidth = size.X - HeightOf(ButtonHeight.Row) - StudioSpacing.Inset * scale - textLeft;
        var name = FitText(look.Title, textWidth);
        var shownLine = line is null ? null : FitText(line, textWidth);
        var font = ImGui.GetFontSize();
        var gap = StudioSpacing.Hairline * scale;
        var textTop = start.Y + (size.Y - (line is null ? font : 2f * font + gap)) / 2f;
        draw.AddText(new Vector2(start.X + textLeft, textTop), ImGui.GetColorU32(ImGuiCol.Text), name);
        if (shownLine is not null)
            draw.AddText(new Vector2(start.X + textLeft, textTop + font + gap), ImGui.GetColorU32(warns ? Warning : Muted), shownLine);
        return (name != look.Title, shownLine != line);
    }

    // The line under a mod's name, and whether it warns. Nothing is measured for the order a drag shows.
    private (string? Text, bool Warns) LayerLine(CurrentStack stack, int index)
    {
        if (staleTattoos.Contains(stack.Layers[index].ModDirectory))
            return ("Made for another skin", true);
        if (layerDrag is null && stack.MayHide[index] && HiddenLayerNote(index, stack.Layers, stack.Conflicts, preview.VisibleFiles) is { } hidden)
            return (hidden, true);
        return (stack.Fitted[index], false);
    }

    // Like a card in the list, a row previews its mod's picture, name and what it changes, then what the row does not say:
    // the mods it wins over, what a hidden recolor or a stale tattoo needs, and cutLine, the row's line when it was cut. A
    // size layer and a mod Penumbra no longer lists have no card, so they keep a text tooltip, shown only when it says
    // more than the row; so does every row while the details panel shows, which the preview would cover.
    private void HoverLayer(CurrentStack stack, int index, CardLook look, bool nameCut, string? cutLine, float rowTop, float scale)
    {
        var directory = stack.Layers[index].ModDirectory;
        var mod = stack.Choices[index];
        var hidden = stack.MayHide[index] && HiddenLayerNote(index, stack.Layers, stack.Conflicts, preview.VisibleFiles) is not null;
        var notes = stack.Conflicts.Where(conflict => conflict.Winner == index)
            .Select(conflict => $"Wins over {stack.Names[conflict.Loser]} on {Summarize(conflict.SharedItems)}.")
            .Prepend(mod is null ? null : installedSummaries.GetValue(mod.AffectedItems, Summarize))
            .Append(cutLine)
            .Append(hidden ? NeedHint(directory) : null)
            .Append(staleTattoos.Contains(directory) ? StaleTattooNote : null)
            .Where(note => note is { Length: > 0 });
        if (mod is not null && ShownDetails() is null)
        {
            HoverCard($"layer:{directory}", look with { Summary = string.Join("\n", notes) }, rowTop, scale);
            return;
        }
        var text = string.Join("\n", nameCut ? notes.Prepend(stack.Names[index]) : notes);
        if (text.Length > 0)
            ImGui.SetTooltip(text);
    }

    // Moves the held row to the row under the pointer, on screen only. The studio's own rules apply to the order at once
    // (a base stays under its recolors), so the row stops where the release would leave it.
    private void DragLayer(CurrentStack stack, int[] members, int from, int to)
    {
        layerDrag ??= new LayerDrag(preview.ActiveLayers, stack.Active);
        if (to == from)
            return;
        var order = preview.StudioOrder(LayerOrder.Move(stack.Layers, stack.FitOf, members[from], members[to]));
        if (!order.SequenceEqual(stack.Layers))
            layerDrag = layerDrag with { Order = order };
    }

    private void DropLayer()
    {
        var drag = layerDrag;
        layerDrag = null;
        if (drag is not null && CanEdit && !drag.Order.SequenceEqual(drag.From))
            ApplyLayerOrder(drag.Order);
    }

    private bool ApplyLayerOrder(IReadOnlyList<RecipeLayer> order)
        => RunPreview(() => preview.ApplyLayers(order, brio.Actor, "Mod order changed."), () => preview.Status);
}
