using System.Text;
using System.Text.RegularExpressions;

namespace Sorcha;

// The text of a problem report (SorchaWindow.ProblemReport.cs collects it). Sorcha sends nothing: the report goes to the
// clipboard, and the player pastes it where they ask for help. It is one code block, so Discord and GitHub read no mention,
// link or markup in other people's text, and every line goes through Plain, which takes out any place on the PC.
internal static partial class ProblemReport
{
    internal sealed record Section(string Title, IReadOnlyList<string> Lines);

    // Still fits a GitHub issue (65,536 characters) with what the player writes.
    private const int MaxLength = 50_000;
    // Sorcha Refit says up to about 500 characters of a garment, the skin that still shows last.
    private const int MaxLine = 600;
    private const string Cut = "(cut here: the report is too long)";

    public static string Text(IEnumerable<Section> sections)
    {
        var text = new StringBuilder("```text\n");
        foreach (var section in sections)
        {
            foreach (var line in section.Lines.Select(line => $"  {Plain(line)}").DefaultIfEmpty("  none").Prepend(section.Title))
            {
                if (text.Length + line.Length > MaxLength)
                    return text.Append(Cut).Append("\n```").ToString();
                text.Append(line).Append('\n');
            }
        }
        return text.Append("```").ToString();
    }

    // One line of at most MaxLine characters, without backticks or any place on the PC.
    private static string Plain(string text)
    {
        var line = LocalPath().Replace(text, "(path)").Replace('`', '\'').ReplaceLineEndings(" ").Trim();
        return line.Length <= MaxLine ? line : line[..MaxLine].TrimEnd() + "...";
    }

    // A drive or network path, which can hold the Windows user name, up to a quote or the line's end since its folders can
    // have spaces.
    [GeneratedRegex("""(?:\b[A-Za-z]:[\\/]|\\\\)[^"\r\n]*""", RegexOptions.CultureInvariant)]
    private static partial Regex LocalPath();

#if DEBUG
    public static void SelfCheck()
    {
        var text = Text([new("Mod", ["Dress ``` @someone\nsecond", @"Cannot read C:\Users\Some One\mods\legs.mdl"]), new("Warnings", [])]);
        if (text != "```text\nMod\n  Dress ''' @someone second\n  Cannot read (path)\nWarnings\n  none\n```")
            throw new InvalidOperationException("A problem report must be one code block of plain lines, with no path.");
        var longest = Text([new("Layers", [.. Enumerable.Repeat(new string('a', 900), 400)])]);
        if (longest.Length > MaxLength + 100 || !longest.EndsWith($"{Cut}\n```", StringComparison.Ordinal))
            throw new InvalidOperationException("A problem report must stay short enough to paste, and say when it was cut.");
    }
#endif
}
