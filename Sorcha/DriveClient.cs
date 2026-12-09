using System.Net;
using System.Text.RegularExpressions;

namespace Sorcha;

// Google Drive's public files and folders, read the way a visitor's browser reads them, without Google's API (no cookie or
// key needed). Every request goes through OnlineWeb under
// DriveLink's host rules: a folder's plain HTML listing on drive.google.com, and a file's download on
// drive.usercontent.google.com. Two uses, like MegaClient:
//   ChooseAsync, when XmaSearch reads a mod page whose download is a Drive link: a folder's listing (and its subfolders',
//     at most MaxListings) names its files, LinkedFiles.Choose decides what a click installs, and one request for the
//     first byte of the chosen file gives its real name and size (a folder listing has no sizes). A folder of several
//     modpacks becomes a bundle card of unknown size, which costs no request per file. A link Drive answers 404 or 403
//     for (deleted, or no longer shared) is left out like any mod without a one-click file.
//   DownloadAsync, on the click: the chosen file, or, for a bundle, every modpack of the folder packed into one stored
//     .zip, which ModPackage reads as a bundle whose versions the player picks from.
// Drive answers an HTML page instead of a file when it will not hand the file over (a download limit, a file that is a
// Google Doc); that is never taken as the file. Requests happen only for those two uses, one at a time from their
// callers. A link is never logged.
internal sealed partial class DriveClient(OnlineWeb web)
{
    public const string NotAnswering = "Google Drive did not answer. Try again later.";
    private const string Gone = "This mod's file is no longer shared on Google Drive.";
    private const string NoFile = "Google Drive did not hand over the file. Its download limit may have been reached; try again later.";
    // Folder listings read for one link: the folder and its subfolders, breadth first.
    private const int MaxListings = 8;
    private const int MaxDepth = 3;
    private const int MaxEntries = 500;

    // One file of a folder: its own link, its path under the folder, and its size (unknown, -1, until probed).
    internal sealed record DriveFile(DriveLink Link, string Path, long Size) : ILinkedFile;

    // What a click on this link would install, or null when it holds nothing Sorcha installs or leads nowhere. Throws
    // what LinkedFiles.IsReadFailure accepts when Drive does not answer or hands over no file.
    public async Task<LinkedPick?> ChooseAsync(DriveLink link, CancellationToken cancellation)
    {
        try
        {
            var chosen = link.IsFolder ? LinkedFiles.Choose(await ListAsync(link, cancellation).ConfigureAwait(false))
                : [new DriveFile(link, string.Empty, -1)];
            switch (chosen)
            {
                case null:
                    return null;
                case [var one]:
                    var (name, size) = await ProbeAsync(one.Link, cancellation).ConfigureAwait(false);
                    return LinkedFiles.Choose([one with { Path = name, Size = size }]) is [_] ? new LinkedPick(name, Math.Max(0, size), one.Link.Address, false) : null;
                default:
                    return new LinkedPick(string.Empty, 0, link.Address, true);
            }
        }
        catch (GoneException)
        {
            return null;
        }
    }

    // Downloads what ChooseAsync picked for this link (from its LinkedPick.Url) to target, whole or not at all. Throws
    // InvalidDataException with words for the player, HttpRequestException, TransferCutException, IOException or
    // OperationCanceledException (also when Drive stalls).
    public async Task DownloadAsync(DriveLink link, string target, long maxBytes, Action<double>? progress, CancellationToken cancellation)
    {
        try
        {
            if (!link.IsFolder)
            {
                await LinkedFiles.WriteAtomicallyAsync(target, stream => CopyFileAsync(link, stream, maxBytes, progress, cancellation)).ConfigureAwait(false);
                return;
            }
            // A bundle: the folder's modpacks now (a folder whose creator left one still makes a bundle of one version).
            var modpacks = LinkedFiles.Choose(await ListAsync(link, cancellation).ConfigureAwait(false))?.Where(LinkedFiles.IsModpack).ToList() ?? [];
            if (modpacks.Count == 0)
                throw new GoneException();
            await LinkedFiles.WriteBundleAsync(target, modpacks, maxBytes, progress,
                (file, entry, left, fileProgress) => CopyFileAsync(file.Link, entry, left, fileProgress, cancellation)).ConfigureAwait(false);
        }
        catch (GoneException)
        {
            throw new InvalidDataException(Gone);
        }
    }

