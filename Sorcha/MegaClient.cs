using System.IO.Compression;
using System.Net;
using System.Text.Json;

namespace Sorcha;

// Mega's public files and folders, read through Mega's own JSON API (POST https://g.api.mega.co.nz/cs, the commands its
// web client sends) and decrypted here (MegaCrypto, MegaDecryptor). Every request goes through OnlineWeb under
// MegaLink's host rules: the API host, then the https storage server the API names for one file. Two uses:
//   ChooseAsync, when XmaSearch reads a mod page whose download is a Mega link: one API call for a file, or one listing
//     for a folder, decides what a click installs (LinkedFiles.Choose), so the card names the real file and size, and a link to
//     nothing installable (or one Mega took down) is left out like any mod without a one-click file.
//   DownloadAsync, on the click: the chosen file, decrypted as it arrives and checked against the MAC its key holds,
//     or, for a folder holding several modpacks (one per sculpt, race or body), all of them packed into one stored .zip,
//     which ModPackage reads as a bundle whose versions the player picks from like any other.
// Requests happen only for those two, one at a time from their callers; the API is not paced further (XmaSearch already
// reads one mod page a second). A link's key is never logged.
internal sealed class MegaClient(OnlineWeb web)
{
    public const string NotAnswering = "Mega did not answer. Try again later.";
    private const string QuotaReached = "Mega's free download limit for your connection was reached. Try again in a few hours.";
    private const string Gone = "This mod's file is no longer on Mega.";
    private const string Mismatch = "The file from Mega did not match its link, so Sorcha did not keep it.";
    private const int MaxNodes = 5000;
    private const int MaxDepth = 32;
    // Mega's API error codes (its SDK's names): these mean the link leads nowhere, not that Mega is unwell.
    private static readonly int[] GoneCodes = [-2 /* EARGS */, -9 /* ENOENT */, -11 /* EACCESS */, -14 /* EKEY */, -16 /* EBLOCKED */];
    private const int TryAgainCode = -3; // EAGAIN
    private const int OverQuotaCode = -17; // EOVERQUOTA
    private int sequence = Random.Shared.Next(1, int.MaxValue / 2);

    // Folders run from the linked folder's children down to the file's parent. Keep their handles so a bundle
    // selected inside an archive can be fetched by its own subfolder link.
    internal sealed record MegaFile(string Handle, string Name, long Size, byte[] Key, IReadOnlyList<MegaFolder> Folders) : ILinkedFile
    {
        public string Path { get; } = string.Join('/', Folders.Select(folder => folder.Name).Append(Name));
    }

    public async Task<LinkedPick?> ChooseAsync(TrelloCard card, CancellationToken cancellation)
        => await card.ReadFileAsync(web, cancellation).ConfigureAwait(false) is { } file
            ? await ChooseAsync(file, cancellation).ConfigureAwait(false) : null;

    // A post's title can narrow a shared archive to the mod's own folder. A missing package or link returns null.
    // A host failure throws what LinkedFiles.IsReadFailure accepts so the caller can try again.
    public async Task<LinkedPick?> ChooseAsync(MegaLink link, CancellationToken cancellation, string titled = "")
    {
        try
        {
            if (!link.IsFolder)
            {
                var info = await CallAsync(new { a = "g", p = link.Handle }, null, cancellation).ConfigureAwait(false);
                var size = Size(info);
                return Text(info, "at") is { } attributes && MegaCrypto.Name(link.KeyBytes, attributes) is { } name
                    && LinkedFiles.Choose([new MegaFile(link.Handle, name, size, link.KeyBytes, [])]) is [_]
                    ? new LinkedPick(name, size, link.Address, false) : null;
            }
            return MegaFolder.Choose(link, await ListAsync(link, cancellation).ConfigureAwait(false), titled);
        }
        catch (GoneException)
        {
            return null;
        }
    }

