using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sorcha;

// The model files a body mod's chosen options put on the Emperor's New gear (GlamourerPreview.BareModelSet): the
// invisible gear the character wears bare, which Sorcha's bare view shows. Body mods such as RueXB+ choose that body in
// groups of their own beside the smallclothes' ("Top Options (The Emperor's New Clothes)" beside "Top Options
// (SmallClothes)"), from the same files, while Proteus lists each size under one group only. So the bare body's choice
// is read here by file, and BodyFit.TargetSize matches it against the sizes' files. A file is relative to the mod's
// folder, as ModOptionFiles.Normal gives it.
internal static class BareBodyFiles
{
    private static readonly Regex BareModel = new($@"^chara/equipment/e{GlamourerPreview.BareModelSet:D4}/model/c\d{{4}}e{GlamourerPreview.BareModelSet:D4}_(top|dwn|glv|sho)\.mdl$",
        RegexOptions.CultureInvariant);

    // bodyFolder: the body mod's own folder; chosen: its chosen options by group. None when they cannot be read, which
    // leaves the smallclothes' choice to decide.
    public static IReadOnlySet<string> Read(string bodyFolder, IReadOnlyDictionary<string, List<string>> chosen)
        => Of(ModOptionFiles.Read(bodyFolder, chosen));

    private static HashSet<string> Of(IEnumerable<ModOptionFiles.Served> served)
        => served.Where(file => BareModel.IsMatch(file.GamePath)).Select(file => file.File).ToHashSet(StringComparer.Ordinal);

#if DEBUG
    public static void SelfCheck()
    {
        // RueXB+'s two chest groups serve the same files; its smallclothes chest is Small, its bare one Puffy+Buff.
        using var meta = JsonDocument.Parse("""
            { "Groups": [
              { "Name": "Top Options (SmallClothes)", "Type": "Single", "Options": [
                { "Name": "Puffy+Buff", "Files": { "chara/equipment/e0000/model/c0201e0000_top.mdl": "nipple options\\c0201e0000_toppuffybuff.mdl" } },
                { "Name": "Small", "Files": { "chara/equipment/e0000/model/c0201e0000_top.mdl": "nipple options\\c0201e0000_topsmall.mdl" } } ] },
              { "Name": "Top Options (The Emperor's New Clothes)", "Type": "Single", "Options": [
                { "Name": "Disabled" },
                { "Name": "Puffy+Buff", "Files": { "chara/equipment/e0279/model/c0201e0279_top.mdl": "Nipple Options\\c0201e0000_toppuffybuff.mdl" } },
                { "Name": "Small", "Files": { "chara/equipment/e0279/model/c0201e0279_top.mdl": "nipple options\\c0201e0000_topsmall.mdl" } } ] },
              { "Name": "Legs (The Emperor's New Clothes)", "Type": "Single", "Options": [
                { "Name": "Gen A", "Files": { "chara/equipment/e0279/model/c0201e0279_dwn.mdl": "legs\\c0201e0000_dwna.mdl",
                                              "chara/equipment/e0279/texture/v01_c0201e0279_dwn_d.tex": "legs\\skin.tex" } } ] } ] }
            """);
        var chosen = new Dictionary<string, List<string>>
        {
            ["Top Options (SmallClothes)"] = ["Small"],
            ["Top Options (The Emperor's New Clothes)"] = ["Puffy+Buff"],
            ["Legs (The Emperor's New Clothes)"] = ["Gen A"],
        };
        if (Of(ModOptionFiles.Of(meta.RootElement, chosen)) is not { Count: 2 } bare || !bare.Contains("nipple options/c0201e0000_toppuffybuff.mdl") || !bare.Contains("legs/c0201e0000_dwna.mdl"))
            throw new InvalidOperationException("The bare body's files must be the models the chosen options put on the Emperor's New gear, and only those.");
        chosen["Top Options (The Emperor's New Clothes)"] = ["Disabled"];
        chosen.Remove("Legs (The Emperor's New Clothes)");
        if (Of(ModOptionFiles.Of(meta.RootElement, chosen)).Count != 0)
            throw new InvalidOperationException("A bare body option that puts on no model must leave the smallclothes' choice to decide.");
    }
#endif
}
