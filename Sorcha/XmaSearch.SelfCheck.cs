#if DEBUG
using System.Text.Json;

namespace Sorcha;

internal sealed partial class XmaSearch
{
    public static void SelfCheck()
    {
        var (items, pages, text) = ReadSearch("""
            { "searchResults": [
                { "id": "35723", "type": 4, "name": "Steam Mist", "downloads": 0, "nsfw": false },
                { "id": "66298", "type": 4, "name": "Aladdin Sane - Hair", "author": { "display_name": "DVNO" }, "affects": "hair_163_hair_178",
                  "races": ["Midlander", "A u Ra"], "genders": 3, "downloads": 28776, "nsfw": false, "time_version_updated": "1725378884252",
                  "thumbnail": "https://static.xivmodarchive.com/mod-thumbnails/a.jpg" },
                { "id": "2", "type": 4, "name": "Adult", "downloads": 5, "nsfw": true },
                { "id": "../3", "type": 4, "name": "Escape", "downloads": 5 },
                { "id": "con", "type": 4, "name": "Device name", "downloads": 5 },
                { "id": "-5", "type": 4, "name": "Negative", "downloads": 5 },
                { "id": "4", "type": 11, "name": "Legacy", "downloads": 5 } ],
              "searchSettings": { "basic_text": "sane", "results": { "page": 2, "pages": 0, "total_pages": 280 } } }
            """);
        if (pages != 280 || text != "sane" || items.Length != 2 || items[0] is not { Hosted: false, Mod.Key: "xma/35723" }
            || items[1] is not { Hosted: true, VersionTime: 1725378884252 }
            || items[1].Mod is not { Key: "xma/66298", Parts: ModCategory.Hair, Author: "DVNO", Affects: "hair 163 hair 178", BaseModel: "Unisex", Version.Length: 0 } listed
            || !listed.File.IsPending || listed.Updated != new DateOnly(2024, 9, 3) || !listed.Races.SequenceEqual(["Midlander", "Au Ra"])
            || listed.ImageUrl != "https://static.xivmodarchive.com/mod-thumbnails/a.jpg")
            throw new InvalidOperationException("An XMA search page must list only SFW mods under a part, without their files yet, marking those with no downloads from XMA.");
        const string mixed = """
            { "searchResults": [
                { "id": "1", "type": 2, "name": "Plain", "downloads": 5, "nsfw": false },
                { "id": "2", "type": 2, "name": "Adult", "downloads": 5, "nsfw": true },
                { "id": "3", "type": 2, "name": "Gore", "downloads": 5, "nsfw": true, "nsfl": true } ] }
            """;
        if (ReadSearch(mixed).Items.Length != 1 || ReadSearch(mixed, nsfw: true).Items.Select(item => item.Mod.Id).SequenceEqual(["1", "2"]) is false)
            throw new InvalidOperationException("NSFW mods must show only with the sign-in's NSFW, and NSFL mods never.");

        if (!SharedTypes.Contains(VfxType) || ReadSearch("""
            { "searchResults": [{ "id": 7, "type": 14, "name": "Casting Circle" }] }
            """).Items is not [{ Mod.Type: "VFX", Mod.Parts: ModCategory.Other }])
            throw new InvalidOperationException("A shared skill effect must be searchable as VFX.");

        // Two measured Clothes pages kept 8 and 6 one-click mods of 15.
        static bool Laid(int[] counts, bool exhausted, ListPage[] expected) => Paginate(counts, exhausted).SequenceEqual(expected);
        if (!Laid([8, 6], true, [new(0, 10, 0, 1), new(10, 14, 1, 1)])
            || !Laid([8, 6], false, [new(0, 10, 0, 1)])
            || !Laid([15], false, [new(0, 10, 0, 0)])
            || !Laid([30], false, [new(0, 10, 0, 0), new(10, 20, 0, 0), new(20, 30, 0, 0)])
            || !Laid([10, 3], true, [new(0, 10, 0, 0), new(10, 13, 1, 1)])
            || !Laid([3, 3, 3, 3], false, [new(0, 10, 0, 3)])
            || !Laid([2, 2, 2, 2, 2], false, [new(0, 8, 0, 3)])
            || !Laid([0, 0, 0, 0, 5], false, [new(0, 0, 0, 3)])
            || !Laid([0], true, [new(0, 0, 0, 0)])
            || !Laid([10], true, [new(0, 10, 0, 0)])
            || !Laid([], false, []))
            throw new InvalidOperationException("XMA's list pages must hold ListPageSize one-click cards, read at most MaxReadsPerPage search pages each, and end with the cards left.");
        if (!IsXmaId("122609") || IsXmaId("0123") || IsXmaId("0") || IsXmaId("saori-2_b") || IsXmaId("con") || IsXmaId("+5") || IsXmaId(string.Empty))
            throw new InvalidOperationException("An XMA id must be a positive number in its plain form.");
        if (ModIdOf("https://www.xivmodarchive.com/modid/43235") != "43235" || ModIdOf(" xivmodarchive.com/modid/7/ ") != "7"
            || ModIdOf("https://XIVMODARCHIVE.COM/modid/7?x=1") != "7" || ModIdOf("https://www.xivmodarchive.com/user/7") != string.Empty
            || ModIdOf("https://www.xivmodarchive.com/modid/0123") != string.Empty || ModIdOf("https://xivmodarchive.com.evil.example/modid/7") != string.Empty
            || ModIdOf("https://www.xivmodarchive.com/modid/7abc") != string.Empty || ModIdOf(string.Empty) != string.Empty)
            throw new InvalidOperationException("Only an XMA mod page address names an installed mod's XMA id.");

        static string Page(int id, int type, string name, string primary, string links = "{}")
            => $$"""
                { "mod": { "id": {{id}}, "type": {{type}}, "name": "{{name}}", "author": { "display_name": "DVNO" }, "affects": "hair_193",
                  "version": "1.0", "races": ["Midlander", "A u Ra", "Unknown"], "genders": 2, "nsfw": false,
                  "time_version_updated": "1759708800000", "thumbnail": "https://static.xivmodarchive.com/mod-thumbnails/a.jpg",
                  "primary_download": { "link": "{{primary}}" }, "links": {{links}} } }
                """;
        var hair = ReadMod(Page(170286, 4, "5:15 - Hair", "/modid/170286/files/%5BDVNO%5D%205%3A15.pmp"));
        if (hair is null || hair.Key != "xma/170286" || hair.PageUrl != "https://www.xivmodarchive.com/modid/170286" || hair.Parts != ModCategory.Hair
            || hair.File.Name != "[DVNO] 5_15.pmp" || hair.File.Url != "https://www.xivmodarchive.com/modid/170286/files/%5BDVNO%5D%205%3A15.pmp"
            || !hair.Races.SequenceEqual(["Midlander", "Au Ra"]) || hair.BaseModel != "Female" || hair.Affects != "hair 193" || hair.Author != "DVNO"
            || hair.Version != "1.0" || hair.Updated != new DateOnly(2025, 10, 6) || hair.ImageUrl != "https://static.xivmodarchive.com/mod-thumbnails/a.jpg" || hair.Type != "Hair")
            throw new InvalidOperationException("An XMA mod page must map onto the listing's fields.");
        // Mod 23477's shape: the primary download is on Google Drive, a .ttmp2 is uploaded to XMA as well.
        const string uploads = """
            { "https://drive.google.com/x": { "link": "https://drive.google.com/x", "order": 0, "upload_id": null },
              "/modid/1/files/b.png": { "link": "/modid/1/files/b.png", "order": 3, "upload_id": 7 },
              "/modid/1/files/c.ttmp2": { "link": "/modid/1/files/c.ttmp2", "order": 4, "upload_id": 9 },
              "/modid/1/files/a.pmp": { "link": "/modid/1/files/a.pmp", "order": 5, "upload_id": 8 } }
            """;
        if (ReadMod(Page(1, 4, "Drive", "https://drive.google.com/x", uploads))?.File.Url != "https://www.xivmodarchive.com/modid/1/files/c.ttmp2")
            throw new InvalidOperationException("An XMA mod whose primary download is elsewhere must use the first package XMA hosts.");
        // Mod 126951's shape: the primary download is the mod's page on Heliosphere; a file XMA hosts comes first.
        const string heliosphere = "https://heliosphere.app/mod/n8sqxvkt3s5t5evn9p74npvpp0";
        if (ReadMod(Page(1, AnimationType, "Orchestral: Serenity.", heliosphere)) is not
            { Parts: ModCategory.Emotes, File: { Name: "Orchestral_ Serenity.pmp", Url: heliosphere, Bytes: 0 }, FileSite: HeliosphereLink.Name }
            || ReadMod(Page(1, 4, "Linked", "https://mega.nz/x", $$"""{ "h": { "link": "{{heliosphere}}/variant/2", "order": 1, "upload_id": null } }"""))?.File.Url != heliosphere
            || ReadMod(Page(1, 4, "Both", heliosphere, uploads))?.File.Url != "https://www.xivmodarchive.com/modid/1/files/c.ttmp2"
            || ReadMod(Page(1, 4, "Look-alike", "https://heliosphere.app.example.org/mod/n8sqxvkt3s5t5evn9p74npvpp0")) is not null
            || ReadMod(Page(1, 4, "Author page", "https://heliosphere.app/user/n8sqxvkt3s5t5evn9p74npvpp0")) is not null)
            throw new InvalidOperationException("An XMA mod linking to its Heliosphere page must come with that page as its package, after any file XMA hosts.");
        // A pose: a .pose or .cmp XMA hosts is its file, a .pose of any other mod is not, and Heliosphere (modpacks only) is not one.
        if (ReadMod(Page(1, PoseType, "Duo", "/modid/1/files/Duo.pose")) is not { Parts: ModCategory.Poses, Type: "Pose", File.Name: "Duo.pose" }
            || ReadMod(Page(1, PoseType, "Wall", "/modid/1/files/Wall.cmp"))?.File.Name != "Wall.cmp"
            || ReadMod(Page(1, 4, "Duo", "/modid/1/files/Duo.pose")) is not null
            || ReadMod(Page(1, PoseType, "Duo pack", "/modid/1/files/Duo.7z"))?.File.Name != "Duo.7z"
            || ReadMod(Page(1, PoseType, "Duo", heliosphere)) is not null)
            throw new InvalidOperationException("An XMA pose must come with its .pose or .cmp file or archive, never Heliosphere.");
        // Mod 133526's shape: the primary download is a Mega folder; what it holds comes from Mega (ReadLinkedModAsync).
        const string mega = "https://mega.nz/folder/BbsXkRRD#_hsF-gsqWhDxhHloIlzCSA";
        var megaFile = new OnlineFile("Delicate.zip", 3_248_806, string.Empty, mega);
        if (LinkedOf(Page(1, 3, "Delicate", mega)) != mega
            || LinkedOf(Page(1, 3, "Delicate", "https://payhip.com/x", $$"""{ "m": { "link": "{{mega}}", "order": 1, "upload_id": null } }""")) != mega
            || LinkedOf(Page(1, 3, "Delicate", "https://mega.nz.example.org/folder/BbsXkRRD#_hsF-gsqWhDxhHloIlzCSA")) is not null
            || ReadMod(Page(1, 3, "Delicate", mega)) is not null
            || ReadMod(Page(1, 3, "Delicate", mega), elsewhere: megaFile) is not { FileSite: MegaLink.Name, File.Bytes: 3_248_806 } onMega
            || OnlineCatalog.Parse(OnlineCatalog.Write(Source, [onMega]), out _) is not [{ File.Url: mega, File.Name: "Delicate.zip" }]
            || ReadMod(Page(1, 4, "Both", mega, uploads), elsewhere: megaFile)?.File.Url != "https://www.xivmodarchive.com/modid/1/files/c.ttmp2"
            || ReadMod(Page(1, 11, "Legacy", mega), elsewhere: megaFile) is not null)
            throw new InvalidOperationException("An XMA mod linking to Mega must take what the link holds, after any file XMA hosts, and only when it is shown.");
        const string trello = "https://trello.com/c/Abc123YZ";
        if (LinkedOf(Page(1, 4, "Ribbon", trello)) != trello
            || LinkedOf(Page(1, 4, "Ribbon", trello, $$"""{ "m": { "link": "{{mega}}", "order": 1, "upload_id": null } }""")) != mega
            || ReadMod(Page(1, 4, "Ribbon", trello)) is not null)
            throw new InvalidOperationException("A Trello card can lead to a package only when a direct download is missing.");
        // Mod 7560's shape: no primary download, the original mod's page, then a short link to the file.
        const string shortened = "https://bit.ly/2kuEEPB";
        var behindShort = $$"""{ "o": { "link": "https://www.xivmodarchive.com/modid/7349", "order": 0, "upload_id": null }, "s": { "link": "{{shortened}}", "order": 1, "upload_id": null } }""";
        if (LinkedOf(Page(1, 1, "Topless", string.Empty, behindShort)) != shortened || LinkedOf(Page(1, 1, "Topless", mega, behindShort)) != mega
            || LinkedOf(Page(1, 1, "Topless", trello, behindShort)) != trello || LinkedSiteOf(shortened).NotAnswering != ShortLinks.NotAnswering)
            throw new InvalidOperationException("A short link must be asked only when the page names no host Sorcha knows.");
        const string oldUpload = """{ "n": { "link": "/modid/1/files/new.zip", "order": 2, "upload_id": 3 } }""";
        if (ReadMod(Page(1, 4, "Old", "/modid/1/files/old.ttmp"))?.File.Name != "old.ttmp"
            || ReadMod(Page(1, 4, "Both", "/modid/1/files/old.ttmp", oldUpload))?.File.Name != "new.zip")
            throw new InvalidOperationException("An old TexTools pack XMA hosts counts only when nothing newer is beside it.");

        // Mod 20415's shape: the primary download is a Drive folder; a Mega link before it in the page's order wins.
        const string drive = "https://drive.google.com/drive/folders/1uZlSocvNOGbryPESvzeLlTmVtUL2XfYG";
        var driveFile = new OnlineFile("Asymmetrical Eyes Framework 2.0.2.pmp", 27_849_408, string.Empty, drive);
        if (LinkedOf(Page(1, 3, "Framework", $"{drive}?usp=sharing")) != $"{drive}?usp=sharing"
            || LinkedOf(Page(1, 3, "Both", mega, $$"""{ "d": { "link": "{{drive}}", "order": 1, "upload_id": null } }""")) != mega
            || LinkedOf(Page(1, 3, "Look-alike", "https://drive.google.com.example.org/drive/folders/1uZlSocvNOGbryPESvzeLlTmVtUL2XfYG")) is not null
            || ReadMod(Page(1, 3, "Framework", drive)) is not null
            || ReadMod(Page(1, 3, "Framework", drive), elsewhere: driveFile) is not { FileSite: DriveLink.Name } onDrive
            || OnlineCatalog.Parse(OnlineCatalog.Write(Source, [onDrive]), out _) is not [{ File.Url: drive, FileSite: DriveLink.Name }])
            throw new InvalidOperationException("An XMA mod linking to Google Drive must take what the link holds, and its listing must keep the link.");
        // Mod 100992's shape: the primary download is a Patreon post with one public .pmp attachment.
        const string patreon = "https://www.patreon.com/posts/holo-douce-lune-86856657";
        const string patreonPick = "https://www.patreon.com/posts/86856657#media-335842800";
        var patreonFile = new OnlineFile("[Holo] DT - Douce Lune - Panties.pmp", 7_552_481, string.Empty, patreonPick);
        if (LinkedOf(Page(1, 4, "Douce Lune", patreon)) != patreon
            || LinkedOf(Page(1, 4, "Both", patreon, $$"""{ "d": { "link": "{{drive}}", "order": 1, "upload_id": null } }""")) != patreon
            || LinkedOf(Page(1, 4, "Creator page", "https://www.patreon.com/holowolfy")) is not null
            || LinkedSiteOf(patreon) != (PatreonLink.Name, PatreonClient.NotAnswering) || LinkedSiteOf(drive).Site != DriveLink.Name || LinkedSiteOf(mega).Site != MegaLink.Name
            || ReadMod(Page(1, 4, "Douce Lune", patreon)) is not null
            || ReadMod(Page(1, 4, "Douce Lune", patreon), elsewhere: patreonFile) is not { FileSite: PatreonLink.Name } onPatreon
            || OnlineCatalog.Parse(OnlineCatalog.Write(Source, [onPatreon]), out _) is not [{ File.Url: patreonPick, FileSite: PatreonLink.Name }])
            throw new InvalidOperationException("An XMA mod linking to a Patreon post must take what the post holds, and its listing must keep the link.");
        if (ReadMod(Page(1, 4, "Elsewhere", "https://www.patreon.com/a.pmp")) is not null
            || ReadMod(Page(1, 4, "Other mod's file", "/modid/2/files/a.pmp")) is not null
            || ReadMod(Page(1, 4, "Picture", "/modid/1/files/a.png")) is not null
            || ReadMod(Page(1, 10, "Tattoo", "/modid/1/files/Tattoo%20Overlay.png")) is not { Parts: ModCategory.Tattoos, File.Name: "Tattoo Overlay.png" }
            || ReadMod(Page(1, 10, "Tattoo", "/modid/1/files/Tattoo.psd")) is not null
            || ReadMod(Page(1, 4, "Unmarked", "https://mega.nz/x", """{ "/modid/1/files/a.pmp": { "link": "/modid/1/files/a.pmp", "upload_id": null } }""")) is not null
            || ReadMod(Page(1, 7, "Minion", "/modid/1/files/a.pmp")) is not { Parts: ModCategory.Minions, Type: "Minion" }
            || ReadMod(Page(1, 8, "Mount", "/modid/1/files/a.pmp")) is not { Parts: ModCategory.Mounts, Type: "Mount" }
            || ReadMod(Page(1, 11, "Legacy", "/modid/1/files/a.pmp")) is not null
            || ReadMod(Page(1, 4, "Adult", "/modid/1/files/a.pmp").Replace("\"nsfw\": false", "\"nsfw\": true", StringComparison.Ordinal)) is not null
            || ReadMod("""{ "mod": { "id": 1 } }""") is not null || ReadMod("[]") is not null)
            throw new InvalidOperationException("Only a one-click SFW mod under a Sorcha part may come from XMA.");
        var adult = Page(1, 2, "Adult body", "/modid/1/files/a.pmp").Replace("\"nsfw\": false", "\"nsfw\": true", StringComparison.Ordinal);
        if (ReadMod(adult, nsfw: true) is not { Key: "xma/1" } || !IsNsfwPage(adult) || IsNsfwPage(Page(1, 2, "Plain body", "/modid/1/files/a.pmp"))
            || ReadMod(adult.Replace("\"nsfw\": true", "\"nsfw\": true, \"nsfl\": true", StringComparison.Ordinal), nsfw: true) is not null)
            throw new InvalidOperationException("A signed-in player's NSFW mod page must come from XMA like any other, never an NSFL one.");
        CheckModPageResponses(Page(1, 4, "Elsewhere", "https://www.patreon.com/a.pmp"));
        if (ReadMod(Page(1, 4, "Escape", "/modid/1/files/..%2F..%5Ca.pmp"))?.File.Name != ".._.._a.pmp")
            throw new InvalidOperationException("An XMA file name must not leave Sorcha's folder.");
        if (ReadMod(Page(1, 4, "Default picture", "/modid/1/files/a.pmp").Replace("mod-thumbnails/a.jpg", "images/thumbnail-default.jpg", StringComparison.Ordinal)) is not { ImageUrl.Length: 0 })
            throw new InvalidOperationException("XMA's placeholder picture must not become a card picture.");
        if (OnlineCatalog.Parse(OnlineCatalog.Write(Source, [hair]), out var skippedCount) is not { Count: 1 } written || skippedCount != 0 || written[0] with { Races = hair.Races } != hair)
            throw new InvalidOperationException("A resolved XMA mod must pass the listing's own checks.");
        var details = ReadDetails("""
            { "mod": { "id": 9, "comments": " Hat compatible. ", "tags": ["hair", "Hair", "long hair", 3],
              "images": { "b": { "order": 1, "url": "https://static.xivmodarchive.com/mod-images/b.jpg" },
                          "a": { "order": 0, "url": "https://static.xivmodarchive.com/mod-images/a.jpg" },
                          "c": { "order": 2, "url": "https://example.com/c.jpg" } } },
              "similar_mods": [
                { "id": "9", "type": 4, "name": "Itself", "downloads": 5 },
                { "id": "77", "type": 4, "name": "Elsewhere", "downloads": 0 },
                { "id": "135869", "type": 12, "name": "Individual Height Modifiers", "downloads": 4548, "time_version_updated": "1745764433704" },
                { "id": "135869", "type": 12, "name": "Twice", "downloads": 4548 },
                { "id": "2", "type": 4, "name": "Adult", "downloads": 5, "nsfw": true },
                "text" ] }
            """);
        if (details.Description != "Hat compatible." || !details.Tags.SequenceEqual(["hair", "long hair"])
            || !details.Pictures.SequenceEqual(["https://static.xivmodarchive.com/mod-images/a.jpg", "https://static.xivmodarchive.com/mod-images/b.jpg"])
            || details.Similar is not [{ Mod: { Key: "xma/135869", Parts: ModCategory.Body, File.IsPending: true }, VersionTime: 1745764433704 }]
            || ReadDetails("[]") is not { Description.Length: 0, Tags.Length: 0, Pictures.Length: 0, Similar.Length: 0 })
            throw new InvalidOperationException("An XMA mod page's details must keep its text, distinct tags, own pictures in order and similar mods.");
        LinkedSelfCheck();
        BodyPackageSelfCheck();
        if (!ReadState("""{ "Skipped": { "6581": 5, "../x": 1 } }""").SequenceEqual([new KeyValuePair<string, long>("6581", 5)])
            || ReadState("""{ "7": 9 }""")["7"] != 9)
            throw new InvalidOperationException("XMA's state must read both of its layouts and keep only plain ids.");
        var savedPictures = new Dictionary<string, PagePicture>
        {
            ["7"] = new(5, "https://static.xivmodarchive.com/mod-images/a.jpg"),
            ["../8"] = new(5, "https://static.xivmodarchive.com/mod-images/b.jpg"),
            ["9"] = new(5, "https://example.com/c.jpg"),
        };
        if (ReadPictures(JsonSerializer.Serialize(savedPictures, StateOptions)) is not { Count: 1 } readPictures
            || readPictures["7"] != savedPictures["7"] || ReadPictures("[]").Count != 0)
            throw new InvalidOperationException("XMA's saved page pictures must round-trip and keep only plain ids and its own pictures.");
        const string thumb = "https://static.xivmodarchive.com/mod-thumbnails/a.jpg";
        static SearchItem Result(string id, string name, string picture = thumb)
            => new(new OnlineMod(Source, id, string.Empty, name, string.Empty, string.Empty, string.Empty, string.Empty, [], string.Empty,
                DateOnly.MinValue, ModCategory.Clothing, OnlineFile.Pending, picture), 0);
        if (SameTitle([Result("1", "Sloppy Fiend"), Result("2", "Sloppy Fiend - Rue SML")], "[alee] Sloppy Fiend- Rue SML")?.Id != "2"
            || SameTitle([Result("1", "Spring Ribbon")], "[HS] [Rifuya] Koneko's Spring Ribbon Rue+ YAS") is not null
            || SameTitle([Result("1", "Rue+"), Result("2", "RUE +")], "Rue+") is not null
            || SameTitle([Result("1", "Rue+"), Result("1", "Rue+")], "Rue+")?.Id != "1"
            || SameTitle([Result("1", "Rue+", string.Empty)], "Rue+") is not null
            || SameTitle([Result("1", "+")], "[HS] +") is not null)
            throw new InvalidOperationException("An installed mod's XMA search must take only the one result of its title, creator tags and punctuation aside.");
        if (ReadFoundPictures($$"""
                { "Rue+": { "Id": "7", "Picture": "{{thumb}}" }, "Bad id": { "Id": "../8", "Picture": "{{thumb}}" },
                  "Elsewhere": { "Id": "9", "Picture": "https://example.com/c.jpg" }, " ": { "Id": "10", "Picture": "{{thumb}}" } }
                """) is not { Count: 1 } found
            || found["rue+"] is not { Id: "7", ImageUrl: thumb, Name: "Rue+", Key: "xma/7" } || ReadFoundPictures("[]").Count != 0)
            throw new InvalidOperationException("Installed mods' found pictures must keep only plain ids, names and XMA's own pictures.");

        const ModCategory sculpt = ModCategory.Face | ModCategory.Nose | ModCategory.Lips | ModCategory.Cheeks | ModCategory.Chin | ModCategory.HeadDetails;
        if (Parts(3, "Darkened Eyebrows (Dawntrail)") != ModCategory.Eyebrows || Parts(3, "Eye Shader Collection") != ModCategory.Eyes
            || Parts(3, "Remnant of Sin Sculpt 1.2.0") != sculpt || Parts(3, "Head Hound female midlander face 1") != sculpt
            || Parts(3, "Juli Freckles (fcpaint 26)") != ModCategory.HeadDetails
            || Parts(1, "Bear Bucket Hat DT") != (ModCategory.Clothing | ModCategory.Headwear) || Parts(1, "Wintertide Sweater top") != (ModCategory.Clothing | ModCategory.Chest)
            || Parts(1, "Sorg 2.0 piercing set") != ModCategory.Piercings || Parts(1, "New World Set") != ModCategory.Clothing
            || Parts(2, "[DT] Monochrome Scales") != ModCategory.Skin || Parts(2, "TBSE") != ModCategory.Body || Parts(12, "Height") != ModCategory.Body
            || Parts(10, "Deathly Arms") != ModCategory.Tattoos || Parts(7, "Minion") != ModCategory.Minions
            || QueryFor(ModCategory.Minions, "Female", "Au Ra", "cat", "") is not { Types: [7], Races: 0, Genders: 0, Text: "cat" }
            || QueryFor(ModCategory.Mounts, "Male", "Viera", "", "") is not { Types: [8], Races: 0, Genders: 0 }
            || Parts(15, "Hips Don't Lie (Fortnite dance)") != ModCategory.Emotes || TypeName(15) != "Animation"
            || Parts(13, "Couple Stargazing") != ModCategory.Poses || TypeName(13) != "Pose" || Parts(11, "Legacy") != ModCategory.None)
            throw new InvalidOperationException("XMA mod types must map onto Sorcha's parts.");

        if (QueryFor(ModCategory.Hair, string.Empty, string.Empty, " ", string.Empty) is not { } any || any.Key != "4|0|0||followers"
            || any.Path(2) != "/search?types=4&races=511&genders=0&nsfw=false&sortby=followers&sortorder=desc&page=2&json=true"
            || QueryFor(ModCategory.Hair, string.Empty, string.Empty, " lost ark&x ", "time_edited")?.Path(1) != "/search?types=4&races=511&genders=0&nsfw=false&sortby=time_edited&sortorder=desc&page=1&basic_text=lost%20ark%26x&json=true"
            || QueryFor(ModCategory.Tattoos, "Male", "Au Ra", string.Empty, string.Empty)?.Path(1) != "/search?types=10&races=64&genders=1&nsfw=false&sortby=followers&sortorder=desc&page=1&json=true"
            || QueryFor(ModCategory.Hair, string.Empty, string.Empty, string.Empty, "views_today&x=1")?.Sort != "followers"
            || QueryFor(ModCatalog.BodyParts, "Male", "Au Ra", string.Empty, "views_today")?.Key != "2,12|64|1||views_today"
            || QueryFor(ModCategory.Skin, string.Empty, string.Empty, string.Empty, string.Empty) is not null
            || QueryFor(ModCatalog.FaceParts, "Female", "Midlander", string.Empty, string.Empty)?.Key != "3|1|2||followers"
            || QueryFor(ModCategory.Chin, string.Empty, string.Empty, string.Empty, string.Empty) is not null
            || QueryFor(ModCategory.Clothing, string.Empty, "Hrothgar", string.Empty, string.Empty)?.Key != "1|256|0||followers"
            || QueryFor(ModCategory.Emotes, string.Empty, string.Empty, string.Empty, string.Empty)?.Key != "15|0|0||followers"
            || QueryFor(ModCategory.Poses, "Female", string.Empty, string.Empty, string.Empty)?.Key != "13|0|2||followers"
            || QueryFor(ModCategory.Hands, string.Empty, string.Empty, string.Empty, string.Empty) is not null
            || QueryFor(ModCategory.Piercings, string.Empty, string.Empty, string.Empty, string.Empty)?.Key != "1|0|0|piercing|followers"
            || QueryFor(ModCategory.Piercings, string.Empty, string.Empty, " hoop ", string.Empty)?.Text != "piercing hoop"
            || QueryFor(ModCategory.Other, string.Empty, string.Empty, string.Empty, string.Empty) is not null)
            throw new InvalidOperationException("A part's XMA search must ask for its mod types, race bit, gender, text and a known order.");
        if ((1 << OnlineCatalog.Races.Length) - 1 != 511
            || QueryFor(ModCategory.Clothing, "Female", string.Empty, string.Empty, string.Empty, bodyMod: "RUE+") is not { } tagged
            || tagged.Key != "1|0|2||followers|tag:rue"
            || tagged.Path(1) != "/search?types=1&races=511&genders=2&nsfw=false&sortby=followers&sortorder=desc&page=1&tags=rue&json=true"
            || QueryFor(ModCatalog.BodyParts, "Female", string.Empty, string.Empty, string.Empty, bodyMod: "RUE+")?.Key != "2,12|0|2||followers")
            throw new InvalidOperationException("A body mod filter must send its tag on per-body parts only, and any race every race bit.");
        if (QueryFor(ModCatalog.BodyParts, "Female", string.Empty, "rue+", string.Empty, nsfw: true) is not { } signedIn
            || signedIn.Key != "2,12|0|2|rue+|followers|nsfw"
            || signedIn.Path(2) != "/search?types=2%2C12&races=511&genders=2&sortby=followers&sortorder=desc&page=2&basic_text=rue%2B&json=true")
            throw new InvalidOperationException("A signed-in search must ask XMA for SFW and NSFW mods together (no nsfw), under its own key.");
    }
}
#endif
