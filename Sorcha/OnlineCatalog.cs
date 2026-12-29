using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Sorcha;

// The package a listing names for a mod: a bare file name, and either its size and SHA-256 (lowercase; a file placed
// outside Sorcha, like /sorcha test tryout's generated one) or the address Sorcha downloads it from (Url, on the source's package host;
// Sha256 empty, Bytes 0 when the site does not say). Identity tells versions of a file apart in caches: the hash, or
// for a downloaded file a hash of its address, since a site that changes a file uploads it under a new address.
internal sealed record OnlineFile(string Name, long Bytes, string Sha256, string Url = "")
{
    // A card shown before its file is known: XIV Mod Archive's search results name no files, so XmaSearch reads the
    // file from the mod's page on the player's click. Never written to a listing.
    public static OnlineFile Pending { get; } = new(string.Empty, 0, string.Empty);

    public string Identity { get; } = Sha256.Length > 0 ? Sha256 : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Url)));

    // Only shared Heliosphere entries use a named build. They never enter an XMA listing.
    public string? HeliosphereVariant { get; init; }

    public bool IsDownload => Url.Length > 0;

    public bool IsPending => Name.Length == 0;
}

// One mod as its site lists it, whatever the site. Id is the site's own id and also a folder name under the listing's
// folder; Key tells mods of different sites apart. PageUrl is on the source's own host (ModSource.OwnsPage). Parts are
// the Sorcha categories it is listed under; a face sculpt is listed under every face part because it reshapes all of
// them. Only mods whose package Sorcha can install with one click are listed; a mod sold or hosted where Sorcha cannot
// download it is left out rather than sent through the player's browser.
internal sealed record OnlineMod(
    ModSource Source,
    string Id,
    string PageUrl,
    string Name,
    string Author,
    string Version,
    string Type,
    string Affects,
    string[] Races,
    string BaseModel,
    DateOnly Updated,
    ModCategory Parts,
    OnlineFile File,
    string ImageUrl = "")
{
    public string Key => $"{Source.Key}/{Id}";

    // The body mods (BodyMods labels) the site says the mod is made for; empty when it does not say. Glamour Dresser's
    // listing has them. An XIV Mod Archive page has them in its tags or description, kept only when its title names none
    // (BodyFit.PageBodies): its search filters by body mod itself.
    public string[] Bodies { get; init; } = [];

    // Where the package comes from: Heliosphere, Mega, Google Drive or Patreon for an XMA mod whose package Sorcha gets
    // there (only their mod pages and links pass as such a package, ModSource.OwnsPackage, and MegaLink.Address,
    // DriveLink.Address and PatreonLink.Address are on mega.nz, drive.google.com and www.patreon.com), else the mod's own
    // site.
    public string FileSite => File.Url.StartsWith($"https://{HeliosphereLink.Host}/", StringComparison.Ordinal) ? HeliosphereLink.Name
        : File.Url.StartsWith($"https://{MegaLink.Host}/", StringComparison.Ordinal) ? MegaLink.Name
        : File.Url.StartsWith($"https://{DriveLink.Host}/", StringComparison.Ordinal) ? DriveLink.Name
        : File.Url.StartsWith($"https://{PatreonLink.Host}/", StringComparison.Ordinal) ? PatreonLink.Name
        : Source.Name;
}

// The player's filters on the part list's site tabs. Empty strings mean "any".
internal sealed record OnlineFilter(string Search, string BaseModel, string Race, string BodyMod = "");

