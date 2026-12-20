namespace Sorcha;

// A site Sorcha lists mods from. Every listing names its source by Key, and each listed page must be an https address
// on the source's own host, so a listing can only send the player's browser to that site. DownloadHost is where Sorcha
// itself may download a listed picture, and a package unless PackageHost names another host (empty: Sorcha downloads
// nothing from this source); OnlineWeb and XmaBrowser refuse any other address. LinksElsewhere: a listed package may
// also be a Heliosphere mod page, which Sorcha builds the package from (HeliosphereLink), a Mega file or folder link,
// which Sorcha downloads and decrypts (MegaLink, MegaClient), a Google Drive file or folder link (DriveLink,
// DriveClient), or a Patreon post whose attachments a visitor may download (PatreonLink, PatreonClient).
internal sealed record ModSource(string Key, string Name, string Host, string DownloadHost = "", string PackageHost = "", bool LinksElsewhere = false)
{
    public bool OwnsPage(string url) => IsOn(url, Host);

    public bool OwnsDownload(string url) => DownloadHost.Length > 0 && IsOn(url, DownloadHost);

    public bool OwnsPackage(string url)
        => (PackageHost.Length > 0 ? IsOn(url, PackageHost) : OwnsDownload(url)) || LinksElsewhere && IsLinkElsewhere(url);

    // A Heliosphere mod page or a Mega, Google Drive or Patreon link: a package Sorcha gets through that host's own client
    // (XmaClient.DownloadAsync), whichever site listed it.
    public static bool IsLinkElsewhere(string url)
        => HeliosphereLink.Parse(url) is not null || MegaLink.Parse(url) is not null || DriveLink.Parse(url) is not null
            || PatreonLink.Parse(url) is not null;

    // The one address rule: https on the default port, no user info, exactly this host.
    public static bool IsHttpsOn(Uri uri, string host)
        => uri.IsAbsoluteUri
            && uri.Scheme == Uri.UriSchemeHttps
            && uri.IsDefaultPort
            && uri.UserInfo.Length == 0
            && string.Equals(uri.Host, host, StringComparison.OrdinalIgnoreCase);

    private static bool IsOn(string url, string host)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri) && IsHttpsOn(uri, host);
}

// The sites Sorcha lists mods from. Every site goes through the same path: a listing of OnlineMod records
// (OnlineCatalog), then a package file that ModPackage checks and Penumbra installs (OnlineLibrary, Tryouts). A new
// site is one entry here plus whatever produces its listing. Only one-click mods are listed: Nexus Mods is out because
// a free account downloads only through the website's button, unvaulted.lol because it archives paid or taken-down
// mods. Heliosphere, Mega, Google Drive and Patreon are no listings of their own: an XMA mod whose page links to one is
// listed with XMA's, and Sorcha builds its package from Heliosphere (HeliosphereLink) or downloads it from Mega
// (MegaLink), Drive (DriveLink) or a Patreon post (PatreonLink). Heliosphere's terms ask unofficial clients for a
// written exception, MEGA's ask for a registered, approved app, Drive's download host's robots.txt disallows every
// agent, and Patreon asks to be asked before any scraping; Sorcha uses the public endpoints each site's web client
// uses, and a source is removed if its site objects. XIV Mod Archive's mods are shown a ?json=true search page at a time
// as the player browses (XmaSearch); its packages download from its own pages (through XmaClient) and its pictures from
// its picture server. Glamour Dresser's API cannot filter and few of its mods are one click, so players never read it:
// they download one published index of its one-click mods (GlamourDresserIndex, GlamourDresserMods), and its pictures
// and hosted packages from its download server; its Mega, Drive and Patreon links are read like XMA's.
internal static class ModSources
{
    public static readonly ModSource XivModArchive = new("xma", "XIV Mod Archive", "www.xivmodarchive.com", "static.xivmodarchive.com", "www.xivmodarchive.com",
        LinksElsewhere: true);

    public static readonly ModSource GlamourDresser = new("gd", "Glamour Dresser", "www.glamourdresser.com", "armoire.glamourdresser.com",
        LinksElsewhere: true);

    public static readonly IReadOnlyList<ModSource> All = [XivModArchive, GlamourDresser];

