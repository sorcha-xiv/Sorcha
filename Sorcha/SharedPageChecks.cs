#if DEBUG
using System.IO.Compression;
using System.Text.Json;

namespace Sorcha;

internal static class SharedPageChecks
{
    public static void SelfCheck()
    {
        const string playlist = "Luna Vibes CunderThut & Kato's EDM Playlist Edit 1.3.1";
        const string heels = "Snezhnaya Lace Heels";
        const string creator = "https://catcraftxiv.github.io/";
        var look = new SharedLook(SharedLook.CurrentVersion,
        [
            new(playlist, "", []),
            new(heels, creator, []),
            new("Squeeky Playdead", "", []),
            new("[LStudio] Jiggle Physics", "", []),
            new("[ninka] - basic ver. 2 (viera)", "", new() { ["face"] = ["1 - right ring slot"] }),
            new("[sily] ★ Slumber Slippers", "", []),
            new("[W] Dream (Hair Mod) [DT]", "", []),
            new("[yllisne] Expressive Buns [revived!]", "", []),
        ]);
        var plan = SharedLookPlan.For(look, []);
        if (plan.ByName != 2 || plan.Downloads.Length != 8 || plan.Steps is not
            [
            { Route: SharedModRoute.XmaHint, Key: "123807" },
            { Route: SharedModRoute.Patreon, Key: "https://www.patreon.com/posts/156596062" },
            { Route: SharedModRoute.XmaHint, Key: "122967" },
            { Route: SharedModRoute.XmaHint, Key: "171576" },
            { Route: SharedModRoute.XmaByName },
            { Route: SharedModRoute.XmaHint, Key: "143479" },
            { Route: SharedModRoute.XmaHint, Key: "163663" },
            { Route: SharedModRoute.XmaByName },
            ] || plan.Downloads.Any(step => step.Key == "95338"))
            throw new InvalidOperationException("Known public pages must avoid a search without substituting WiggleEars for Expressive Buns.");

        if (SharedModMatch.SearchText(playlist) != "Luna Vibes EDM Edit"
            || XmaSearch.SharedQuery("Ribbon A & B's Jazz Playlist Edit 2.5", false).Text != "Ribbon Jazz Edit"
            || XmaSearch.SharedQuery("[W] Dream (Hair Mod) [DT]", true) is not { Types: [4], Text: "Dream", Nsfw: true, Sort: "rank" }
            || XmaSearch.SharedQuery("Dream", false).Types.Length <= 1)
            throw new InvalidOperationException("A playlist query keeps the genre. A hair package narrows the search without changing account visibility.");

        if (SharedPages.AccessProblem("143479", XmaSignIn.SignedOut) is null || SharedPages.AccessProblem("143479", XmaSignIn.NsfwOff) is not null
            || SharedPages.AccessProblem("171576", XmaSignIn.NsfwOff) is null || SharedPages.AccessProblem("171576", XmaSignIn.SignedIn) is not null
            || SharedPages.XmaId("[other] Dream (Hair Mod) [DT]") is not null)
            throw new InvalidOperationException("A known page must respect creator tags and the signed-in account's visibility.");

        var direct = look.Mods[0] with { Website = "https://www.xivmodarchive.com/modid/42" };
        var local = new ModChoice("other", "Different version", ModCategory.Other, [], [], null, null, [], "123807");
        var repeated = new SharedLook(SharedLook.CurrentVersion, [direct, look.Mods[0], look.Mods[0], look.Mods[1], look.Mods[1]]);
        if (SharedLookPlan.For(repeated, [local]).Downloads is not
            [{ Route: SharedModRoute.Xma, Key: "42" }, { Route: SharedModRoute.XmaHint }, { Route: SharedModRoute.Patreon }])
            throw new InvalidOperationException("Direct links take precedence and another package from a suggested page cannot claim a shared download.");

        var post = SharedPages.CreatorPost(creator, heels)!;
        var pick = new LinkedPick(heels + ".pmp", 123, post.WithMedia("11").Address, false);
        if (SharedPages.CreatorPost(creator + "other", heels) is not null || SharedPages.CreatorPost(creator, heels + " port") is not null
            || SharedPages.CreatorPost("https://catcraftxiv.github.io.example/", heels) is not null
            || SharedPages.PostMod(post, heels, pick) is not { Id: "patreon-156596062-11", FileSite: PatreonLink.Name } package
            || !package.Source.OwnsPackage(package.File.Url) || !OnlineCatalog.IsBareFileName(package.File.Name)
            || SharedPages.PostMod(post, heels, pick with { Url = post.WithMedia("12").Address })?.Id == package.Id
            || SharedPages.PostMod(post, heels, pick with { Url = new PatreonLink("1", "11").Address }) is not null
            || SharedPages.PostMod(post, heels, pick with { Url = "https://example.com/file.pmp" }) is not null
            || SharedPages.PostMod(post, heels, pick with { Bytes = 0 }) is not null
            || SharedPages.PostMod(post, heels, pick with { Bytes = ModPackage.MaxPackageBytes + 1 }) is not null
            || SharedPages.PostMod(post, heels, pick with { Name = "../" + pick.Name }) is not null
            || SharedPages.PostMod(post, heels, pick with { IsBundle = true }) is not null || SharedPages.PostMod(post, heels, null) is not null)
            throw new InvalidOperationException("Only the mapped post's matching public attachment has a usable cache entry.");

        foreach (var step in plan.Steps)
        {
            var page = package with { Name = step.Mod.Name };
            if (step.Route is SharedModRoute.XmaHint or SharedModRoute.Patreon && step.RequiredNameFor(page) != step.Mod.Name)
                throw new InvalidOperationException("A matching public title must not skip package verification for known links.");
        }
        var ears = plan.Steps[7].RequiredNameFor(package with { Id = "95338", Name = "WiggleEars" });
        if (SharedModMatch.AcceptsPackage(ears, "[yllisne] WiggleEars"))
            throw new InvalidOperationException("A different mod by the same creator cannot replace a missing shared package.");

        var piercing = look.Mods[4];
        var (items, _, _) = XmaSearch.ReadSearch("""
            { "searchResults": [
                { "id": "137764", "type": 1, "name": "basic piercings - sculpt bundle", "author": { "display_name": "ninka" } },
                { "id": "137759", "type": 1, "name": "basic piercings - vanilla bundle", "author": { "display_name": "ninka" } }
            ] }
            """);
        var sculpt = items[0].Mod;
        var vanilla = items[1].Mod;
        var numbered = SharedBundle.NumberedFace(piercing);
        if (plan.Steps[4].RequiredNameFor(vanilla) != piercing.Name || !numbered
            || SharedBundle.NumberedFace(piercing with { Options = new() { ["face"] = ["Aerin"] } })
            || SharedModMatch.Candidate([sculpt, vanilla], piercing.Name, true, numbered).Id != vanilla.Id
            || SharedModMatch.Candidate([vanilla, sculpt], piercing.Name, true, numbered).Id != vanilla.Id
            || SharedModMatch.Candidate([vanilla, sculpt], piercing.Name, true).Id is not null
            || SharedModMatch.Candidate([sculpt], piercing.Name, true, numbered).Id is not null
            || SharedModMatch.Candidate([vanilla with { Author = "Other" }], piercing.Name, true, numbered).Id is not null
            || !SharedModMatch.Candidate([vanilla, vanilla with { Id = "1" }], piercing.Name, true, numbered).Ambiguous)
            throw new InvalidOperationException("A numbered face may select only the same creator's unique vanilla bundle.");

        if (FindVersion(piercing.Name, "Other", piercing.Name) != 1 || FindVersion(piercing.Name, piercing.Name, piercing.Name) != -1
            || FindVersion(piercing.Name, "Other", "Also other") != -1 || SharedModMatch.AcceptsPackage(piercing.Name, "basic piercings"))
            throw new InvalidOperationException("Only a unique inner package name may resolve unrelated bundle filenames.");
    }

    private static int FindVersion(string requested, params string[] versions)
    {
        using var bundle = new MemoryStream();
        using (var zip = new ZipArchive(bundle, ZipArchiveMode.Create, leaveOpen: true))
        {
            for (var i = 0; i < versions.Length; i++)
            {
                using var inner = new MemoryStream();
                using (var pack = new ZipArchive(inner, ZipArchiveMode.Create, leaveOpen: true))
                {
                    using var metadata = pack.CreateEntry("meta.json").Open();
                    JsonSerializer.Serialize(metadata, new { Name = versions[i] });
                }
                using var entry = zip.CreateEntry($"{i}/rings.pmp").Open();
                inner.WriteTo(entry);
            }
        }
        bundle.Position = 0;
        var report = ModPackage.Inspect(bundle, "bundle.zip");
        bundle.Position = 0;
        return SharedBundle.ByMetadata(bundle, report.Variants, requested, CancellationToken.None);
    }
}
#endif