    // The folder's files with their paths under it, from its listing and its subfolders' (breadth first, at most
    // MaxListings listings and MaxDepth levels).
    private async Task<IReadOnlyList<DriveFile>> ListAsync(DriveLink folder, CancellationToken cancellation)
    {
        var files = new List<DriveFile>();
        var queue = new Queue<(DriveLink Folder, string Prefix, int Depth)>([(folder, string.Empty, 0)]);
        var seen = new HashSet<string>(StringComparer.Ordinal) { folder.Id };
        for (var listings = 0; queue.Count > 0 && listings < MaxListings; listings++)
        {
            var (current, prefix, depth) = queue.Dequeue();
            string html;
            try
            {
                html = await web.GetTextAsync(current.ListingAddress, DriveLink.IsListing, cancellation).ConfigureAwait(false);
            }
            catch (HttpRequestException exception) when (IsGone(exception))
            {
                if (listings == 0)
                    throw new GoneException();
                continue;
            }
            foreach (var (link, name) in ReadListing(html))
            {
                if (!link.IsFolder)
                    files.Add(new DriveFile(link, prefix + name, -1));
                else if (depth < MaxDepth && seen.Add(link.Id))
                    queue.Enqueue((link, $"{prefix}{name}/", depth + 1));
            }
        }
        return files;
    }

    // A folder listing's entries (Drive's embeddedfolderview page): each entry's own link and its name, '/' made '_' so
    // a name stays one path part. Entries that are no Drive file or folder (a Google Doc) are skipped.
    internal static IReadOnlyList<(DriveLink Link, string Name)> ReadListing(string html)
    {
        var entries = new List<(DriveLink, string)>();
        foreach (Match match in ListingEntry().Matches(html))
        {
            if (entries.Count >= MaxEntries)
                break;
            var name = WebUtility.HtmlDecode(match.Groups["name"].Value).Trim().Replace('/', '_');
            if (name.Length > 0 && DriveLink.Parse(WebUtility.HtmlDecode(match.Groups["href"].Value)) is { } link)
                entries.Add((link, name));
        }
        return entries;
    }

    [GeneratedRegex("""<div class="flip-entry" id="entry-[A-Za-z0-9_-]+"[^>]*>.*?<a href="(?<href>[^"]+)"[^>]*>.*?<div class="flip-entry-title">(?<name>[^<]*)</div>""",
        RegexOptions.Singleline | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 2000)]
    private static partial Regex ListingEntry();

    // The file's name (Drive's Content-Disposition) and whole size (-1 when Drive does not say), from its first byte.
    private async Task<(string Name, long Size)> ProbeAsync(DriveLink file, CancellationToken cancellation)
    {
        HttpResponseMessage response;
        try
        {
            response = await web.GetFirstByteAsync(file.DownloadAddress, DriveLink.IsDownload, cancellation).ConfigureAwait(false);
        }
        catch (HttpRequestException exception) when (IsGone(exception))
        {
            throw new GoneException();
        }
        using (response)
        {
            RequireFile(response);
            var headers = response.Content.Headers;
            var name = (headers.ContentDisposition?.FileNameStar ?? headers.ContentDisposition?.FileName)?.Trim('"').Trim();
            if (string.IsNullOrEmpty(name))
                throw new InvalidDataException(NoFile);
            var size = headers.ContentRange?.Length ?? (response.StatusCode == HttpStatusCode.OK ? headers.ContentLength : null) ?? -1;
            return (name, size);
        }
    }

