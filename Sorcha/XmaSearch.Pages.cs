using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sorcha;

// XMA's JSON answers (search pages and mod pages) read into cards, details and files; pure, with SelfCheck cases.
internal sealed partial class XmaSearch
{
    // Whether a mod page (IsModPage) is marked NSFW.
    internal static bool IsNsfwPage(string json)
    {
        using var document = JsonDocument.Parse(json);
        return Flag(document.RootElement.GetProperty("mod"), "nsfw");
    }

    // A mod Sorcha does not show: NSFW unless the player is signed in with NSFW Content on (nsfw), and NSFL (gore and
    // the like, which XMA rates apart from NSFW) always.
    private static bool Hidden(JsonElement mod, bool nsfw) => Flag(mod, "nsfl") || !nsfw && Flag(mod, "nsfw");

    // The shown mods (Hidden) under a Sorcha part on a search page (searchResults), each saying whether XMA hosts its
    // file, the search's page count (searchSettings.results.total_pages) and the text XMA searched for
    // (searchSettings.basic_text).
    internal static (SearchItem[] Items, int TotalPages, string? Text) ReadSearch(string json, bool nsfw = false)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var items = new List<SearchItem>();
        foreach (var element in root.GetProperty("searchResults").EnumerateArray())
            if (element.ValueKind == JsonValueKind.Object && SearchMod(element, nsfw) is { } item)
                items.Add(item);
        var hasSettings = root.TryGetProperty("searchSettings", out var settings) && settings.ValueKind == JsonValueKind.Object;
        var totalPages = hasSettings && settings.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Object
            && Number(results, "total_pages") is { } count ? (int)Math.Clamp(count, 0, int.MaxValue) : 0;
        var text = hasSettings && settings.TryGetProperty("basic_text", out var echoed) && echoed.ValueKind == JsonValueKind.String ? echoed.GetString() : null;
        return (items.ToArray(), totalPages, text);
    }

    // A search result as a card whose file is read on click: shown (Hidden), a plain id and a part; Hosted with downloads
    // from XMA.
    private static SearchItem? SearchMod(JsonElement element, bool nsfw)
    {
        if (Hidden(element, nsfw) || IdText(element) is not { } id || !OnlineCatalog.IsSafeId(id))
            return null;
        try
        {
            return Describe(element, id, OnlineFile.Pending, string.Empty) is { } mod
                ? new SearchItem(mod, Number(element, "time_version_updated") ?? 0, (Number(element, "downloads") ?? 0) > 0)
                : null;
        }
        catch (Exception exception) when (exception is KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    // A mod page (/modid/<id>?json=true) as a card with its file, or null when it is not a one-click shown mod (Hidden)
    // under a Sorcha part: XMA must host a file of this mod in a package format Sorcha installs, or the page must link
    // to the mod on Heliosphere, or elsewhere is the file a Mega, Drive or Patreon link on the page holds
    // (ReadLinkedModAsync). A pose's file is a .pose or .cmp or an archive of them; Heliosphere only builds modpacks, so a
    // pose is never read from there.
    internal static OnlineMod? ReadMod(string json, bool nsfw = false, OnlineFile? elsewhere = null)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var mod = document.RootElement.GetProperty("mod");
            var type = Number(mod, "type");
            if (Hidden(mod, nsfw) || IdText(mod) is not { } id || !OnlineCatalog.IsSafeId(id)
                || (HostedFile(mod, id, type == TattooType, type == PoseType) ?? (type == PoseType ? null : HeliosphereFile(mod)) ?? elsewhere) is not { } file)
                return null;
            var version = mod.TryGetProperty("version", out var value) && value.ValueKind == JsonValueKind.String ? Clip(value.GetString()) : string.Empty;
            return Describe(mod, id, file, version);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    // Whether the answer is this mod's own page with the fields every card needs.
    internal static bool IsModPage(string json, string id)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("mod", out var mod) && mod.ValueKind == JsonValueKind.Object
                && IdText(mod) == id
                && mod.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String
                && mod.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.Number;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    // A mod page's details; empty ones when the page has none. The description is the creator's text, cut to
    // MaxDescription; pictures are the page's own, in its order, on XMA's picture server only; similar mods pass the
    // search's rules (SearchMod) and leave out the mod itself.
    internal static Details ReadDetails(string json, bool nsfw = false)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var mod = document.RootElement.GetProperty("mod");
            var id = IdText(mod);
            var similar = document.RootElement.TryGetProperty("similar_mods", out var similarMods) && similarMods.ValueKind == JsonValueKind.Array
                ? similarMods.EnumerateArray().Where(element => element.ValueKind == JsonValueKind.Object).Select(element => SearchMod(element, nsfw))
                    .OfType<SearchItem>().Where(item => item.Hosted && item.Mod.Id != id).DistinctBy(item => item.Mod.Id).Take(MaxSimilar).ToArray()
                : [];
            var description = mod.TryGetProperty("comments", out var comments) && comments.ValueKind == JsonValueKind.String
                ? comments.GetString()!.Trim() : string.Empty;
            var linked = LinkedIds(description, id);
            if (description.Length > MaxDescription)
                description = description[..MaxDescription].TrimEnd() + "...";
            var tags = mod.TryGetProperty("tags", out var tagList) && tagList.ValueKind == JsonValueKind.Array
                ? tagList.EnumerateArray().Where(tag => tag.ValueKind == JsonValueKind.String).Select(tag => Clip(tag.GetString()))
                    .Where(tag => tag.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxTags).ToArray()
                : [];
            var pictures = mod.TryGetProperty("images", out var images) && images.ValueKind == JsonValueKind.Object
                ? images.EnumerateObject().Select(image => image.Value)
                    .Where(image => image.ValueKind == JsonValueKind.Object && image.TryGetProperty("url", out var url) && url.ValueKind == JsonValueKind.String)
                    .OrderBy(image => Number(image, "order") ?? long.MaxValue)
                    .Select(image => image.GetProperty("url").GetString()!)
                    .Where(url => OnlineCatalog.IsSitePicture(Source, url))
                    .Take(MaxPictures).ToArray()
                : [];
            return new Details(description, tags, pictures, similar, linked);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return Details.Empty;
        }
    }

    // The fields a search result and a mod page share, as a card; null when it is under no Sorcha part.
    private static OnlineMod? Describe(JsonElement mod, string id, OnlineFile file, string version)
    {
        var name = Clip(mod.GetProperty("name").GetString());
        var affects = Clip(mod.TryGetProperty("affects", out var affected) && affected.ValueKind == JsonValueKind.String
            ? affected.GetString()!.Replace('_', ' ') : string.Empty);
        var type = mod.GetProperty("type").GetInt32();
        var parts = Parts(type, $"{name} {affects}");
        if (parts == ModCategory.None || name.Length == 0)
            return null;
        var author = mod.TryGetProperty("author", out var person) && person.ValueKind == JsonValueKind.Object
            && person.TryGetProperty("display_name", out var display) ? Clip(display.GetString()) : string.Empty;
        var thumbnail = mod.TryGetProperty("thumbnail", out var picture) && picture.ValueKind == JsonValueKind.String ? picture.GetString()! : string.Empty;
        return new OnlineMod(
            Source,
            id,
            $"https://{Source.Host}/modid/{id}",
            name,
            author.Length > 0 ? author : "Unknown",
            version,
            TypeName(type),
            affects,
            Races(mod),
            (Number(mod, "genders") ?? 0) switch { 1 => "Male", 2 => "Female", _ => "Unisex" },
            Day(Number(mod, "time_version_updated") ?? Number(mod, "time_published") ?? 0),
            parts,
            file,
            OnlineCatalog.IsSitePicture(Source, thumbnail) && !thumbnail.Contains("-default.", StringComparison.Ordinal) ? thumbnail : string.Empty);
    }

    // The primary download when XMA hosts it as a package, else the first other file XMA hosts as one (in the page's
    // order; XMA marks its own uploads with an upload_id and serves them under /modid/<id>/files/). looseTextures: a
    // texture on its own (.png, .dds, .tex) counts too, for a tattoo. poses: a .pose or .cmp on its own counts too, for a pose.
    private static OnlineFile? HostedFile(JsonElement mod, string id, bool looseTextures, bool poses)
    {
        foreach (var link in Links(mod, uploadsOnly: true))
        {
            if (!link.StartsWith($"/modid/{id}/files/", StringComparison.Ordinal))
                continue;
            var url = $"https://{Source.Host}{link}";
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !Source.OwnsPackage(url))
                continue;
            var fileName = SafeFileName(Uri.UnescapeDataString(uri.Segments[^1]));
            if (OnlineCatalog.IsBareFileName(fileName)
                && (ModPackage.IsInstallable(fileName) || looseTextures && ModPackage.IsTextureName(fileName) || poses && ModPackage.IsPoseName(fileName)))
                return new OnlineFile(fileName, 0, string.Empty, url);
        }
        return null;
    }

    // The first of the page's download links (the primary download, then the others in order) that is a mod page on
    // Heliosphere, as the package Sorcha builds from it. Heliosphere names no file, so it is named after the mod.
    private static OnlineFile? HeliosphereFile(JsonElement mod)
    {
        if (Links(mod, uploadsOnly: false).Select(HeliosphereLink.Parse).FirstOrDefault(link => link is not null) is not { } found)
            return null;
        var fileName = SafeFileName(Clip(mod.GetProperty("name").GetString())).TrimEnd('.', ' ') + ".pmp";
        return OnlineCatalog.IsBareFileName(fileName) ? new OnlineFile(fileName, 0, string.Empty, found.PageUrl) : null;
    }

    // A mod page that ReadMod finds no file for but whose download links (primary first) include a Mega, Google Drive or
    // Patreon post link: the mod with what the first such link holds (MegaClient.ChooseAsync: one API call;
    // DriveClient.ChooseAsync: a folder listing and one probe of the chosen file; PatreonClient.ChooseAsync: one read of
    // the post), named as the host names the file, or the mod's name as a .zip for a folder's or post's modpacks packed
    // into a bundle. Null when the page has no such link, the mod would not be shown anyway (the host is then not asked),
    // or the link holds nothing Sorcha installs (a members-only post included). Throws what LinkedFiles.IsReadFailure
    // accepts when the host does not answer.
    internal static async Task<OnlineMod?> ReadLinkedModAsync(string json, bool nsfw, MegaClient mega, DriveClient drive, PatreonClient patreon,
        CancellationToken cancellation)
    {
        var url = LinkedOf(json);
        var onMega = url is null ? null : MegaLink.Parse(url);
        var onDrive = url is null || onMega is not null ? null : DriveLink.Parse(url);
        var onPatreon = url is null || onMega is not null || onDrive is not null ? null : PatreonLink.Parse(url);
        var address = onMega?.Address ?? onDrive?.Address ?? onPatreon?.Address;
        // The card first with a stand-in file, so a mod that would not be shown costs no request to the host.
        if (address is null || ReadMod(json, nsfw, new OnlineFile("linked.pmp", 0, string.Empty, address)) is not { } mod)
            return null;
        var pick = onMega is not null ? await mega.ChooseAsync(onMega, cancellation).ConfigureAwait(false)
            : onDrive is not null ? await drive.ChooseAsync(onDrive, cancellation).ConfigureAwait(false)
            : await patreon.ChooseAsync(onPatreon!, cancellation).ConfigureAwait(false);
        if (pick is null)
            return null;
        var name = pick.IsBundle ? SafeFileName(mod.Name).TrimEnd('.', ' ') + ".zip" : SafeFileName(pick.Name);
        return OnlineCatalog.IsBareFileName(name) && name.Length <= MaxText && pick.Url.Length <= MaxText
            ? mod with { File = new OnlineFile(name, pick.Bytes, string.Empty, pick.Url) }
            : null;
    }

    // The site of a link LinkedOf found, and what the player is told when it does not answer.
    private static (string Site, string NotAnswering) LinkedSiteOf(string url)
        => DriveLink.Parse(url) is not null ? (DriveLink.Name, DriveClient.NotAnswering)
            : PatreonLink.Parse(url) is not null ? (PatreonLink.Name, PatreonClient.NotAnswering)
            : (MegaLink.Name, MegaClient.NotAnswering);

    // The first Mega, Google Drive or Patreon post link among a page's download links (the primary download, then the
    // others in order).
    internal static string? LinkedOf(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return Links(document.RootElement.GetProperty("mod"), uploadsOnly: false)
                .FirstOrDefault(link => MegaLink.Parse(link) is not null || DriveLink.Parse(link) is not null || PatreonLink.Parse(link) is not null);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    // The addresses of a page's primary download, then of its other links in the page's order (uploadsOnly: those XMA
    // marks as its own uploads, with an upload_id).
    private static IEnumerable<string> Links(JsonElement mod, bool uploadsOnly)
    {
        var candidates = new List<JsonElement>();
        if (mod.TryGetProperty("primary_download", out var primary) && primary.ValueKind == JsonValueKind.Object)
            candidates.Add(primary);
        if (mod.TryGetProperty("links", out var links) && links.ValueKind == JsonValueKind.Object)
            candidates.AddRange(links.EnumerateObject().Select(link => link.Value)
                .Where(link => link.ValueKind == JsonValueKind.Object
                    && (!uploadsOnly || link.TryGetProperty("upload_id", out var upload) && upload.ValueKind == JsonValueKind.Number))
                .OrderBy(link => Number(link, "order") ?? long.MaxValue));
        foreach (var candidate in candidates)
            if (candidate.TryGetProperty("link", out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: <= MaxText } link)
                yield return link;
    }

    // A name that becomes a file under Sorcha's folder. Characters Windows refuses (XMA keeps "5:15" or a slash a
    // creator typed) become '_', which also leaves no path separator.
    private static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string([.. name.Select(character => invalid.Contains(character) ? '_' : character)]).Trim();
    }

    // XMA's mod types (clientHelpers.js) as Sorcha parts. Face and gear mods are placed by the words in their name and
    // affected items, with the rules installed mods use (ModCatalog): a sculpt is a Face mod that also reshapes every
    // face part; anything else on the face is a HeadDetails mod. All of them list under Face (ModCatalog.FaceParts).
    internal static ModCategory Parts(int type, string text)
    {
        switch (type)
        {
            case 4:
                return ModCategory.Hair;
            case 3:
                if (ModCatalog.IsFaceSculpt(text))
                    return ModCategory.Face | ModCategory.Nose | ModCategory.Lips | ModCategory.Cheeks | ModCategory.Chin | ModCategory.HeadDetails;
                var face = ModCatalog.Classify(text, null);
                return face is ModCategory.Eyebrows or ModCategory.Eyes or ModCategory.Nose or ModCategory.Lips or ModCategory.Ears
                    or ModCategory.Cheeks or ModCategory.Chin or ModCategory.Skin ? face : ModCategory.HeadDetails;
            case 1:
                if (ModCatalog.ContainsAny(text, "piercing"))
                    return ModCategory.Piercings;
                var gear = ModCatalog.Classify(text, null);
                return gear.HasFlag(ModCategory.Clothing) ? gear : ModCategory.Clothing;
            case 2:
                return ModCatalog.ContainsAny(text, "skin", "texture", "scales") ? ModCategory.Skin : ModCategory.Body;
            case 12:
                return ModCategory.Body;
            case 10:
                return ModCategory.Tattoos;
            case MinionType:
                return ModCategory.Minions;
            case MountType:
                return ModCategory.Mounts;
            case AnimationType:
                return ModCategory.Emotes;
            case PoseType:
                return ModCategory.Poses;
            default:
                return ModCategory.None;
        }
    }

    private static string TypeName(int type)
        => type switch
        {
            1 => "Gear",
            2 => "Body Replacement",
            3 => "Face",
            4 => "Hair",
            10 => "Tattoo",
            12 => "Character Scaling",
            MinionType => "Minion",
            MountType => "Mount",
            AnimationType => "Animation",
            PoseType => "Pose",
            _ => "Other",
        };

    // XMA's race names, matched without spaces or case (one search answer had "A u Ra").
    private static string[] Races(JsonElement mod)
    {
        if (!mod.TryGetProperty("races", out var races) || races.ValueKind != JsonValueKind.Array)
            return [];
        static string Plain(string text) => new([.. text.Where(char.IsLetter).Select(char.ToLowerInvariant)]);
        var known = OnlineCatalog.Races.ToDictionary(Plain);
        return races.EnumerateArray()
            .Select(race => race.ValueKind == JsonValueKind.String && known.TryGetValue(Plain(race.GetString()!), out var name) ? name : null)
            .OfType<string>()
            .Distinct()
            .ToArray();
    }

    // XMA writes ids and times as numbers on mod pages and as strings in search results. An id becomes a folder and file
    // name and part of a page address, so only a positive number passes, in its plain form ("0123" gives "123").
    private static string? IdText(JsonElement element)
        => element.TryGetProperty("id", out var id) ? id.ValueKind switch
        {
            JsonValueKind.Number when id.TryGetInt64(out var value) && value > 0 => value.ToString(CultureInfo.InvariantCulture),
            JsonValueKind.String when long.TryParse(id.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0
                => value.ToString(CultureInfo.InvariantCulture),
            _ => null,
        } : null;

    // An id as IdText gives it, for the ids Sorcha's own files keep.
    internal static bool IsXmaId(string id)
        => long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0
            && value.ToString(CultureInfo.InvariantCulture) == id;

    // The mod id of an XMA mod page address as creators write it in an installed mod's Website (with or without
    // https:// and www.), else empty. A profile or any other page names no mod.
    internal static string ModIdOf(string address)
        => ModPageAddress().Match(address.Trim()) is { Success: true } found && IsXmaId(found.Groups["id"].Value)
            ? found.Groups["id"].Value : string.Empty;

    [GeneratedRegex(@"^(?:https?://)?(?:www\.)?xivmodarchive\.com/modid/(?<id>[0-9]+)(?:[/?#]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ModPageAddress();

    private static long? Number(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) ? value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt64(out var number) => number,
            JsonValueKind.String when long.TryParse(value.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) => number,
            _ => null,
        } : null;

    private static bool Flag(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static DateOnly Day(long milliseconds)
        => DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeMilliseconds(Math.Clamp(milliseconds, 0, 253402300799999)).UtcDateTime);

    private static string Clip(string? text)
    {
        text = (text ?? string.Empty).Trim();
        return text.Length <= MaxText ? text : text[..MaxText].TrimEnd();
    }
}
