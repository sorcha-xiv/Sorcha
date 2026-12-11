using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace Sorcha;

// Text the studio draws every frame, built once: icon glyphs, cut titles and icon-button ids. A steady frame then
// builds no strings for them (uncached, the browse test measured 0.4 to 0.9 KB a card per frame, most of it FitText's
// halving). Only the render thread calls these. The caches that grow with what the player browses are emptied when
// full rather than evicted one by one: a refill costs one frame of the old work.
internal static partial class StudioTheme
{
    private const int MaxCachedTexts = 1024;

    // In their own class, so the offline checks (no Dalamud loaded) can use StudioTheme without loading FontAwesomeIcon.
    private static class Cached
    {
        public static readonly Dictionary<FontAwesomeIcon, string> IconTexts = [];
        public static readonly Dictionary<(string Text, float Width, float FontSize), string> FittedTexts = [];
        public static readonly Dictionary<(FontAwesomeIcon Icon, string Tooltip), string> IconIds = [];
    }

    // The icon's glyph, for text drawn in UiBuilder.IconFont.
    internal static string IconText(FontAwesomeIcon icon)
    {
        if (!Cached.IconTexts.TryGetValue(icon, out var text))
            Cached.IconTexts[icon] = text = icon.ToIconString();
        return text;
    }

    // Draws the icon with its drawn shape centered on center, at fontSize (the icon font's current size when 0). Every
    // icon placed in a box goes through here: a glyph's text box (CalcTextSize: advance width by line height) is not
    // where FontAwesome draws its shape, so centering the box, as ImGui does for a button's label, leaves the shape
    // visibly off-center. The glyph's own bounds are offsets from the text position at the font's size.
    internal static unsafe void DrawIconCentered(ImDrawListPtr draw, FontAwesomeIcon icon, Vector2 center, uint color, float fontSize = 0f)
    {
        ImGui.PushFont(UiBuilder.IconFont);
        var font = ImGui.GetFont();
        var size = fontSize > 0f ? fontSize : ImGui.GetFontSize();
        var text = IconText(icon);
        // ImGui's font owns the glyph; it lives as long as the font atlas, past this call.
        var glyph = font.FindGlyph(text[0]);
        var middle = glyph is null
            ? ImGui.CalcTextSize(text) * (size / ImGui.GetFontSize() / 2f)
            : new Vector2(glyph->X0 + glyph->X1, glyph->Y0 + glyph->Y1) * (size / font.FontSize / 2f);
        draw.AddText(font, size, center - middle, color, text);
        ImGui.PopFont();
    }

    // The text cut to fit the width, ending in "...". The game font has no ellipsis character.
    internal static string FitText(string text, float width)
    {
        var key = (text, width, ImGui.GetFontSize());
        if (Cached.FittedTexts.TryGetValue(key, out var fitted))
            return fitted;
        fitted = Fit(text, width);
        Remember(Cached.FittedTexts, key, fitted);
        return fitted;
    }

    // An icon button's ImGui id, with no visible label (IconButton draws the glyph): its glyph and its tooltip.
    private static string IconId(FontAwesomeIcon icon, string tooltip)
    {
        if (Cached.IconIds.TryGetValue((icon, tooltip), out var id))
            return id;
        id = $"##{IconText(icon)}{tooltip}";
        Remember(Cached.IconIds, (icon, tooltip), id);
        return id;
    }

    private static void Remember<TKey>(Dictionary<TKey, string> cache, TKey key, string text)
        where TKey : notnull
    {
        if (cache.Count >= MaxCachedTexts)
            cache.Clear();
        cache[key] = text;
    }

    private static string Fit(string text, float width)
    {
        if (ImGui.CalcTextSize(text).X <= width)
            return text;
        // The longest start that fits with its dots, by halving: a long title cut one character at a time measured the
        // text once per character.
        var fits = 0;
        var tooLong = text.Length;
        while (fits + 1 < tooLong)
        {
            var middle = (fits + tooLong) / 2;
            if (ImGui.CalcTextSize(text[..middle] + "...").X <= width)
                fits = middle;
            else
                tooLong = middle;
        }
        return text[..fits].TrimEnd() + "...";
    }
}
