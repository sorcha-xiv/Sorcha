using System.Text.RegularExpressions;

namespace Sorcha;

// The Body mod filter of the XIV Mod Archive tab: most clothing is made for one body mod and does not fit another. XMA
// has no body field: its "Base Model" is the gender (OnlineCatalog.BaseModels), and authors name the body in their tags.
// Its search takes one tag (&tags=, echoed back as searchSettings.tags) and matches it as a word of the mod's tags, so
// "bibo" also finds "bibo+". Clothes search counts: bibo 3,975, yab 2,783, rue 2,581, gen3 1,326, lavabod 1,221 (female),
// tbse 2,898 (male); hr3 finds only 76 and is not offered, and an unknown tag finds none. RueXB+, LaRue (LavaBod+'s Rue
// option), Neolithe, Tre and Eve (a gen3-layout body; its clothes name it in their options, "Default Eve Chest") are
// less common but popular bodies; their tags (ruexb, larue, neolithe, tre, eve) follow mod titles and were not counted.
// Eve's name skips Christmas Eve and New Year's Eve. Bimbo+ is published as Rox+, and clothes name it either way, often
// with its release ("Bimbo+ 2.0 M"), which is part of the name and no size; plain "Rox" in a credit is its author.
// Tight&Firm is a Gen3 body whose clothes often name only it ("TightAndFirm-Lingerie-3-2-1", or run on into the next word, "TightAndFirmDominaNoctis"), so its
// name reads as Gen3, as does its short form on size options ("TF3 M"). A mod tagged for several bodies
// matches each; one that names its body only in its title or description is missed. Only parts whose mods are made per
// body take the filter (AppliesTo): Body is where a body mod is chosen, so it lists every body, skins included.
internal static class BodyMods
{
    // Name recognizes the body mod among installed mod names (Detect). BuiltOn is the label of the body whose package
    // this one needs under it: RueXB+ ships only models and textures, and its models name the skin materials Rue+ holds,
    // so without Rue+ the body draws nothing (AppearancePlan.WithLayer keeps or adds it). Page is the Heliosphere page of a
    // body published there, which is got from it without a search (SorchaWindow.BodyFitSource.cs).
    internal sealed record BodyMod(string Label, string Tag, string Gender, Regex Name, string BuiltOn = "", string Page = "");

    public static readonly BodyMod[] All =
    [
        new("Bibo+", "bibo", "Female", Pattern(@"\bbibo")),
        new("Gen3", "gen3", "Female", Pattern(@"\bgen ?3(?:body)?\b|\btight ?(?:&|and) ?firm(?-i:(?!\p{Ll}))|\bt(?:n|&)?f ?3\b")),
        new("Eve", "eve", "Female", Pattern(@"(?<!christmas |year'?s )\beve\b")),
        new("RUE+", "rue", "Female", Pattern(@"\brue\b")),
        new("YAB", "yab", "Female", Pattern(@"\byab\b|\byet another body")),
        new("Lavabod", "lavabod", "Female", Pattern(@"\blavabod")),
        new("LaRue", "larue", "Female", Pattern(@"\blarue\b")),
        new("RueXB+", "ruexb", "Female", Pattern(@"\bruexb"), BuiltOn: "RUE+"),
        new("Bimbo+", "bimbo", "Female", Pattern(@"\bbimbo(?:\+? ?[12]\.0)?(?!\p{L})|\brox\+"), Page: "https://heliosphere.app/mod/ark1mr1x913376d60hbfbxzj1m"),
        new("Neolithe", "neolithe", "Female", Pattern(@"\bneolithe")),
        new("Tre", "tre", "Female", Pattern(@"\btre\b")),
        new("TBSE", "tbse", "Male", Pattern(@"\btbse|\bthe body se\b")),
    ];

    public static readonly string[] Labels = [.. All.Select(body => body.Label)];

    public static bool AppliesTo(ModCategory part) => part is ModCategory.Clothing or ModCategory.Tattoos;

    // The XMA tag for a filter label; empty for Any or a label this version does not know.
    public static string TagFor(string label) => All.FirstOrDefault(body => body.Label == label)?.Tag ?? string.Empty;

