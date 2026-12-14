namespace Sorcha;

internal enum SharedModRoute
{
    // Already in the player's library (Key: its mod directory).
    Installed,
    // One XIV Mod Archive mod page (Key: the mod id), installed like a card's click.
    Xma,
    // Known page for a package name (Key: XMA id or canonical public post). Both require the package's own name.
    XmaHint,
    Patreon,
    // One Heliosphere mod page (Key: the page address), built like a recolor's original.
    Heliosphere,
    // No page Sorcha downloads from (Reason says where its page is): looked up on XIV Mod Archive by its name (Key),
    // XmaSearch.IdForName.
    XmaByName,
    // No page Sorcha downloads from and a name with nothing to search for (Reason says where its page is).
    Unavailable,
}

// One mod of a shared look and how this player gets it.
internal sealed record SharedModStep(SharedMod Mod, SharedModRoute Route, string Key, string Reason)
{
    public string? Variant { get; } = Route switch
    {
        SharedModRoute.Heliosphere => HeliosphereLink.SharedVariant(Mod.Name),
        SharedModRoute.XmaHint or SharedModRoute.Patreon => Mod.Name.Trim(),
        _ => null,
    };
    public (SharedModRoute Route, string Key, string? Variant) Identity => (Route, Key, Variant);

    // A hint, a bundle or a different public label identifies a page only. Its package must pass
    // the name check before either reusing a local copy or asking Penumbra to install it.
    public string? RequiredNameFor(OnlineMod page) => Route switch
    {
        SharedModRoute.Patreon or SharedModRoute.XmaHint => Mod.Name.Trim(),
        SharedModRoute.XmaByName when SharedBundle.HasRaceVersion(Key) || SharedModMatch.IsHairAlias(page, Key)
            || !SharedModMatch.Confirmed(page, Key) => Key,
        _ => null,
    };
}

// What getting a shared look's mods takes on this PC (SorchaWindow.SharedDownloads.cs): each mod is installed already
// (same name, or the same XIV Mod Archive page as an installed mod's meta.json), downloadable from its own page, else
// identified by SharedPages or looked up on XIV Mod Archive by name. Only XMA and Heliosphere mod links
// are accepted from the sender's untrusted Website. A page is downloaded once per variant.
internal sealed record SharedLookPlan(SharedModStep[] Steps)
{
    public const string NoPage = "No page";
    public const string CreatorPage = "XIV Mod Archive creator page";
    public const string OtherSite = "Another site";

    // Own pages first, then name searches, which may find nothing.
    public SharedModStep[] Downloads { get; } = Steps.Where(step => step.Route is SharedModRoute.Xma or SharedModRoute.XmaHint
            or SharedModRoute.Patreon or SharedModRoute.Heliosphere or SharedModRoute.XmaByName)
        .DistinctBy(step => step.Identity).OrderBy(step => step.Route == SharedModRoute.XmaByName).ToArray();

    public int ByName { get; } = Steps.Where(step => step.Route == SharedModRoute.XmaByName).DistinctBy(step => step.Key).Count();

    public int Installed { get; } = Steps.Count(step => step.Route == SharedModRoute.Installed);

    public int Unavailable { get; } = Steps.Count(step => step.Route == SharedModRoute.Unavailable);

