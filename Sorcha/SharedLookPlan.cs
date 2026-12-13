namespace Sorcha;

internal enum SharedModRoute
{
    // Already in the player's library (Key: its mod directory).
    Installed,
    // One XIV Mod Archive mod page (Key: the mod id), installed like a card's click.
    Xma,
    // One Heliosphere mod page (Key: the page address), built like a recolor's original.
    Heliosphere,
    // No page Sorcha downloads from (Reason says where its page is): looked up on XIV Mod Archive by its name (Key),
    // XmaSearch.IdForName.
    XmaByName,
    // No page Sorcha downloads from and a name with nothing to search for (Reason says where its page is).
    Unavailable,
}

// One mod of a shared look and how this player gets it.
internal sealed record SharedModStep(SharedMod Mod, SharedModRoute Route, string Key, string Reason);

// What getting a shared look's mods takes on this PC (SorchaWindow.SharedDownloads.cs): each mod is installed already
// (same name, or the same XIV Mod Archive page as an installed mod's meta.json), downloadable from its own page, else
// looked up on XIV Mod Archive by name. A mod's page is the sender's meta.json Website, untrusted: only an address
// XmaSearch.ModIdOf or HeliosphereLink.Parse accepts leads anywhere. Two shared mods with one page or name download once.
internal sealed record SharedLookPlan(SharedModStep[] Steps)
{
    public const string NoPage = "No page";
    public const string CreatorPage = "XIV Mod Archive creator page";
    public const string OtherSite = "Another site";

    // Own pages first, then name searches, which may find nothing.
    public SharedModStep[] Downloads { get; } = Steps.Where(step => step.Route is SharedModRoute.Xma or SharedModRoute.Heliosphere or SharedModRoute.XmaByName)
        .DistinctBy(step => (step.Route, step.Key)).OrderBy(step => step.Route == SharedModRoute.XmaByName).ToArray();

    public int ByName { get; } = Steps.Where(step => step.Route == SharedModRoute.XmaByName).DistinctBy(step => step.Key).Count();

    public int Installed { get; } = Steps.Count(step => step.Route == SharedModRoute.Installed);

    public int Unavailable { get; } = Steps.Count(step => step.Route == SharedModRoute.Unavailable);

    // installed: the player's mods as (directory, name, XmaId from its meta.json, else empty).
    public static SharedLookPlan For(SharedLook look, IEnumerable<(string Directory, string Name, string XmaId)> installed,
        IReadOnlyDictionary<(SharedModRoute Route, string Key), (string Directory, string Name)>? received = null)
    {
        var byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var byXma = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (directory, name, xmaId) in installed)
        {
            byName.TryAdd(name.Trim(), directory);
            if (xmaId.Length > 0)
                byXma.TryAdd(xmaId, directory);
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
                Download(SharedModRoute.Heliosphere, link.PageUrl);
            else if (XmaSearch.TitleKey(mod.Name).Length > 0)
                Download(SharedModRoute.XmaByName, mod.Name.Trim(), ReasonFor(website));
            else
                steps.Add(new SharedModStep(mod, SharedModRoute.Unavailable, string.Empty, ReasonFor(website)));

            // A package can have a different name and no matching page. Keep the queue's exact match across
            // library reloads, only while that name still identifies the same directory.
            void Download(SharedModRoute route, string key, string reason = "")
            {
                if (received is not null && received.TryGetValue((route, key), out var package)
                    && byName.TryGetValue(package.Name.Trim(), out var current) && current == package.Directory)
                    steps.Add(new SharedModStep(mod, SharedModRoute.Installed, current, string.Empty));
                else
                    steps.Add(new SharedModStep(mod, route, key, reason));
            }
        }
        return new SharedLookPlan([.. steps]);
    }

    // The mods of a route without a page Sorcha downloads from, counted by reason, most first ("24 Ko-fi").
    public IEnumerable<(string Reason, int Count)> ByReason(SharedModRoute route)
        => Steps.Where(step => step.Route == route).GroupBy(step => step.Reason)
            .Select(group => (group.Key, group.Count())).OrderByDescending(group => group.Item2).ThenBy(group => group.Key, StringComparer.Ordinal);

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
        var plan = For(look, [("bibo dir", "Bibo+", string.Empty), ("jacket dir", "Jacket", "2")]);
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
        var received = new Dictionary<(SharedModRoute, string), (string, string)> { [(SharedModRoute.XmaByName, "Nails")] = ("hands", "Manicure") };
        var after = For(nails, [("hands", "Manicure", "8")], received);
        if (after.Installed != 2 || after.Steps.Any(step => step.Key != "hands") || after.Downloads.Length != 0
            || For(nails, [("hands", "Another mod", "9")], received).Installed != 0 || For(nails, [], received).Installed != 0)
            throw new InvalidOperationException("A completed download must match its installed package only while that package remains in the library.");

        // Ko-fi twice, the others once, then by reason.
        if (!plan.ByReason(SharedModRoute.XmaByName).SequenceEqual([("Ko-fi", 2), (OtherSite, 1), (NoPage, 1), ("Patreon", 1), (CreatorPage, 1)])
            || !plan.ByReason(SharedModRoute.Unavailable).SequenceEqual([(NoPage, 1)]))
            throw new InvalidOperationException("Shared mods without a page must be counted under fixed reasons, never their addresses.");
    }
#endif
}
