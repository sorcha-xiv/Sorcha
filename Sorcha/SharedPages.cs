namespace Sorcha;

// Published pages for packages whose labels don't lead to a unique search result. A direct mod link from
// the share takes precedence. These hints only select a page to read, never a package to install by id.
internal static class SharedPages
{
    private const string Slippers = "143479";
    private const string Physics = "171576";

    public static string? XmaId(string name) => name.Trim() switch
    {
        "Luna Vibes CunderThut & Kato's EDM Playlist Edit 1.3.1" => "123807",
        "Squeeky Playdead" => "122967",
        "[LStudio] Jiggle Physics" => Physics,
        "[sily] ★ Slumber Slippers" => Slippers,
        "[W] Dream (Hair Mod) [DT]" => "163663",
        _ => null,
    };

    // A known restricted page can return a login screen instead of JSON. Don't let that stop the queue.
    public static string? AccessProblem(string id, XmaSignIn state) => id switch
    {
        Slippers when state is not (XmaSignIn.SignedIn or XmaSignIn.NsfwOff) => "Sign in to XIV Mod Archive to get Slumber Slippers.",
        Physics when state != XmaSignIn.SignedIn => XmaSearch.NsfwHidden,
        _ => null,
    };

    // A creator's homepage may name any number of mods. Only a known title at that exact homepage
    // identifies a public post. No request ever goes to a URL supplied by the sharing player.
    public static PatreonLink? CreatorPost(string website, string name)
        => website.Equals("https://catcraftxiv.github.io/", StringComparison.OrdinalIgnoreCase)
            && name.Trim().Equals("Snezhnaya Lace Heels", StringComparison.OrdinalIgnoreCase)
            ? new PatreonLink("156596062") : null;

    // Only the one matching public modpack is eligible. Both cache components come from checked numeric
    // ids, so replacing the attachment under the same name doesn't reuse an earlier download.
    public static OnlineMod? PostMod(PatreonLink post, string name, LinkedPick? pick)
    {
        if (pick is not { IsBundle: false, Bytes: > 0 and <= ModPackage.MaxPackageBytes } || !pick.Name.Equals(name + ".pmp", StringComparison.OrdinalIgnoreCase)
            || PatreonLink.Parse(pick.Url) is not { MediaId.Length: > 0 } file || file.PostId != post.PostId)
            return null;
        var id = $"patreon-{post.PostId}-{file.MediaId}";
        return new OnlineMod(ModSources.XivModArchive, id, post.Address, name, string.Empty, string.Empty, string.Empty, string.Empty,
            [], string.Empty, DateOnly.MinValue, ModCategory.None, new OnlineFile(id + ".pmp", pick.Bytes, string.Empty, file.Address));
    }
}
