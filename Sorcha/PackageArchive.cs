using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace Sorcha;

// One file inside an archive. Name is the archive's own key (either separator), only used to find the entry again.
internal sealed record PackageArchiveEntry(string Name, long Length);

// Read access to a downloaded archive (.zip, .pmp, .ttmp2, .7z, .rar) through SharpCompress, the library Penumbra's
// own importer uses. Archives are untrusted: Open refuses the whole archive when any entry is a link, is encrypted,
// declares no size or has a path that could leave a folder (IsSafeEntryName), so callers only ever see plain files,
// and nothing here writes to a path taken from an archive (CopyEntry writes where Sorcha says).
// Any parser failure on malformed data surfaces as InvalidDataException.
internal sealed class PackageArchive : IDisposable
{
    private const int MaxEntryNameLength = 400;
    private readonly IArchive archive;

    private PackageArchive(IArchive archive, IReadOnlyList<PackageArchiveEntry> entries)
    {
        this.archive = archive;
        Entries = entries;
    }

    public ArchiveType Type => archive.Type;

    // The archive's files, without directory entries.
    public IReadOnlyList<PackageArchiveEntry> Entries { get; }

    // Throws InvalidDataException when the stream is not a readable archive or holds an entry Sorcha refuses.
    // The stream stays open; the caller owns it.
    public static PackageArchive Open(Stream stream, int maxEntries)
    {
        IArchive? archive = null;
        try
        {
            archive = ArchiveFactory.OpenArchive(stream, new ReaderOptions { LeaveStreamOpen = true });
            var entries = new List<PackageArchiveEntry>();
            foreach (var entry in archive.Entries)
            {
                if (entries.Count >= maxEntries)
                    throw new InvalidDataException("The package holds too many files.");
                if (entry.Key is not { } key || !IsSafeEntryName(key))
                    throw new InvalidDataException("The package contains a file path that is not allowed.");
                if (!string.IsNullOrEmpty(entry.LinkTarget))
                    throw new InvalidDataException("The package contains a link, which is not allowed.");
                if (entry.IsEncrypted)
                    throw new InvalidDataException("The package is password protected.");
                if (entry.IsDirectory)
                    continue;
                if (entry.Size < 0)
                    throw new InvalidDataException("The package does not declare its file sizes.");
                entries.Add(new PackageArchiveEntry(key, entry.Size));
            }
            var opened = new PackageArchive(archive, entries);
            archive = null;
            return opened;
        }
        catch (Exception exception) when (exception is not (InvalidDataException or OperationCanceledException))
        {
            // SharpCompress reports malformed or unknown data with many exception types (InvalidOperationException,
            // ArchiveException, IndexOutOfRangeException, ...). All of them mean the same thing for an untrusted file.
            throw new InvalidDataException("The file is damaged or not an archive Sorcha can read.", exception);
        }
        finally
        {
            archive?.Dispose();
        }
    }

    // The entry's bytes when it is at most maxBytes long, otherwise null.
    public byte[]? ReadSmall(string name, int maxBytes)
    {
        if (Entries.FirstOrDefault(entry => entry.Name == name) is not { Length: > 0 } found || found.Length > maxBytes)
            return null;
        try
        {
            using var stream = OpenEntry(name, out var reader);
            using (reader)
            {
                using var memory = new MemoryStream();
                var buffer = new byte[1 << 16];
                int read;
                while ((read = stream.Read(buffer)) > 0)
                {
                    if (memory.Length + read > maxBytes)
                        return null;
                    memory.Write(buffer, 0, read);
                }
                return memory.ToArray();
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
    }

    // Copies one archive entry to destination, a path Sorcha chose. Reports progress from 0 to 1 and stops with an
    // exception once more than maxBytes were written, whatever the entry declared. Writes a .part file first, so a
    // cancelled copy never leaves something that looks complete.
    public static void CopyEntry(string archivePath, string entryName, string destination, long maxBytes, Action<double>? progress, CancellationToken cancellation)
    {
        using var file = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var opened = Open(file, ModPackage.MaxEntries);
        var entry = opened.Entries.FirstOrDefault(candidate => candidate.Name == entryName) ?? throw new InvalidDataException("The archive entry is missing.");
        if (entry.Length > maxBytes)
            throw new InvalidDataException("The archive entry is not allowed.");

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var partial = destination + ".part";
        try
        {
            using (var input = opened.OpenEntry(entryName, out var reader))
            using (reader)
            using (var output = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var buffer = new byte[1 << 16];
                long written = 0;
                int read;
                while ((read = ReadChecked(input, buffer)) > 0)
                {
                    cancellation.ThrowIfCancellationRequested();
                    written += read;
                    if (written > maxBytes)
                        throw new InvalidDataException("The archive entry is larger than it declared.");
                    output.Write(buffer, 0, read);
                    progress?.Invoke(entry.Length > 0 ? Math.Min(1d, (double)written / entry.Length) : 1d);
                }
                if (written != entry.Length)
                    throw new InvalidDataException("The archive entry is shorter than it declared.");
                progress?.Invoke(1d);
            }
            File.Move(partial, destination, overwrite: true);
        }
        finally
        {
            if (File.Exists(partial))
                File.Delete(partial);
        }
    }

    // Archive paths must stay relative and inside the archive: no rooted paths, drive letters or alternate data
    // streams (':'), no parent segments, no control characters.
    public static bool IsSafeEntryName(string name)
    {
        if (name.Length is 0 or > MaxEntryNameLength || name[0] is '/' or '\\' || name.Contains(':'))
            return false;
        if (name.Any(char.IsControl))
            return false;
        return !name.Split('/', '\\').Any(segment => segment == "..");
    }

    public void Dispose() => archive.Dispose();

    // A solid archive (every 7z Penumbra sees, most solid RARs) compresses its files as one stream, so an entry can
    // only be reached by decompressing the ones before it; SharpCompress's reader does that sequentially, as
    // Penumbra's ArchiveUtility.ForEachEntry does. Other archives open the entry directly. reader is null then.
    private Stream OpenEntry(string name, out IDisposable? reader)
    {
        try
        {
            if (archive.IsSolid || archive.Type == ArchiveType.SevenZip)
            {
                var sequential = archive.ExtractAllEntries();
                while (sequential.MoveToNextEntry())
                {
                    if (sequential.Entry.IsDirectory || sequential.Entry.Key != name)
                        continue;
                    reader = sequential;
                    return sequential.OpenEntryStream();
                }
                sequential.Dispose();
                throw new InvalidDataException("The archive entry is missing.");
            }

            reader = null;
            var entry = archive.Entries.FirstOrDefault(candidate => !candidate.IsDirectory && candidate.Key == name)
                ?? throw new InvalidDataException("The archive entry is missing.");
            return entry.OpenEntryStream();
        }
        catch (Exception exception) when (exception is not (InvalidDataException or OperationCanceledException))
        {
            throw new InvalidDataException("The archive entry could not be read.", exception);
        }
    }

    private static int ReadChecked(Stream input, byte[] buffer)
    {
        try
        {
            return input.Read(buffer);
        }
        catch (Exception exception) when (exception is not (InvalidDataException or OperationCanceledException or IOException))
        {
            throw new InvalidDataException("The archive entry is damaged.", exception);
        }
    }
}
