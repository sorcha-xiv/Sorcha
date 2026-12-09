using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

namespace Sorcha;

// Text the studio draws every frame, built once: icon glyphs, cut titles and icon-button labels. A steady frame then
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
        public static readonly Dictionary<(FontAwesomeIcon Icon, string Tooltip), string> IconLabels = [];
    }

    // The icon's glyph, for text drawn in UiBuilder.IconFont.
    internal static string IconText(FontAwesomeIcon icon)
    {
        if (!Cached.IconTexts.TryGetValue(icon, out var text))
            Cached.IconTexts[icon] = text = icon.ToIconString();
        return text;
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

    // An icon button's ImGui label: its glyph, with the tooltip as its id.
    private static string IconLabel(FontAwesomeIcon icon, string tooltip)
    {
        if (Cached.IconLabels.TryGetValue((icon, tooltip), out var label))
            return label;
        label = $"{IconText(icon)}##{tooltip}";
        Remember(Cached.IconLabels, (icon, tooltip), label);
        return label;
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