    public static ModSource? Find(string key) => All.FirstOrDefault(source => source.Key == key);

#if DEBUG
    public static void SelfCheck()
    {
        if (All.Select(source => source.Key).Distinct().Count() != All.Count || Find("xma") != XivModArchive || Find("XMA") is not null
            || Find("heliosphere") is not null || Find("gd") != GlamourDresser)
            throw new InvalidOperationException("Mod sources must be found by their exact, unique key.");
        if (!GlamourDresser.OwnsPage("https://www.glamourdresser.com/mods/scruffy-estinien")
            || !GlamourDresser.OwnsPackage("https://armoire.glamourdresser.com/2026/12/Scruffy-Estinien.pmp")
            || !GlamourDresser.OwnsDownload("https://armoire.glamourdresser.com/2026/12/a.png")
            || GlamourDresser.OwnsPackage("https://www.glamourdresser.com/wp-json/wp/v2/mods")
            || GlamourDresser.OwnsPackage("https://ko-fi.com/s/5ae01a12bc")
            || GlamourDresser.OwnsPackage("https://www.xivmodarchive.com/modid/1/files/a.pmp")
            || !GlamourDresser.OwnsPackage("https://www.patreon.com/LuxMods/posts/blue-project-tre-178769164"))
            throw new InvalidOperationException("Glamour Dresser's packages must be on its download server or behind a link Sorcha reads.");
        if (!XivModArchive.OwnsPage("https://www.xivmodarchive.com/modid/1")
            || !XivModArchive.OwnsPage("https://WWW.XIVMODARCHIVE.COM/modid/1")
            || XivModArchive.OwnsPage("http://www.xivmodarchive.com/modid/1")
            || XivModArchive.OwnsPage("https://www.xivmodarchive.com.evil.example/modid/1")
            || XivModArchive.OwnsPage("https://user@www.xivmodarchive.com/modid/1")
            || XivModArchive.OwnsPage("https://www.xivmodarchive.com:8443/modid/1")
            || XivModArchive.OwnsPage("https://www.nexusmods.com/finalfantasy14/mods/1")
            || XivModArchive.OwnsPage("modid/1"))
            throw new InvalidOperationException("A source must own only https pages on its own host.");
        if (XivModArchive.OwnsDownload("https://www.xivmodarchive.com/private/1.pmp")
            || !XivModArchive.OwnsPackage("https://www.xivmodarchive.com/modid/1/files/a.pmp")
            || XivModArchive.OwnsPackage("https://static.xivmodarchive.com/a.pmp")
            || XivModArchive.OwnsPackage("http://www.xivmodarchive.com/modid/1/files/a.pmp")
            || !XivModArchive.OwnsDownload("https://static.xivmodarchive.com/mod-thumbnails/a.jpg")
            || XivModArchive.OwnsDownload("http://static.xivmodarchive.com/mod-thumbnails/a.jpg")
            || XivModArchive.OwnsDownload("https://static.xivmodarchive.com.evil.example/a.jpg")
            || XivModArchive.OwnsPage("https://static.xivmodarchive.com/mod-thumbnails/a.jpg"))
            throw new InvalidOperationException("A source must download only over https from its own download host.");
        if (!XivModArchive.OwnsPackage("https://heliosphere.app/mod/n8sqxvkt3s5t5evn9p74npvpp0")
            || XivModArchive.OwnsPackage("https://heliosphere.app/api/graphql") || XivModArchive.OwnsPackage("https://data.heliosphere.app/files/a")
            || XivModArchive.OwnsDownload("https://heliosphere.app/mod/n8sqxvkt3s5t5evn9p74npvpp0")
            || new ModSource("x", "X", "x.example", "x.example").OwnsPackage("https://heliosphere.app/mod/n8sqxvkt3s5t5evn9p74npvpp0"))
            throw new InvalidOperationException("Only a source that links to Heliosphere may name a Heliosphere mod page as its package.");
        if (!XivModArchive.OwnsPackage("https://mega.nz/folder/BbsXkRRD#_hsF-gsqWhDxhHloIlzCSA")
            || XivModArchive.OwnsPackage("https://mega.nz/folder/BbsXkRRD") || XivModArchive.OwnsDownload("https://mega.nz/folder/BbsXkRRD#_hsF-gsqWhDxhHloIlzCSA")
            || new ModSource("x", "X", "x.example", "x.example").OwnsPackage("https://mega.nz/folder/BbsXkRRD#_hsF-gsqWhDxhHloIlzCSA"))
            throw new InvalidOperationException("Only a source that links elsewhere may name a Mega link as its package.");
        if (!XivModArchive.OwnsPackage("https://drive.google.com/drive/folders/1uZlSocvNOGbryPESvzeLlTmVtUL2XfYG")
            || XivModArchive.OwnsPackage("https://drive.google.com/drive/my-drive")
            || XivModArchive.OwnsDownload("https://drive.google.com/drive/folders/1uZlSocvNOGbryPESvzeLlTmVtUL2XfYG")
            || new ModSource("x", "X", "x.example", "x.example").OwnsPackage("https://drive.google.com/drive/folders/1uZlSocvNOGbryPESvzeLlTmVtUL2XfYG"))
            throw new InvalidOperationException("Only a source that links elsewhere may name a Google Drive link as its package.");
        if (!XivModArchive.OwnsPackage("https://www.patreon.com/posts/86856657#media-335842800")
            || XivModArchive.OwnsPackage("https://www.patreon.com/api/posts/86856657")
            || XivModArchive.OwnsDownload("https://www.patreon.com/posts/86856657")
            || new ModSource("x", "X", "x.example", "x.example").OwnsPackage("https://www.patreon.com/posts/86856657"))
            throw new InvalidOperationException("Only a source that links elsewhere may name a Patreon post as its package.");
    }
#endif
}