// Pure rules for the online mod list: reading a listing, filtering it, and the text shown on its cards. Every site's
// mods arrive as one listing format (version 2), so the rest of Sorcha never asks which site a mod came from except to
// name it. A listing is a JSON object { "version": 2, "source": <ModSource.Key>, "mods": [...] }; each mod has id,
// page, name, author, version (may be empty), type, affects, races, baseModel, updated (yyyy-MM-dd), parts, file,
// and either bytes and sha256 or url (on the source's package host, ModSource.OwnsPackage; bytes optional), and may
// have image, a picture address on the download host, and bodies (BodyMods labels). No listing ships: Glamour
// Dresser's is written from its published index (GlamourDresserMods), XmaSearch keeps the XIV Mod Archive files its
// clicks found in this format (files.json) but shows its mods a search page at a time, and /sorcha test tryout lists one
// generated mod. OnlineLibrary does the file work and finds a placed picture by mod id first.
internal static class OnlineCatalog
{
    public const int ListingVersion = 2;
    public static readonly string[] BaseModels = ["Female", "Male", "Unisex"];
    public static readonly string[] Races = ["Midlander", "Highlander", "Miqo'te", "Elezen", "Roegadyn", "Lalafell", "Au Ra", "Viera", "Hrothgar"];

    // The longest text field or address a listing keeps (XmaSearch clips to it too, so files.json reads back whole).
    public const int MaxTextLength = 300;
    private const int MaxIdLength = 64;
    private static readonly JsonDocumentOptions JsonOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    // Reads a listing and keeps only well-formed entries: the file is untrusted input like the packages it names.
    // Skipped counts entries that were dropped. Throws InvalidDataException for a listing of another version or of a
    // source Sorcha does not know.
    public static IReadOnlyList<OnlineMod> Parse(string json, out int skipped)
    {
        skipped = 0;
        using var document = JsonDocument.Parse(json, JsonOptions);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("version", out var version) || version.ValueKind != JsonValueKind.Number
            || !version.TryGetInt32(out var number) || number != ListingVersion)
            throw new InvalidDataException($"The listing is not a version {ListingVersion} listing.");
        if (!root.TryGetProperty("source", out var key) || key.ValueKind != JsonValueKind.String || ModSources.Find(key.GetString()!) is not { } source)
            throw new InvalidDataException("The listing names no known source.");
        if (!root.TryGetProperty("mods", out var listed) || listed.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("The listing has no mods array.");

        var mods = new List<OnlineMod>();
        foreach (var element in listed.EnumerateArray())
        {
            if (TryRead(element, source) is { } mod && mods.All(existing => existing.Id != mod.Id))
                mods.Add(mod);
            else
                skipped++;
        }
        return mods;
    }

