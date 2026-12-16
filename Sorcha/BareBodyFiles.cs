using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sorcha;

// The model files a body mod's chosen options put on the Emperor's New gear (GlamourerPreview.BareModelSet): the
// invisible gear the character wears bare, which Sorcha's bare view shows. Body mods such as RueXB+ choose that body in
// groups of their own beside the smallclothes' ("Top Options (The Emperor's New Clothes)" beside "Top Options
// (SmallClothes)"), from the same files, while Proteus lists each size under one group only. So the bare body's choice
// is read here by file, and BodyFit.TargetSize matches it against the sizes' files. A file is relative to the mod's
// folder, as Normal gives it. Penumbra keeps a mod's groups in its meta.json (ReshapedModels).
internal static class BareBodyFiles
{
    private const long MaxMetaBytes = 4 * 1024 * 1024;
    private static readonly JsonDocumentOptions MetaOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };
    private static readonly Regex BareModel = new($@"^chara/equipment/e{GlamourerPreview.BareModelSet:D4}/model/c\d{{4}}e{GlamourerPreview.BareModelSet:D4}_(top|dwn|glv|sho)\.mdl$",
        RegexOptions.CultureInvariant);

    // A mod-relative file as compared here: forward slashes, lower case.
    public static string Normal(string file) => file.Replace('\\', '/').ToLowerInvariant();

    // bodyFolder: the body mod's own folder; chosen: its chosen options by group. An unreadable or oversized meta.json
    // gives none, which leaves the smallclothes' choice to decide.
    public static IReadOnlySet<string> Read(string bodyFolder, IReadOnlyDictionary<string, List<string>> chosen)
    {
        try
        {
            var meta = new FileInfo(Path.Combine(bodyFolder, "meta.json"));
            if (!meta.Exists || meta.Length > MaxMetaBytes || (meta.Attributes & FileAttributes.ReparsePoint) != 0)
                return new HashSet<string>();
            using var stream = meta.OpenRead();
            using var document = JsonDocument.Parse(stream, MetaOptions);
            return Of(document.RootElement, chosen);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return new HashSet<string>();
        }
    }

    private static HashSet<string> Of(JsonElement root, IReadOnlyDictionary<string, List<string>> chosen)
    {
        var files = new HashSet<string>(StringComparer.Ordinal);
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Groups", out var groups) || groups.ValueKind != JsonValueKind.Array)
            return files;
        foreach (var group in groups.EnumerateArray())
        {
            if (group.ValueKind != JsonValueKind.Object
                || !group.TryGetProperty("Name", out var name) || name.ValueKind != JsonValueKind.String
                || !chosen.TryGetValue(name.GetString()!, out var options)
                || !group.TryGetProperty("Options", out var list) || list.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var option in list.EnumerateArray())
            {
                if (option.ValueKind != JsonValueKind.Object
                    || !option.TryGetProperty("Name", out var optionName) || optionName.ValueKind != JsonValueKind.String
                    || !options.Contains(optionName.GetString()!, StringComparer.Ordinal)
                    || !option.TryGetProperty("Files", out var replaced) || replaced.ValueKind != JsonValueKind.Object)
                    continue;
                foreach (var file in replaced.EnumerateObject())
                {
                    if (file.Value.ValueKind == JsonValueKind.String && BareModel.IsMatch(Normal(file.Name)))
                        files.Add(Normal(file.Value.GetString()!));
                }
            }
        }
        return files;
    }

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
        if (Of(meta.RootElement, chosen) is not { Count: 2 } bare || !bare.Contains("nipple options/c0201e0000_toppuffybuff.mdl") || !bare.Contains("legs/c0201e0000_dwna.mdl"))
            throw new InvalidOperationException("The bare body's files must be the models the chosen options put on the Emperor's New gear, and only those.");
        chosen["Top Options (The Emperor's New Clothes)"] = ["Disabled"];
        chosen.Remove("Legs (The Emperor's New Clothes)");
        if (Of(meta.RootElement, chosen).Count != 0)
            throw new InvalidOperationException("A bare body option that puts on no model must leave the smallclothes' choice to decide.");
    }
#endif
}