    // Streams one file into output, at most maxBytes and exactly the length Drive announces.
    private async Task CopyFileAsync(DriveLink file, Stream output, long maxBytes, Action<double>? progress, CancellationToken cancellation)
    {
        try
        {
            await LinkedFiles.CopyAsync(web, file.DownloadAddress, DriveLink.IsDownload, output, maxBytes, progress, NoFile, cancellation).ConfigureAwait(false);
        }
        catch (HttpRequestException exception) when (IsGone(exception))
        {
            throw new GoneException();
        }
    }

    private static void RequireFile(HttpResponseMessage response)
    {
        if (string.Equals(response.Content.Headers.ContentType?.MediaType, "text/html", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(NoFile);
    }

    private static bool IsGone(HttpRequestException exception) => exception.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden;

    // The link names a file or folder Drive no longer shares (or never did).
    private sealed class GoneException : Exception;

#if DEBUG
    public static void SelfCheck()
    {
        // Mod 20415's folder listing as Drive serves it, trimmed, plus a subfolder, a Google Doc and an
        // escaped name.
        const string html = """
            <div class="flip-entries"><div class="flip-entry" id="entry-1nTzKnWuqCe8_4P4A-iWcyPz-gJlbY2o0" tabindex="0" role="link"><div class="flip-entry-info"><a href="https://drive.google.com/file/d/1nTzKnWuqCe8_4P4A-iWcyPz-gJlbY2o0/view?usp=drive_web" target="_blank"><div class="flip-entry-visual"><div class="flip-entry-icon"><img src="https://drive-thirdparty.googleusercontent.com/128/type/application/x-zip" alt="Compressed Archive"/></div></div><div class="flip-entry-title">Asymmetrical Eyes Framework 2.0.2.pmp</div></a></div><div class="flip-entry-last-modified"><div>2/23/25</div></div></div>
            <div class="flip-entry" id="entry-1W4qX9iZ8wOz7cu3pyuhT8WKSBsz8RFt5" tabindex="0" role="link"><div class="flip-entry-info"><a href="https://drive.google.com/file/d/1W4qX9iZ8wOz7cu3pyuhT8WKSBsz8RFt5/view?usp=drive_web" target="_blank"><div class="flip-entry-title">Guide &amp; notes/v2.rtf</div></a></div></div>
            <div class="flip-entry" id="entry-1uZlSocvNOGbryPESvzeLlTmVtUL2XfYG" tabindex="0" role="link"><div class="flip-entry-info"><a href="https://drive.google.com/drive/folders/1uZlSocvNOGbryPESvzeLlTmVtUL2XfYG" target="_blank"><div class="flip-entry-title">Races</div></a></div></div>
            <div class="flip-entry" id="entry-1AbCdEfGhIjKlMnOpQrStUvWxYz012345" tabindex="0" role="link"><div class="flip-entry-info"><a href="https://docs.google.com/document/d/1AbCdEfGhIjKlMnOpQrStUvWxYz012345/edit?usp=drive_web" target="_blank"><div class="flip-entry-title">Read me</div></a></div></div></div>
            """;
        var entries = ReadListing(html);
        if (entries.Count != 3
            || entries[0] is not ({ IsFolder: false, Id: "1nTzKnWuqCe8_4P4A-iWcyPz-gJlbY2o0" }, "Asymmetrical Eyes Framework 2.0.2.pmp")
            || entries[1].Name != "Guide & notes_v2.rtf"
            || entries[2] is not ({ IsFolder: true, Id: "1uZlSocvNOGbryPESvzeLlTmVtUL2XfYG" }, "Races")
            || ReadListing("<html><body>Sign in</body></html>").Count != 0)
            throw new InvalidOperationException("A Google Drive folder listing must give each file's and subfolder's link and name, and nothing else.");
    }
#endif
}
