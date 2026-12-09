namespace Sorcha;

// A public Google Drive link (drive.google.com), where some XIV Mod Archive creators keep their mods instead of uploading
// them to XMA; Drive is the third most common host there, after Patreon and Mega (/sorcha test hosts). Sorcha reads the
// link itself (DriveClient) so such a mod installs in one click. Google's robots.txt for drive.usercontent.google.com,
// where Drive's downloads come from, disallows every agent, and Google's API needs a registered app. Sorcha uses
// neither, as for Mega; Drive support is to be removed if Google objects.
//
// Forms read: https://drive.google.com/file/d/<id>[/view|/edit|...] (also /file/u/<n>/d/<id>), /open?id=<id> and
// /uc?id=<id> (a file; open?id= may also name a folder, whose probe then finds no file), /drive/folders/<id> (also
// /drive/u/<n>/folders/<id> and /drive/mobile/folders/<id>) and /folderview?id=<id> (a folder), docs.google.com/uc?id=<id>
// and drive.usercontent.google.com/download?id=<id> (a file). A resourcekey query parameter (links shared before
// Google's 2021 security update) is kept and passed on. Address writes the first or the fourth form, on drive.google.com.
// Like Mega links, Drive links are never written to the log.
internal sealed record DriveLink(bool IsFolder, string Id, string ResourceKey = "")
{
    public const string Name = "Google Drive";
    public const string Host = "drive.google.com";
    // Drive's file downloads (no cookie needed; confirm=t skips the "can't scan for viruses" page
    // that a file over about 25 MB gets otherwise).
    private const string DownloadHost = "drive.usercontent.google.com";
    private const string ListingPath = "/embeddedfolderview";
    private const string DownloadPath = "/download";
    private const int MinIdLength = 20;
    private const int MaxIdLength = 100;

    public string Address => IsFolder ? $"https://{Host}/drive/folders/{Id}{Key('?')}" : $"https://{Host}/file/d/{Id}/view{Key('?')}";

    // A folder's plain HTML listing (each entry's id, link and name), the one Drive serves for embedding a folder.
    public Uri ListingAddress => new($"https://{Host}{ListingPath}?id={Id}{Key('&')}");

    // A file's download.
    public Uri DownloadAddress => new($"https://{DownloadHost}{DownloadPath}?id={Id}&export=download&confirm=t{Key('&')}");

    private string Key(char separator) => ResourceKey.Length > 0 ? $"{separator}resourcekey={ResourceKey}" : string.Empty;

    // A Drive file or folder link in one of the forms above, else null.
    public static DriveLink? Parse(string url)
    {
        if (url.Length > OnlineCatalog.MaxTextLength || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length > 0)
            return null;
        var query = Query(uri.Query);
        var key = query.GetValueOrDefault("resourcekey", string.Empty);
        if (key.Length > 0 && !IsIdText(key, 1))
            return null;
        var path = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var id = query.GetValueOrDefault("id");
        (bool Folder, string? Id) found = uri.Host.ToLowerInvariant() switch
        {
            Host => path switch
            {
                ["file", "d", var file, ..] => (false, file),
                ["file", "u", _, "d", var file, ..] => (false, file),
                ["open"] or ["uc"] => (false, id),
                ["drive", "folders", var folder, ..] => (true, folder),
                ["drive", "u", _, "folders", var folder, ..] => (true, folder),
                ["drive", "mobile", "folders", var folder, ..] => (true, folder),
                ["folderview"] => (true, id),
                _ => (false, null),
            },
            "docs.google.com" => path is ["uc"] ? (false, id) : (false, null),
            DownloadHost => path is ["download"] ? (false, id) : (false, null),
            _ => (false, null),
        };
        return found.Id is { } text && IsIdText(text, MinIdLength) ? new DriveLink(found.Folder, text, key) : null;
    }

    // A folder listing's address, exactly.
    public static bool IsListing(Uri uri) => ModSource.IsHttpsOn(uri, Host) && uri.AbsolutePath == ListingPath;

    // A file download's address, exactly.
    public static bool IsDownload(Uri uri) => ModSource.IsHttpsOn(uri, DownloadHost) && uri.AbsolutePath == DownloadPath;

    private static bool IsIdText(string text, int minLength)
        => text.Length >= minLength && text.Length <= MaxIdLength && text.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');

