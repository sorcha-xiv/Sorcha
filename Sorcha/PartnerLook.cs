using Newtonsoft.Json.Linq;

namespace Sorcha;

// A character's look copied for the studio's partner (SorchaWindow.Partner.cs): its Glamourer state, the files Penumbra
// serves it as redirects (game path -> a file on disk, or another game file for a swap) and its collection's meta, the
// way Penumbra's AddTemporaryMod takes them. Only files loaded when the copy is taken are in it (a hidden hat's are
// not), plus the models under its gear that its collection serves (ModelsUnderGear) and, when it shares a look, what its
// shared mods give where the copy has nothing (WithShared); animation files are left out so the partner plays the emote
// mod's. A copy lasts the session unless the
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

    // A look's kept files with the half they lack added from served, the files recorded with the outfit shown (WithGear)
    // or hidden (WithBody, the body under it); null when served adds no half. A look without files takes served as it is.
    // The outfit's file wins where both serve a path, and its meta is kept (one collection serves both).
    public static LookFiles? Complete(LookFiles? kept, LookFiles served)
    {
        if (kept is null)
            return served;
        if (!(served.WithBody && !kept.WithBody) && !(served.WithGear && !kept.WithGear))
            return null;
        var (clothed, bare) = kept.WithGear ? (kept, served) : (served, kept);
        var files = new Dictionary<string, string>(bare.Files, StringComparer.OrdinalIgnoreCase);
        foreach (var (gamePath, file) in clothed.Files)
            files[gamePath] = file;
        return new LookFiles(files, clothed.Meta, kept.WithBody || served.WithBody, kept.WithGear || served.WithGear);
    }

    // The copy with the files its character's shared look gives (PenumbraPreview.SharedLookFiles) where the copy has
    // none: what the character is served now wins, and the share adds what it does not load, such as the body under its
    // outfit. Its meta stays the copy's, since a sync plugin sends the whole collection's.
    public PartnerLook WithShared(IReadOnlyDictionary<string, string> shared)
    {
        var files = new Dictionary<string, string>(shared, StringComparer.OrdinalIgnoreCase);
        foreach (var (gamePath, file) in Files)
            files[gamePath] = file;
        return this with { Files = files };
    }

    // A share only changes redirects. A new plan can still give the same files, for example when the copy wins.
    public bool HasSameFiles(IReadOnlyDictionary<string, string> other)
        => Files.Count == other.Count && other.All(pair => Files.TryGetValue(pair.Key, out var file)
            && string.Equals(pair.Value, file, StringComparison.OrdinalIgnoreCase));

    // A look of the player's that a partner wears without the files of the body under its outfit, or of its outfit: kept
    // before looks recorded them, or not shown the other way in the studio since its save, which records the missing half
    // (SorchaWindow.Recipes.cs). A partner look is a copy and is never completed.
    public static bool LacksBody(AppearanceRecipe look) => !look.PartnerOnly && look.Partner?.WithBody != true;

    public static bool LacksGear(AppearanceRecipe look) => !look.PartnerOnly && look.Partner?.WithGear != true;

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

    // The models a character shows where its chest, hand, leg and foot gear is hidden: the body models of each body folder
    // its copied files use, and the Emperor's New models (the invisible gear a partner wears with its outfit hidden,
    // GlamourerPreview.Unclothed) for each race its body and gear models use, since the game may draw that gear from the
    // race's own models or a shared one. A dressed character loads none of them, so a copy asks the character's collection
    // for them (PenumbraPreview.CopyCharacter); body mods replace both and come with gear made for them, so the skin
    // materials those models use are usually in the copy already.
    public static string[] ModelsUnderGear(IEnumerable<string> gamePaths)
    {
        var bodies = new SortedSet<(string Race, string Body)>();
        var races = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var gamePath in gamePaths)
            switch (gamePath.ToLowerInvariant().Split('/'))
            {
                case ["chara", "human", { Length: 5 } race, "obj", "body", { Length: 5 } body, ..]:
                    bodies.Add((race, body));
                    races.Add(race);
                    break;
                case ["chara", "equipment", _, "model", { Length: > 5 } model]:
                    races.Add(model[..5]);
                    break;
            }
        var emperors = $"e{GlamourerPreview.BareModelSet:D4}";
        return [.. bodies.SelectMany(folder => BareSlots.Select(slot =>
                $"chara/human/{folder.Race}/obj/body/{folder.Body}/model/{folder.Race}{folder.Body}_{slot}.mdl")),
            .. races.SelectMany(race => BareSlots.Select(slot => $"chara/equipment/{emperors}/model/{race}{emperors}_{slot}.mdl"))];
    }

    private static readonly string[] BareSlots = ["top", "glv", "dwn", "sho"];

    // A model ModelsUnderGear asks for: a dressed character loads none of them.
    public static bool IsModelUnderGear(string gamePath) => IsBodyModel(gamePath) || EmperorsSlot(gamePath) is not null;

    private static bool IsBodyModel(string gamePath)
        => gamePath.ToLowerInvariant().Split('/') is ["chara", "human", _, "obj", "body", _, "model", ..];

    // The slot (top, glv, dwn, sho) of an Emperor's New model, else null. A partner with its outfit hidden loads one race's
    // model per slot, whichever the game picks, so a copy holding several races' models never loads them all.
    public static string? EmperorsSlot(string gamePath)
        => gamePath.ToLowerInvariant().Split('/') is ["chara", "equipment", var set, "model", var model]
            && set == $"e{GlamourerPreview.BareModelSet:D4}" && model.EndsWith(".mdl", StringComparison.Ordinal)
            && model[..^4].Split('_') is [_, var slot] && BareSlots.Contains(slot)
            ? slot
            : null;

    // Game paths counted by kind and file type, most first ("gear .tex 12, weapon .mdl 2"), so a test that finds a copy's
    // files missing says which part of the look lost them without naming any file.
    public static string DescribeKinds(IEnumerable<string> gamePaths)
        => string.Join(", ", gamePaths.GroupBy(KindOf).OrderByDescending(group => group.Count()).ThenBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => $"{group.Key} {group.Count()}"));

    private static string KindOf(string gamePath)
    {
        var parts = gamePath.Replace('\\', '/').ToLowerInvariant().Split('/');
        var kind = parts switch
        {
            ["chara", "equipment", ..] => "gear",
            ["chara", "accessory", ..] => "accessories",
            ["chara", "weapon", ..] => "weapon",
            ["chara", "human", _, "obj", var part, ..] => part,
            ["chara", "human", _, "skeleton", ..] => "skeleton",
            ["chara", "common", ..] => "common",
            ["chara", var other, ..] => other,
            _ => parts[0],
        };
        return $"{kind} {Path.GetExtension(parts[^1])}";
    }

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

        var kinds = DescribeKinds(["chara/equipment/e0001/texture/v01_c0201e0001_top_n.tex", "chara/equipment/e0002/texture/v01_c0201e0002_dwn_n.tex",
            "chara/human/c0201/obj/hair/h0001/model/c0201h0001_hir.mdl", "chara/weapon/w0101/obj/body/b0001/model/w0101b0001.mdl", "vfx/common/eff/x.avfx"]);
        if (kinds != "gear .tex 2, hair .mdl 1, vfx .avfx 1, weapon .mdl 1")
            throw new InvalidOperationException($"Game paths count by kind and file type, most first: {kinds}");

        var models = ModelsUnderGear(["chara/human/c0401/obj/body/b0001/material/v0001/mt_c0401b0001_bibo.mtrl", "chara/human/c0401/obj/body/b0001/texture/c0401b0001_d.tex",
            "chara/equipment/e6108/model/c0201e6108_top.mdl", "chara/equipment/e6108/texture/v01_c0201e6108_top_n.tex", "yab/skin.tex"]);
        if (!models.SequenceEqual(["chara/human/c0401/obj/body/b0001/model/c0401b0001_top.mdl", "chara/human/c0401/obj/body/b0001/model/c0401b0001_glv.mdl",
                "chara/human/c0401/obj/body/b0001/model/c0401b0001_dwn.mdl", "chara/human/c0401/obj/body/b0001/model/c0401b0001_sho.mdl",
                "chara/equipment/e0279/model/c0201e0279_top.mdl", "chara/equipment/e0279/model/c0201e0279_glv.mdl",
                "chara/equipment/e0279/model/c0201e0279_dwn.mdl", "chara/equipment/e0279/model/c0201e0279_sho.mdl",
                "chara/equipment/e0279/model/c0401e0279_top.mdl", "chara/equipment/e0279/model/c0401e0279_glv.mdl",
                "chara/equipment/e0279/model/c0401e0279_dwn.mdl", "chara/equipment/e0279/model/c0401e0279_sho.mdl"])
            || !models.All(IsModelUnderGear) || IsModelUnderGear("chara/human/c0401/obj/body/b0001/material/v0001/mt_c0401b0001_a.mtrl")
            || IsModelUnderGear("chara/equipment/e6108/model/c0201e6108_top.mdl") || EmperorsSlot("chara/equipment/e0279/model/c0401e0279_dwn.mdl") != "dwn"
            || EmperorsSlot("chara/equipment/e0279/texture/v01_c0401e0279_top_n.tex") is not null || ModelsUnderGear(["yab/skin.tex"]).Length != 0)
            throw new InvalidOperationException("A copy asks for the body models of each body folder its files use and the Emperor's New models of each race, and only those.");

        var gone = Path.Combine(Path.GetTempPath(), $"SorchaGone-{Guid.NewGuid():N}.mdl");
        var saved = new AppearanceRecipe(2, Guid.NewGuid().ToString("N"), "Friend", "{\"Customize\":{\"Gender\":{\"Value\":1,\"Apply\":false}}}", [],
            Partner: new LookFiles(new Dictionary<string, string> { ["chara/a.mdl"] = gone, ["chara/b.mdl"] = "chara/c.mdl" }, "meta"), PartnerOnly: true);
        if (Saved(saved) is not ({ Gender: 1, Meta: "meta", Files.Count: 1 } look, 1) || look.Files["chara/b.mdl"] != "chara/c.mdl"
            || look.State["Customize"]?["Gender"]?["Apply"]?.Value<bool>() != true || Saved(saved with { Partner = null, PartnerOnly = false }) is not null)
            throw new InvalidOperationException("A saved look dresses the partner with its state marked applied and the files still there, and counts the rest.");

        var clothed = new LookFiles(new Dictionary<string, string> { ["chara/top.mdl"] = "top", ["chara/skin.tex"] = "clothed" }, "meta");
        var bare = new LookFiles(new Dictionary<string, string> { ["chara/body.mdl"] = "body", ["CHARA/skin.tex"] = "bare" }, "other", WithBody: true, WithGear: false);
        var merged = Complete(clothed, bare);
        if (merged is not { Files.Count: 3, Meta: "meta", WithBody: true, WithGear: true } || merged.Files["chara/body.mdl"] != "body" || merged.Files["chara/skin.tex"] != "clothed"
            || Complete(bare, clothed) is not { Files.Count: 3, Meta: "meta", WithBody: true, WithGear: true } reversed || reversed.Files["chara/skin.tex"] != "clothed"
            || Complete(clothed, clothed) is not null || Complete(bare, bare) is not null || Complete(merged, bare) is not null || Complete(merged, clothed) is not null
            || Complete(null, bare) != bare)
            throw new InvalidOperationException("A look's files gain only the half they lack, the outfit's files winning.");

        var copy = new PartnerLook("Friend", new JObject(), new Dictionary<string, string> { ["chara/skin.tex"] = "synced" }, "meta");
        var shared = copy.WithShared(new Dictionary<string, string> { ["chara/body.mdl"] = "mod body", ["CHARA/skin.tex"] = "mod skin" });
        if (shared.Files.Count != 2 || shared.Files["chara/body.mdl"] != "mod body" || shared.Files["chara/skin.tex"] != "synced" || shared.Meta != "meta")
            throw new InvalidOperationException("A shared look adds the files a copy lacks, the copy's own winning.");

        if (shared.HasSameFiles(copy.Files) || shared.HasSameFiles(copy.WithShared(new Dictionary<string, string> { ["chara/body.mdl"] = "new body" }).Files)
            || !shared.HasSameFiles(copy.WithShared(new Dictionary<string, string> { ["CHARA/body.mdl"] = "mod body" }).Files))
            throw new InvalidOperationException("Only added, removed or replaced files need a shared partner redraw.");

        var own = saved with { PartnerOnly = false };
        if (!LacksBody(own) || !LacksBody(own with { Partner = null }) || LacksBody(own with { Partner = merged }) || LacksBody(saved)
            || LacksGear(own) || !LacksGear(own with { Partner = null }) || !LacksGear(own with { Partner = bare }) || LacksGear(own with { Partner = merged })
            || LacksGear(saved with { Partner = bare }))
            throw new InvalidOperationException("Only a look of the player's kept without the body under its outfit, or without its outfit, lacks it.");
    }
}