    // The other body mods of a body's gender: what clothing worn on it may have been made for.
    public static string[] OthersFor(string label)
        => All.FirstOrDefault(body => body.Label == label) is { } own ? [.. All.Where(body => body.Gender == own.Gender && body != own).Select(body => body.Label)] : [];

    // Whether clothes made for one of these bodies can be worn on the other: a woman's body and a man's share no model.
    public static bool SameGender(string label, string other)
        => All.FirstOrDefault(body => body.Label == label)?.Gender == All.FirstOrDefault(body => body.Label == other)?.Gender;

    // The body mods of the character's gender (empty: either) among the names of the body mods on for it (ReplacesBody). A
    // body that another one on is built on (BuiltOn: Rue+ under RueXB+) is that one's base, not a second body.
    public static BodyMod[] Among(IEnumerable<string> enabledBodyModNames, string gender)
    {
        var names = enabledBodyModNames.ToArray();
        var found = All.Where(body => (gender.Length == 0 || body.Gender == gender) && names.Any(body.Name.IsMatch)).ToArray();
        return [.. found.Where(body => !found.Any(other => other.BuiltOn == body.Label))];
    }

    // The one of several bodies on (Among) that the character shows, else null. packages: each body's mods, with their folder
    // and gear model game paths (ModFiles.GearModels); served: the file Penumbra gives the character for a game path. Only a
    // bare chest or legs model every body has says which wins, and one body must win both, since a chest from one body over
    // the legs of another has no single body to fit onto.
    public static BodyMod? Shown(IReadOnlyCollection<(BodyMod Body, string Folder, IReadOnlyCollection<string> GearModels)> packages, Func<string, string?> served)
    {
        var bodies = packages.Select(package => package.Body).Distinct().ToArray();
        var winners = packages.SelectMany(package => package.GearModels).Where(path => BodyModel.IsMatch(path)).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(path => bodies.All(body => packages.Any(package => package.Body == body && package.GearModels.Contains(path, StringComparer.OrdinalIgnoreCase))))
            .Select(path => (Slot: path[^"top.mdl".Length..].ToLowerInvariant(), File: served(path)))
            .SelectMany(model => packages.Where(package => SkinFit.IsIn(model.File, package.Folder)).Select(package => (model.Slot, package.Body)))
            .ToArray();
        return winners.DistinctBy(winner => winner.Slot).Count() == 2 && winners.Select(winner => winner.Body).Distinct().ToArray() is [var only] ? only : null;
    }

    // The filter's starting value: the one body mod Among finds, else Any (none, or several).
    public static string Detect(IEnumerable<string> enabledBodyModNames, string gender)
        => Among(enabledBodyModNames, gender) is [var only] ? only.Label : string.Empty;

    // Whether a mod with these gear model game paths (ModFiles.GearModels) replaces the body itself: the game draws the
    // bare chest and legs as the smallclothes and the Emperor's New gear, so every body mod ships those models. A skin, a
    // skeleton or an outfit named for a body does not, and says nothing of the body the character wears.
    public static bool ReplacesBody(IEnumerable<string> gearModels) => gearModels.Any(BodyModel.IsMatch);

    public static bool IsBodyModName(string name) => All.Any(body => body.Name.IsMatch(name));

    // Whether a title (creator tags already taken off) starts with a body mod's name, as the body's own package is named
    // ("Rue+", "Bibo+ (DT Update)", "♡ Neolithe"); clothing made for a body names it after its own name.
    public static bool IsBodyModTitle(string title) => OfTitle(title) is not null;

    // The body mod whose own package the title names (as IsBodyModTitle), else null.
    public static BodyMod? OfTitle(string title)
        => All.FirstOrDefault(body => body.Name.Match(title) is { Success: true } found && !title[..found.Index].Any(char.IsLetterOrDigit));

    // Whether the title (creator tags already taken off) is the body's own package alone ("Rue+", "Rue+ 2.1"), not a
    // package named after it ("Rue+ Physics").
    public static bool IsOwnPackage(string title, BodyMod body)
        => body.Name.Match(title) is { Success: true } found && !title[..found.Index].Any(char.IsLetterOrDigit)
            && !title[(found.Index + found.Length)..].Any(char.IsLetter);

