using System.IO.Compression;
using System.Text.Json;

namespace Sorcha;

// One file behind a link on an XIV Mod Archive page that Sorcha reads itself (MegaClient, DriveClient, PatreonClient): its path under
// the link's folder ('/' separated, the file's own name last) and its size, or -1 when the host does not say it before
// the download (a Google Drive folder lists names only).
internal interface ILinkedFile
{
    string Path { get; }
    long Size { get; }
}

// What a click on such a link installs: one file (Url points at it, Name is the host's name for it), or several
// modpacks of a folder packed into one bundle (Url is the folder link, no name). Bytes is 0 when not known.
internal sealed record LinkedPick(string Name, long Bytes, string Url, bool IsBundle);

// The rules Mega, Google Drive and Patreon share: which of a link's files a click installs, and how a folder's or
// post's modpacks become one bundle that ModPackage reads like any other. Drive and Patreon also share the plain
// download (CopyAsync, WriteBundleAsync); Mega decrypts as it downloads, so it streams itself.
internal static class LinkedFiles
{
    // ModPackage refuses a bundle of more versions than this.
    public const int MaxVersions = 64;

    // What a failed read of a Mega, Drive or Patreon link throws (ChooseAsync, DownloadAsync).
    public static bool IsReadFailure(Exception exception)
        => exception is HttpRequestException or InvalidDataException or JsonException or TimeoutException or OperationCanceledException;

