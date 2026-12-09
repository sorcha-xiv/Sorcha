using System.Net;
using System.Text.Json;

namespace Sorcha;

// A Patreon post's attachments, read through the JSON:API answer the post's own page uses (plain requests get it: no
// challenge, no cookie). Every request goes through OnlineWeb under PatreonLink's host rules: the post's API address,
// then each attachment's signed download address on Patreon's file servers. Two uses, like DriveClient:
//   ChooseAsync, when XmaSearch reads a mod page whose download is a Patreon post: one read of the post gives its
//     attachments with their names and sizes, and LinkedFiles.Choose decides what a click installs. A post the visitor
//     may not see (members only: current_user_can_view false, no attachments given) or one Patreon no longer has (404)
//     holds nothing, and the mod is left out like any mod without a one-click file.
//   DownloadAsync, on the click: the post is read again, since its download addresses are signed and expire, then the
//     chosen attachment, or every modpack of the post packed into one stored .zip, downloads like any file.
// Requests happen only for those two uses, one at a time from their callers. The signed addresses are never logged.
internal sealed class PatreonClient(OnlineWeb web)
{
    public const string NotAnswering = "Patreon did not answer. Try again later.";
    private const string Gone = "This mod's Patreon post is gone, or only its members can download it now.";
    private const string NotAFile = "Patreon did not hand over the file. Try again later.";
    private const int MaxAttachments = 200;

    // One attachment of a post: its media id, its name, its size and its signed download address.
    internal sealed record PatreonFile(string MediaId, string Path, long Size, Uri Download) : ILinkedFile;

    // What a click on this post would install, or null when it holds nothing Sorcha installs, is for members only, or is
    // gone. Throws what LinkedFiles.IsReadFailure accepts when Patreon does not answer.
    public async Task<LinkedPick?> ChooseAsync(PatreonLink link, CancellationToken cancellation)
    {
        if (await ReadAsync(link, cancellation).ConfigureAwait(false) is not { } files)
            return null;
        return LinkedFiles.Choose(files) switch
        {
            null => null,
            [var one] => new LinkedPick(one.Path, one.Size, link.WithMedia(one.MediaId).Address, false),
            var several => new LinkedPick(string.Empty, several.Sum(file => file.Size), link.WithMedia(string.Empty).Address, true),
        };
    }

    // Downloads what ChooseAsync picked for this post (from its LinkedPick.Url) to target, whole or not at all. Throws
    // InvalidDataException with words for the player, HttpRequestException, TransferCutException, IOException or
    // OperationCanceledException (also when Patreon stalls).
    public async Task DownloadAsync(PatreonLink link, string target, long maxBytes, Action<double>? progress, CancellationToken cancellation)
    {
        var files = await ReadAsync(link, cancellation).ConfigureAwait(false) ?? throw new InvalidDataException(Gone);
        if (link.MediaId.Length > 0)
        {
            var file = files.FirstOrDefault(found => found.MediaId == link.MediaId) ?? throw new InvalidDataException(Gone);
            await LinkedFiles.WriteAtomicallyAsync(target, stream => CopyAsync(file, stream, maxBytes, progress, cancellation)).ConfigureAwait(false);
            return;
        }
        // A bundle: the post's modpacks now (a post whose creator left one still makes a bundle of one version).
        var modpacks = LinkedFiles.Choose(files)?.Where(file => LinkedFiles.IsModpack(file)).ToList() ?? [];
        if (modpacks.Count == 0)
            throw new InvalidDataException(Gone);
        await LinkedFiles.WriteBundleAsync(target, modpacks, maxBytes, progress,
            (file, entry, left, fileProgress) => CopyAsync(file, entry, left, fileProgress, cancellation)).ConfigureAwait(false);
    }

    // The post's attachments, or null when Patreon no longer has the post. An answer of another shape throws
    // InvalidDataException, like one that does not come.
    private async Task<IReadOnlyList<PatreonFile>?> ReadAsync(PatreonLink link, CancellationToken cancellation)
    {
        string json;
        try
        {
            json = await web.GetTextAsync(link.ApiAddress, PatreonLink.IsApi, cancellation).ConfigureAwait(false);
        }
        catch (HttpRequestException exception) when (exception.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            return null;
        }
        try
        {
            return ReadPost(json);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new InvalidDataException(NotAnswering);
        }
    }

