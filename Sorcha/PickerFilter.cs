using System.Globalization;

namespace Sorcha;

// The text search of the studio's pickers (SorchaWindow.PickerSearch.cs). A name matches when it holds every word of the
// query in any order, ignoring case and accents, since item names follow the game client's language: "black round"
// finds "Round Glasses (Black)" and "lunettes a" finds "Lunettes à monture". It allocates nothing, so a picker can match
// its whole list every frame it is open.
internal static class PickerFilter
{
    // Lists longer than this get a search box; shorter ones are read at a glance.
    public const int LongList = 12;

    private const CompareOptions Loose = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;

    public static bool Matches(string name, string query)
    {
        var text = query.AsSpan();
        foreach (var range in text.Split(' '))
        {
            var word = text[range];
            if (!word.IsEmpty && CultureInfo.InvariantCulture.CompareInfo.IndexOf(name.AsSpan(), word, Loose) < 0)
                return false;
        }
        return true;
    }

#if DEBUG
    public static void SelfCheck()
    {
        const string glasses = "Round Glasses (Black)";
        if (!Matches(glasses, string.Empty) || !Matches(glasses, "   ") || !Matches(glasses, "black round")
            || !Matches(glasses, "GLASS") || !Matches(glasses, " round  black ") || Matches(glasses, "black square")
            || Matches(glasses, "rounds") || !Matches("Lunettes à monture", "lunettes a") || !Matches("Café", "CAFE"))
            throw new InvalidOperationException("Picker search must match every word, ignoring case and accents.");
    }
#endif
}
