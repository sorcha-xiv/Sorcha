using System.Numerics;
using System.Text.RegularExpressions;
using Dalamud.Bindings.ImGui;
using Dalamud.Utility;
using static Sorcha.StudioTheme;

namespace Sorcha;

// A creator's description from a site, as ImGui text that keeps its paragraphs instead of reading as one long one.
// Creators write plain text: line breaks, blank lines between paragraphs, headings set between or
// over rule lines ("==========\nHow to use\n=========="), Markdown bold ("**Important**") that ImGui cannot draw, and
// bare links. Parse keeps each line, turns a short line followed by a rule, or a short line wholly in bold, into a
// heading (dropping its rules and asterisks), drops the asterisks of bold words inside a line, keeps any other rule as
// a separator and a blank line as a gap.
// Draw shows http(s) links as links: hovering one shows its address, a click opens it in the player's own browser.
// The text is a stranger's, so a click never opens what they typed: it opens the address .NET parsed from it, rebuilt
// from its parts (SafeAddress), and the tooltip shows exactly that. An address with user info
// ("https://xivmodarchive.com@evil.example" goes to evil.example) or a host that is not a name stays plain text.
internal static class SiteText
{
    internal enum BlockKind
    {
        Line,
        Heading,
        Gap,
        Rule,
    }

    internal readonly record struct Block(BlockKind Kind, string Text);

    // A word holding a link: the text around it, the link as the creator wrote it, and the address a click opens.
    internal readonly record struct LinkWord(string Before, string Text, string Address, string After);

    // Longer lines next to a rule are text, not a title.
    private const int MaxHeading = 60;
    private const string RuleCharacters = "=-_*~#";
    private static readonly char[] LinkEnd = ['.', ',', ';', ':', '!', '?', ')', ']', '>', '"', '\''];
    private const string Bold = "**";
    // A bold span inside a line: text between two **, starting and ending with a non-space, as Markdown reads it.
    private static readonly Regex BoldSpan = new(@"\*\*(?=\S)(.+?)(?<=\S)\*\*", RegexOptions.CultureInvariant);