    private async Task CopyAsync(PatreonFile file, Stream output, long maxBytes, Action<double>? progress, CancellationToken cancellation)
    {
        try
        {
            await LinkedFiles.CopyAsync(web, file.Download, PatreonLink.IsFile, output, maxBytes, progress, NotAFile, cancellation).ConfigureAwait(false);
        }
        // The address was signed moments ago, so a refusal means the file itself is gone or locked.
        catch (HttpRequestException exception) when (exception.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
        {
            throw new InvalidDataException(Gone);
        }
    }

    // A post's API answer: the attachments a visitor may download (none when the post is for members only). Media
    // without a name, a size or a download address on Patreon's file servers are skipped. Throws JsonException,
    // KeyNotFoundException or InvalidOperationException for an answer of another shape.
    internal static IReadOnlyList<PatreonFile> ReadPost(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var post = root.GetProperty("data");
        if (!post.GetProperty("attributes").TryGetProperty("current_user_can_view", out var canView) || canView.ValueKind != JsonValueKind.True)
            return [];
        var ids = post.TryGetProperty("relationships", out var relationships) && relationships.TryGetProperty("attachments_media", out var attachments)
            && attachments.TryGetProperty("data", out var references) && references.ValueKind == JsonValueKind.Array
            ? references.EnumerateArray().Select(reference => Text(reference, "id")).OfType<string>().ToHashSet(StringComparer.Ordinal)
            : [];
        var files = new List<PatreonFile>();
        if (!root.TryGetProperty("included", out var included) || included.ValueKind != JsonValueKind.Array)
            return files;
        foreach (var media in included.EnumerateArray())
        {
            if (files.Count >= MaxAttachments)
                break;
            if (Text(media, "type") != "media" || Text(media, "id") is not { } id || !ids.Contains(id) || !PatreonLink.IsId(id)
                || !media.TryGetProperty("attributes", out var attributes)
                || Text(attributes, "file_name") is not { Length: > 0 } name
                || !attributes.TryGetProperty("size_bytes", out var size) || size.ValueKind != JsonValueKind.Number || !size.TryGetInt64(out var bytes)
                || Text(attributes, "download_url") is not { } address || !Uri.TryCreate(address, UriKind.Absolute, out var download) || !PatreonLink.IsFile(download))
                continue;
            files.Add(new PatreonFile(id, name.Trim().Replace('/', '_'), bytes, download));
        }
        return files;
    }

    private static string? Text(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

#if DEBUG
    public static void SelfCheck()
    {
        // Post 86856657's answer, trimmed: one .pmp attachment, plus a stray media the post does not list and one whose
        // address is elsewhere.
        static string Post(bool canView) => $$"""
            { "data": { "id": "86856657", "type": "post",
                "attributes": { "current_user_can_view": {{(canView ? "true" : "false")}}, "title": "[Holo] DT - Douce Lune - Panties", "post_type": "image_file" },
                "relationships": { "attachments_media": { "data": [ { "id": "335842800", "type": "media" }, { "id": "335842801", "type": "media" } ] } } },
              "included": [
                { "id": "335842800", "type": "media", "attributes": { "file_name": "[Holo] DT - Douce Lune - Panties.pmp", "size_bytes": 7552481,
                  "download_url": "https://c10.patreonusercontent.com/4/patreon-media/p/post/86856657/a/1.pmp?token-hash=x&token-time=1", "owner_relationship": "attachment" } },
                { "id": "335842801", "type": "media", "attributes": { "file_name": "Elsewhere.pmp", "size_bytes": 10, "download_url": "https://evil.example/1.pmp" } },
                { "id": "999", "type": "media", "attributes": { "file_name": "Stray.pmp", "size_bytes": 10, "download_url": "https://c10.patreonusercontent.com/2.pmp" } } ] }
            """;
        if (ReadPost(Post(canView: true)) is not [{ MediaId: "335842800", Path: "[Holo] DT - Douce Lune - Panties.pmp", Size: 7552481 } file]
            || !PatreonLink.IsFile(file.Download)
            || ReadPost(Post(canView: false)).Count != 0
            || ReadPost("""{ "data": { "attributes": { "current_user_can_view": true } } }""").Count != 0)
            throw new InvalidOperationException("A Patreon post must give the attachments it lists on Patreon's file servers, and none when it is for members only.");
    }
#endif
}