    // Downloads what ChooseAsync picked for this link (from its Pick.Url) to target, whole or not at all: target + ".part"
    // is moved into place only once every file matched its MAC. Throws InvalidDataException with words for the player,
    // HttpRequestException, TransferCutException, IOException or OperationCanceledException (also when Mega stalls).
    public async Task DownloadAsync(MegaLink link, string target, long maxBytes, Action<double>? progress, CancellationToken cancellation)
    {
        try
        {
            if (!link.IsFolder)
            {
                var (address, size) = await DownloadAddressAsync(new { a = "g", g = 1, ssl = 2, p = link.Handle }, null, maxBytes, cancellation).ConfigureAwait(false);
                await LinkedFiles.WriteAtomicallyAsync(target, file => CopyDecryptedAsync(address, size, link.KeyBytes, file, LinkedFiles.Counter(size, progress), cancellation)).ConfigureAwait(false);
                return;
            }
            var files = await ListAsync(link, cancellation).ConfigureAwait(false);
            if (link.Node.Length > 0)
            {
                var file = files.FirstOrDefault(found => found.Handle == link.Node) ?? throw new GoneException();
                var (address, size) = await DownloadAddressAsync(new { a = "g", g = 1, ssl = 2, n = file.Handle }, link.Handle, maxBytes, cancellation).ConfigureAwait(false);
                if (size != file.Size)
                    throw new InvalidDataException(Mismatch);
                await LinkedFiles.WriteAtomicallyAsync(target, stream => CopyDecryptedAsync(address, size, file.Key, stream, LinkedFiles.Counter(size, progress), cancellation)).ConfigureAwait(false);
                return;
            }
            // A bundle: the folder's modpacks now (a folder whose creator left one still makes a bundle of one version).
            var modpacks = LinkedFiles.Choose(files)?.Where(LinkedFiles.IsModpack).ToList() ?? [];
            if (modpacks.Count == 0)
                throw new GoneException();
            var total = modpacks.Sum(file => file.Size);
            if (total > maxBytes)
                throw new InvalidDataException($"The mod's files are larger than the {OnlineCatalog.Size(maxBytes)} Sorcha accepts.");
            var count = LinkedFiles.Counter(total, progress);
            await LinkedFiles.WriteAtomicallyAsync(target, async stream =>
            {
                using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var file in modpacks)
                {
                    var (address, size) = await DownloadAddressAsync(new { a = "g", g = 1, ssl = 2, n = file.Handle }, link.Handle, maxBytes, cancellation).ConfigureAwait(false);
                    if (size != file.Size)
                        throw new InvalidDataException(Mismatch);
                    await using var entryStream = LinkedFiles.OpenEntry(zip, file.Path, names);
                    await CopyDecryptedAsync(address, size, file.Key, entryStream, count, cancellation).ConfigureAwait(false);
                }
            }).ConfigureAwait(false);
        }
        catch (GoneException)
        {
            throw new InvalidDataException(Gone);
        }
    }

    // The link's files with their paths under the link's folder (or its subfolder), from one folder listing.
    private async Task<IReadOnlyList<MegaFile>> ListAsync(MegaLink link, CancellationToken cancellation)
    {
        var answer = await CallAsync(new { a = "f", c = 1, ca = 1, r = 1 }, link.Handle, cancellation).ConfigureAwait(false);
        if (!answer.TryGetProperty("f", out var nodes) || nodes.ValueKind != JsonValueKind.Array)
            throw new JsonException("Mega's folder listing has no nodes.");
        return ReadNodes(nodes, link);
    }

    internal static IReadOnlyList<MegaFile> ReadNodes(JsonElement nodes, MegaLink link)
    {
        if (nodes.GetArrayLength() > MaxNodes)
            throw new InvalidDataException("This Mega folder holds too many files for Sorcha to read.");
        var folderKey = link.KeyBytes;
        var read = new Dictionary<string, (string Parent, bool IsFolder, string Name, long Size, byte[] Key)>(StringComparer.Ordinal);
        foreach (var node in nodes.EnumerateArray())
        {
            if (node.ValueKind != JsonValueKind.Object || Text(node, "h") is not { } handle || !MegaLink.IsHandle(handle)
                || Text(node, "p") is not { } parent || Text(node, "k") is not { } pairs || Text(node, "a") is not { } attributes
                || !node.TryGetProperty("t", out var type) || type.ValueKind != JsonValueKind.Number || !type.TryGetInt32(out var kind) || kind is not (0 or 1)
                || MegaCrypto.NodeKey(pairs, attributes, folderKey) is not { } decrypted)
                continue;
            var isFolder = kind == 1;
            if (decrypted.Key.Length != (isFolder ? 16 : 32))
                continue;
            read[handle] = (parent, isFolder, decrypted.Name.Replace('/', '_').Replace('\\', '_'), isFolder ? 0 : Size(node), decrypted.Key);
        }
        // The link's own folder: the subfolder it names, else the folder no other listed folder holds.
        if (link.Subfolder.Length > 0 && (!read.TryGetValue(link.Subfolder, out var selected) || !selected.IsFolder))
            return [];
        var tops = link.Subfolder.Length > 0 ? new HashSet<string>(StringComparer.Ordinal) { link.Subfolder }
            : read.Where(node => node.Value.IsFolder && !read.ContainsKey(node.Value.Parent)).Select(node => node.Key).ToHashSet(StringComparer.Ordinal);
        var files = new List<MegaFile>();
        foreach (var (handle, node) in read)
        {
            if (node.IsFolder || link.Node.Length > 0 && handle != link.Node)
                continue;
            var folders = new List<MegaFolder>();
            var current = node.Parent;
            for (var depth = 0; depth <= MaxDepth && !tops.Contains(current) && read.TryGetValue(current, out var folder); depth++)
            {
                if (!folder.IsFolder)
                    break;
                folders.Insert(0, new MegaFolder(current, folder.Name));
                current = folder.Parent;
            }
            if (tops.Contains(current))
                files.Add(new MegaFile(handle, node.Name, node.Size, node.Key, folders));
        }
        return files;
    }

    // One API command; the answer's object, or an exception for Mega's error codes (GoneException for a dead link).
    private async Task<JsonElement> CallAsync(object command, string? folder, CancellationToken cancellation)
    {
        for (var attempt = 0; ; attempt++)
        {
            var id = Interlocked.Increment(ref sequence);
            var address = new Uri($"{MegaLink.Api}?id={id}{(folder is null ? string.Empty : "&n=" + folder)}");
            var text = await web.PostJsonAsync(address, JsonSerializer.Serialize(new[] { command }), MegaLink.IsApi, cancellation).ConfigureAwait(false);
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            var result = root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0 ? root[0] : root;
            var code = result.ValueKind == JsonValueKind.Number ? (result.TryGetInt32(out var number) ? number : int.MinValue)
                : result.ValueKind == JsonValueKind.Object && result.TryGetProperty("e", out var error) && error.ValueKind == JsonValueKind.Number
                    ? (error.TryGetInt32(out var errorNumber) ? errorNumber : int.MinValue)
                : 0;
            if (code == TryAgainCode && attempt == 0)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), cancellation).ConfigureAwait(false);
                continue;
            }
            if (code < 0)
                throw GoneCodes.Contains(code) ? new GoneException()
                    : new InvalidDataException(code == OverQuotaCode ? QuotaReached : NotAnswering);
            if (result.ValueKind != JsonValueKind.Object)
                throw new JsonException("Mega answered something else than a result.");
            return result.Clone();
        }
    }

    // A file's download address on a Mega storage server, and its size.
    private async Task<(Uri Address, long Size)> DownloadAddressAsync(object command, string? folder, long maxBytes, CancellationToken cancellation)
    {
        var answer = await CallAsync(command, folder, cancellation).ConfigureAwait(false);
        var size = Size(answer);
        if (size is <= 0)
            throw new InvalidDataException(Gone);
        if (size > maxBytes)
            throw new InvalidDataException($"The file is larger than the {OnlineCatalog.Size(maxBytes)} Sorcha accepts.");
        if (Text(answer, "g") is not { } link || !Uri.TryCreate(link, UriKind.Absolute, out var address) || !MegaLink.IsStorage(address))
            throw new InvalidDataException(NotAnswering);
        return (address, size);
    }

    // Streams one file from its storage server through the decryptor into output, a MAC chunk at a time.
    private async Task CopyDecryptedAsync(Uri address, long size, byte[] key, Stream output, Action<long> advanced, CancellationToken cancellation)
    {
        HttpResponseMessage response;
        try
        {
            response = await web.GetStreamAsync(address, MegaLink.IsStorage, cancellation).ConfigureAwait(false);
        }
        // Mega's storage servers answer 509 once the free transfer quota of the player's address is used up.
        catch (HttpRequestException exception) when (exception.StatusCode == (HttpStatusCode)509)
        {
            throw new InvalidDataException(QuotaReached);
        }
        using (response)
        {
            if (response.Content.Headers.ContentLength is { } length && length != size)
                throw new InvalidDataException(Mismatch);
            await using var body = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
            using var decryptor = new MegaDecryptor(key);
            var buffer = new byte[1 << 20];
            for (long offset = 0; offset < size;)
            {
                var end = Math.Min(MegaDecryptor.ChunkEnd(offset), size);
                var count = (int)(end - offset);
                for (var filled = 0; filled < count;)
                {
                    var read = await OnlineWeb.ReadSomeAsync(body, buffer.AsMemory(filled, count - filled), cancellation).ConfigureAwait(false);
                    if (read == 0)
                        throw new TransferCutException("The transfer ended before the whole file arrived.");
                    filled += read;
                }
                decryptor.Decrypt(buffer.AsSpan(0, count), offset);
                await output.WriteAsync(buffer.AsMemory(0, count), cancellation).ConfigureAwait(false);
                offset = end;
                advanced(count);
            }
            if (!decryptor.MacMatches())
                throw new InvalidDataException(Mismatch);
        }
    }

    private static long Size(JsonElement element)
        => element.TryGetProperty("s", out var size) && size.ValueKind == JsonValueKind.Number && size.TryGetInt64(out var value) ? value : -1;

    private static string? Text(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    // The link names a file or folder Mega no longer has (or never had).
    private sealed class GoneException : Exception;

#if DEBUG
    public static void SelfCheck()
    {
        static string[] Paths(IReadOnlyList<MegaFile> files) => [.. files.Select(file => file.Path)];
        // A folder tree like the real one, encrypted under a folder key: root > modpack > two files, and a stray node.
        var folderKey = System.Security.Cryptography.RandomNumberGenerator.GetBytes(16);
        var link = new MegaLink(true, "BbsXkRRD", Convert.ToBase64String(folderKey).TrimEnd('=').Replace('+', '-').Replace('/', '_'));
        string Node(string handle, string parent, string name, bool folder)
        {
            var key = System.Security.Cryptography.RandomNumberGenerator.GetBytes(folder ? 16 : 32);
            using var aes = System.Security.Cryptography.Aes.Create();
            aes.Key = MegaCrypto.AesKey(key);
            var plain = System.Text.Encoding.UTF8.GetBytes($"MEGA{{\"n\":\"{name}\"}}");
            var attributes = aes.EncryptCbc(plain.Concat(new byte[(16 - plain.Length % 16) % 16]).ToArray(), new byte[16], System.Security.Cryptography.PaddingMode.None);
            aes.Key = folderKey;
            var encryptedKey = aes.EncryptEcb(key, System.Security.Cryptography.PaddingMode.None);
            static string Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            return $$"""{ "h": "{{handle}}", "p": "{{parent}}", "t": {{(folder ? 1 : 0)}}, "s": 10, "a": "{{Url(attributes)}}", "k": "{{parent}}:{{Url(encryptedKey)}}" }""";
        }
        using var listing = JsonDocument.Parse($"[{Node("ROOTROOT", "SHARESHA", "Lashes", true)}, {Node("PACKPACK", "ROOTROOT", "modpack", true)},"
            + $"{Node("FILEAAAA", "PACKPACK", "A.pmp", false)}, {Node("FILEBBBB", "ROOTROOT", "B.pmp", false)}, {Node("STRAYSTR", "ELSEWHER", "C.pmp", false)},"
            + """{ "h": "BADKEYBA", "p": "ROOTROOT", "t": 0, "s": 10, "a": "AAAA", "k": "ROOTROOT:AAAA" }]""");
        var files = ReadNodes(listing.RootElement, link);
        if (!files.Select(file => file.Path).Order(StringComparer.Ordinal).SequenceEqual(["B.pmp", "modpack/A.pmp"])
            || MegaFolder.Choose(link, files, "modpack")?.Url != link.WithNode("FILEAAAA").Address
            || ReadNodes(listing.RootElement, link with { Subfolder = "MISSING1" }).Count != 0
            || !Paths(ReadNodes(listing.RootElement, link with { Subfolder = "PACKPACK" })).SequenceEqual(["A.pmp"])
            || !Paths(ReadNodes(listing.RootElement, link.WithNode("FILEBBBB"))).SequenceEqual(["B.pmp"])
            || ReadNodes(listing.RootElement, link with { Key = new MegaLink(true, "BbsXkRRD", "_hsF-gsqWhDxhHloIlzCSA").Key }).Count != 0)
            throw new InvalidOperationException("A Mega folder's files must be the ones under its own folder that its key decrypts.");
    }
#endif
}
