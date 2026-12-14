using System.Globalization;
using System.Text.RegularExpressions;

namespace Sorcha;

// XMA searches page titles, while a share names the package in Penumbra. A shorter query can locate a
// differently titled page. A title or filename can confirm the match. Any other page is a download to check: it
// installs only when its package has the shared name. That name also picks its modpack in a download that holds several.
internal static partial class SharedModMatch
{
    public static string SearchText(string name)
    {
        var title = ModCatalog.WithoutCreatorTags(name).Trim();
        var text = Suffix().Replace(title, string.Empty).Trim();
        text = PlaylistCredits().Replace(text, " $1 Edit");
        // A creator can be part of the filename ("Maker - Silver Ribbon") but absent from the page title.
        var separator = text.IndexOf(" - ", StringComparison.Ordinal);
        if (separator > 0 && text[(separator + 3)..].Contains(' '))
            text = text[(separator + 3)..];
        var start = 0;
        while (start < text.Length && !char.IsLetterOrDigit(text[start]))
            start++;
        text = text[start..].TrimEnd('!', '.', ' ');
        return text.Count(char.IsLetterOrDigit) >= 5 ? text : title;
    }

    // Package labels often add slot tags, a category or a version. Keep them in the identity check.
    [GeneratedRegex(@"(?:\s*\[[^\[\]]+\](?:=.*)?|,\s*outfit|\s+(?:hair|\(hair mod\)|set!?|dawntrail|\(dt\)|\(low-res\)|v\d+|v?\d+(?:\.\d+)+)|\s+\|.*|\s+-\s+hair for .*)+$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Suffix();

    // Keep the genre that distinguishes a playlist edit from the original dance.
    [GeneratedRegex(@"\s+\S+ & \S+'s (\w+) Playlist Edit$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex PlaylistCredits();

    public static bool Confirmed(OnlineMod mod, string name)
        => XmaSearch.TitleKey(name) is { Length: > 0 } key && Matches(mod, name, key);

    // A creator's old race list and newer public title can describe the same hair. A one-letter
    // tag is useful only with both full labels and the same title, never as a general author match.
    public static bool IsHairAlias(OnlineMod mod, string name)
    {
        const string original = " - Hair for HAMVERL and Bunboys";
        const string published = " - Hair for all Ladies and Bunboys";
        if (mod.Parts != ModCategory.Hair || !name.EndsWith(original, StringComparison.OrdinalIgnoreCase)
            || !mod.Name.EndsWith(published, StringComparison.OrdinalIgnoreCase)
            || CreatorTag(name) is not { Length: > 0 } creator || CreatorTag(mod.Name) != creator)
            return false;
        var title = name.AsSpan(name.IndexOf(']') + 1)[..^original.Length].Trim();
        var page = mod.Name.AsSpan(mod.Name.IndexOf(']') + 1)[..^published.Length].Trim();
        return !title.IsEmpty && title.Equals(page, StringComparison.OrdinalIgnoreCase);
    }

    // Compared as displayed, so a decorated creator tag does not make two builds of a package different mods.
    public static bool AcceptsPackage(string? requiredName, string actualName)
        => requiredName is null
            || string.Equals(OnlineCatalog.DisplayText(requiredName), OnlineCatalog.DisplayText(actualName), StringComparison.OrdinalIgnoreCase);

    // The one version of a bundle named like the shared package, else -1. Letters and digits decide, since a file
    // name cannot hold every character of a package's name.
    public static int Version(IReadOnlyList<string> versionNames, string name)
    {
        var key = Letters(name);
        var found = -1;
        for (var index = 0; index < versionNames.Count && key.Length > 0; index++)
        {
            if (Letters(versionNames[index]) != key)
                continue;
            if (found >= 0)
                return -1;
            found = index;
        }
        return found;

        static string Letters(string text) => string.Concat(text.Where(char.IsLetterOrDigit)).ToLowerInvariant();
    }

    private static string CreatorTag(string name)
    {
        var end = name.IndexOf(']');
        return end > 1 && name.StartsWith('[') ? XmaSearch.TitleKey(name[1..end]) : string.Empty;
    }

    // What a page's title should hold: the search text without the body mod that names one version of a bundle.
    private static string Phrase(string name)
    {
        var text = SearchText(name);
        var separator = text.LastIndexOf(" - ", StringComparison.Ordinal);
        return separator > 0 && BodyMods.IsBodyModTitle(text[(separator + 3)..]) ? text[..separator].TrimEnd() : text;
    }

    // A page's title without its closing notes in brackets, such as "(Updated)" or the bodies it fits.
    private static string TitleOnly(string title)
    {
        var text = title.TrimEnd();
        while (text.Length > 0 && text[^1] is ')' or ']')
        {
            var open = text.LastIndexOf(text[^1] == ')' ? '(' : '[');
            if (open <= 0)
                break;
            text = text[..open].TrimEnd();
        }
        return text;
    }

    // Titles reorder a package's words and change their number, so words compare without case or a plural's ending.
    private static HashSet<string> Words(string text)
        => [.. string.Concat(text.Select(letter => char.IsLetterOrDigit(letter) ? char.ToLowerInvariant(letter) : ' '))
            .Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(word => word.Length > 3 ? word.TrimEnd('s') : word)];

    private static bool Matches(OnlineMod mod, string name, string key)
    {
        if (XmaSearch.TitleKey(mod.Name) == key)
        {
            var creator = CreatorTag(name);
            var pageCreator = CreatorTag(mod.Name);
            if (creator.Length == 0 || pageCreator.Length == 0 || creator == pageCreator)
                return true;
        }
        if (mod.File.IsPending)
            return false;
        var file = Path.GetFileNameWithoutExtension(mod.File.Name);
        if (string.Equals(file, name.Trim(), StringComparison.OrdinalIgnoreCase))
            return true;

        // Some creators append a build date to the file and a category to the page. Require both
        // names to agree, with only a real date allowed after the package name.
        return file.Length > 11 && file[^11] == ' ' && file[..^11].Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)
            && DateOnly.TryParseExact(file.AsSpan(file.Length - 10), "dd-MM-yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            && XmaSearch.TitleKey(mod.Name.Split(" // ", 2)[0]) == key;
    }

    // One page at most, the closest to the name: the same title, then the title under other labels, then a title that
    // holds the name or all its words, a matching creator first. Two equally close pages are not guessed between.
    public static (string? Id, bool Ambiguous) Candidate(IEnumerable<OnlineMod> mods, string name, bool allowRelated, bool numberedFace = false)
    {
        var key = XmaSearch.TitleKey(name);
        if (key.Length == 0)
            return default;
        string? exact = null;
        string? hairAlias = null;
        string? sameTitle = null;
        string? titleByCreator = null;
        string? related = null;
        string? byWords = null;
        var phrase = allowRelated ? Phrase(name) : string.Empty;
        var phraseKey = XmaSearch.TitleKey(phrase);
        var words = Words(phrase);
        var creator = allowRelated ? CreatorTag(name) : string.Empty;
        var vanilla = numberedFace && creator.Length > 1 ? SharedBundle.VanillaPrefix(phrase) : null;
        string? bundle = null;
        string? byCreator = null;
        string? onlyResult = null;
        foreach (var mod in mods)
        {
            if (!XmaSearch.IsXmaId(mod.Id))
                continue;
            if (allowRelated)
                onlyResult = Unique(onlyResult, mod.Id);
            if (Matches(mod, name, key))
            {
                if (exact is not null && exact != mod.Id)
                    return (null, true);
                exact = mod.Id;
            }
            else if (vanilla is not null)
            {
                if (mod.Name.StartsWith(vanilla, StringComparison.OrdinalIgnoreCase)
                    && mod.Name.EndsWith(" vanilla bundle", StringComparison.OrdinalIgnoreCase)
                    && XmaSearch.TitleKey(mod.Author) == creator)
                    bundle = Unique(bundle, mod.Id);
            }
            else if (IsHairAlias(mod, name))
                hairAlias = Unique(hairAlias, mod.Id);
            else if (phraseKey.Length > 0 && XmaSearch.TitleKey(TitleOnly(mod.Name)) == phraseKey)
            {
                sameTitle = Unique(sameTitle, mod.Id);
                // With the same title, even a one-letter tag tells the creator's page from another's.
                if (creator.Length > 0 && (CreatorTag(mod.Name) == creator || creator.Length > 1 && XmaSearch.TitleKey(mod.Author) == creator))
                    titleByCreator = Unique(titleByCreator, mod.Id);
            }
            else if (phrase.Length >= 5 && mod.Name.Contains(phrase, StringComparison.OrdinalIgnoreCase))
            {
                related = Unique(related, mod.Id);
                // A matching author tag can tell a port apart. This only selects the page to inspect.
                if (creator.Length > 1 && (CreatorTag(mod.Name) == creator || XmaSearch.TitleKey(mod.Author) == creator))
                    byCreator = Unique(byCreator, mod.Id);
            }
            else if (words.Count > 1 && words.IsSubsetOf(Words(mod.Name)))
                byWords = Unique(byWords, mod.Id);
        }
        // XMA also searches descriptions. A lone result may have expanded abbreviations in its title. Past an exact
        // match, the page still needs the original filename or the package's own name before installation.
        var id = exact ?? bundle ?? hairAlias ?? titleByCreator ?? byCreator ?? sameTitle ?? related ?? byWords;
        if (id is null && vanilla is null && onlyResult is { Length: > 0 })
            id = onlyResult;
        return id == string.Empty ? (null, true) : (id, false);

        static string Unique(string? previous, string id) => previous is null || previous == id ? id : string.Empty;
    }

#if DEBUG
    public static void SelfCheck()
    {
        static OnlineMod Page(string id, string name, string? file = null)
            => new(ModSources.XivModArchive, id, string.Empty, name, string.Empty, string.Empty, string.Empty, string.Empty, [], string.Empty,
                DateOnly.MinValue, ModCategory.Hair, file is null ? OnlineFile.Pending : new OnlineFile(file, 0, string.Empty));

        const string package = "[studio] Ribbon Dance Hair";
        var related = Page("1", "Ribbon Dance");
        var confirmed = Page("1", "Ribbon Dance", package + ".pmp");
        var other = Page("2", "Ribbon Dance - Port");
        if (SearchText(package) != "Ribbon Dance" || SearchText("Sit Down [Slot] [Maker]") != "Sit Down"
            || SearchText("★ Ribbon Dance v1.0") != "Ribbon Dance" || SearchText("Essentials | A+ & B+") != "Essentials"
            || SearchText("Maker - Basset Jewelry") != "Basset Jewelry" || SearchText("A Skill Pack[DT]=alias") != "A Skill Pack"
            || SearchText("Warrior VFX Dawntrail") != "Warrior VFX" || SearchText("Roadster, Outfit") != "Roadster"
            || SearchText("★ Silver Set!") != "Silver" || SearchText("Rue+") != "Rue+" || SearchText("Glitter (Hair Mod) [DT]") != "Glitter")
            throw new InvalidOperationException("A shared search must keep a useful title while removing package labels.");

        const string sharedHair = "[c] Ribbon - Hair for HAMVERL and Bunboys";
        var hair = Page("5", "[°c°] Ribbon - Hair for all Ladies and Bunboys");
        var accessory = Page("6", "Ribbon Trap - Accessory") with { Parts = ModCategory.Clothing };
        var port = Page("7", "[other] Ribbon for all Males");
        if (SearchText(sharedHair) != "Ribbon" || Candidate([accessory, port, hair], sharedHair, true).Id != hair.Id
            || Candidate([hair], sharedHair, false).Id != hair.Id || Candidate([hair, Page("9", sharedHair)], sharedHair, true).Id != "9"
            || !Candidate([hair, hair with { Id = "8" }], sharedHair, true).Ambiguous || Confirmed(hair, sharedHair)
            || IsHairAlias(hair with { Parts = ModCategory.Clothing }, sharedHair)
            || IsHairAlias(hair, sharedHair.Replace("[c]", "[d]")) || IsHairAlias(hair, sharedHair[4..])
            || IsHairAlias(hair, sharedHair.Replace("Ribbon", "Ribbon Port")) || IsHairAlias(hair, sharedHair.Replace("Bunboys", "Males")))
            throw new InvalidOperationException("A matching hair label may identify one page, but still needs package verification.");

        if (!AcceptsPackage(sharedHair, " " + sharedHair.ToUpperInvariant()) || !AcceptsPackage(null, "Other")
            || AcceptsPackage(sharedHair, hair.Name) || AcceptsPackage(sharedHair, sharedHair[4..])
            || AcceptsPackage(sharedHair, sharedHair + " (Port)") || AcceptsPackage(sharedHair, ""))
            throw new InvalidOperationException("Only the requested package's metadata can confirm a shared hair alias.");

        string[] versions = ["[°c°] Ribbon - Hair for HAMVERL and Bunboys", "[°c°] Ribbon - Hair for Hrothgals"];
        if (Version(versions, sharedHair) != 0 || Version(versions, "[°c°] Ribbon: Hair for Hrothgals") != 1 || Version(versions, hair.Name) != -1
            || Version([.. versions, sharedHair], sharedHair) != -1 || Version(versions, "[°]") != -1 || Version([], sharedHair) != -1
            || !AcceptsPackage(sharedHair, versions[0]) || AcceptsPackage(sharedHair, versions[1]))
            throw new InvalidOperationException("A shared look takes the one bundle version named like its package, else none.");

        var dated = Page("1", "Empress // Outfit", "Empress 13-11-2025.pmp");
        var original = related with { Author = "studio" };
        if (!Confirmed(dated, "Empress") || Confirmed(dated with { Name = "Other // Outfit" }, "Empress")
            || Confirmed(Page("1", dated.Name, "Empress 31-02-2025.pmp"), "Empress")
            || Candidate([other, original], package, true).Id != original.Id || Confirmed(original, package)
            || Candidate([original, other with { Author = "studio" }], package, true).Id != original.Id
            || !Candidate([other with { Author = "studio" }, Page("3", "Ribbon Dance - Remix") with { Author = "studio" }], package, true).Ambiguous)
            throw new InvalidOperationException("A creator tag can select a page to check, but cannot replace filename verification.");

        var reordered = Page("3", "Ribbon for Dancers");
        if (Candidate([reordered], package, true).Id != "3" || Confirmed(reordered, package)
            || Candidate([reordered, Page("4", "Dance")], package, true).Id is not null
            || Candidate([related, Page("4", "[studio] Ribbon Dance")], package, true).Id != "4")
            throw new InvalidOperationException("A lone search hit or a matching creator prefix can select one page for filename verification.");

        if (Candidate([related], package, false).Id is not null || Candidate([related], package, true).Id != "1"
            || Confirmed(related, package) || !Confirmed(confirmed, package) || Candidate([confirmed], package, false).Id != "1"
            || Confirmed(Page("1", "Ribbon Dance", "[other] Ribbon Dance Hair.pmp"), package)
            || Confirmed(Page("1", "[other] Ribbon Dance Hair"), package)
            || !Confirmed(Page("1", "[renamed] Ribbon Dance Hair", package + ".pmp"), package)
            || Candidate([related, other], package, true).Id != "1" || !Candidate([other, other with { Id = "3" }], package, true).Ambiguous
            || !Candidate([related, related with { Id = "3" }], "Ribbon Dance", false).Ambiguous
            || Candidate([related, related, other], "Ribbon Dance", true).Id != "1"
            || Candidate([Page("../1", package)], package, true).Id is not null
            || Candidate([Page("4", "Festival's Ribbon Dance")], "[studio] Ribbon Dance", true).Id != "4"
            || Candidate([Page("5", "★ Slippers")], "[brand] ★ Slippers", true).Id != "5")
            throw new InvalidOperationException("A shared lookup needs a unique title or a verified download name, even without a thumbnail.");

        const string bodyVersion = "[alee] TASTE - Rue+";
        var bundle = Page("10", "[DT] TASTE (Tre / Rue / YAB / LavaBod / Muse)", "[alee] TASTE.zip") with { Author = "alee" };
        var necks = Page("11", "Black Neck for Tattoos | ALL Fem", "JxT_BlackNecksFem.zip");
        var updated = Page("12", "Shooting Stars (Updated)");
        var dream = Page("13", "[W] Dream (Hair) [DT]");
        var studioPage = Page("14", "[L Studio] Jiggle Physics ♥");
        if (Candidate([Page("2", "Aftertaste Rue"), bundle], bodyVersion, true).Id != bundle.Id || Confirmed(bundle, bodyVersion)
            || Candidate([Page("2", "Black Neck for Tattoos | ALL Males"), necks], "[JxT] Black Necks For ALL Fems (dt)", true).Id != necks.Id
            || Candidate([updated, Page("2", "Shooting Stars Pose Pack"), Page("3", "Stars")], "Shooting Stars", true).Id != updated.Id
            || !Candidate([updated, Page("2", "Shooting Stars [DT]")], "Shooting Stars", true).Ambiguous
            || Candidate([Page("2", "Dream"), dream, Page("3", "Dreamcatcher")], "[W] Dream (Hair Mod) [DT]", true).Id != dream.Id
            || Candidate([Page("2", "Jiggle Physics for Sexy Lads"), studioPage], "[LStudio] Jiggle Physics", true).Id != studioPage.Id
            || !Confirmed(studioPage, "[LStudio] Jiggle Physics") || Candidate([bundle, necks, updated, dream], bodyVersion, false).Id is not null)
            throw new InvalidOperationException("A title under other labels, or one holding all the package's words, selects the page to check.");
    }
#endif
}
