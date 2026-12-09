using System.Text.Json;

namespace Sorcha;

// Where an XIV Mod Archive mod page's download links point, for /sorcha test hosts (SorchaWindow.HostSurveyTest.cs), to
// see which hosts would be worth an adapter. Names each link's site; Mega, Google Drive and Patreon are split by kind of
// link (a folder or one file, a post or a file attachment), since an adapter would handle each differently. Only names
// and counts leave this class, never a full address (Mega and Drive links carry their decryption or access key).
internal static class LinkHosts
{
    // Primary: the site of the link XMA marks as the primary download, else of the first link. Sites: every link's site.
    // SimilarWithoutDownloads: the ids of the page's similar mods that XMA counts no download for, which are likely
    // hosted elsewhere too.
    internal sealed record PageLinks(string Primary, string[] Sites, string[] SimilarWithoutDownloads);

    // Throws JsonException, KeyNotFoundException or InvalidOperationException for a page of another shape.
    public static PageLinks Read(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var mod = root.GetProperty("mod");
        var links = new List<(int Order, string Site, bool Primary)>();
        if (mod.TryGetProperty("links", out var all) && all.ValueKind == JsonValueKind.Object)
            foreach (var property in all.EnumerateObject())
            {
                var link = property.Value;
                if (link.ValueKind != JsonValueKind.Object)
                    continue;
                var address = link.TryGetProperty("link", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : property.Name;
                var upload = link.TryGetProperty("upload_id", out var id) && id.ValueKind is JsonValueKind.Number or JsonValueKind.String;
                var order = link.TryGetProperty("order", out var number) && number.ValueKind == JsonValueKind.Number && number.TryGetInt32(out var parsed)
                    ? parsed : int.MaxValue;
                var primary = link.TryGetProperty("primary_download", out var flag) && flag.ValueKind == JsonValueKind.True;
                links.Add((order, upload ? Upload(address) : SiteOf(address), primary));
            }
        var primarySite = links.Where(link => link.Primary).Select(link => link.Site).FirstOrDefault()
            ?? links.OrderBy(link => link.Order).Select(link => link.Site).FirstOrDefault()
            ?? "no link";
        var similar = new List<string>();
        if (root.TryGetProperty("similar_mods", out var mods) && mods.ValueKind == JsonValueKind.Array)
            foreach (var other in mods.EnumerateArray())
                if (other.ValueKind == JsonValueKind.Object && Text(other, "id") is { } otherId && XmaSearch.IsXmaId(otherId)
                    && Text(other, "downloads") == "0")
                    similar.Add(otherId);
        return new PageLinks(primarySite, [.. links.Select(link => link.Site)], [.. similar]);

        // XMA writes some numbers as strings ("id": "162013" in similar mods, 133526 on the page itself).
        static string? Text(JsonElement element, string name)
            => !element.TryGetProperty(name, out var found) ? null
                : found.ValueKind == JsonValueKind.String ? found.GetString()
                : found.ValueKind == JsonValueKind.Number ? found.GetRawText()
                : null;
    }

    public static string SiteOf(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
            return "not a web address";
        var host = uri.Host.ToLowerInvariant();
        if (host.StartsWith("www.", StringComparison.Ordinal))
            host = host[4..];
        var path = uri.AbsolutePath;
        return host switch
        {
            // Mega's older links put the kind in the fragment: #F! for a folder, #! for a file.
            "mega.nz" or "mega.co.nz" or "mega.io" => path.StartsWith("/folder", StringComparison.OrdinalIgnoreCase)
                || uri.Fragment.StartsWith("#F!", StringComparison.Ordinal) ? "Mega folder" : "Mega file",
            "drive.google.com" => path.Contains("/folders/", StringComparison.OrdinalIgnoreCase) ? "Google Drive folder" : "Google Drive file",
            "docs.google.com" => "Google Docs",
            // /file?h=... is a post's attachment, a direct download for whoever may see the post. A post is /posts/... or,
            // as Patreon now writes it, /<creator>/posts/...
            "patreon.com" => path.Contains("/posts/", StringComparison.OrdinalIgnoreCase) ? "Patreon post"
                : path.Equals("/file", StringComparison.OrdinalIgnoreCase) ? "Patreon file" : "Patreon page",
            "heliosphere.app" => "Heliosphere",
            "discord.com" or "discord.gg" or "discordapp.com" or "cdn.discordapp.com" => "Discord",
            "xivmodarchive.com" => "XIV Mod Archive page",
            _ => RegistrableName(host),
        };
    }

    // A file XMA hosts itself, by extension: a mod Sorcha left out despite one has a file it does not install.
    private static string Upload(string address)
    {
        var path = Uri.TryCreate(address, UriKind.Absolute, out var uri) ? uri.AbsolutePath : address.Split('?', '#')[0];
        var extension = Path.GetExtension(path).ToLowerInvariant();
        return $"XIV Mod Archive upload ({(extension.Length is > 1 and <= 6 ? extension : "no extension")})";
    }

    // The host's last two labels (ko-fi.com, gumroad.com for name.gumroad.com).
    private static string RegistrableName(string host)
    {
        var labels = host.Split('.');
        return labels.Length <= 2 ? host : string.Join('.', labels[^2..]);
    }

#if DEBUG
    public static void SelfCheck()
    {
        (string Address, string Site)[] cases =
        [
            ("https://mega.nz/folder/BbsXkRRD#_hsF-gsqWhDxhHloIlzCSA", "Mega folder"),
            ("https://mega.nz/file/abc#key", "Mega file"),
            ("https://mega.nz/#F!abc!key", "Mega folder"),
            ("https://mega.co.nz/#!abc!key", "Mega file"),
            ("https://drive.google.com/drive/folders/abc?usp=sharing", "Google Drive folder"),
            ("https://drive.google.com/file/d/abc/view", "Google Drive file"),
            ("https://www.patreon.com/posts/free-mod-123", "Patreon post"),
            ("https://www.patreon.com/LStudioStore/posts/bratty-bounce-173996693", "Patreon post"),
            ("https://www.patreon.com/file?h=1&i=2", "Patreon file"),
            ("https://www.patreon.com/someone", "Patreon page"),
            ("https://heliosphere.app/mod/abc", "Heliosphere"),
            ("https://cronoxiv.gumroad.com", "gumroad.com"),
            ("https://ko-fi.com/s/abc", "ko-fi.com"),
            ("https://discord.gg/abc", "Discord"),
            ("not a link", "not a web address"),
        ];
        foreach (var (address, site) in cases)
            if (SiteOf(address) != site)
                throw new InvalidOperationException($"A download link must name its site: {site}.");

        var page = Read("""
            { "mod": { "id": 7, "links": {
                "https://payhip.com/x": { "link": "https://payhip.com/x", "order": 1, "primary_download": false, "upload_id": null },
                "https://mega.nz/folder/a#b": { "link": "https://mega.nz/folder/a#b", "order": 0, "primary_download": true, "upload_id": null },
                "u": { "link": "https://www.xivmodarchive.com/private/1/2/mod.RAR", "order": 2, "primary_download": false, "upload_id": 55 } } },
              "similar_mods": [ { "id": "8", "downloads": 0 }, { "id": "9", "downloads": 12 }, { "id": "../x", "downloads": 0 } ] }
            """);
        if (page.Primary != "Mega folder" || !page.Sites.SequenceEqual(["payhip.com", "Mega folder", "XIV Mod Archive upload (.rar)"])
            || !page.SimilarWithoutDownloads.SequenceEqual(["8"]))
            throw new InvalidOperationException("A mod page must give its primary download's site, every link's site and its similar mods without downloads.");
        if (Read("""{ "mod": { "links": {} } }""").Primary != "no link")
            throw new InvalidOperationException("A mod page without links must say so.");
    }
#endif
}
