using System.IO.Compression;
using System.Text.RegularExpressions;

namespace Sorcha;

// The report behind the flag beside a fit (SorchaWindow.BodyFitAuto.cs): a new issue on Sorcha's public GitHub page,
// opened filled in in the player's own browser. Sorcha sends nothing: the player reads it, adds to it and submits it, or
// closes the page. It names the mod, its XIV Mod Archive page when known, the fit, the versions and what was said of each
// garment, never the character or a file's place on the PC (LocalPath). A fit mod carries what was said of its garments
// in NotesEntry, so a fit made in an earlier session can still be reported in full.
internal static partial class FitReport
{
    public const string NotesEntry = "fit-notes.txt";
    internal const string NewIssue = "https://github.com/sorcha-xiv/Sorcha/issues/new";
    // Windows refuses to open an address of about 2,080 characters or more, so long texts are cut until it fits.
    private const int MaxAddress = 2000;
    // How Sorcha Refit says that a finished fit shows more skin through its cloth than the garment did as made
    // (docs/refit-ipc.md in the Proteus fork).
    private const string MoreSkin = "More skin shows through than as made";
    // An outfit has at most ten gear models.
    private const int MaxNotes = 10;
    private static readonly int[] TextLimits = [600, 300, 200, 150, 100, 70, 40];

    // page is empty when unknown; fit is what the fit goes from and onto ("Rue+ M on RueXB+ Small").
    public static string Address(string modName, string page, string fit, string versions, IReadOnlyList<string> notes, bool failed)
    {
        foreach (var limit in TextLimits)
        {
            if (Build(modName, page, fit, versions, notes, failed, limit) is { Length: <= MaxAddress } address)
                return address;
        }
        return Build(modName, page, fit, versions, [], failed, TextLimits[^1]);
    }

    // What was said of each garment of an installed fit; empty for a fit made before fits kept it.
    public static string[] ReadNotes(string modFolder)
    {
        try
        {
            return [.. File.ReadLines(Path.Combine(modFolder, NotesEntry)).Take(MaxNotes)];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public static bool ShowsMoreSkin(IEnumerable<string> notes) => notes.Any(note => note.Contains(MoreSkin, StringComparison.Ordinal));

    public static void WriteNotes(ZipArchive archive, IReadOnlyList<string> notes)
    {
        if (notes.Count == 0)
            return;
        using var writer = new StreamWriter(archive.CreateEntry(NotesEntry).Open());
        foreach (var note in notes)
            writer.WriteLine(note.ReplaceLineEndings(" "));
    }

    // Names and notes are other people's text: shown as code, so GitHub reads no mention, link or markup in them.
    private static string Build(string modName, string page, string fit, string versions, IReadOnlyList<string> notes, bool failed, int limit)
    {
        var nameLimit = Math.Min(limit, 80);
        var name = Plain(modName, nameLimit);
        var body = $"""
            ### {(failed ? "The fit failed. Anything to add?" : "What looks wrong, and where?")}



            This report is public. Please attach no mod files and no explicit pictures.

            - Mod: `{name}` {page}
            - Fit: `{Plain(fit, nameLimit)}`
            - {versions}
            """;
        if (notes.Count > 0)
            body += $"\n\n```text\n{string.Join('\n', notes.Take(MaxNotes).Select(note => Plain(note, limit)))}\n```";
        return $"{NewIssue}?title={Escape($"{(failed ? "Failed fit" : "Fit")}: {name}")}&body={Escape(body.ReplaceLineEndings("\n"))}";
    }

    // One line of at most limit characters, without backticks or any place on the PC.
    internal static string Plain(string text, int limit)
    {
        var line = LocalPath().Replace(text, "(path)").Replace('`', '\'').ReplaceLineEndings(" ").Trim();
        return line.Length <= limit ? line : line[..limit].TrimEnd() + "...";
    }

    // A space takes one character as "+", three as "%20".
    internal static string Escape(string text) => Uri.EscapeDataString(text).Replace("%20", "+", StringComparison.Ordinal);

    // A drive or network path, which can hold the Windows user name, up to a quote or the line's end since its folders can
    // have spaces.
    [GeneratedRegex("""(?:\b[A-Za-z]:[\\/]|\\\\)[^"\r\n]*""", RegexOptions.CultureInvariant)]
    private static partial Regex LocalPath();

#if DEBUG
    public static void SelfCheck()
    {
        const string page = "https://www.xivmodarchive.com/modid/1";
        var shown = Address("[A] Dress & `Bow` @someone", page, "Rue+ M on RueXB+ Small", "Sorcha 1.2.3, Proteus refit 1.4",
            ["_top: Refitted.", "_dwn: Cannot read C:\\Users\\Some One\\mods\\legs.mdl"], failed: false);
        var text = Uri.UnescapeDataString(shown.Replace('+', ' '));
        if (!shown.StartsWith(NewIssue + "?title=Fit%3A+", StringComparison.Ordinal) || shown.Count(character => character == '&') != 1 || shown.Contains('#')
            || !text.Contains($"- Mod: `[A] Dress & 'Bow' @someone` {page}\n- Fit: `Rue+ M on RueXB+ Small`\n- Sorcha 1.2.3, Proteus refit 1.4\n", StringComparison.Ordinal)
            || !text.EndsWith("```text\n_top: Refitted.\n_dwn: Cannot read (path)\n```", StringComparison.Ordinal))
            throw new InvalidOperationException("A fit's report must name the mod, the fit and the versions as plain text, and no path.");

        // The longest names and notes, in a script whose characters escape to nine each, and an outfit's usual notes.
        var wide = new string('\u670d', 700);
        var usual = Address("Dress", page, "Rue+ M on RueXB+ Small", "Sorcha 1.2.3, Proteus refit 1.4", [.. Enumerable.Range(0, 6).Select(slot => $"{slot}: {new string('a', 500)}")], failed: true);
        if (Address(wide, page, wide, "Sorcha 1.2.3, Proteus refit 1.4", [.. Enumerable.Repeat(wide, 30)], failed: true).Length > MaxAddress
            || usual.Length > MaxAddress || !Enumerable.Range(0, 6).All(slot => usual.Contains($"%0A{slot}%3A+aaaa", StringComparison.Ordinal))
            || !usual.Contains("title=Failed+fit%3A+Dress&", StringComparison.Ordinal))
            throw new InvalidOperationException("A fit's report must stay short enough to open, keeping a line for each garment of an outfit.");
        if (ReadNotes(Path.Combine(Path.GetTempPath(), $"sorcha-none-{Guid.NewGuid():N}")).Length != 0)
            throw new InvalidOperationException("A fit without notes must read as having none.");
        if (ShowsMoreSkin([]) || ShowsMoreSkin(["_top: Refitted. 1.2 mm still shows."])
            || !ShowsMoreSkin(["_dwn: Refitted.", "_top: Refitted. More skin shows through than as made: 62 px against 0."]))
            throw new InvalidOperationException("A fit must warn of skin only when a garment's note says that more shows than as made.");
    }
#endif
}
