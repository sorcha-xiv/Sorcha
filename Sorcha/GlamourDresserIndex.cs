using System.Globalization;
using System.Text.Json;

namespace Sorcha;

// Glamour Dresser's one-click mods as one published file. The site's REST API cannot filter by category, race or slot
// and few of its mods install in one click, so no player reads it: tools\Update-GlamourDresserIndex.ps1, run daily by
// the glamourdresser-index workflow, reads the catalog (newest first, only what is new since its last run) and publishes
// this index on the public repository's glamourdresser-index branch, and every player downloads that one file
// (GlamourDresserMods). The index keeps the site's own facts, its terms as the slugs of its class_list; this class maps
// them onto Sorcha's parts, races and bodies, and OnlineCatalog checks the result like any listing.
//
// { "version": 1, "mods": [ { "id": 278071, "page", "name", "author", "updated": "yyyy-MM-dd", "file", "image",
//   "affects", "categories": ["hair"], "slots": ["head"], "races": ["miqote"], "genders": ["female"], "bodies": ["yab"] } ] }
// file is a package on the site's download server, or a Mega, Google Drive or Patreon link whose file is chosen when
// the card is checked or clicked (GlamourDresserMods.ResolveAsync); image is a picture on the download server or empty.
internal static class GlamourDresserIndex
{
    public const int Version = 1;
    public const string Address = "https://raw.githubusercontent.com/sorcha-xiv/Sorcha/glamourdresser-index/index.json";

    // Every part Parts may give: Glamour Dresser's tab shows on the parts it has a category or gear slot for only.
    public const ModCategory ListedParts = ModCategory.Hair | ModCatalog.FaceParts | ModCatalog.BodyParts | ModCategory.Clothing
        | ModCategory.Headwear | ModCategory.Chest | ModCategory.Hands | ModCategory.Legs | ModCategory.Feet | ModCategory.Accessories
        | ModCategory.Piercings | ModCategory.Emotes | ModCategory.Mounts | ModCategory.Minions | ModCategory.Other;

    private static readonly ModSource Source = ModSources.GlamourDresser;

    // The site's race terms (mod_race-<slug>) by the listing's race names.
    private static readonly Dictionary<string, string> RaceSlugs = new(StringComparer.Ordinal)
    {
        ["midlander"] = "Midlander",
        ["highlander"] = "Highlander",
        ["miqote"] = "Miqo'te",
        ["elezen"] = "Elezen",
        ["roegadyn"] = "Roegadyn",
        ["lalafell"] = "Lalafell",
        ["aura"] = "Au Ra",
        ["viera"] = "Viera",
        ["hrothgar"] = "Hrothgar",
    };

    public static bool IsAddress(Uri uri) => uri.AbsoluteUri == Address;