    // Whether a bundle version's name names the body mod (a label of All), as authors name each body's modpack.
    public static bool Fits(string versionName, string bodyLabel)
        => All.FirstOrDefault(body => body.Label == bodyLabel) is { } body && body.Name.IsMatch(versionName);

    // The one version a click installs for the character's body mod, else -1: none names it, or several do (one body's
    // sizes), and the player chooses. A bundle often ships one modpack per body (e.g. Rue-Yab and TBSE).
    public static int FittingVersion(IReadOnlyList<string> versionNames, string bodyLabel)
    {
        var found = -1;
        for (var index = 0; index < versionNames.Count; index++)
        {
            if (!Fits(versionNames[index], bodyLabel))
                continue;
            if (found >= 0)
                return -1;
            found = index;
        }
        return found;
    }

    // The option a single-choice group switches to from its start, as one modpack often holds every body's model as
    // options of one group: one named for the character's body mod (bodyLabel), else for the body it is built on, whose
    // clothing it wears (RueXB+ on Rue+). A start named for another body switches to the same size first ("Rue+ M"
    // becomes "YAB M"). A start named for no body is another body's plain version when its variant sits beside it, and
    // switches to the variant sharing most of its words ("Large" becomes "Large Rue", "Watermelon Crushers" becomes
    // "Watermelon Rue"), else to the first with a model ("Large" becomes "Lavabod Teardrop") when the start holds one too
    // (hasModel, when known), so "None" stays. Null keeps the start: it names that body, or no option names it, or none stands
    // in for the start.
    public static string? FittingOption(IReadOnlyList<string> options, string start, string bodyLabel, Func<string, bool>? hasModel = null)
    {
        if (All.FirstOrDefault(body => body.Label == bodyLabel) is not { } body)
            return null;
        var fitting = options.Where(option => body.Name.IsMatch(option)).ToArray();
        if (fitting.Length == 0 && body.BuiltOn.Length > 0)
        {
            body = All.First(candidate => candidate.Label == body.BuiltOn);
            fitting = [.. options.Where(option => body.Name.IsMatch(option))];
        }
        if (fitting.Length == 0 || body.Name.IsMatch(start))
            return null;
        if (IsBodyModName(start))
            return fitting.FirstOrDefault(option => Size(option) == Size(start)) ?? fitting[0];
        var words = Words(start);
        return fitting
            .Select(option => (Option: option, Shared: Words(option).Count(words.Contains), Other: Words(option).Count(word => !words.Contains(word))))
            .Where(candidate => candidate.Shared > 0)
            .OrderByDescending(candidate => candidate.Shared)
            .ThenBy(candidate => candidate.Other)
            .Select(candidate => candidate.Option)
            .FirstOrDefault() ?? (hasModel?.Invoke(start) == true ? fitting.FirstOrDefault(hasModel) : null);
    }

