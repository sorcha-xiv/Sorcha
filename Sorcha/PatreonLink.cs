namespace Sorcha;

// A Patreon post (www.patreon.com/posts/<slug>-<id>), where most XIV Mod Archive mods without an XMA file keep their
// download (40 of a sampled 80 primary downloads). A public post's attachments download like any file, so Sorcha reads
// the post itself (PatreonClient) and such a mod installs in one click; a post only paying members can see has nothing
// to install and is left out. Patreon's security policy asks anyone indexing it to check with Patreon first, and its
// robots.txt closes /api/ and /file; Sorcha uses the public endpoints the post page uses, and if Patreon objects, this
// source is removed.
//
// Forms read: https://www.patreon.com/posts/<slug>-<id> and /posts/<id>, and the same under a creator's name,
// /<creator>/posts/<slug>-<id>, which is the address Patreon itself now gives a post (its API's url, 2026-12-09: post
// 173996693 on /LStudioStore/posts/), also on patreon.com, any query. A creator's page names no post, so it is not
// read. Address writes https://www.patreon.com/posts/<id>, with #media-<media id> when it names one attachment of the
// post. Post links are public and carry no key, but the download addresses the post
// gives are signed and are never logged or kept.
internal sealed record PatreonLink(string PostId, string MediaId = "")
{
    public const string Name = "Patreon";
    public const string Host = "www.patreon.com";
    // Attachments download from Patreon's file servers (c10.patreonusercontent.com).
    private const string FileHostSuffix = ".patreonusercontent.com";
    private const string MediaPrefix = "#media-";
    private const int MaxIdLength = 20;
    private const int MaxCreatorLength = 64;

    public string Address => $"https://{Host}/posts/{PostId}{(MediaId.Length > 0 ? MediaPrefix + MediaId : string.Empty)}";

    // The post with its attachments, in Patreon's JSON:API form, as the post's own page asks for it.
    public Uri ApiAddress => new($"https://{Host}/api/posts/{PostId}?include=attachments_media");

    public PatreonLink WithMedia(string mediaId) => this with { MediaId = mediaId };

    // A Patreon post link in one of the forms above, else null.
    public static PatreonLink? Parse(string url)
    {
        if (url.Length > OnlineCatalog.MaxTextLength || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length > 0
            || uri.Host.ToLowerInvariant() is not (Host or "patreon.com"))
            return null;
        var slug = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries) switch
        {
            ["posts", var bare] => bare,
            [var creator, "posts", var named] when IsCreator(creator) => named,
            _ => null,
        };
        if (slug is null)
            return null;
        var id = slug[(slug.LastIndexOf('-') + 1)..];
        var media = uri.Fragment.StartsWith(MediaPrefix, StringComparison.Ordinal) ? uri.Fragment[MediaPrefix.Length..] : string.Empty;
        return IsId(id) && (media.Length == 0 || IsId(media)) ? new PatreonLink(id, media) : null;
    }

    // A post's API address, exactly.
    public static bool IsApi(Uri uri)
        => ModSource.IsHttpsOn(uri, Host) && uri.AbsolutePath.StartsWith("/api/posts/", StringComparison.Ordinal) && IsId(uri.AbsolutePath["/api/posts/".Length..]);

    // An attachment's download address the post gave: https on the default port on one of Patreon's file servers.
    public static bool IsFile(Uri uri)
        => uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0
            && uri.Host.Length > FileHostSuffix.Length && uri.Host.EndsWith(FileHostSuffix, StringComparison.OrdinalIgnoreCase);

    public static bool IsId(string text) => text.Length is > 0 and <= MaxIdLength && text.All(char.IsAsciiDigit);

    // A creator's name in a post address: letters, digits and underscores. "api" is Patreon's API, not a creator.
    private static bool IsCreator(string text)
        => text.Length is > 0 and <= MaxCreatorLength && text.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')
            && !text.Equals("api", StringComparison.OrdinalIgnoreCase);

#if DEBUG
    public static void SelfCheck()
    {
        // Mod 100992's and mod 90028's posts, as XMA lists them.
        if (Parse("https://www.patreon.com/posts/holo-douce-lune-86856657") is not { PostId: "86856657", MediaId: "" } post
            || post.Address != "https://www.patreon.com/posts/86856657"
            || post.ApiAddress.AbsoluteUri != "https://www.patreon.com/api/posts/86856657?include=attachments_media" || !IsApi(post.ApiAddress)
            || Parse("https://patreon.com/posts/86542685?utm_medium=clipboard_copy")?.Address != "https://www.patreon.com/posts/86542685"
            || Parse(post.WithMedia("335842800").Address) is not { PostId: "86856657", MediaId: "335842800" } withMedia
            || withMedia.Address != "https://www.patreon.com/posts/86856657#media-335842800")
            throw new InvalidOperationException("A Patreon post link must name its post, and any attachment Sorcha chose.");
        // Post 173996693 under its creator's name, the address Patreon itself gives it.
        if (Parse("https://www.patreon.com/LStudioStore/posts/bratty-bounce-173996693")?.Address != "https://www.patreon.com/posts/173996693")
            throw new InvalidOperationException("A Patreon post link under its creator's name must name its post.");
        foreach (var refused in new[]
        {
            "http://www.patreon.com/posts/86856657", "https://www.patreon.com.evil.example/posts/86856657", "https://user@www.patreon.com/posts/86856657",
            "https://www.patreon.com:8443/posts/86856657", "https://www.patreon.com/holowolfy", "https://www.patreon.com/posts/free-mod",
            "https://www.patreon.com/posts/86856657/comments", "https://www.patreon.com/file?h=86856657&i=1", "https://www.patreon.com/posts/86856657#media-x",
            "https://www.patreon.com/posts/123456789012345678901", "https://ko-fi.com/posts/86856657",
            "https://www.patreon.com/api/posts/86856657", "https://www.patreon.com/LStudioStore/posts", "https://www.patreon.com/a/b/posts/86856657",
            "https://www.patreon.com/L.Studio/posts/86856657", "https://www.patreon.com/LStudioStore/posts/86856657/comments",
        })
            if (Parse(refused) is not null)
                throw new InvalidOperationException("Only an https Patreon post link with a numeric id may name a Patreon post.");
        if (IsApi(new Uri("https://www.patreon.com/api/posts/1/attachments")) || IsApi(new Uri("http://www.patreon.com/api/posts/1"))
            || IsApi(new Uri("https://patreon.com/api/posts/1")) || !IsFile(new Uri("https://c10.patreonusercontent.com/4/patreon-media/p/post/1/a/1.zip"))
            || IsFile(new Uri("http://c10.patreonusercontent.com/a.zip")) || IsFile(new Uri("https://patreonusercontent.com/a.zip"))
            || IsFile(new Uri("https://c10.patreonusercontent.com.evil.example/a.zip")) || IsFile(new Uri("https://c10.patreonusercontent.com:8443/a.zip")))
            throw new InvalidOperationException("Sorcha may reach only Patreon's post API and its file servers, over https.");
    }
#endif
}