    public static SharedLookPlan For(SharedLook look, IEnumerable<ModChoice> installed,
        IReadOnlyDictionary<(SharedModRoute Route, string Key, string? Variant), (string Directory, string Name)>? received = null)
    {
        var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var byXma = new Dictionary<string, string>(StringComparer.Ordinal);
        var untagged = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var defaults = new Dictionary<HeliosphereLink, ModChoice?>();
        foreach (var item in installed)
        {
            byName.TryAdd(item.Name.Trim(), item.Directory);
            if (item.XmaId.Length > 0)
                byXma.TryAdd(item.XmaId, item.Directory);
            if (item.Heliosphere is { } page && !defaults.TryAdd(page, item))
                defaults[page] = null;

            // An imported package can omit the sender's creator prefix. A second package with that
            // base name or a different prefix makes the name alone insufficient.
            var bare = ModCatalog.WithoutCreatorTags(item.Name).Trim();
            if (!untagged.TryAdd(bare, bare == item.Name.Trim() ? item.Directory : null))
                untagged[bare] = null;
        }
        var steps = new List<SharedModStep>(look.Mods.Length);
        foreach (var mod in look.Mods)
        {
            var website = mod.Website.Trim();
            var xmaId = XmaSearch.ModIdOf(website);
            if (byName.TryGetValue(mod.Name.Trim(), out var directory) || xmaId.Length > 0 && byXma.TryGetValue(xmaId, out directory))
                steps.Add(new SharedModStep(mod, SharedModRoute.Installed, directory, string.Empty));
            else if (xmaId.Length > 0)
                Download(SharedModRoute.Xma, xmaId);
            else if (HeliosphereLink.Parse(WithHttps(website)) is { } link)
            {
                // The Heliosphere plugin adds " (Default)" to the website builder's package name.
                // Other variants on the same page must not count as that package.
                if (defaults.GetValueOrDefault(link) is { } item
                    && string.Equals(mod.Name.Trim(), $"{item.Name.Trim()} (Default)", StringComparison.OrdinalIgnoreCase))
                    steps.Add(new SharedModStep(mod, SharedModRoute.Installed, item.Directory, string.Empty));
                else
                    Download(SharedModRoute.Heliosphere, link.PageUrl);
            }
            else if (ModCatalog.WithoutCreatorTags(mod.Name).Trim() is { Length: > 0 } bare && untagged.GetValueOrDefault(bare) is { } match)
                steps.Add(new SharedModStep(mod, SharedModRoute.Installed, match, string.Empty));
            else if (SharedPages.CreatorPost(website, mod.Name) is { } post)
                Download(SharedModRoute.Patreon, post.Address);
            else if (SharedPages.XmaId(mod.Name) is { } id)
                Download(SharedModRoute.XmaHint, id);
            else if (XmaSearch.TitleKey(mod.Name).Length > 0)
                Download(SharedModRoute.XmaByName, mod.Name.Trim(), ReasonFor(website));
            else
                steps.Add(new SharedModStep(mod, SharedModRoute.Unavailable, string.Empty, ReasonFor(website)));

            // A package can have a different name and no matching page. Keep the queue's exact match across
            // library reloads, only while that name still identifies the same directory.
            void Download(SharedModRoute route, string key, string reason = "")
            {
                var step = new SharedModStep(mod, route, key, reason);
                if (received is not null && received.TryGetValue(step.Identity, out var package)
                    && byName.TryGetValue(package.Name.Trim(), out var current) && current == package.Directory)
                    steps.Add(new SharedModStep(mod, SharedModRoute.Installed, current, string.Empty));
                else
                    steps.Add(step);
            }
        }
        return new SharedLookPlan([.. steps]);
    }

    // Creators write pages with or without https://.
    private static string WithHttps(string website)
        => website.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? website
            : website.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? $"https://{website["http://".Length..]}"
            : $"https://{website}";

