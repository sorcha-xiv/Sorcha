using System.Net;
using System.Text.Json;

namespace Sorcha;

// A Patreon post's attachments, read through the JSON:API answer the post's own page uses (plain requests get it: no
// challenge, no cookie). Every request goes through OnlineWeb under PatreonLink's host rules: the post's API address,
// then each attachment's signed download address on Patreon's file servers. Two uses, like DriveClient:
//   ChooseAsync, when XmaSearch or GlamourDresserMods reads a mod whose download is a Patreon post: one read of the post
//     gives its attachments with their names and sizes, and LinkedFiles.Choose decides what a click installs. A post
//     with no installable attachment whose text links exactly one Mega or Google Drive address ("Download here") is
//     read through that host instead, so the pick, and the click's download, are that host's. Such a Mega folder may be
//     the creator's whole archive, so the folder named like the post's title is looked for first (MegaClient). A post the visitor may
//     not see (members only: current_user_can_view false, no attachments given) or one Patreon no longer has (404)
//     holds nothing, and the mod is left out like any mod without a one-click file.
//   DownloadAsync, on the click: the post is read again, since its download addresses are signed and expire, then the
//     chosen attachment, or every modpack of the post packed into one stored .zip, downloads like any file.
// Requests happen only for those two uses, one at a time from their callers. The signed addresses are never logged.
internal sealed class PatreonClient(OnlineWeb web, MegaClient mega, DriveClient drive)
{
    public const string NotAnswering = "Patreon did not answer. Try again later.";
    private const string Gone = "This mod's Patreon post is gone, or only its members can download it now.";
    private const string NotAFile = "Patreon did not hand over the file. Try again later.";
    private const int MaxAttachments = 200;

    // One attachment of a post: its media id, its name, its size and its signed download address.
    internal sealed record PatreonFile(string MediaId, string Path, long Size, Uri Download) : ILinkedFile;

    // A post as a visitor sees it: its attachments, the one Mega or Google Drive address its text links, if exactly one,
    // and its title.
    internal sealed record PatreonPost(IReadOnlyList<PatreonFile> Files, string? Link, string Title);

    // What a click on this post would install, or null when it holds nothing Sorcha installs, is for members only, or is
    // gone. Throws what LinkedFiles.IsReadFailure accepts when Patreon, or the Mega or Drive host its text links, does
    // not answer.
    public async Task<LinkedPick?> ChooseAsync(PatreonLink link, CancellationToken cancellation)
    {
        if (await ReadAsync(link, cancellation).ConfigureAwait(false) is not { } post)
            return null;
        return LinkedFiles.Choose(post.Files) switch
        {
            [var one] => new LinkedPick(one.Path, one.Size, link.WithMedia(one.MediaId).Address, false),
            { } several => new LinkedPick(string.Empty, several.Sum(file => file.Size), link.WithMedia(string.Empty).Address, true),
            null when MegaLink.Parse(post.Link ?? string.Empty) is { } onMega => await mega.ChooseAsync(onMega, cancellation, post.Title).ConfigureAwait(false),
            null when DriveLink.Parse(post.Link ?? string.Empty) is { } onDrive => await drive.ChooseAsync(onDrive, cancellation).ConfigureAwait(false),
            null => null,
        };
    }

