using System.Buffers.Binary;

namespace Sorcha;

// Finds the animation files that crash the game. A timeline shows a prop (a guitar, a book) with a C198 entry, which names
// one of the character's two prop slots, 0 or 1. The game does not check the number: with any other it writes past the
// animation's memory into whatever lies next, and crashes seconds or minutes later, when the character is next hidden or
// redrawn. Nothing in the preview shows it, so no mod is put on with such a file turned on (PenumbraPreview.CrashingMod).
// A mod installed by trying it is repaired first where the right slot is plain (Repaired, by DawntrailUpgrade).
internal static class PropSlots
{
    // The main hand's, which mods' props use.
    private const int MainSlot = 0;
    private const int LastSlot = 1;
    // In a C198 entry: its magic, its size (int32), and further on the slot (byte).
    private const int SizeOffset = 4;
    private const int SlotOffset = 0x1C;
    // Entries are 0x28 bytes. Anything far from it is other data that happens to hold the magic.
    private const int MaxEntrySize = 0x100;
    // A .pap's header holds the offset of its timelines, which run to the end of the file.
    private const int PapTimelineOffset = 22;
    private const int PapHeaderSize = 26;
    private const int MaxTimelineBytes = 4 * 1024 * 1024;
    private const int MaxRepairedBytes = 32 * 1024 * 1024;

    // The mod's animation files, in any option, that name a slot the game lacks, as full paths. Reads files.
    public static IReadOnlySet<string> BrokenFiles(AnimationLayout layout, string modFolder)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modFolder)) + Path.DirectorySeparatorChar;
        return layout.Default.Values
            .Concat(layout.Groups.SelectMany(group => group.Options.Concat(group.Containers ?? [])).SelectMany(option => option.Animations.Values))
            .Select(relative => AnimationLayout.FileIn(root, relative)).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(IsBroken)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    // The file with its prop in the main hand's slot, or null when it needs no repair or which slot is right is a guess: a
    // file with several props may need both slots, and only its author knows which prop goes where. Throws what reading
    // the file throws.
    public static byte[]? Repaired(string file) => new FileInfo(file).Length <= MaxRepairedBytes ? Repaired(File.ReadAllBytes(file)) : null;

    private static byte[]? Repaired(byte[] file)
    {
        if (TimelineStart(file, file.Length) is not { } start || Props(file.AsSpan(start)) is not [var prop] || file[start + prop + SlotOffset] <= LastSlot)
            return null;
        file[start + prop + SlotOffset] = MainSlot;
        return file;
    }

    private static bool IsBroken(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            return IsBroken(stream);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsBroken(Stream stream)
    {
        var header = new byte[PapHeaderSize];
        var read = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        if (TimelineStart(header.AsSpan(0, read), stream.Length) is not { } start)
            return false;
        stream.Position = start;
        var timelines = new byte[Math.Min(stream.Length - start, MaxTimelineBytes)];
        stream.ReadAtLeast(timelines, timelines.Length, throwOnEndOfStream: false);
        return Props(timelines).Any(prop => timelines[prop + SlotOffset] > LastSlot);
    }

    // Where a file's timelines start, from its first bytes, or null when it has none.
    private static int? TimelineStart(ReadOnlySpan<byte> header, long length)
    {
        if (header.StartsWith("TMLB"u8))
            return 0;
        return header.Length >= PapHeaderSize && header.StartsWith("pap "u8)
            && BinaryPrimitives.ReadInt32LittleEndian(header[PapTimelineOffset..]) is >= 0 and var start && start < length ? start : null;
    }

    // Where each prop entry starts.
    private static List<int> Props(ReadOnlySpan<byte> timelines)
    {
        var props = new List<int>();
        for (var from = 0; timelines[from..].IndexOf("C198"u8) is >= 0 and var found; from += found + 4)
            if (timelines[(from + found)..] is { Length: > SlotOffset } entry
                && BinaryPrimitives.ReadInt32LittleEndian(entry[SizeOffset..]) is > SlotOffset and <= MaxEntrySize)
                props.Add(from + found);
        return props;
    }

    // For /sorcha test dawntrail: a timeline with one prop entry and nothing the game could play.
    public static byte[] TestTimeline(byte slot) => [.. "TMLB"u8, .. new byte[8], .. Entry(slot)];

    private static byte[] Entry(byte slot, int size = 0x28)
    {
        var entry = new byte[0x28];
        "C198"u8.CopyTo(entry);
        BinaryPrimitives.WriteInt32LittleEndian(entry.AsSpan(SizeOffset), size);
        entry[SlotOffset] = slot;
        return entry;
    }

#if DEBUG
    public static void SelfCheck()
    {
        static byte[] Pap(int offset, params byte[][] entries)
        {
            var header = new byte[PapHeaderSize];
            "pap "u8.CopyTo(header);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(PapTimelineOffset), offset);
            // Motion data before the timelines may hold the same bytes by chance.
            return [.. header, .. Entry(8), .. "TMLB"u8, .. entries.SelectMany(entry => entry)];
        }
        static bool Broken(byte[] file) => IsBroken(new MemoryStream(file));

        const int timelines = PapHeaderSize + 0x28;
        if (Broken(Pap(timelines, Entry(0), Entry(1))) || !Broken(Pap(timelines, Entry(0), Entry(8))) || !Broken([.. "TMLB"u8, .. Entry(2)]))
            throw new InvalidOperationException("Only a prop slot other than 0 and 1 crashes the game.");
        if (Broken(Pap(timelines, Entry(8, size: 0x7000_0000))) || Broken([.. "TMLB"u8, .. Entry(8)[..SlotOffset]])
            || Broken(Pap(-1, Entry(8))) || Broken(Pap(int.MaxValue, Entry(8))) || Broken("pap "u8.ToArray()) || Broken([]))
            throw new InvalidOperationException("A damaged animation file must read as having no prop.");
        if (Repaired(Pap(timelines, Entry(8))) is not { } repaired || !repaired.SequenceEqual(Pap(timelines, Entry(0)))
            || Repaired(Pap(timelines, Entry(1))) is not null || Repaired(Pap(timelines, Entry(8), Entry(0))) is not null
            || Repaired(Pap(int.MaxValue, Entry(8))) is not null || Repaired(Array.Empty<byte>()) is not null)
            throw new InvalidOperationException("Only a file's one prop in a missing slot moves to the main hand's, and nothing else in the file changes.");

        var folder = Directory.CreateTempSubdirectory("sorcha-props-").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(folder, "bad.pap"), Pap(timelines, Entry(8)));
            File.WriteAllBytes(Path.Combine(folder, "good.pap"), Pap(timelines, Entry(0)));
            var none = new Dictionary<string, string>();
            AnimationOption Option(string file) => new(file, 0, new Dictionary<string, string> { ["hum.pap"] = file }, none);
            var layout = new AnimationLayout(new Dictionary<string, string> { ["a.pap"] = "gone.pap", ["b.pap"] = "..\\bad.pap" }, none,
                [new AnimationGroup("Guitar", true, 0, [Option("good.pap"), Option("bad.pap")])]);
            if (!BrokenFiles(layout, folder).SetEquals([Path.Combine(folder, "bad.pap")]))
                throw new InvalidOperationException("A mod's crashing files must be found in its options, and only inside its folder.");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
#endif
}