    // A short, fixed name for where an out-of-reach mod's page is, never the untrusted address itself.
    private static string ReasonFor(string website)
    {
        if (website.Length == 0)
            return NoPage;
        if (!Uri.TryCreate(WithHttps(website), UriKind.Absolute, out var uri))
            return OtherSite;
        var host = uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host;
        return host.ToLowerInvariant() switch
        {
            "xivmodarchive.com" => CreatorPage,
            "ko-fi.com" => "Ko-fi",
            "patreon.com" => "Patreon",
            "discord.gg" or "discord.com" => "Discord",
            _ => OtherSite,
        };
    }

#if DEBUG
    internal static void SelfCheck()
    {
        static SharedMod Mod(string name, string website) => new(name, website, []);
        static ModChoice Local(string directory, string name, string id) => new(directory, name, ModCategory.Other, [], [], null, null, [], id);
        var look = new SharedLook(SharedLook.CurrentVersion,
        [
            Mod("Bibo+", "https://www.xivmodarchive.com/modid/1"),
            Mod(" bibo+ ", string.Empty),
            Mod("Renamed jacket", "xivmodarchive.com/modid/2/"),
            Mod("Boots", "https://www.xivmodarchive.com/modid/3"),
            Mod("Boots, other version", "https://www.xivmodarchive.com/modid/3?tab=files"),
            Mod("Hair", "heliosphere.app/mod/m56exewres66v770qpdq1ywm2w"),
            Mod("Skin", "https://ko-fi.com/someone"),
            Mod("Eyes", "https://www.xivmodarchive.com/user/5"),
            Mod("Nails", string.Empty),
            Mod("Lips", "https://xivmodarchive.com.evil.example/modid/4"),
            Mod("Ears", "https://www.patreon.com/posts/1"),
            Mod(" Nails ", "https://ko-fi.com/other"),
            Mod("[***]", string.Empty),
        ]);
        var plan = For(look, [Local("bibo dir", "Bibo+", string.Empty), Local("jacket dir", "Jacket", "2")]);
        var routes = plan.Steps.Select(step => step.Route).ToArray();
        if (!routes.SequenceEqual([SharedModRoute.Installed, SharedModRoute.Installed, SharedModRoute.Installed, SharedModRoute.Xma, SharedModRoute.Xma,
                SharedModRoute.Heliosphere, SharedModRoute.XmaByName, SharedModRoute.XmaByName, SharedModRoute.XmaByName, SharedModRoute.XmaByName,
                SharedModRoute.XmaByName, SharedModRoute.XmaByName, SharedModRoute.Unavailable])
            || plan.Steps[0].Key != "bibo dir" || plan.Steps[2].Key != "jacket dir" || plan.Steps[3].Key != "3"
            || plan.Steps[5].Key != "https://heliosphere.app/mod/m56exewres66v770qpdq1ywm2w" || plan.Steps[11].Key != "Nails"
            || plan.Downloads.Length != 7 || plan.Downloads[2].Route != SharedModRoute.XmaByName || plan.ByName != 5 || plan.Installed != 3 || plan.Unavailable != 1)
            throw new InvalidOperationException("A shared look's mods must be matched by name or XMA page, downloaded once per page or name, and searched by name without a page.");
        // A name search can find a mod installed under a different name. Its page is absent from the share.
        var nails = new SharedLook(SharedLook.CurrentVersion, [look.Mods[8], look.Mods[11]]);
        var received = new Dictionary<(SharedModRoute, string, string?), (string, string)> { [(SharedModRoute.XmaByName, "Nails", null)] = ("hands", "Manicure") };
        var after = For(nails, [Local("hands", "Manicure", "8")], received);
        if (after.Installed != 2 || after.Steps.Any(step => step.Key != "hands") || after.Downloads.Length != 0
            || For(nails, [Local("hands", "Another mod", "9")], received).Installed != 0 || For(nails, [], received).Installed != 0)
            throw new InvalidOperationException("A completed download must match its installed package only while that package remains in the library.");

        var link = HeliosphereLink.Parse(plan.Downloads[1].Key)!;
        var renamed = new SharedLook(SharedLook.CurrentVersion, [Mod("[studio] Ribbon", ""), Mod("[HS] Notes (Default)", link.PageUrl)]);
        var ribbon = Local("r", "Ribbon", "");
        var notes = Local("n", "[HS] Notes", "") with { Heliosphere = link };
        if (For(renamed, [ribbon, notes]).Installed != 2
            || For(renamed, [ribbon, ribbon with { Name = "[other] Ribbon" }, notes with { Heliosphere = null }]).Installed != 0
            || For(renamed, [ribbon with { Name = "[other] Ribbon" }, notes with { Name = "[HS] Notes (Extra)" }]).Installed != 0)
            throw new InvalidOperationException("Reopening must recognize unambiguous imports without substituting another creator or variant.");

        var variants = new SharedLook(SharedLook.CurrentVersion, [Mod("[HS] Set (Base)", link.PageUrl), Mod("[HS] Set (Extra)", link.PageUrl)]);
        var both = For(variants, []).Downloads;
        if (both is not [{ Variant: "Base" }, { Variant: "Extra" }])
            throw new InvalidOperationException("Two shared variants of one Heliosphere mod need separate downloads.");
        received[both[0].Identity] = (ribbon.Directory, ribbon.Name);
        if (For(variants, [ribbon], received).Downloads is not [{ Variant: "Extra" }])
            throw new InvalidOperationException("Receiving one variant must leave the other one missing.");

        if (!plan.Steps.Where(step => step.Route == SharedModRoute.XmaByName).Select(step => step.Reason)
                .SequenceEqual(["Ko-fi", CreatorPage, NoPage, OtherSite, "Patreon", "Ko-fi"])
            || plan.Steps[^1] is not { Route: SharedModRoute.Unavailable, Reason: NoPage })
            throw new InvalidOperationException("Shared mods without a page must be counted under fixed reasons, never their addresses.");
    }
#endif
}
