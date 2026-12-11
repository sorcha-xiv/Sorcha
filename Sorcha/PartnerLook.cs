using Newtonsoft.Json.Linq;

namespace Sorcha;

// A character's look copied for the studio's partner (SorchaWindow.Partner.cs): its Glamourer state, the files Penumbra
// serves it as redirects (game path -> a file on disk, or another game file for a swap) and its collection's meta, the
// way Penumbra's AddTemporaryMod takes them. Only files loaded when the copy is taken are in it (a hidden hat's are
// not), and animation files are left out so the partner plays the emote mod's. A copy lasts the session unless the
// player saves it as a look (RecipeStore.SavePartnerLook); a saved look that kept its files dresses the partner too (Saved).
// Name: the character's name, or the saved look's.
internal sealed record PartnerLook(string Name, JObject State, IReadOnlyDictionary<string, string> Files, string Meta)
{
    // 0 male, 1 female, as Glamourer's state holds it; null when the state has none.
    public int? Gender => State["Customize"]?["Gender"]?["Value"]?.Value<int>();

    public LookFiles ToSaved() => new(new Dictionary<string, string>(Files, StringComparer.OrdinalIgnoreCase), Meta);

    // A saved look on the partner, or null when it kept no files (saved before looks recorded them). Missing counts the
    // files on disk that are gone since, such as a sync plugin's cleaned cache; they are left out, so the partner shows the
    // game's own file there instead of Penumbra failing to load it.
    public static (PartnerLook Look, int Missing)? Saved(AppearanceRecipe recipe)
    {
        if (recipe.Partner is not { } kept)
            return null;
        var state = JObject.Parse(recipe.GlamourerState);
        // As RecipeWear wears a look: Glamourer applies only the fields marked for applying.
        GlamourerPreview.MarkApplied(state);
        var files = kept.Files.Where(file => !Path.IsPathRooted(file.Value) || File.Exists(file.Value))
            .ToDictionary(file => file.Key, file => file.Value, StringComparer.OrdinalIgnoreCase);
        return (new PartnerLook(recipe.Name, state, files, kept.Meta), kept.Files.Count - files.Count);
    }

    // A look's files recorded with the outfit shown, plus those recorded with it hidden (the body under it); the first
    // wins where both serve a path, and its meta is kept (one collection serves both).
    public static LookFiles Merge(LookFiles clothed, LookFiles? bare)
    {
        if (bare is null)
            return clothed;
        var files = new Dictionary<string, string>(bare.Files, StringComparer.OrdinalIgnoreCase);
        foreach (var (gamePath, file) in clothed.Files)
            files[gamePath] = file;
        return new LookFiles(files, clothed.Meta, WithBody: true);
    }

    // A look of the player's that a partner wears without its body mod under the outfit (kept before looks recorded it,
    // LookFiles.WithBody): saving it again in the studio records it. A partner look is a copy and cannot be saved again.
    public static bool LacksBody(AppearanceRecipe look) => !look.PartnerOnly && look.Partner?.WithBody != true;

    // Penumbra's resource paths (a served file -> the game paths it serves) as redirects. A game file served for its own
    // path needs none, and a game path Penumbra cannot take as a key (a material's short name) would fail the whole mod.
    public static Dictionary<string, string> Redirects(IReadOnlyDictionary<string, HashSet<string>> served)
    {
        var redirects = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (file, gamePaths) in served)
        {
            if (file.Length == 0)
                continue;
            // Penumbra hands game files back with backslashes.
            var target = Path.IsPathRooted(file) ? file : file.Replace('\\', '/');
            foreach (var gamePath in gamePaths)
            {
                var path = gamePath.Replace('\\', '/');
                if (path.Length == 0 || path[0] == '/' || IsAnimation(path) || string.Equals(path, target, StringComparison.OrdinalIgnoreCase))
                    continue;
                redirects[path] = target;
            }
        }
        return redirects;
    }

    private static bool IsAnimation(string gamePath)
        => gamePath.EndsWith(".pap", StringComparison.OrdinalIgnoreCase) || gamePath.EndsWith(".tmb", StringComparison.OrdinalIgnoreCase);

    public static void SelfCheck()
    {
        var disk = Path.Combine(Path.GetTempPath(), "mods", "hair.mdl");
        var redirects = Redirects(new Dictionary<string, HashSet<string>>
        {
            [disk] = ["chara/human/c0201/obj/hair/h0001/model/c0201h0001_hir.mdl", "/mt_c0201h0001_hir_a.mtrl"],
            ["chara\\equipment\\e0002\\model\\c0201e0002_top.mdl"] = ["chara/equipment/e0001/model/c0201e0001_top.mdl"],
            ["chara/human/c0201/obj/body/b0001/model/c0201b0001_top.mdl"] = ["chara/human/c0201/obj/body/b0001/model/c0201b0001_top.mdl"],
            [Path.Combine(Path.GetTempPath(), "mods", "dance.pap")] = ["chara/human/c0201/animation/a0001/bt_common/emote/dance.pap"],
            [string.Empty] = ["chara/human/c0201/obj/face/f0001/model/c0201f0001_fac.mdl"],
        });
        if (redirects.Count != 2
            || redirects.GetValueOrDefault("chara/human/c0201/obj/hair/h0001/model/c0201h0001_hir.mdl") != disk
            || redirects.GetValueOrDefault("chara/equipment/e0001/model/c0201e0001_top.mdl") != "chara/equipment/e0002/model/c0201e0002_top.mdl")
            throw new InvalidOperationException("A copied look keeps files on disk and swaps, and drops game files served as themselves, short paths, animations and missing files.");

        var gone = Path.Combine(Path.GetTempPath(), $"SorchaGone-{Guid.NewGuid():N}.mdl");
        var saved = new AppearanceRecipe(2, Guid.NewGuid().ToString("N"), "Friend", "{\"Customize\":{\"Gender\":{\"Value\":1,\"Apply\":false}}}", [],
            Partner: new LookFiles(new Dictionary<string, string> { ["chara/a.mdl"] = gone, ["chara/b.mdl"] = "chara/c.mdl" }, "meta"), PartnerOnly: true);
        if (Saved(saved) is not ({ Gender: 1, Meta: "meta", Files.Count: 1 } look, 1) || look.Files["chara/b.mdl"] != "chara/c.mdl"
            || look.State["Customize"]?["Gender"]?["Apply"]?.Value<bool>() != true || Saved(saved with { Partner = null, PartnerOnly = false }) is not null)
            throw new InvalidOperationException("A saved look dresses the partner with its state marked applied and the files still there, and counts the rest.");

        var clothed = new LookFiles(new Dictionary<string, string> { ["chara/top.mdl"] = "top", ["chara/skin.tex"] = "clothed" }, "meta");
        var merged = Merge(clothed, new LookFiles(new Dictionary<string, string> { ["chara/body.mdl"] = "body", ["CHARA/skin.tex"] = "bare" }, "other"));
        if (merged.Files.Count != 3 || merged.Files["chara/body.mdl"] != "body" || merged.Files["chara/skin.tex"] != "clothed" || merged.Meta != "meta"
            || !merged.WithBody || Merge(clothed, null) != clothed)
            throw new InvalidOperationException("A look kept with its outfit shown adds the bare body's files, its own winning.");

        var own = saved with { PartnerOnly = false };
        if (!LacksBody(own) || !LacksBody(own with { Partner = null }) || LacksBody(own with { Partner = merged }) || LacksBody(saved))
            throw new InvalidOperationException("Only a look of the player's kept without the body under its outfit lacks it.");
    }
}