    // The listing for these mods, in the format Parse reads; mods Parse would refuse are left out.
    public static string Write(ModSource source, IEnumerable<OnlineMod> mods)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("version", ListingVersion);
            writer.WriteString("source", source.Key);
            writer.WriteStartArray("mods");
            foreach (var mod in mods.Where(mod => mod.Source == source))
            {
                writer.WriteStartObject();
                writer.WriteString("id", mod.Id);
                writer.WriteString("page", mod.PageUrl);
                writer.WriteString("name", mod.Name);
                writer.WriteString("author", mod.Author);
                writer.WriteString("version", mod.Version);
                writer.WriteString("type", mod.Type);
                writer.WriteString("affects", mod.Affects);
                writer.WriteStartArray("races");
                foreach (var race in mod.Races)
                    writer.WriteStringValue(race);
                writer.WriteEndArray();
                writer.WriteString("baseModel", mod.BaseModel);
                writer.WriteString("updated", mod.Updated.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                writer.WriteStartArray("parts");
                foreach (var part in Enum.GetValues<ModCategory>().Where(part => part != ModCategory.None && mod.Parts.HasFlag(part)))
                    writer.WriteStringValue(part.ToString());
                writer.WriteEndArray();
                writer.WriteString("file", mod.File.Name);
                writer.WriteNumber("bytes", mod.File.Bytes);
                if (mod.File.IsDownload)
                    writer.WriteString("url", mod.File.Url);
                else
                    writer.WriteString("sha256", mod.File.Sha256);
                if (mod.ImageUrl.Length > 0)
                    writer.WriteString("image", mod.ImageUrl);
                if (mod.Bodies.Length > 0)
                {
                    writer.WriteStartArray("bodies");
                    foreach (var body in mod.Bodies)
                        writer.WriteStringValue(body);
                    writer.WriteEndArray();
                }
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    // A site id becomes a folder name (packages\<id>, images\<id>.jpg), so only letters, digits, '-' and '_' pass, and
    // never a Windows device name ("con", "nul", "com1"; "con.jpg" opens the console on older Windows). XIV Mod
    // Archive's own ids are stricter still (XmaSearch.IsXmaId); this rule also covers the tryout test's generated id.
    public static bool IsSafeId(string id)
        => id.Length is > 0 and <= MaxIdLength && id.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_')
            && !IsDeviceName(id);

    private static bool IsDeviceName(string name)
        => name.ToUpperInvariant() is "CON" or "PRN" or "AUX" or "NUL"
            || name.Length == 4 && (name.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || name.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) && char.IsAsciiDigit(name[3]);

    public static bool Matches(OnlineMod mod, ModCategory category, OnlineFilter filter)
    {
        if ((mod.Parts & category) == 0)
            return false;
        if ((mod.Parts & ModCatalog.Companions) != 0)
            filter = new OnlineFilter(filter.Search, string.Empty, string.Empty);
        // A unisex mod fits either body; a female or male one only fits its own.
        if (filter.BaseModel.Length > 0 && mod.BaseModel != filter.BaseModel && mod.BaseModel != "Unisex")
            return false;
        // An empty race or body list means the site does not say, so it is not hidden by that filter.
        if (filter.Race.Length > 0 && mod.Races.Length > 0 && !mod.Races.Contains(filter.Race))
            return false;
        if (filter.BodyMod.Length > 0 && mod.Bodies.Length > 0 && !mod.Bodies.Contains(filter.BodyMod))
            return false;
        var search = filter.Search.Trim();
        return search.Length == 0
            || mod.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
            || mod.Author.Contains(search, StringComparison.OrdinalIgnoreCase)
            || mod.Affects.Contains(search, StringComparison.OrdinalIgnoreCase);
    }

    // Site text for an ImGui label: compatibility forms (full-width colons, superscripts) become plain characters,
    // and symbols and emoji, which the game font does not draw, are dropped.
    public static string DisplayText(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var character in text.Normalize(NormalizationForm.FormKC))
        {
            var category = char.GetUnicodeCategory(character);
            if (category is UnicodeCategory.OtherSymbol or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse
                or UnicodeCategory.OtherNotAssigned or UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.NonSpacingMark)
                continue;
            if (char.IsWhiteSpace(character))
            {
                if (builder.Length > 0 && builder[^1] != ' ')
                    builder.Append(' ');
                continue;
            }
            builder.Append(character);
        }
        return builder.ToString().Trim();
    }

    public static string Size(long bytes)
        => bytes >= 1_000_000_000 ? $"{bytes / 1_000_000_000d:0.0} GB"
            : bytes >= 1_000_000 ? $"{bytes / 1_000_000d:0.#} MB"
            : $"{Math.Max(1, bytes / 1000)} KB";

    // The listing's body for an actor's Glamourer Gender value (0 male, 1 female); empty when unknown.
    public static string BodyFor(int? gender)
        => gender switch { 0 => "Male", 1 => "Female", _ => string.Empty };

    // The listing's race for Glamourer's Race (the Race sheet row) and Clan (the Tribe row, which tells the two Hyur
    // apart); empty when unknown.
    public static string RaceFor(int? race, int? clan)
        => race switch
        {
            1 => clan switch { 1 => "Midlander", 2 => "Highlander", _ => string.Empty },
            2 => "Elezen",
            3 => "Lalafell",
            4 => "Miqo'te",
            5 => "Roegadyn",
            6 => "Au Ra",
            7 => "Hrothgar",
            8 => "Viera",
            _ => string.Empty,
        };

    public static string RaceSummary(string[] races)
        => races.Length == 0 ? "Races not listed"
            : races.Length == Races.Length ? "All races"
            : races.Length <= 3 ? string.Join(", ", races)
            : $"{races.Length} races";

    private static OnlineMod? TryRead(JsonElement element, ModSource source)
    {
        try
        {
            var races = element.GetProperty("races").EnumerateArray().Select(race => race.GetString() ?? string.Empty).ToArray();
            var parts = element.GetProperty("parts").EnumerateArray()
                .Select(part => Enum.TryParse<ModCategory>(part.GetString(), out var parsed) && Enum.IsDefined(parsed) ? parsed : ModCategory.None)
                .ToArray();
            var file = ReadFile(element, source);
            var mod = new OnlineMod(
                source,
                Text(element, "id"),
                Text(element, "page"),
                Text(element, "name"),
                Text(element, "author"),
                Text(element, "version", allowEmpty: true),
                Text(element, "type"),
                Text(element, "affects", allowEmpty: true),
                races,
                Text(element, "baseModel"),
                DateOnly.ParseExact(Text(element, "updated"), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                parts.Aggregate(ModCategory.None, (all, part) => all | part),
                file,
                ReadImage(element, source))
            {
                Bodies = element.TryGetProperty("bodies", out var bodies)
                    ? [.. bodies.EnumerateArray().Select(body => body.GetString() ?? string.Empty)]
                    : [],
            };
            var valid = IsSafeId(mod.Id)
                && source.OwnsPage(mod.PageUrl)
                && parts.Length > 0 && parts.All(part => part != ModCategory.None)
                && BaseModels.Contains(mod.BaseModel)
                && races.All(race => Races.Contains(race))
                && mod.Bodies.All(body => BodyMods.Labels.Contains(body));
            return valid ? mod : null;
        }
        catch (Exception exception) when (exception is KeyNotFoundException or InvalidOperationException or FormatException or JsonException)
        {
            return null;
        }
    }

    private static OnlineFile ReadFile(JsonElement element, ModSource source)
    {
        var name = Text(element, "file");
        var bareName = IsBareFileName(name);
        if (element.TryGetProperty("url", out var url))
        {
            var download = new OnlineFile(name, element.TryGetProperty("bytes", out var size) ? size.GetInt64() : 0, string.Empty, url.GetString() ?? string.Empty);
            return bareName && download.Bytes is >= 0 and <= ModPackage.MaxPackageBytes && download.Url.Length <= MaxTextLength && source.OwnsPackage(download.Url)
                ? download
                : throw new FormatException("Listing file is not a bare name with an address on the source's package host.");
        }
        var file = new OnlineFile(name, element.GetProperty("bytes").GetInt64(), Text(element, "sha256").ToLowerInvariant());
        var valid = bareName && file.Bytes is > 0 and <= ModPackage.MaxPackageBytes
            && file.Sha256.Length == 64 && file.Sha256.All(Uri.IsHexDigit);
        return valid ? file : throw new FormatException("Listing file is not a bare name with a size and SHA-256.");
    }

    // A picture address on the source's download host, or empty.
    private static string ReadImage(JsonElement element, ModSource source)
        => element.TryGetProperty("image", out var image) && image.ValueKind == JsonValueKind.String
            && image.GetString() is { } url && IsSitePicture(source, url)
            ? url
            : string.Empty;

    // A picture Sorcha may fetch for a card or the details panel: on the source's download host, in a format a card
    // can draw, no longer than a listing keeps.
    public static bool IsSitePicture(ModSource source, string url)
        => url.Length <= MaxTextLength && source.OwnsDownload(url)
            && Uri.TryCreate(url, UriKind.Absolute, out var uri) && ModPackage.IsImageName(uri.AbsolutePath);

    // A file name becomes a path under Sorcha's folder, so it must be a bare name: no folder, no character Windows
    // refuses, not only dots and spaces.
    public static bool IsBareFileName(string name)
        => name == Path.GetFileName(name) && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && name.Trim('.', ' ').Length > 0;

    // A site's name for a file, made one Sorcha can keep under its folder: characters Windows refuses (a site keeps "5:15"
    // or a slash a creator typed) become '_', which also leaves no path separator.
    public static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string([.. name.Select(character => invalid.Contains(character) ? '_' : character)]).Trim();
    }

    private static string Text(JsonElement element, string name, bool allowEmpty = false)
    {
        var value = element.GetProperty(name).GetString()?.Trim() ?? string.Empty;
        if ((!allowEmpty && value.Length == 0) || value.Length > MaxTextLength)
            throw new FormatException($"Listing field {name} is empty or too long.");
        return value;
    }

#if DEBUG
    public static void SelfCheck()
    {
        const string hash = "56d6556ab1efaf765f05a905a587f47256daff5922e463939acefed926874161";
        const string page = "https://www.xivmodarchive.com/modid/";
        const string common = "\"author\": \"A\", \"version\": \"1\", \"type\": \"Gear\", \"affects\": \"\", \"races\": [], \"baseModel\": \"Unisex\", \"updated\": \"2026-01-01\"";
        var json = $$"""
            {
              "version": 2,
              "source": "xma",
              "mods": [
                { "id": "1", "page": "{{page}}1", "name": "5:15 - Hair", "author": "DVNO", "version": "1.0", "type": "Hair", "affects": "Hair 193", "races": ["Au Ra", "Viera"], "baseModel": "Female", "updated": "2026-10-06", "parts": ["Hair"], "file": "[DVNO] 5：15.pmp", "bytes": 10, "sha256": "{{hash}}", "image": { "url": "https://static.xivmodarchive.com/mod-images/x.jpg", "bytes": 10, "sha256": "{{hash}}" } },
                { "id": "2", "page": "{{page}}2", "name": "Sculpt", "author": "ESRA", "version": "1.0", "type": "Face", "affects": "", "races": [], "baseModel": "Unisex", "updated": "2026-11-29", "parts": ["Nose", "Chin"], "file": "Sculpt.pmp", "bytes": 10, "sha256": "{{hash.ToUpperInvariant()}}" },
                { "id": "3", "page": "{{page}}3", "name": "Escape", {{common}}, "parts": ["Hair"], "file": "../x.pmp", "bytes": 10, "sha256": "{{hash}}" },
                { "id": "4", "page": "{{page}}4", "name": "Bad part", {{common}}, "parts": ["Wings"], "file": "x.pmp", "bytes": 10, "sha256": "{{hash}}" },
                { "id": "5", "page": "{{page}}5", "name": "Bad hash", {{common}}, "parts": ["Hair"], "file": "x.pmp", "bytes": 10, "sha256": "zz" },
                { "id": "1", "page": "{{page}}1", "name": "Duplicate", {{common}}, "parts": ["Hair"], "file": "x.pmp", "bytes": 10, "sha256": "{{hash}}" },
                { "id": "../7", "page": "{{page}}7", "name": "Path id", {{common}}, "parts": ["Hair"], "file": "x.pmp", "bytes": 10, "sha256": "{{hash}}" },
                { "id": 8, "page": "{{page}}8", "name": "Number id", {{common}}, "parts": ["Hair"], "file": "x.pmp", "bytes": 10, "sha256": "{{hash}}" },
                { "id": "10", "page": "https://www.nexusmods.com/finalfantasy14/mods/10", "name": "Other site's page", {{common}}, "parts": ["Hair"], "file": "x.pmp", "bytes": 10, "sha256": "{{hash}}" },
                { "id": "11", "page": "{{page}}11", "name": "No file", {{common}}, "parts": ["Hair"] },
                { "id": "6", "name": "Missing fields" }
              ]
            }
            """;
        var mods = Parse(json, out var skipped);
        if (mods.Count != 2 || skipped != 9 || mods[0].Parts != ModCategory.Hair || mods[1].Parts != (ModCategory.Nose | ModCategory.Chin)
            || mods[1].File.Sha256 != hash || mods[0].File.Name != "[DVNO] 5：15.pmp"
            || mods[0].PageUrl != "https://www.xivmodarchive.com/modid/1" || mods[0].Key != "xma/1" || mods[0].Source != ModSources.XivModArchive)
            throw new InvalidOperationException("The online listing must keep only well-formed entries.");
        var mount = mods[0] with { Parts = ModCategory.Mounts, Affects = "Magitek armor" };
        if (!Matches(mount, ModCategory.Mounts, new OnlineFilter("magitek", "Male", "Viera"))
            || Matches(mount, ModCategory.Minions, new OnlineFilter("", "", ""))
            || Matches(mount, ModCategory.Mounts, new OnlineFilter("unrelated", "", "")))
            throw new InvalidOperationException("Companion searches must use the model name and category independently of the rider.");
        foreach (var header in new[] { "\"version\": 1, \"source\": \"xma\"", "\"version\": 2, \"source\": \"heliosphere\"", "\"version\": 2" })
        {
            try
            {
                Parse($"{{ {header}, \"mods\": [] }}", out _);
                throw new InvalidOperationException("A listing of another version or an unknown source must be refused.");
            }
            catch (InvalidDataException)
            {
            }
        }
        const string thumbnail = "https://static.xivmodarchive.com/mod-thumbnails/a.jpg";
        var live = Parse($$"""
            {
              "version": 2,
              "source": "xma",
              "mods": [
                { "id": "276832", "page": "{{page}}276832", "name": "Hair 126", {{common}}, "version": "", "parts": ["Hair"], "file": "Hair 126.pmp", "bytes": 0, "url": "{{page}}276832/files/Hair%20126.pmp", "image": "{{thumbnail}}" },
                { "id": "2", "page": "{{page}}2", "name": "Elsewhere", {{common}}, "parts": ["Hair"], "file": "y.pmp", "url": "https://www.patreon.com/y.pmp" },
                { "id": "3", "page": "{{page}}3", "name": "Plain http", {{common}}, "parts": ["Hair"], "file": "z.pmp", "url": "http://www.xivmodarchive.com/modid/3/files/z.pmp" },
                { "id": "4", "page": "{{page}}4", "name": "Odd picture", {{common}}, "parts": ["Hair"], "file": "w.pmp", "url": "{{page}}4/files/w.pmp", "image": "https://example.com/w.png" }
              ]
            }
            """, out var liveSkipped);
        if (Parse($$"""
                { "version": 2, "source": "xma", "mods": [
                    { "id": "126951", "page": "{{page}}126951", "name": "Serenity", {{common}}, "parts": ["Emotes"], "file": "Serenity.pmp", "url": "https://heliosphere.app/mod/n8sqxvkt3s5t5evn9p74npvpp0" },
                    { "id": "2", "page": "{{page}}2", "name": "Other page", {{common}}, "parts": ["Emotes"], "file": "x.pmp", "url": "https://heliosphere.app/user/n8sqxvkt3s5t5evn9p74npvpp0" } ] }
                """, out var linkedSkipped) is not [{ FileSite: HeliosphereLink.Name, File.IsDownload: true }] || linkedSkipped != 1
            || live.Count > 0 && live[0].FileSite != "XIV Mod Archive")
            throw new InvalidOperationException("An XMA listing may name a Heliosphere mod page as its package, and no other Heliosphere page.");
        if (live.Count != 2 || liveSkipped != 2 || !live[0].File.IsDownload || live[0].File.Bytes != 0 || live[0].Version.Length != 0
            || live[0].ImageUrl != thumbnail || live[1].ImageUrl.Length != 0
            || live[0].File.Identity == live[1].File.Identity || live[0].File.Identity.Length != 64 || mods[0].File.Identity != hash)
            throw new InvalidOperationException("A listed download must be on the source's download host, with only its pictures.");
        var xma = Parse($$"""
            { "version": 2, "source": "xma", "mods": [
                { "id": "1", "page": "{{page}}1", "name": "On the site", {{common}}, "parts": ["Hair"], "file": "a.pmp", "url": "{{page}}1/files/a.pmp", "image": "https://static.xivmodarchive.com/mod-thumbnails/a.jpg" },
                { "id": "2", "page": "{{page}}2", "name": "Picture server", {{common}}, "parts": ["Hair"], "file": "b.pmp", "url": "https://static.xivmodarchive.com/b.pmp" } ] }
            """, out var xmaSkipped);
        if (xma.Count != 1 || xmaSkipped != 1 || xma[0].ImageUrl.Length == 0)
            throw new InvalidOperationException("An XIV Mod Archive package must be on its own site, and its picture on its picture server.");
        if (Parse(Write(ModSources.XivModArchive, live), out var rewrittenSkipped) is not { Count: 2 } rewritten || rewrittenSkipped != 0
            || !rewritten.Zip(live).All(pair => pair.First with { Races = pair.Second.Races } == pair.Second && pair.First.Races.SequenceEqual(pair.Second.Races))
            || Parse(Write(ModSources.XivModArchive, mods), out _) is not { Count: 2 } sample || sample[1] with { Races = mods[1].Races } != mods[1])
            throw new InvalidOperationException("A written listing must read back as the same mods.");

        if (!IsSafeId("122609") || !IsSafeId("saori-2_b") || !IsSafeId("console") || !IsSafeId("com10") || IsSafeId(string.Empty) || IsSafeId("a/b")
            || IsSafeId("..") || IsSafeId(new string('1', 65)) || IsSafeId("con") || IsSafeId("Nul") || IsSafeId("COM1") || IsSafeId("lpt9"))
            throw new InvalidOperationException("Only plain ids may become folder names.");

        var hair = mods[0];
        var sculpt = mods[1];
        var any = new OnlineFilter(string.Empty, string.Empty, string.Empty);
        if (!Matches(hair, ModCategory.Hair, any) || Matches(hair, ModCategory.Eyes, any)
            || !Matches(sculpt, ModCategory.Chin, any) || !Matches(sculpt, ModCategory.Nose, any))
            throw new InvalidOperationException("Online mods must match the parts they are listed under.");
        if (Matches(hair, ModCategory.Hair, any with { BaseModel = "Male" }) || !Matches(hair, ModCategory.Hair, any with { BaseModel = "Female" })
            || !Matches(sculpt, ModCategory.Chin, any with { BaseModel = "Male" }))
            throw new InvalidOperationException("A body filter must keep unisex mods and the matching body.");
        if (Matches(hair, ModCategory.Hair, any with { Race = "Lalafell" }) || !Matches(hair, ModCategory.Hair, any with { Race = "Au Ra" })
            || !Matches(sculpt, ModCategory.Chin, any with { Race = "Lalafell" }))
            throw new InvalidOperationException("A race filter must keep listed races and mods that list none.");
        if (!Matches(hair, ModCategory.Hair, any with { Search = " dvno " }) || !Matches(hair, ModCategory.Hair, any with { Search = "193" })
            || Matches(hair, ModCategory.Hair, any with { Search = "sweater" }))
            throw new InvalidOperationException("Online search must look at the name, author and affected items.");

        if (DisplayText("[DVNO] 5：15") != "[DVNO] 5:15" || DisplayText("snapdragon ⚘ horns") != "snapdragon horns"
            || DisplayText("⁺cerobi") != "+cerobi" || DisplayText("[☀️DT] Lipstick") != "[DT] Lipstick" || DisplayText("🅺🅰🆉") != string.Empty)
            throw new InvalidOperationException("Site text must be reduced to characters the game font draws.");
        // Sizes use the player's decimal separator, so the expected text does too.
        var point = CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator;
        if (Size(1005) != "1 KB" || Size(112_813_852) != $"112{point}8 MB" || Size(2_000_000_000) != $"2{point}0 GB"
            || RaceSummary([]) != "Races not listed" || RaceSummary(Races) != "All races" || RaceSummary(["Au Ra"]) != "Au Ra" || RaceSummary(Races[..5]) != "5 races")
            throw new InvalidOperationException("Online card text is wrong.");
        if (BodyFor(0) != "Male" || BodyFor(1) != "Female" || BodyFor(null) != string.Empty
            || RaceFor(1, 1) != "Midlander" || RaceFor(1, 2) != "Highlander" || RaceFor(1, null) != string.Empty
            || RaceFor(6, 12) != "Au Ra" || RaceFor(8, 16) != "Viera" || RaceFor(9, 0) != string.Empty
            || new[] { BodyFor(1) }.Except(BaseModels).Any()
            || Enumerable.Range(1, 8).Select(race => RaceFor(race, 1)).Except(Races).Any())
            throw new InvalidOperationException("An actor's body and race must map onto the listing's names.");
    }
#endif
}