    // What a click installs from a link's files: the only package, else the only modpack (IsModpack) beside archives
    // of loose files, else every modpack as a bundle's versions, else the first archive by path; null when none is a
    // package Sorcha installs. Sorted by path, so the same folder always gives the same answer. A file of unknown size
    // counts as fitting; its download enforces the limit. Old TexTools packs (LegacyTexToolsPack) count only when the link
    // holds nothing newer, which is then the same mod saved again.
    public static IReadOnlyList<T>? Choose<T>(IReadOnlyList<T> files) where T : ILinkedFile
    {
        var packages = files.Where(file => (file.Size < 0 || file.Size is > 0 and <= ModPackage.MaxPackageBytes) && ModPackage.IsInstallable(Name(file)))
            .OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase).ToList();
        if (packages.Any(file => !LegacyTexToolsPack.IsName(Name(file))))
            packages.RemoveAll(file => LegacyTexToolsPack.IsName(Name(file)));
        if (packages.Count == 0)
            return null;
        var modpacks = packages.Where(file => IsModpack(file)).ToList();
        if (modpacks.Count > 1)
            return modpacks.Count <= MaxVersions && modpacks.Where(file => file.Size > 0).Sum(file => file.Size) <= ModPackage.MaxPackageBytes ? modpacks : null;
        return [modpacks.Count == 1 ? modpacks[0] : packages[0]];
    }

    public static string Name(ILinkedFile file) => file.Path[(file.Path.LastIndexOf('/') + 1)..];

    // The listed file for what a click installs from a mod's link: the host's own name for one file, or the mod's name for
    // a bundle of several; null when the name or address cannot be kept in a listing.
    public static OnlineFile? FileFor(string modName, LinkedPick pick)
    {
        var name = pick.IsBundle ? OnlineCatalog.SafeFileName(modName).TrimEnd('.', ' ') + ".zip" : OnlineCatalog.SafeFileName(pick.Name);
        return OnlineCatalog.IsBareFileName(name) && name.Length <= OnlineCatalog.MaxTextLength && pick.Url.Length <= OnlineCatalog.MaxTextLength
            ? new OnlineFile(name, pick.Bytes, string.Empty, pick.Url)
            : null;
    }

    public static bool IsModpack(ILinkedFile file) => System.IO.Path.GetExtension(Name(file)).ToLowerInvariant() is ".pmp" or ".ttmp2" || LegacyTexToolsPack.IsName(Name(file));

    // A bundle entry's name: the file's path under the folder, each part made a plain file name, and a repeat numbered.
    public static string EntryName(string path, HashSet<string> taken)
    {
        var invalid = System.IO.Path.GetInvalidFileNameChars();
        var parts = path.Split('/').Select(part =>
        {
            var safe = new string([.. part.Select(character => invalid.Contains(character) ? '_' : character)]).Trim().TrimEnd('.');
            return safe.Length == 0 ? "_" : safe;
        }).ToArray();
        var name = string.Join('/', parts);
        var stem = name[..^System.IO.Path.GetExtension(name).Length];
        for (var number = 2; !taken.Add(name); number++)
            name = $"{stem} ({number}){System.IO.Path.GetExtension(parts[^1])}";
        return name;
    }

    // A bundle being written: each modpack becomes one stored entry (modpacks are archives already, and ModPackage takes
    // the chosen one out as it is).
    public static Stream OpenEntry(ZipArchive zip, string path, HashSet<string> names)
        => zip.CreateEntry(EntryName(path, names), CompressionLevel.NoCompression).Open();

    // Calls progress with the share of total done so far, as counts of bytes arrive.
    public static Action<long> Counter(long total, Action<double>? progress)
    {
        long done = 0;
        return count =>
        {
            done += count;
            progress?.Invoke(total > 0 ? Math.Min(1, (double)done / total) : 1);
        };
    }

    // Streams one file's plain download into output: at most maxBytes, and exactly the length the host announces. An HTML
    // answer where a file was expected (a host's error or limit page) throws InvalidDataException(notAFile). Throws what
    // OnlineWeb.GetStreamAsync and CopyLimitedAsync throw otherwise.
    public static async Task CopyAsync(OnlineWeb web, Uri address, Func<Uri, bool> allowed, Stream output, long maxBytes, Action<double>? progress,
        string notAFile, CancellationToken cancellation)
    {
        using var response = await web.GetStreamAsync(address, allowed, cancellation).ConfigureAwait(false);
        if (string.Equals(response.Content.Headers.ContentType?.MediaType, "text/html", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(notAFile);
        var length = response.Content.Headers.ContentLength;
        if (length > maxBytes)
            throw new InvalidDataException($"The mod's files are larger than the {OnlineCatalog.Size(maxBytes)} Sorcha accepts.");
        await using var body = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
        await OnlineWeb.CopyLimitedAsync(body, output, maxBytes, length, progress, cancellation).ConfigureAwait(false);
    }

    // Writes several modpacks into target as one bundle, whole or not at all. copy streams one file into its entry with
    // the bytes still allowed and that file's progress. Sizes may be known only as each file arrives, so the bar moves one
    // file's share at a time.
    public static Task WriteBundleAsync<T>(string target, IReadOnlyList<T> modpacks, long maxBytes, Action<double>? progress,
        Func<T, Stream, long, Action<double>, Task> copy) where T : ILinkedFile
        => WriteAtomicallyAsync(target, async stream =>
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var left = maxBytes;
            for (var index = 0; index < modpacks.Count; index++)
            {
                var done = index;
                await using var entry = new CountingStream(OpenEntry(zip, modpacks[index].Path, names));
                await copy(modpacks[index], entry, left, value => progress?.Invoke((done + value) / modpacks.Count)).ConfigureAwait(false);
                left -= entry.Written;
            }
        });

    // Writes target + ".part" and moves it into place only once write finished, so a file at target is always whole.
    public static async Task WriteAtomicallyAsync(string target, Func<Stream, Task> write)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
        var part = target + ".part";
        try
        {
            await using (var file = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
                await write(file).ConfigureAwait(false);
            File.Move(part, target, overwrite: true);
        }
        catch
        {
            try { File.Delete(part); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    // A write-only wrapper that counts what a bundle entry received, so the next file's size limit is what is left.
    private sealed class CountingStream(Stream inner) : Stream
    {
        public long Written { get; private set; }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            inner.Write(buffer, offset, count);
            Written += count;
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
            Written += buffer.Length;
        }

        public override async ValueTask DisposeAsync()
        {
            await inner.DisposeAsync().ConfigureAwait(false);
            await base.DisposeAsync().ConfigureAwait(false);
        }
    }

#if DEBUG
    private sealed record TestFile(string Path, long Size) : ILinkedFile;

    public static void SelfCheck()
    {
        static TestFile File(string path, long size = 10) => new(path, size);
        static string[] Paths(IReadOnlyList<TestFile>? files) => files is null ? [] : [.. files.Select(file => file.Path)];
        // Mega mod 133526's shape: seven modpacks, one per sculpt, beside a picture and loose textures.
        if (!Paths(Choose([File("delicate.png"), File("modpack/Marie.pmp"), File("modpack/Aerin.pmp"), File("loose/Aerin.dds")])).SequenceEqual(["modpack/Aerin.pmp", "modpack/Marie.pmp"])
            || !Paths(Choose([File("Mod.rar"), File("Mod.pmp"), File("Read me.txt")])).SequenceEqual(["Mod.pmp"])
            || !Paths(Choose([File("b.rar"), File("a.7z")])).SequenceEqual(["a.7z"])
            || !Paths(Choose([File("Only.ttmp2")])).SequenceEqual(["Only.ttmp2"])
            || !Paths(Choose([File("Flat.ttmp"), File("Body.ttmp"), File("Guide.txt")])).SequenceEqual(["Body.ttmp", "Flat.ttmp"])
            || !Paths(Choose([File("Mod.ttmp"), File("Mod.ttmp2")])).SequenceEqual(["Mod.ttmp2"]) || !Paths(Choose([File("Mod.ttmp"), File("Mod.zip")])).SequenceEqual(["Mod.zip"])
            || Choose([File("preview.png"), File("textures/a.dds")]) is not null
            || Choose([File("Empty.pmp", 0), File("Huge.pmp", ModPackage.MaxPackageBytes + 1)]) is not null
            || Choose([.. Enumerable.Range(0, MaxVersions + 1).Select(index => File($"{index}.pmp"))]) is not null)
            throw new InvalidOperationException("A link must install its only package, its modpacks as versions, or nothing.");
        // Drive mod 20415's shape: names only, sizes unknown until the download.
        if (!Paths(Choose([File("Asymmetrical Eyes Framework Guide.rtf", -1), File("Asymmetrical Eyes Framework 2.0.2.pmp", -1)])).SequenceEqual(["Asymmetrical Eyes Framework 2.0.2.pmp"])
            || !Paths(Choose([File("B.pmp", -1), File("A.pmp", -1)])).SequenceEqual(["A.pmp", "B.pmp"]))
            throw new InvalidOperationException("A file of unknown size must still be chosen by its name.");
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (EntryName("modpack/A.pmp", taken) != "modpack/A.pmp" || EntryName("modpack/a.pmp", taken) != "modpack/a (2).pmp"
            || EntryName("../x:y/ ./B.pmp", taken) != "_/x_y/_/B.pmp" || EntryName("C.pmp", taken) != "C.pmp")
            throw new InvalidOperationException("A bundle's entries must be plain, unique paths.");
    }
#endif
}
