using System.Text;

namespace Sorcha;

// The text of a problem report (SorchaWindow.ProblemReport.cs collects it), and the GitHub issue it goes into. Sorcha sends
// nothing: the report goes to the clipboard, since it is far longer than an address can carry, and the player pastes and
// submits it. It is one code block, so GitHub and Discord read no mention, link or markup in other people's text, and
// every line goes through FitReport.Plain, which takes out any place on the PC.
internal static class ProblemReport
{
    internal sealed record Section(string Title, IReadOnlyList<string> Lines);

    // GitHub refuses an issue of more than 65,536 characters; the rest is for what the player writes.
    private const int MaxLength = 50_000;
    private const int MaxLine = 400;
    private const string Cut = "(cut here: the report is too long)";

    public static readonly string IssueAddress = $"{FitReport.NewIssue}?title=Problem%3A+&body={FitReport.Escape("""
        ### What did you do, and what happened instead?



        This report is public. Please attach no mod files and no explicit pictures.

        ### Paste the copied report here (Ctrl+V)


        """.ReplaceLineEndings("\n"))}";

    public static string Text(IEnumerable<Section> sections)
    {
        var text = new StringBuilder("```text\n");
        foreach (var section in sections)
        {
            foreach (var line in section.Lines.Select(line => $"  {FitReport.Plain(line, MaxLine)}").DefaultIfEmpty("  none").Prepend(section.Title))
            {
                if (text.Length + line.Length > MaxLength)
                    return text.Append(Cut).Append("\n```").ToString();
                text.Append(line).Append('\n');
            }
        }
        return text.Append("```").ToString();
    }

#if DEBUG
    public static void SelfCheck()
    {
        var text = Text([new("Mod", ["Dress ``` @someone\nsecond", @"Cannot read C:\Users\Some One\mods\legs.mdl"]), new("Warnings", [])]);
        if (text != "```text\nMod\n  Dress ''' @someone second\n  Cannot read (path)\nWarnings\n  none\n```")
            throw new InvalidOperationException("A problem report must be one code block of plain lines, with no path.");
        var longest = Text([new("Layers", [.. Enumerable.Repeat(new string('a', 900), 400)])]);
        if (longest.Length > MaxLength + 100 || !longest.EndsWith($"{Cut}\n```", StringComparison.Ordinal))
            throw new InvalidOperationException("A problem report must stay short enough for a GitHub issue, and say when it was cut.");
        if (IssueAddress.Length > 2000 || IssueAddress.Any(character => character is ' ' or '#' or '\n'))
            throw new InvalidOperationException("The address of a new issue must be one Windows opens.");
    }
#endif
}