    // Downloads what ChooseAsync picked for this post (from its LinkedPick.Url) to target, whole or not at all. Throws
    // InvalidDataException with words for the player, HttpRequestException, TransferCutException, IOException or
    // OperationCanceledException (also when Patreon stalls).
    public async Task DownloadAsync(PatreonLink link, string target, long maxBytes, Action<double>? progress, CancellationToken cancellation)
    {
        var files = (await ReadAsync(link, cancellation).ConfigureAwait(false))?.Files ?? throw new InvalidDataException(Gone);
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

    // The post, or null when Patreon no longer has it. An answer of another shape throws InvalidDataException, like one
    // that does not come.
    private async Task<PatreonPost?> ReadAsync(PatreonLink link, CancellationToken cancellation)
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

    // A post's API answer: the attachments a visitor may download and its text's one Mega or Drive link (neither when the
    // post is for members only). Media without a name, a size or a download address on Patreon's file servers are
    // skipped. Throws JsonException, KeyNotFoundException or InvalidOperationException for an answer of another shape.
    internal static PatreonPost ReadPost(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var post = root.GetProperty("data");
        var attributes = post.GetProperty("attributes");
        if (!attributes.TryGetProperty("current_user_can_view", out var canView) || canView.ValueKind != JsonValueKind.True)
            return new PatreonPost([], null, string.Empty);
        return new PatreonPost(Attachments(root, post), TextLink(Text(attributes, "content_json_string")), Text(attributes, "title")?.Trim() ?? string.Empty);
    }

    private static List<PatreonFile> Attachments(JsonElement root, JsonElement post)
    {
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

    // The one Mega or Google Drive address the post's text links (its rich text, a JSON document whose links are marks
    // { "type": "link", "attrs": { "href": ... } }), or null when it links none or several (versions or parts the player
    // picks on the post). Other links, such as the body mod or base a creator credits, do not count.
    private static string? TextLink(string? content)
    {
        if (content is null)
            return null;
        var found = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            using var document = JsonDocument.Parse(content);
            Collect(document.RootElement, found);
        }
        catch (JsonException)
        {
            return null;
        }
        return found.Count == 1 ? found.First() : null;

        static void Collect(JsonElement element, HashSet<string> found)
        {
            if (element.ValueKind == JsonValueKind.Array)
                foreach (var item in element.EnumerateArray())
                    Collect(item, found);
            if (element.ValueKind != JsonValueKind.Object)
                return;
            if (Text(element, "type") == "link" && element.TryGetProperty("attrs", out var attrs) && Text(attrs, "href") is { } href
                && (MegaLink.Parse(href)?.Address ?? DriveLink.Parse(href)?.Address) is { } address)
                found.Add(address);
            foreach (var property in element.EnumerateObject())
                Collect(property.Value, found);
        }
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
        if (ReadPost(Post(canView: true)).Files is not [{ MediaId: "335842800", Path: "[Holo] DT - Douce Lune - Panties.pmp", Size: 7552481 } file]
            || !PatreonLink.IsFile(file.Download)
            || ReadPost(Post(canView: false)).Files.Count != 0
            || ReadPost("""{ "data": { "attributes": { "current_user_can_view": true } } }""") is not { Files.Count: 0, Link: null })
            throw new InvalidOperationException("A Patreon post must give the attachments it lists on Patreon's file servers, and none when it is for members only.");

        // Post 68525119's text, trimmed: a credited body mod on XMA, then "Download Here" to a Mega folder.
        var folder = new MegaLink(true, "Abcd1234", new string('A', 22));
        var other = new MegaLink(false, "Efgh5678", new string('B', 43));
        static string Mark(string href) => $$"""{ "type": "text", "marks": [ { "type": "link", "attrs": { "href": "{{href}}", "target": "_blank" } }, { "type": "bold" } ], "text": "Download Here" }""";
        static string Written(bool canView, params string[] hrefs) => JsonSerializer.Serialize(new
        {
            data = new
            {
                attributes = new
                {
                    title = " Valeria ",
                    current_user_can_view = canView,
                    content_json_string = $$"""{ "type": "doc", "content": [ { "type": "paragraph", "content": [ {{string.Join(", ", hrefs.Select(Mark))}} ] } ] }""",
                },
                relationships = new { attachments_media = new { data = Array.Empty<object>() } },
            },
        });
        const string credit = "https://www.xivmodarchive.com/modid/29029";
        if (ReadPost(Written(true, credit, folder.Address)) is not { Files.Count: 0, Title: "Valeria" } linked || linked.Link != folder.Address
            || ReadPost(Written(true, folder.Address, folder.Address)).Link != folder.Address
            || ReadPost(Written(true, credit)).Link is not null
            || ReadPost(Written(true, folder.Address, other.Address)).Link is not null
            || ReadPost(Written(false, folder.Address)).Link is not null
            || ReadPost(Written(true, folder.Address.Replace("mega.nz", "mega.nz.example.org"))).Link is not null
            || TextLink("not json") is not null)
            throw new InvalidOperationException("A Patreon post's text must lead on only through its one Mega or Drive link, and only when the post is public.");
    }
#endif
}
