using System.Text.RegularExpressions;

namespace Sorcha;

// The Body mod filter of the XIV Mod Archive tab: most clothing is made for one body mod and does not fit another. XMA
// has no body field: its "Base Model" is the gender (OnlineCatalog.BaseModels), and authors name the body in their tags.
// Its search takes one tag (&tags=, echoed back as searchSettings.tags) and matches it as a word of the mod's tags, so
// "bibo" also finds "bibo+". Clothes search counts: bibo 3,975, yab 2,783, rue 2,581, gen3 1,326, lavabod 1,221 (female),
// tbse 2,898 (male); hr3 finds only 76 and is not offered, and an unknown tag finds none. RueXB+, LaRue (LavaBod+'s Rue
// option), Neolithe and Tre are less common but popular bodies; their tags (ruexb, larue, neolithe, tre) follow mod
// titles and were not counted. A mod tagged for several bodies
// matches each; one that names its body only in its title or description is missed. Only parts whose mods are made per
// body take the filter (AppliesTo): Body is where a body mod is chosen, so it lists every body, skins included.
internal static class BodyMods
{
    // Name recognizes the body mod among installed mod names (Detect).
    internal sealed record BodyMod(string Label, string Tag, string Gender, Regex Name);

    public static readonly BodyMod[] All =
    [
        new("Bibo+", "bibo", "Female", Pattern(@"\bbibo")),
        new("Gen3", "gen3", "Female", Pattern(@"\bgen ?3\b")),
        new("RUE+", "rue", "Female", Pattern(@"\brue\b")),
        new("YAB", "yab", "Female", Pattern(@"\byab\b|\byet another body")),
        new("Lavabod", "lavabod", "Female", Pattern(@"\blavabod")),
        new("LaRue", "larue", "Female", Pattern(@"\blarue\b")),
        new("RueXB+", "ruexb", "Female", Pattern(@"\bruexb")),
        new("Neolithe", "neolithe", "Female", Pattern(@"\bneolithe")),
        new("Tre", "tre", "Female", Pattern(@"\btre\b")),
        new("TBSE", "tbse", "Male", Pattern(@"\btbse|\bthe body se\b")),
    ];

    public static readonly string[] Labels = [.. All.Select(body => body.Label)];

    public static bool AppliesTo(ModCategory part) => part is ModCategory.Clothing or ModCategory.Tattoos;

    // The XMA tag for a filter label; empty for Any or a label this version does not know.
    public static string TagFor(string label) => All.FirstOrDefault(body => body.Label == label)?.Tag ?? string.Empty;

    // The filter's starting value: the one body mod of the character's gender (empty: either) among the names of the
    // Body mods on for it, else Any (none, or several, where Penumbra's priorities decide and Sorcha cannot tell which
    // shows).
    public static string Detect(IEnumerable<string> enabledBodyModNames, string gender)
    {
        var names = enabledBodyModNames.ToArray();
        var found = All.Where(body => (gender.Length == 0 || body.Gender == gender) && names.Any(body.Name.IsMatch)).ToArray();
        return found.Length == 1 ? found[0].Label : string.Empty;
    }

    public static bool IsBodyModName(string name) => All.Any(body => body.Name.IsMatch(name));

    // Whether a title (creator tags already taken off) starts with a body mod's name, as the body's own package is named
    // ("Rue+", "Bibo+ (DT Update)", "♡ Neolithe"); clothing made for a body names it after its own name.
    public static bool IsBodyModTitle(string title)
        => All.Any(body => body.Name.Match(title) is { Success: true } found && !title[..found.Index].Any(char.IsLetterOrDigit));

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

    private static Regex Pattern(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

#if DEBUG
    public static void SelfCheck()
    {
        if (Detect(["Rue+"], "Female") != "RUE+" || Detect(["Rue+", "TBSE-Z"], "Female") != "RUE+" || Detect(["Rue+", "TBSE-Z"], "Male") != "TBSE"
            || Detect(["Rue+", "TBSE-Z"], string.Empty) != string.Empty || Detect(["Bibo+ (DT Update)", "[Gen3] Body"], "Female") != string.Empty
            || Detect(["Yet Another Body+"], "Female") != "YAB" || Detect(["True Colors", "Treasure"], "Female") != string.Empty
            || Detect(["LaRue Upscale"], "Female") != "LaRue" || Detect(["RUEXB+"], "Female") != "RueXB+" || Detect(["Rue+", "RUEXB+"], "Female") != string.Empty
            || Detect(["[YAS] Tre 5.3.3"], "Female") != "Tre" || Detect(["♡ Neolithe"], "Female") != "Neolithe" || Detect([], "Female") != string.Empty)
            throw new InvalidOperationException("The body filter must start on the one body mod of the character's gender, else Any.");
        if (TagFor("RUE+") != "rue" || TagFor("RueXB+") != "ruexb" || TagFor(string.Empty) != string.Empty || TagFor("Unknown") != string.Empty
            || !AppliesTo(ModCategory.Clothing) || AppliesTo(ModCatalog.BodyParts) || AppliesTo(ModCategory.Hair))
            throw new InvalidOperationException("Only per-body parts take the body filter, as its XMA tag.");
        if (!IsBodyModTitle("Rue+") || !IsBodyModTitle("♡ Neolithe") || !IsBodyModTitle("Yet Another Body+") || !IsBodyModTitle("TBSE-Z")
            || IsBodyModTitle("Sloppy Fiend- Rue SML") || IsBodyModTitle("Precise Control for TBSE-X") || IsBodyModTitle("Treasure") || IsBodyModTitle(string.Empty))
            throw new InvalidOperationException("Only a title that starts with a body mod's name names the body itself.");
        string[] obsesso = ["[alee] Obsesso - LavaBod & LaRue", "[alee] Obsesso - Muse+", "[alee] Obsesso - Rue+", "[alee] Obsesso - Tre+", "[alee] Obsesso - YAB+"];
        if (FittingVersion(["[Pocky] Aviator Jacket Rue-Yab S-M-L", "[Pocky] Aviator Jacket TBSE X-Q-Z"], "RUE+") != 0
            || FittingVersion(["[Pocky] Aviator Jacket Rue-Yab S-M-L", "[Pocky] Aviator Jacket TBSE X-Q-Z"], "TBSE") != 1
            || FittingVersion(obsesso, "RUE+") != 2 || FittingVersion(obsesso, "YAB") != 4 || FittingVersion(obsesso, "Bibo+") != -1
            || FittingVersion(obsesso, "LaRue") != 0 || FittingVersion(obsesso, "Tre") != 3
            || FittingVersion(["Rue S", "Rue M"], "RUE+") != -1 || FittingVersion(obsesso, string.Empty) != -1)
            throw new InvalidOperationException("A click must pick the one version named for the character's body mod, else none.");
    }
#endif
}