    internal static Block[] Parse(string text)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n')
            .Select(OnlineCatalog.DisplayText).ToArray();
        var blocks = new List<Block>();
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index];
            if (line.Length == 0)
            {
                if (blocks.Count > 0 && blocks[^1].Kind != BlockKind.Gap)
                    blocks.Add(new Block(BlockKind.Gap, string.Empty));
            }
            else if (IsRule(line))
            {
                if (!IsHeading(lines, index - 1) && !IsHeading(lines, index + 1) && blocks.Count > 0 && blocks[^1].Kind != BlockKind.Rule)
                    blocks.Add(new Block(BlockKind.Rule, string.Empty));
            }
            else if (BoldHeading(line) is { } heading)
            {
                blocks.Add(new Block(BlockKind.Heading, heading));
            }
            else
            {
                blocks.Add(new Block(IsHeading(lines, index) ? BlockKind.Heading : BlockKind.Line, BoldSpan.Replace(line, "$1")));
            }
        }
        while (blocks.Count > 0 && blocks[^1].Kind is BlockKind.Gap or BlockKind.Rule)
            blocks.RemoveAt(blocks.Count - 1);
        return blocks.ToArray();
    }

    internal static void Draw(IReadOnlyList<Block> blocks)
    {
        foreach (var block in blocks)
        {
            switch (block.Kind)
            {
                case BlockKind.Gap:
                    ImGui.Dummy(new Vector2(1f, ImGui.GetTextLineHeight() * 0.4f));
                    break;
                case BlockKind.Rule:
                    ImGui.Separator();
                    break;
                case BlockKind.Heading:
                    ImGui.Spacing();
                    WrappedText(AccentGold, block.Text);
                    break;
                default:
                    DrawLine(block.Text);
                    break;
            }
        }
    }

    // A line without a link wraps as usual; one with a link is laid out word by word, so the link is an item of its own.
    // Its rows are set with no item spacing between them, so they wrap as tightly as TextWrapped's, and the line ends
    // with the one ItemSpacing any other line has under it.
    private static void DrawLine(string line)
    {
        if (!line.Contains("http", StringComparison.OrdinalIgnoreCase))
        {
            ImGui.TextWrapped(line);
            return;
        }
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, ImGui.GetStyle().ItemSpacing with { Y = 0f });
        DrawLinkLine(line);
        ImGui.PopStyleVar();
        ImGui.Dummy(Vector2.Zero);
    }

    private static void DrawLinkLine(string line)
    {
        var full = ImGui.GetContentRegionAvail().X;
        var right = ImGui.GetCursorPosX() + full;
        var space = ImGui.CalcTextSize(" ").X;
        var first = true;
        foreach (var word in line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var link = SplitLink(word);
            var shown = StudioTheme.FitText(word, full);
            if (!first)
            {
                ImGui.SameLine(0f, space);
                if (ImGui.GetCursorPosX() + ImGui.CalcTextSize(shown).X > right)
                    ImGui.NewLine();
            }
            first = false;
            if (link is not { } part)
            {
                ImGui.TextUnformatted(shown);
                continue;
            }
            if (part.Before.Length > 0)
            {
                ImGui.TextUnformatted(part.Before);
                ImGui.SameLine(0f, 0f);
            }
            DrawLink(part.Address, StudioTheme.FitText(part.Text, MathF.Max(space, right - ImGui.GetCursorPosX() - ImGui.CalcTextSize(part.After).X)));
            if (part.After.Length > 0)
            {
                ImGui.SameLine(0f, 0f);
                ImGui.TextUnformatted(part.After);
            }
        }
    }

    // address is a SafeAddress result; only it is shown in the tooltip and opened.
    private static void DrawLink(string address, string shown)
    {
        ImGui.TextColored(Link, shown);
        if (!ImGui.IsItemHovered())
            return;
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        ImGui.GetWindowDrawList().AddLine(new Vector2(min.X, max.Y), max, ImGui.GetColorU32(Link));
        ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        ImGui.SetTooltip(address);
        if (ImGui.IsItemClicked())
            Util.OpenLink(address);
    }

    // A word's http(s) link with what surrounds it ("(https://a.b/c)." gives "(", the link and ")."); null when the
    // word holds no link SafeAddress accepts.
    internal static LinkWord? SplitLink(string word)
    {
        var start = word.IndexOf("https://", StringComparison.OrdinalIgnoreCase);
        if (start < 0)
            start = word.IndexOf("http://", StringComparison.OrdinalIgnoreCase);
        if (start < 0)
            return null;
        var end = word.Length;
        while (end > start && LinkEnd.Contains(word[end - 1]))
            end--;
        var link = word[start..end];
        return SafeAddress(link) is { } address ? new LinkWord(word[..start], link, address, word[end..]) : null;
    }

    // The address to open for a link a creator wrote: http or https, a host name (no IP literal), no user info, rebuilt
    // from the parsed parts with the host in its ASCII (punycode) form, so a look-alike Unicode host shows what it is.
    internal static string? SafeAddress(string link)
        => Uri.TryCreate(link, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            && uri.HostNameType == UriHostNameType.Dns && uri.UserInfo.Length == 0
            ? $"{uri.Scheme}://{uri.IdnHost}{(uri.IsDefaultPort ? string.Empty : $":{uri.Port}")}{uri.PathAndQuery}{uri.Fragment}"
            : null;

    private static bool IsRule(string line)
        => line.Length >= 3 && RuleCharacters.Contains(line[0]) && line.All(character => character == line[0]);

    // A short line wholly in bold ("**How to install**"), as the heading's text; null for any other line.
    private static string? BoldHeading(string line)
    {
        if (line.Length <= 2 * Bold.Length || !line.StartsWith(Bold, StringComparison.Ordinal) || !line.EndsWith(Bold, StringComparison.Ordinal))
            return null;
        var text = line[Bold.Length..^Bold.Length].Trim();
        return text.Length is > 0 and <= MaxHeading && !text.Contains(Bold, StringComparison.Ordinal) ? text : null;
    }

    // A short line with a rule under it, starting the text or after a blank line or a rule.
    private static bool IsHeading(string[] lines, int index)
        => index >= 0 && index + 1 < lines.Length
            && lines[index].Length is > 0 and <= MaxHeading && !IsRule(lines[index]) && IsRule(lines[index + 1])
            && (index == 0 || lines[index - 1].Length == 0 || IsRule(lines[index - 1]));

#if DEBUG
    public static void SelfCheck()
    {
        var blocks = Parse("Intro line.\nSecond line.\n\n==========\nHow to use\n==========\nShort step\n\nTitle\n-----\nBody\n\n*****\nEnd\n\n");
        Block[] expected =
        [
            new(BlockKind.Line, "Intro line."),
            new(BlockKind.Line, "Second line."),
            new(BlockKind.Gap, string.Empty),
            new(BlockKind.Heading, "How to use"),
            new(BlockKind.Line, "Short step"),
            new(BlockKind.Gap, string.Empty),
            new(BlockKind.Heading, "Title"),
            new(BlockKind.Line, "Body"),
            new(BlockKind.Gap, string.Empty),
            new(BlockKind.Rule, string.Empty),
            new(BlockKind.Line, "End"),
        ];
        if (!blocks.SequenceEqual(expected)
            || !Parse("**Important**\nBody with **bold** words\n**Bold** start, plain end\n\n**Title**\n=====\nx\n** **\n2 ** 3").SequenceEqual([
                new(BlockKind.Heading, "Important"),
                new(BlockKind.Line, "Body with bold words"),
                new(BlockKind.Line, "Bold start, plain end"),
                new(BlockKind.Gap, string.Empty),
                new(BlockKind.Heading, "Title"),
                new(BlockKind.Line, "x"),
                new(BlockKind.Line, "** **"),
                new(BlockKind.Line, "2 ** 3")])
            || Parse("**" + new string('a', MaxHeading + 1) + "**").Single() != new Block(BlockKind.Line, new string('a', MaxHeading + 1))
            || Parse("A\r\nB").Length != 2
            || Parse(string.Empty).Length != 0
            || SplitLink("(https://discord.gg/abc).") != new LinkWord("(", "https://discord.gg/abc", "https://discord.gg/abc", ").")
            || SplitLink("Feedback:") is not null
            || SplitLink("javascript:https://x") != new LinkWord("javascript:", "https://x", "https://x/", string.Empty)
            || SplitLink("https://") is not null
            || SplitLink("https://xivmodarchive.com@evil.example/a") is not null
            || SplitLink("https://user:pass@evil.example") is not null
            || SplitLink("http://127.0.0.1:8080/x") is not null
            || SafeAddress("https://exämple.com/p?q=1#top") != "https://xn--exmple-cua.com/p?q=1#top"
            || SafeAddress("HTTPS://Example.com:8443/a b") != "https://example.com:8443/a%20b")
        {
            throw new InvalidOperationException("Sorcha's site text self-check failed.");
        }
    }
#endif
}