    // The options the single-choice groups of a pack with one group per body start on ("RUE", "YAB", each with "Nothing"),
    // where they differ from start (a group's option now): the groups named for the character's body mod (bodyLabel), else
    // for the body it is built on, else for the first body whose group is on, show a model, in the size another body's group
    // showed when they have it, and every other body's group goes to an option without one, since the group of the highest
    // priority would otherwise be drawn whatever body it is for. Of two groups of one body for the same piece ("BIMBO 2.0",
    // "BIMBO 1.0") the first goes on. Empty when no other body's group is on: the pack starts right, or the group is an extra.
    public static Dictionary<string, string> GroupStarts(IReadOnlyList<FirstOptions.Group> groups, Func<string, string?> start, string bodyLabel)
    {
        var changes = new Dictionary<string, string>(StringComparer.Ordinal);
        var named = groups.Where(group => group.Single && IsBodyModName(group.Name) && group.Options.Any(option => option.Has)).ToArray();
        bool IsOn(FirstOptions.Group group) => start(group.Name) is { } now && group.Options.Any(option => option.Has && option.Name == now);
        BodyMod? Holds(BodyMod? body) => body is not null && named.Any(group => body.Name.IsMatch(group.Name)) ? body : null;
        var worn = All.FirstOrDefault(body => body.Label == bodyLabel);
        if (worn is null || named.FirstOrDefault(IsOn) is not { } first)
            return changes;
        var body = Holds(worn) ?? Holds(All.FirstOrDefault(candidate => candidate.Label == worn.BuiltOn)) ?? All.First(candidate => candidate.Name.IsMatch(first.Name));
        var own = named.Where(group => body.Name.IsMatch(group.Name)).ToArray();
        var others = named.Except(own).Where(IsOn).ToArray();
        if (others.Length == 0)
            return changes;
        var size = Size(start(others[0].Name)!);
        foreach (var piece in own.GroupBy(group => Size(group.Name)).Where(piece => !piece.Any(IsOn)))
        {
            var group = piece.First();
            var models = group.Options.Where(option => option.Has).Select(option => option.Name).ToArray();
            var fitting = models.Where(option => body.Name.IsMatch(option)).ToArray() is { Length: > 0 } naming ? naming : models;
            changes[group.Name] = fitting.FirstOrDefault(option => Size(option) == size) ?? fitting[0];
        }
        foreach (var other in others)
        {
            if (other.Options.FirstOrDefault(option => !option.Has).Name is { } off)
                changes[other.Name] = off;
        }
        return changes;
    }

    // The option a pack turns on whose default files already show the piece, with every other body's and size's model in groups
    // that replace it (groups, ModelOptions.OverDefault) and start on none: the first named for the character's body mod
    // (bodyLabel), else for the body it is built on. Null when one of the groups shows a model already, or none names the body.
    public static (string Group, string Option)? OverDefaultStart(IReadOnlyList<FirstOptions.Group> groups, Func<string, string?> start, string bodyLabel)
    {
        if (All.FirstOrDefault(body => body.Label == bodyLabel) is not { } worn
            || groups.Any(group => !group.Single || group.Options.Any(option => option.Has && option.Name == start(group.Name))))
            return null;
        foreach (var body in new[] { worn, All.FirstOrDefault(body => body.Label == worn.BuiltOn) }.OfType<BodyMod>())
        {
            foreach (var group in groups)
            {
                if (group.Options.FirstOrDefault(option => option.Has && body.Name.IsMatch(option.Name)).Name is { } fitting)
                    return (group.Name, fitting);
            }
        }
        return null;
    }

    // An option's name without body mod names, as lower-case letters and digits: "Rue+ M" and "YAB M" are both "m".
    private static string Size(string option) => string.Concat(Words(option));

    // An option's words without body mod names, in lower case: "Watermelon Rue - Penis" is watermelon, penis.
    private static string[] Words(string option)
        => [.. NonWord.Split(All.Aggregate(option, (name, body) => body.Name.Replace(name, " ")).ToLowerInvariant()).Where(word => word.Length > 0)];

    private static readonly Regex BodyModel = Pattern($@"^chara/equipment/e(0000|{GlamourerPreview.BareModelSet:D4})/model/c\d{{4}}e\1_(top|dwn)\.mdl$");

    private static readonly Regex NonWord = new(@"[^\p{L}\p{N}]+", RegexOptions.CultureInvariant);

