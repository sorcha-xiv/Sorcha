using System.IO.Compression;

namespace Sorcha;

// What Sorcha Refit said of each garment of a fit. The fit mod carries it in Entry, so the card can warn of skin and a
// problem report (SorchaWindow.ProblemReport.cs) can hold it for a fit made in an earlier session.
internal static class FitNotes
{
    public const string Entry = "fit-notes.txt";
    // How Sorcha Refit says that a finished fit shows more skin through its cloth than the garment did as made
    // (docs/refit-ipc.md in the Proteus fork).
    private const string MoreSkin = "More skin shows through than as made";
    // An outfit has at most ten gear models.
    private const int MaxNotes = 10;

    // Empty for a fit made before fits kept it.
    public static string[] Read(string modFolder)
    {
        try
        {
            return [.. File.ReadLines(Path.Combine(modFolder, Entry)).Take(MaxNotes)];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public static bool ShowsMoreSkin(IEnumerable<string> notes) => notes.Any(note => note.Contains(MoreSkin, StringComparison.Ordinal));

    public static void Write(ZipArchive archive, IReadOnlyList<string> notes)
    {
        if (notes.Count == 0)
            return;
        using var writer = new StreamWriter(archive.CreateEntry(Entry).Open());
        foreach (var note in notes)
            writer.WriteLine(note.ReplaceLineEndings(" "));
    }

#if DEBUG
    public static void SelfCheck()
    {
        if (Read(Path.Combine(Path.GetTempPath(), $"sorcha-none-{Guid.NewGuid():N}")).Length != 0)
            throw new InvalidOperationException("A fit without notes must read as having none.");
        if (ShowsMoreSkin([]) || ShowsMoreSkin(["_top: Refitted. 1.2 mm still shows."])
            || !ShowsMoreSkin(["_dwn: Refitted.", "_top: Refitted. More skin shows through than as made: 62 px against 0."]))
            throw new InvalidOperationException("A fit must warn of skin only when a garment's note says that more shows than as made.");
    }
#endif
}
