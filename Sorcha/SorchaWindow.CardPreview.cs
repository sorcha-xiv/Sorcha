using System.Diagnostics;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using static Sorcha.StudioTheme;

namespace Sorcha;

// A card's hover preview, showing its picture bigger than a card allows. Once the pointer
// rests on a card for CardPreviewDelay, its picture shows beside the list, level with the card, with its name and
// Summary; it replaces the card's text tooltip. Its width follows the picture's resolution: at least CardPreviewWidth,
// and up to the picture's own width, within the details column (StudioLayout.Details), so a large picture is not
// shrunk and a small one is not blown up further. It reads nothing from a site: an XIV Mod Archive card's picture is
// the search result's 355x200 thumbnail the card already shows (already above its own size at CardPreviewWidth), unless
// the player opened that card before, in this session or an earlier one (XmaSearch.KnownPicture), whose page picture
// (1920x1080) the details panel fetched and kept on disk; that one fills the column (CardLook.LargePicture).
// It is an ImGui tooltip, so it draws over every panel, takes no input and never moves the focus. ImGui has one tooltip
// window per frame, so nothing else may set a tooltip while it shows: DrawCard skips it over the card's action icon,
// whose own tooltip would merge into it. While a details panel shows, no card previews (DrawCard): the preview would
// cover the panel, which already shows its card bigger. A Current appearance row previews its mod the same way,
// opening right of the navigation panel instead (HoverLayer, SorchaWindow.CurrentLook.cs).
internal sealed partial class SorchaWindow
{
    private static readonly TimeSpan CardPreviewDelay = TimeSpan.FromSeconds(0.25);
    // Unscaled. About XMA's thumbnail width at the studio's usual 1.25 scale.
    private const float CardPreviewWidth = 440f;

    // The card under the pointer and since when; a card not hovered on the previous frame starts its delay again.
    private string hoveredCard = string.Empty;
    private long hoveredSince;
    private ulong hoveredFrame;
    // Where the details panel goes (StudioLayout.Details); the preview takes the same column.
    private StudioPanel cardPanelArea;
    // The navigation panel's column; a Current appearance row's preview opens right of it.
    private StudioPanel navigationPanelArea;

    // left: the preview's left edge, or null for the right side of the details column.
    private void HoverCard(string id, CardLook look, float cardTop, float scale, float? left = null)
    {
        var frame = pluginInterface.UiBuilder.FrameCount;
        if (hoveredCard != id || hoveredFrame + 1 < frame)
        {
            hoveredCard = id;
            hoveredSince = Stopwatch.GetTimestamp();
        }
        hoveredFrame = frame;
        if (cardPanelArea.Size.X <= 0f)
            return;
        // Asked for from the first hovered frame, so a picture kept on disk is loaded by the time the preview shows and
        // the preview opens at its final size instead of growing when it arrives.
        var large = look.LargePicture?.Invoke();
        var largeLoaded = GetTexture(large)?.GetWrapOrDefault() is not null;
        if (Stopwatch.GetElapsedTime(hoveredSince) < CardPreviewDelay || ImGui.IsMouseDown(ImGuiMouseButton.Left))
            return;
        DrawCardPreview(largeLoaded ? look with { ThumbnailPath = large } : look, cardTop, scale, left);
    }

    private void DrawCardPreview(CardLook look, float cardTop, float scale, float? left)
    {
        var padding = new Vector2(StudioSpacing.Gap) * scale;
        var spacing = ImGui.GetStyle().ItemSpacing.Y;
        // A card without a picture previews its text only: its part's icon blown up to the preview's size shows nothing.
        var pictureWidth = GetTexture(look.ThumbnailPath)?.GetWrapOrDefault()?.Size.X ?? 0f;
        var hasPicture = pictureWidth > 0f;
        var width = MathF.Min(cardPanelArea.Size.X, MathF.Max(CardPreviewWidth * scale, pictureWidth + 2f * padding.X));
        var inner = width - 2f * padding.X;
        var pictureSize = new Vector2(inner, inner * 9f / 16f);
        // Measured before drawing, so a card near the bottom gets a preview that ends on screen from its first frame.
        var height = 2f * padding.Y + (hasPicture ? pictureSize.Y + spacing : 0f) + ImGui.CalcTextSize(look.Title, false, inner).Y
            + (look.Summary.Length > 0 ? spacing + ImGui.CalcTextSize(look.Summary, false, inner).Y : 0f);
        var bottom = ImGui.GetMainViewport().WorkPos.Y + ImGui.GetMainViewport().WorkSize.Y;
        var top = MathF.Max(cardPanelArea.Position.Y, MathF.Min(cardTop, bottom - height - StudioSpacing.Inset * scale));
        ImGui.SetNextWindowPos(new Vector2(left ?? cardPanelArea.End.X - width, top), ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, padding);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupRounding, ThemeRounding * scale);
        ImGui.PushStyleColor(ImGuiCol.PopupBg, PanelBackground);
        ImGui.BeginTooltip();
        if (hasPicture)
        {
            DrawCardPicture(ImGui.GetWindowDrawList(), look, ImGui.GetCursorScreenPos(), pictureSize, scale);
            ImGui.Dummy(pictureSize);
        }
        else
        {
            // Keeps the preview at its width; the text alone would shrink it to the title.
            ImGui.Dummy(new Vector2(inner, 0f));
        }
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + inner);
        ImGui.TextColored(AccentGoldBright, look.Title);
        if (look.Summary.Length > 0)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, Muted);
            ImGui.TextUnformatted(look.Summary);
            ImGui.PopStyleColor();
        }
        ImGui.PopTextWrapPos();
        ImGui.EndTooltip();
        ImGui.PopStyleColor();
        ImGui.PopStyleVar(2);
    }
}