    // A query's parameters, the first of each name.
    private static Dictionary<string, string> Query(string query)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = pair.IndexOf('=');
            if (equals > 0)
                values.TryAdd(Uri.UnescapeDataString(pair[..equals]), Uri.UnescapeDataString(pair[(equals + 1)..]));
        }
        return values;
    }

#if DEBUG
    public static void SelfCheck()
    {
        // Mod 20415's folder and mod 15879's file, as XMA lists them.
        const string folderId = "1uZlSocvNOGbryPESvzeLlTmVtUL2XfYG";
        const string fileId = "1RhJ4u92ScRgzqfmjFgkeo4K0jqBtOmBH";
        const string folder = $"https://drive.google.com/drive/folders/{folderId}";
        const string file = $"https://drive.google.com/file/d/{fileId}/view";
        if (Parse($"{folder}?usp=sharing") is not { IsFolder: true, Id: folderId, ResourceKey: "" } parsed || parsed.Address != folder
            || parsed.ListingAddress.AbsoluteUri != $"https://drive.google.com/embeddedfolderview?id={folderId}" || !IsListing(parsed.ListingAddress)
            || Parse($"{file}?usp=sharing") is not { IsFolder: false, Id: fileId } parsedFile || parsedFile.Address != file
            || parsedFile.DownloadAddress.AbsoluteUri != $"https://drive.usercontent.google.com/download?id={fileId}&export=download&confirm=t"
            || !IsDownload(parsedFile.DownloadAddress)
            || Parse($"https://drive.google.com/file/u/1/d/{fileId}/edit")?.Address != file
            || Parse($"https://drive.google.com/open?id={fileId}")?.Address != file
            || Parse($"https://drive.google.com/uc?export=download&id={fileId}")?.Address != file
            || Parse($"https://docs.google.com/uc?id={fileId}&export=download")?.Address != file
            || Parse($"https://drive.usercontent.google.com/download?id={fileId}&export=download")?.Address != file
            || Parse($"https://drive.google.com/drive/u/0/folders/{folderId}")?.Address != folder
            || Parse($"https://drive.google.com/drive/mobile/folders/{folderId}?usp=sharing")?.Address != folder
            || Parse($"https://drive.google.com/folderview?id={folderId}&usp=sharing")?.Address != folder)
            throw new InvalidOperationException("A Google Drive link must name its file or folder.");
        if (Parse($"{folder}?resourcekey=0-AbC_d-9") is not { ResourceKey: "0-AbC_d-9" } keyed || keyed.Address != $"{folder}?resourcekey=0-AbC_d-9"
            || keyed.ListingAddress.AbsoluteUri != $"https://drive.google.com/embeddedfolderview?id={folderId}&resourcekey=0-AbC_d-9"
            || (keyed with { IsFolder = false }).DownloadAddress.AbsoluteUri != $"https://drive.usercontent.google.com/download?id={folderId}&export=download&confirm=t&resourcekey=0-AbC_d-9")
            throw new InvalidOperationException("A Google Drive link's resource key must be kept.");
        foreach (var refused in new[]
        {
            $"http://drive.google.com/file/d/{fileId}/view", $"https://drive.google.com.evil.example/file/d/{fileId}/view",
            $"https://user@drive.google.com/file/d/{fileId}/view", $"https://drive.google.com:8443/file/d/{fileId}/view",
            "https://drive.google.com/file/d/short/view", $"https://drive.google.com/file/d/{fileId}!/view", "https://drive.google.com/drive/folders",
            $"https://drive.google.com/drive/my-drive", "https://drive.google.com/open?id=", $"https://docs.google.com/document/d/{fileId}/edit",
            $"https://drive.google.com/file/d/{fileId}/view?resourcekey=a/b", $"https://mega.nz/file/{fileId}", $"drive.google.com/file/d/{fileId}/view",
        })
            if (Parse(refused) is not null)
                throw new InvalidOperationException("Only an https Google Drive link with a well-formed id may name a Drive file.");
        if (IsListing(new Uri("https://drive.google.com/embeddedfolderviewx?id=a")) || IsListing(new Uri("http://drive.google.com/embeddedfolderview?id=a"))
            || IsDownload(new Uri("https://drive.usercontent.google.com/other")) || IsDownload(new Uri("https://drive.google.com/download?id=a"))
            || IsDownload(new Uri("https://drive.usercontent.google.com.evil.example/download")))
            throw new InvalidOperationException("Sorcha may reach only Google Drive's folder listing and download addresses, over https.");
    }
#endif
}