    private static Regex Pattern(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

#if DEBUG
    public static void SelfCheck()
    {
        if (Detect(["Rue+"], "Female") != "RUE+" || Detect(["Rue+", "TBSE-Z"], "Female") != "RUE+" || Detect(["Rue+", "TBSE-Z"], "Male") != "TBSE"
            || Detect(["Rue+", "TBSE-Z"], string.Empty) != string.Empty || Detect(["Bibo+ (DT Update)", "[Gen3] Body"], "Female") != string.Empty
            || Detect(["Yet Another Body+"], "Female") != "YAB" || Detect(["True Colors", "Treasure"], "Female") != string.Empty
            || Detect(["LaRue Upscale"], "Female") != "LaRue" || Detect(["RUEXB+"], "Female") != "RueXB+" || Detect(["Rue+", "RUEXB+"], "Female") != "RueXB+" || Detect(["Rue+", "RUEXB+", "YAB"], "Female") != string.Empty
            || Detect(["[YAS] Tre 5.3.3"], "Female") != "Tre" || Detect(["♡ Neolithe"], "Female") != "Neolithe" || Detect([], "Female") != string.Empty
            || Detect(["Eve"], "Female") != "Eve" || Detect(["Christmas Eve Dress", "New Year's Eve", "Everyday"], "Female") != string.Empty
            || Detect(["Tight&Firm-Gen3Body-Installer"], "Female") != "Gen3" || Detect(["TightAndFirmDominaNoctis"], "Female") != "Gen3"
            || Detect(["Tight Firmament", "Tight and Firmament", "Gen30"], "Female") != string.Empty)
            throw new InvalidOperationException("The body filter must start on the one body mod of the character's gender, else Any.");
        if (!ReplacesBody(["chara/equipment/e0000/model/c0201e0000_top.mdl"]) || !ReplacesBody(["chara/equipment/e0279/model/c0101e0279_dwn.mdl"])
            || ReplacesBody(["chara/equipment/e6100/model/c0201e6100_top.mdl", "chara/equipment/e0000/model/c0201e0000_glv.mdl"]) || ReplacesBody([]))
            throw new InvalidOperationException("Only a mod with models for the bare chest or legs is a body; a skin or an outfit named for one is not.");
        if (Among(["Rue+", "YAB"], "Female") is not [{ Label: "RUE+" }, { Label: "YAB" }] || Among(["Rue+", "RUEXB+", "TBSE"], "Female") is not [{ Label: "RueXB+" }])
            throw new InvalidOperationException("Two bodies on must both be named, without the base another one is built on.");
        ShownSelfCheck();
        GroupStartsSelfCheck();
        OverDefaultStartSelfCheck();
        if (!SameGender("RueXB+", "YAB") || SameGender("RueXB+", "TBSE") || Detect(["TF3 M"], "Female") != "Gen3" || Detect(["TnF3"], "Female") != "Gen3"
            || Detect(["TF31", "stuff 3"], "Female") != string.Empty || FittingOption(["TF3 M", "Tre M", "Tre S"], "Tre S", "Gen3") != "TF3 M")
            throw new InvalidOperationException("Tight&Firm 3's short name must read as Gen3, and a man's body must not stand in for a woman's.");
        if (Detect(["Rox+"], "Female") != "Bimbo+" || Detect(["[HS] Bimbo+ 2.0"], "Female") != "Bimbo+" || Detect(["Bibo+", "Rox+"], "Female") != string.Empty
            || Detect(["Bimbofied", "UBimbo", "Rox", "Roxanne"], "Female") != string.Empty
            || FittingOption(["YAB S", "YAB M"], "Bimbo+ 2.0 M", "YAB") != "YAB M")
            throw new InvalidOperationException("Bimbo+ must be read under both its names, its release not taken for a size.");
        if (TagFor("RUE+") != "rue" || TagFor("RueXB+") != "ruexb" || TagFor(string.Empty) != string.Empty || TagFor("Unknown") != string.Empty
            || !AppliesTo(ModCategory.Clothing) || AppliesTo(ModCatalog.BodyParts) || AppliesTo(ModCategory.Hair))
            throw new InvalidOperationException("Only per-body parts take the body filter, as its XMA tag.");
        // Glamour Dresser's bodies are labels, read as text like a page's title (BodyFit.MadeFor).
        if (All.Any(body => All.Count(other => other.Name.IsMatch(body.Label)) != 1 || !body.Name.IsMatch(body.Label))
            || OthersFor("YAB").Length != All.Length - 2 || OthersFor("YAB").Contains("TBSE") || OthersFor("TBSE").Length != 0 || OthersFor(string.Empty).Length != 0)
            throw new InvalidOperationException("A body's label must name that body alone, and only bodies of one gender stand in for each other.");
        if (!IsBodyModTitle("Rue+") || !IsBodyModTitle("♡ Neolithe") || !IsBodyModTitle("Yet Another Body+") || !IsBodyModTitle("TBSE-Z")
            || IsBodyModTitle("Sloppy Fiend- Rue SML") || IsBodyModTitle("Precise Control for TBSE-X") || IsBodyModTitle("Treasure") || IsBodyModTitle(string.Empty))
            throw new InvalidOperationException("Only a title that starts with a body mod's name names the body itself.");
        if (OfTitle("RUEXB+")?.Label != "RueXB+" || OfTitle("Rue+")?.Label != "RUE+" || OfTitle("Sloppy Fiend- Rue SML") is not null)
            throw new InvalidOperationException("A body's own package must name that body, and only that one.");
        string[] obsesso = ["[alee] Obsesso - LavaBod & LaRue", "[alee] Obsesso - Muse+", "[alee] Obsesso - Rue+", "[alee] Obsesso - Tre+", "[alee] Obsesso - YAB+"];
        if (FittingVersion(["[Pocky] Aviator Jacket Rue-Yab S-M-L", "[Pocky] Aviator Jacket TBSE X-Q-Z"], "RUE+") != 0
            || FittingVersion(["[Pocky] Aviator Jacket Rue-Yab S-M-L", "[Pocky] Aviator Jacket TBSE X-Q-Z"], "TBSE") != 1
            || FittingVersion(obsesso, "RUE+") != 2 || FittingVersion(obsesso, "YAB") != 4 || FittingVersion(obsesso, "Bibo+") != -1
            || FittingVersion(obsesso, "LaRue") != 0 || FittingVersion(obsesso, "Tre") != 3
            || FittingVersion(["Rue S", "Rue M"], "RUE+") != -1 || FittingVersion(obsesso, string.Empty) != -1)
            throw new InvalidOperationException("A click must pick the one version named for the character's body mod, else none.");
        // Veil's Mentally Unstable (XMA 173983): one Body group of six options, starting on Rue+ M, and heels per body.
        string[] chest = ["Rue+ S", "Rue+ M", "Rue+ L", "YAB S", "YAB M", "YAB L"];
        string[] heels = ["Off", "Rue+", "YAB"];
        if (FittingOption(chest, "Rue+ M", "YAB") != "YAB M" || FittingOption(chest, "Rue+ M", "RUE+") is not null
            || FittingOption(chest, "Rue+ M", "RueXB+") is not null || FittingOption(chest, "Rue+ M", "Bibo+") is not null
            || FittingOption(chest, "Rue+ M", string.Empty) is not null || FittingOption(heels, "Rue+", "YAB") != "YAB"
            || FittingOption(heels, "Off", "YAB") is not null || FittingOption(["Rue+ XL", "YAB S", "YAB M"], "Rue+ XL", "YAB") != "YAB S"
            || FittingOption(obsesso, obsesso[2], "LaRue") != obsesso[0])
            throw new InvalidOperationException("A group starting on another body mod's option must switch to the character's, same size first.");
        // Cultist's Confession: plain options are YAB's, each beside its Rue variant, and no option names RueXB+, which
        // wears Rue+'s.
        string[] top = ["Large", "Large Buff", "Large Rue", "Large Rue Buff", "Masc Flat", "Masc Flat Rue", "Lavabod Teardrop", "Lavabod Teardrop Rue"];
        string[] legs = ["Watermelon Crushers", "Watermelon Crushers - Penis", "Watermelon Rue", "Watermelon Rue - Penis", "Skull Crushers", "Skull Rue"];
        if (FittingOption(top, "Large", "RueXB+") != "Large Rue" || FittingOption(top, "Large Buff", "RUE+") != "Large Rue Buff"
            || FittingOption(legs, "Watermelon Crushers", "RueXB+") != "Watermelon Rue" || FittingOption(legs, "Watermelon Crushers - Penis", "RueXB+") != "Watermelon Rue - Penis"
            || FittingOption(top, "Large Rue", "RueXB+") is not null || FittingOption(top, "Large", "YAB") is not null
            || FittingOption(["Shoes and stockings", "Shoes only"], "Shoes only", "RueXB+") is not null || FittingOption(["None", "Rue legs"], "None", "RueXB+") is not null
            || FittingOption(chest, "YAB M", "RueXB+") != "Rue+ M" || FittingOption(["Rue+ M", "RueXB+ M"], "Rue+ M", "RueXB+") != "RueXB+ M")
            throw new InvalidOperationException("A group must start on its variant for the character's body mod, else the one it is built on.");
        static bool Modeled(string option) => option is not ("None" or "Lavabod textures");
        if (FittingOption(top, "Large", "Lavabod", Modeled) != "Lavabod Teardrop" || FittingOption(top, "Large", "Lavabod") is not null
            || FittingOption(top, "Large", "YAB", Modeled) is not null || FittingOption(["None", "Lavabod"], "None", "Lavabod", Modeled) is not null
            || FittingOption(["Large", "Lavabod textures"], "Large", "Lavabod", Modeled) is not null)
            throw new InvalidOperationException("A piece whose version for the character's body shares no size with the start must still start on it, and an empty start must stay.");
    }

    private static void OverDefaultStartSelfCheck()
    {
        // [Luci] Exposed Bikini Top: a top in the default files, and two groups of sizes over it that start on "-".
        FirstOptions.Group[] sizes = [new("Size 1 (Relaxed)", true, [("-", false), ("Rue Large", true), ("YAB Large", true), ("RueXB", true), ("RueXB Buff", true)]),
            new("Size 2 (Stretched)", true, [("-", false), ("Rue Large", true), ("YAB Large", true)])];
        static string? None(string group) => "-";
        if (OverDefaultStart(sizes, None, "RueXB+") != ("Size 1 (Relaxed)", "RueXB") || OverDefaultStart(sizes[1..], None, "RueXB+") != ("Size 2 (Stretched)", "Rue Large")
            || OverDefaultStart(sizes, None, "YAB") != ("Size 1 (Relaxed)", "YAB Large") || OverDefaultStart(sizes, None, "Gen3") is not null
            || OverDefaultStart(sizes, group => group == "Size 2 (Stretched)" ? "YAB Large" : "-", "RueXB+") is not null || OverDefaultStart([], None, "YAB") is not null)
            throw new InvalidOperationException("A pack that shows a default model must start on its version for the character's body, unless a size is already on.");
    }

    private static void GroupStartsSelfCheck()
    {
        static FirstOptions.Group Group(string name, string off, params string[] models)
            => new(name, true, [.. models.Select(model => (model, true)), (off, false)]);
        static string Starts(FirstOptions.Group[] groups, Dictionary<string, string> start, string body)
            => string.Join("; ", GroupStarts(groups, start.GetValueOrDefault, body).Select(change => $"{change.Key} = {change.Value}"));
        // Tira's Basic Crop Top: a group per body, each but RUE on Nothing, and two for Bimbo+'s releases.
        FirstOptions.Group[] crop = [Group("RUE", "Nothing", "Rue S", "Rue M"), Group("YAB", "Nothing", "YAB S", "YAB M"), Group("BIBO - Perky", "Nothing", "BIBO XL", "BIBO M"),
            Group("BIMBO 2.0", "Nothing", "BIMBO S", "BIMBO M"), Group("BIMBO 1.0", "Nothing", "BIMBO S", "BIMBO M")];
        var rue = new Dictionary<string, string> { ["RUE"] = "Rue M", ["YAB"] = "Nothing", ["BIBO - Perky"] = "Nothing", ["BIMBO 2.0"] = "Nothing", ["BIMBO 1.0"] = "Nothing" };
        if (Starts(crop, rue, "YAB") != "YAB = YAB M; RUE = Nothing" || Starts(crop, rue, "Bibo+") != "BIBO - Perky = BIBO M; RUE = Nothing"
            || Starts(crop, rue, "Bimbo+") != "BIMBO 2.0 = BIMBO M; RUE = Nothing" || Starts(crop, rue, "RUE+") != string.Empty
            || Starts(crop, rue, "RueXB+") != string.Empty || Starts(crop, rue, "Gen3") != string.Empty || Starts(crop, rue, string.Empty) != string.Empty)
            throw new InvalidOperationException("A pack with one group per body must start on the character's body's group, or stay as made without one.");
        // Technically Clothes: the RueXB+ group is on beside Rue+'s and has the highest priority, so every body sees its model.
        FirstOptions.Group[] clothes = [new("Base", true, [("Required", false)]), Group("Rue/Yab Sizes:", "Disabled", "Rue L", "Rue M", "Yab M"),
            Group("Larue/Lavabod Sizes:", "Disabled", "Larue Omoi", "Lavabod Omoi"), Group("RueXB Sizes:", "Disabled", "Small", "Default Flatter")];
        var both = new Dictionary<string, string> { ["Base"] = "Required", ["Rue/Yab Sizes:"] = "Rue M", ["Larue/Lavabod Sizes:"] = "Disabled", ["RueXB Sizes:"] = "Default Flatter" };
        if (Starts(clothes, both, "RueXB+") != "Rue/Yab Sizes: = Disabled" || Starts(clothes, both, "RUE+") != "RueXB Sizes: = Disabled" || Starts(clothes, both, "YAB") != "RueXB Sizes: = Disabled"
            || Starts(clothes, both, "Lavabod") != "Larue/Lavabod Sizes: = Lavabod Omoi; Rue/Yab Sizes: = Disabled; RueXB Sizes: = Disabled"
            || Starts(clothes, both, "Bibo+") != "RueXB Sizes: = Disabled")
            throw new InvalidOperationException("Only one body's group may show its model, the character's when the pack has one.");
        // An extra for one body stays off, and a group that cannot be switched off is left alone.
        if (Starts([Group("Rue thong", "None", "Lace"), new("Size", true, [("M", true)])], new() { ["Rue thong"] = "None", ["Size"] = "M" }, "RUE+") != string.Empty
            || Starts([Group("Rue", "None", "M"), new("YAB", true, [("M", true)])], new() { ["Rue"] = "None", ["YAB"] = "M" }, "RUE+") != "Rue = M")
            throw new InvalidOperationException("A body's group must go on only in place of another body's.");
    }

    private static void ShownSelfCheck()
    {
        const string top = "chara/equipment/e0000/model/c0201e0000_top.mdl";
        const string legs = "chara/equipment/e0000/model/c0201e0000_dwn.mdl";
        const string bareTop = "chara/equipment/e0279/model/c0201e0279_top.mdl";
        var mods = Path.Combine(Path.GetTempPath(), "mods");
        BodyMod Body(string label) => All.First(body => body.Label == label);
        (BodyMod, string, IReadOnlyCollection<string>) ruexb = (Body("RueXB+"), Path.Combine(mods, "RUEXB+"), [top, legs]);
        (BodyMod, string, IReadOnlyCollection<string>) yab = (Body("YAB"), Path.Combine(mods, "YAB"), [top, legs, bareTop]);
        (BodyMod, string, IReadOnlyCollection<string>) chest = (Body("YAB"), Path.Combine(mods, "YAB"), [top]);
        Func<string, string?> From(string topMod, string legsMod)
            => path => path == legs ? Path.Combine(mods, legsMod, "legs.mdl") : Path.Combine(mods, path == bareTop ? "YAB" : topMod, "top.mdl");
        // YAB alone has the Emperor's New chest, which says nothing of the models both have.
        if (Shown([ruexb, yab], From("RUEXB+", "RUEXB+"))?.Label != "RueXB+" || Shown([ruexb, yab], From("YAB", "YAB"))?.Label != "YAB")
            throw new InvalidOperationException("Of two bodies on, the one whose chest and legs the character loads is its body.");
        if (Shown([ruexb, yab], From("YAB", "RUEXB+")) is not null || Shown([ruexb, chest], From("YAB", "RUEXB+")) is not null
            || Shown([ruexb, yab], From("YAB", "Outfit")) is not null || Shown([ruexb, yab], path => path) is not null || Shown([ruexb, yab], _ => null) is not null)
            throw new InvalidOperationException("Bodies that share the character, or that Penumbra does not serve, must stay unsettled.");
    }
#endif
}