    // The index's mods as listing entries, keeping only those OnlineCatalog accepts; skipped counts the rest. Throws
    // InvalidDataException for an index of another version and JsonException for one that is not JSON.
    public static IReadOnlyList<OnlineMod> Parse(string json, out int skipped)
    {
        var mods = new List<OnlineMod>();
        var refused = 0;
        using (var document = JsonDocument.Parse(json))
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number
                || !version.TryGetInt32(out var number) || number != Version)
                throw new InvalidDataException($"The Glamour Dresser index is not a version {Version} index.");
            if (!root.TryGetProperty("mods", out var listed) || listed.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("The Glamour Dresser index has no mods array.");
            foreach (var element in listed.EnumerateArray())
            {
                if (TryRead(element) is { } mod)
                    mods.Add(mod);
                else
                    refused++;
            }
        }
        // The one check every listing passes (safe ids, pages and files on the site's hosts, no repeated id).
        var listing = OnlineCatalog.Parse(OnlineCatalog.Write(Source, mods), out var invalid);
        skipped = refused + invalid;
        return listing;
    }

    private static OnlineMod? TryRead(JsonElement element)
    {
        try
        {
            var name = Clip(element.GetProperty("name").GetString());
            var affects = Clip(element.TryGetProperty("affects", out var affected) ? affected.GetString() : null);
            var categories = Slugs(element, "categories");
            var parts = Parts(categories, Slugs(element, "slots"), $"{name} {affects}");
            var file = FileFor(name, element.GetProperty("file").GetString() ?? string.Empty);
            if (parts == ModCategory.None || name.Length == 0 || file is null)
                return null;
            var author = Clip(element.TryGetProperty("author", out var person) ? person.GetString() : null);
            var image = element.TryGetProperty("image", out var picture) && picture.GetString() is { } url && OnlineCatalog.IsSitePicture(Source, url) ? url : string.Empty;
            var races = Slugs(element, "races").Select(slug => RaceSlugs.GetValueOrDefault(slug)).OfType<string>().ToHashSet();
            var genders = Slugs(element, "genders");
            return new OnlineMod(
                Source,
                element.GetProperty("id").GetInt64().ToString(CultureInfo.InvariantCulture),
                element.GetProperty("page").GetString() ?? string.Empty,
                name,
                author.Length > 0 ? author : "Unknown",
                string.Empty,
                TypeName(categories),
                affects,
                [.. OnlineCatalog.Races.Where(races.Contains)],
                genders.Contains("female") == genders.Contains("male") ? "Unisex" : genders.Contains("female") ? "Female" : "Male",
                DateOnly.ParseExact(element.GetProperty("updated").GetString() ?? string.Empty, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                parts,
                file,
                image)
            {
                Bodies = [.. Slugs(element, "bodies").Select(BodyFor).OfType<string>().Distinct()],
            };
        }
        catch (Exception exception) when (exception is KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    // The site's categories (and a gear mod's slots) as Sorcha parts. Its other categories (props, furniture, presets,
    // resources, plugins, everything else) are on no Sorcha list.
    internal static ModCategory Parts(IReadOnlyCollection<string> categories, IReadOnlyCollection<string> slots, string text)
    {
        var parts = ModCategory.None;
        foreach (var category in categories)
        {
            parts |= category switch
            {
                "hair" or "hat-compat-hair" => ModCategory.Hair,
                "face" => ModCatalog.FaceModParts(text),
                "skin" => ModCategory.Skin,
                "body-replacement" => ModCatalog.BodyModParts(text),
                "gear" => ModCatalog.GearModParts(text) | SlotParts(slots),
                "accessory" => ModCatalog.ContainsAny(text, "piercing") ? ModCategory.Piercings : ModCategory.Clothing | ModCategory.Accessories,
                "animation" => ModCategory.Emotes,
                "minion" => ModCategory.Minions,
                "mount" => ModCategory.Mounts,
                "weapon" => ModCategory.Other,
                _ => ModCategory.None,
            };
        }
        return parts;
    }

    // A gear mod's slots (mod_gear_slot-<slug>) as the slot categories installed gear has, all within Clothing.
    private static ModCategory SlotParts(IEnumerable<string> slots)
        => slots.Aggregate(ModCategory.None, (parts, slot) => parts | slot switch
        {
            "head" => ModCategory.Clothing | ModCategory.Headwear,
            "chest" => ModCategory.Clothing | ModCategory.Chest,
            "arms" => ModCategory.Clothing | ModCategory.Hands,
            "legs" => ModCategory.Clothing | ModCategory.Legs,
            "feet" => ModCategory.Clothing | ModCategory.Feet,
            "necklace" or "earrings" or "wrist" or "rings" or "left-ring-rings" or "right-ring-rings" or "facewear" => ModCategory.Clothing | ModCategory.Accessories,
            _ => ModCategory.None,
        });

    private static string TypeName(IReadOnlyList<string> categories)
        => categories.Select(category => category switch
        {
            "hair" or "hat-compat-hair" => "Hair",
            "face" => "Face",
            "skin" => "Skin",
            "body-replacement" => "Body Replacement",
            "gear" => "Gear",
            "accessory" => "Accessory",
            "animation" => "Animation",
            "minion" => "Minion",
            "mount" => "Mount",
            "weapon" => "Weapon",
            _ => null,
        }).OfType<string>().FirstOrDefault() ?? "Mod";

    // The site's body terms (mod_body-<slug>) as the body mods Sorcha tells apart (BodyMods), named the way BodyMods
    // matches installed bodies: a Bibo+ or TBSE variant counts as Bibo+ or TBSE, except Tre, which has its own label.
    private static string? BodyFor(string slug)
        => slug switch
        {
            "bibo-tre" => "Tre",
            "rue" => "RUE+",
            "yab" => "YAB",
            "lavabod" => "Lavabod",
            "larue" => "LaRue",
            "bimbo" => "Bimbo+",
            "neolithe" => "Neolithe",
            "tight-firm-gen-3" => "Gen3",
            "the-body-se" => "TBSE",
            _ when slug == "bibo" || slug.StartsWith("bibo-", StringComparison.Ordinal) => "Bibo+",
            _ when slug.StartsWith("tbse-", StringComparison.Ordinal) => "TBSE",
            _ => null,
        };

    // The package a click installs: a file on the download server under its own name, or a Mega, Drive or Patreon link
    // under the mod's name until its file is chosen. Any other address (Ko-fi, Payhip, a shop, XIV Mod Archive, whose
    // mods its own tab lists) is no one-click package.
    private static OnlineFile? FileFor(string modName, string url)
    {
        if (url.Length > OnlineCatalog.MaxTextLength || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return null;
        if (Source.OwnsDownload(url))
        {
            var name = OnlineCatalog.SafeFileName(Uri.UnescapeDataString(uri.Segments[^1]));
            return OnlineCatalog.IsBareFileName(name) && ModPackage.IsInstallable(name) ? new OnlineFile(name, 0, string.Empty, url) : null;
        }
        var link = MegaLink.Parse(url)?.Address ?? DriveLink.Parse(url)?.Address ?? PatreonLink.Parse(url)?.Address;
        var placeholder = OnlineCatalog.SafeFileName(modName).TrimEnd('.', ' ') + ".zip";
        return link is not null && OnlineCatalog.IsBareFileName(placeholder) ? new OnlineFile(placeholder, 0, string.Empty, link) : null;
    }

    // Whether the mod's file is behind a Mega, Drive or Patreon link, which is read to choose the file (GlamourDresserMods).
    public static bool IsLinked(OnlineMod mod)
        => mod.Source == Source && mod.File.IsDownload && ModSource.IsLinkElsewhere(mod.File.Url);

    private static string[] Slugs(JsonElement element, string name)
        => element.TryGetProperty(name, out var list)
            ? [.. list.EnumerateArray().Select(slug => slug.GetString() ?? string.Empty).Where(slug => slug.Length > 0)]
            : [];

    private static string Clip(string? text)
    {
        var value = text?.Trim() ?? string.Empty;
        return value.Length <= OnlineCatalog.MaxTextLength ? value : value[..OnlineCatalog.MaxTextLength].TrimEnd();
    }

#if DEBUG
    public static void SelfCheck()
    {
        const string page = "https://www.glamourdresser.com/mods/";
        const string common = "\"author\": \"SP\", \"updated\": \"2026-12-20\", \"image\": \"\", \"affects\": \"\"";
        // Mods 278071, 277980 and 277976 as the site lists them (12-2026), and links of the forms its mods use.
        var mods = Parse($$"""
            {
              "version": 1,
              "mods": [
                { "id": 278071, "page": "{{page}}scruffy-estinien", "name": "Scruffy Estinien", {{common}}, "file": "https://armoire.glamourdresser.com/2026/12/Scruffy-Estinien.pmp",
                  "categories": ["hair"], "slots": [], "races": ["elezen"], "genders": ["male"], "bodies": [] },
                { "id": 277976, "page": "{{page}}frostfang-shirtless-edit", "name": "Frostfang Shirtless Edit", "author": "", "updated": "2026-12-19",
                  "image": "https://armoire.glamourdresser.com/2026/12/frostfang-768x432.png", "affects": "Frostfang Coat",
                  "file": "https://armoire.glamourdresser.com/2026/12/Frostfang-Shirtless-Edit.ttmp2",
                  "categories": ["gear"], "slots": ["chest", "arms"], "races": ["midlander", "highlander", "miqote", "elezen", "roegadyn", "lalafell", "aura", "viera", "hrothgar"],
                  "genders": ["female", "male"], "bodies": ["yab", "bibo-tre", "tbse-x", "bibo-nymph", "vanilla"] },
                { "id": 3, "page": "{{page}}tre", "name": "Blue Project", {{common}}, "file": "https://www.patreon.com/LuxMods/posts/blue-project-tre-178769164",
                  "categories": ["gear"], "slots": ["head"], "races": [], "genders": ["female"], "bodies": [] },
                { "id": 4, "page": "{{page}}kofi", "name": "Shop", {{common}}, "file": "https://ko-fi.com/s/5ae01a12bc", "categories": ["hair"], "slots": [], "races": [], "genders": [], "bodies": [] },
                { "id": 5, "page": "{{page}}xma", "name": "On XMA", {{common}}, "file": "https://www.xivmodarchive.com/modid/1", "categories": ["hair"], "slots": [], "races": [], "genders": [], "bodies": [] },
                { "id": 6, "page": "{{page}}prop", "name": "Toothpick", {{common}}, "file": "https://armoire.glamourdresser.com/2026/12/Toothpick.ttmp2", "categories": ["prop"], "slots": [], "races": [], "genders": [], "bodies": [] },
                { "id": 7, "page": "https://www.glamourdresser.com.evil.example/mods/x", "name": "Other host", {{common}}, "file": "https://armoire.glamourdresser.com/a.pmp", "categories": ["hair"], "slots": [], "races": [], "genders": [], "bodies": [] },
                { "id": 8, "page": "{{page}}picture", "name": "Picture as file", {{common}}, "file": "https://armoire.glamourdresser.com/2026/12/a.png", "categories": ["hair"], "slots": [], "races": [], "genders": [], "bodies": [] },
                { "id": 278071, "page": "{{page}}again", "name": "Repeated", {{common}}, "file": "https://armoire.glamourdresser.com/b.pmp", "categories": ["hair"], "slots": [], "races": [], "genders": [], "bodies": [] },
                { "id": "9", "name": "Missing fields" }
              ]
            }
            """, out var skipped);
        if (mods is not [var hair, var gear, var linked] || skipped != 7)
            throw new InvalidOperationException("The Glamour Dresser index must keep only one-click mods on its own pages, once each.");
        if (hair.Key != "gd/278071" || hair.Parts != ModCategory.Hair || hair.BaseModel != "Male" || hair.Races is not ["Elezen"] || hair.Bodies.Length != 0
            || hair.File.Name != "Scruffy-Estinien.pmp" || IsLinked(hair) || hair.ImageUrl.Length != 0 || hair.Type != "Hair" || hair.FileSite != "Glamour Dresser")
            throw new InvalidOperationException("A hosted Glamour Dresser mod must list its file, part, body and race.");
        if (gear.Parts != (ModCategory.Clothing | ModCategory.Chest | ModCategory.Hands) || gear.BaseModel != "Unisex" || gear.Races.Length != OnlineCatalog.Races.Length
            || !gear.Bodies.SequenceEqual(["YAB", "Tre", "TBSE", "Bibo+"]) || gear.Author != "Unknown" || gear.ImageUrl.Length == 0 || gear.Updated != new DateOnly(2026, 12, 19))
            throw new InvalidOperationException("A Glamour Dresser gear mod must list its slots, bodies and picture.");
        if (linked.File.Url != "https://www.patreon.com/posts/178769164" || linked.File.Name != "Blue Project.zip" || !IsLinked(linked)
            || linked.FileSite != PatreonLink.Name || linked.Parts != (ModCategory.Clothing | ModCategory.Headwear) || linked.BaseModel != "Female")
            throw new InvalidOperationException("A Glamour Dresser mod behind a Patreon post must wait for its file to be chosen.");

        var any = new OnlineFilter(string.Empty, string.Empty, string.Empty);
        if (!OnlineCatalog.Matches(gear, ModCategory.Clothing, any with { BodyMod = "Tre" }) || OnlineCatalog.Matches(gear, ModCategory.Clothing, any with { BodyMod = "RUE+" })
            || !OnlineCatalog.Matches(linked, ModCategory.Clothing, any with { BodyMod = "RUE+" }))
            throw new InvalidOperationException("A body mod filter must keep mods made for that body and mods that name none.");
        if (OnlineCatalog.Parse(OnlineCatalog.Write(Source, mods), out var rewrittenSkipped) is not [_, { Bodies: ["YAB", "Tre", "TBSE", "Bibo+"] }, _] || rewrittenSkipped != 0)
            throw new InvalidOperationException("A listing must keep a mod's body mods.");

        if (Parts(["face"], [], "Head Hound face 1") != ModCatalog.FaceModParts("face 1") || Parts(["skin"], [], "Scales") != ModCategory.Skin
            || Parts(["accessory"], ["earrings"], "Sorg piercing set") != ModCategory.Piercings || Parts(["accessory"], ["necklace"], "Choker") != (ModCategory.Clothing | ModCategory.Accessories)
            || Parts(["animation"], [], "Dance") != ModCategory.Emotes || Parts(["prop", "furniture"], [], "Chair") != ModCategory.None
            || (Parts(["hair", "hat-compat-hair", "face", "skin", "body-replacement", "gear", "accessory", "animation", "minion", "mount", "weapon"], [], "x") & ~ListedParts) != 0)
            throw new InvalidOperationException("Glamour Dresser's categories must map onto the parts its tab shows on.");
        foreach (var header in new[] { "\"version\": 2, \"mods\": []", "\"version\": 1" })
        {
            try
            {
                Parse($"{{ {header} }}", out _);
                throw new InvalidOperationException("An index of another version or without mods must be refused.");
            }
            catch (InvalidDataException)
            {
            }
        }
    }
#endif
}
