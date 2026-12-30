using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sorcha;

// Fit to my body, its pure part (the flow is SorchaWindow.BodyFit.cs): which garment models the actor draws from a
// clothing mod, which body mod the mod was made on, which size of the character's body mod to refit onto, the request
// Proteus's refit IPC takes (ProteusRefit), and the fit mod's package. The fit mod holds only the refitted models at
// their game paths, so as a layer over the original it changes their shape and nothing else: the original's materials,
// textures and options still apply.
internal static class BodyFit
{
    // A garment model the actor draws from the mod: the file Penumbra serves, the game path it serves, its slot as Proteus
    // names it (_top, _dwn, _glv, _sho, or an accessory's _nek, _ear, _wrs, _rir, _ril) and the model race code (0201 for
    // a Midlander woman).
    internal sealed record Garment(string File, string GamePath, string Slot, string Race);

    // A size Proteus lists for a body mod: Rel names it in a request; Group and Name are the body mod's option group and
    // option that choose it.
    internal sealed record Size(string Rel, string Group, string Name);

    private static readonly Regex GearModel = new(
        @"^chara/(?:equipment/e\d{4}/model/c(?<race>\d{4})e\d{4}_(?<slot>top|dwn|glv|sho)|accessory/a\d{4}/model/c(?<race>\d{4})a\d{4}_(?<slot>nek|ear|wrs|rir|ril))\.mdl$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly string[] AccessorySlots = ["_nek", "_ear", "_wrs", "_rir", "_ril"];
    // A size word right after a body's name: "Rue+ M", "RUE M WC", "Rue+ Medium"; not "Rue SML".
    private static readonly Regex SizeAfterName = new(@"\G[+\s_-]*(xxs|xs|s|m|l|xl|xxl|small|medium|large)(?![\p{L}\p{N}])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly string[] SlotOrder = ["_top", "_glv", "_dwn", "_sho", .. AccessorySlots];
    private static readonly int TrunkSlots = 1 << Array.IndexOf(SlotOrder, "_top") | 1 << Array.IndexOf(SlotOrder, "_dwn");
    private static readonly Regex StampPattern = new(@"^Proteus refit (\d{1,4})\.(\d{1,4})$", RegexOptions.CultureInvariant);

    // loaded: the actor's loaded files (served file -> the game paths it serves), as Penumbra reads them. The gear models
    // among them served from the mod's folder, top first. An accessory model goes along only with a top or legs model of
    // its race, whose body Proteus reads its source sizes off: an outfit's tattoos or body paint drawn on a ring sit on
    // the outfit's skin and are refitted with it, while jewellery stays as made (Proteus refuses what does not lie on the
    // skin). A piercing mod (piercings) gives its accessory models alone, which Proteus moves by the skin they go through
    // (API 1.40, ProteusRefit.RefitsPiercings); a piercing drawn on a top has the body in it, and a refit of it would lose
    // the piercing.
    public static Garment[] Garments(IEnumerable<KeyValuePair<string, HashSet<string>>> loaded, string modFolder, bool piercings = false)
    {
        var prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modFolder)) + Path.DirectorySeparatorChar;
        var garments = new List<Garment>();
        foreach (var (file, gamePaths) in loaded)
        {
            if (!Path.IsPathFullyQualified(file) || !Path.GetFullPath(file).StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                continue;
            foreach (var gamePath in gamePaths)
            {
                if (GearModel.Match(gamePath) is { Success: true } model)
                    garments.Add(new(Path.GetFullPath(file), gamePath.ToLowerInvariant(), "_" + model.Groups["slot"].Value.ToLowerInvariant(), model.Groups["race"].Value));
            }
        }
        return [.. garments.DistinctBy(garment => garment.GamePath)
            .Where(garment => piercings ? IsAccessory(garment.Slot)
                : !IsAccessory(garment.Slot) || garments.Any(worn => worn.Race == garment.Race && worn.Slot is "_top" or "_dwn"))
            .OrderBy(garment => Array.IndexOf(SlotOrder, garment.Slot)).ThenBy(garment => garment.GamePath, StringComparer.Ordinal)];
    }

    public static bool IsAccessory(string slot) => AccessorySlots.Contains(slot, StringComparer.Ordinal);

    // Whether a garment is refitted onto a legs size besides its own (Request's targetLegs): a top for the hips under its
    // hem, an accessory for what it draws on the legs.
    public static bool TakesLegs(string slot) => slot == "_top" || IsAccessory(slot);

    // A shoe or glove, refitted by the leg or arm it reaches.
    public static bool IsEnd(string slot) => slot is "_sho" or "_glv";

    // The body mods a clothing mod names, as BodyMods labels: those its chosen options name (a modpack holding every body's
    // model names them, "Rue+ M"), else its name, else its description ("[Pocky] Laced in Leather": "Fit for RUE M WC"),
    // else the site page it came from (page: its title, "[Legacy Eve] Maidslut", and the bodies the site lists). In the order
    // they are named.
    public static string[] MadeFor(string modName, IReadOnlyCollection<string> chosenOptions, string description, string page)
    {
        foreach (var texts in new[] { chosenOptions, [modName], [description], [page] })
        {
            if (Named(texts) is { Length: > 0 } named)
                return named;
        }
        return [];
    }

    // Whether madeFor (MadeFor) leaves open which body the mod is on: it names none, or several without the character's own
    // (bodyLabel). The player's pick then says.
    public static bool IsUnsettled(IReadOnlyCollection<string> madeFor, string bodyLabel) => madeFor.Count != 1 && !madeFor.Contains(bodyLabel);

    // The body a mod that leaves it open (IsUnsettled) is most likely on, else empty, so its fit starts without asking and
    // the player only corrects a wrong one: of several named, the body the character's is built on, whose clothing it wears;
    // else one that no option holding a model names (options), since a pack names its other bodies' variants and leaves its
    // main body's plain ("Large" beside "Large Rue"); else the first named. A mod naming none has its skin's body (skin,
    // GarmentSkin).
    public static string Likely(IReadOnlyList<string> madeFor, string bodyLabel, IReadOnlyCollection<string> options, string skin)
    {
        if (madeFor.Count == 0)
            return skin;
        var builtOn = BodyMods.All.FirstOrDefault(body => body.Label == bodyLabel)?.BuiltOn ?? string.Empty;
        return madeFor.Contains(builtOn) ? builtOn : madeFor.FirstOrDefault(label => !HasVersion(options, label)) ?? madeFor[0];
    }

    // The body mods a site's tags, else its description, name, for a page whose title names none.
    public static string[] PageBodies(string title, IReadOnlyCollection<string> tags, string description)
        => Named([title]).Length > 0 ? [] : Named(tags) is { Length: > 0 } tagged ? tagged : Named([description]);

    // The body mod to fit a mod from, else empty: the one it names (madeFor), or the player's pick (picked, a label or
    // empty), else the likely one (Likely), when that leaves it open. The character's own body leaves nothing to fit.
    public static string SourceBody(IReadOnlyList<string> madeFor, string bodyLabel, string picked, string likely = "")
    {
        var source = IsUnsettled(madeFor, bodyLabel) ? picked.Length > 0 ? picked : likely : madeFor is [var only] ? only : string.Empty;
        return source == bodyLabel ? string.Empty : source;
    }

    // The chosen options that can say which body mod a mod is on (SourceBody, From): those of groups not named for a body
    // mod. Penumbra keeps an option chosen in every single-choice group, so a group of one body's variants ("02. Legs · YAB")
    // still reports its first option while another body's variants are the ones drawn. A pack with one group per body
    // ("RUE", "YAB", each starting on "Nothing") names no body in its other options, and its name or description lists
    // every body it has; there the body groups' choices naming a body are added, so the one group set to a model says.
    public static string[] DecidingOptions(IReadOnlyDictionary<string, List<string>> chosen, string modName, string description)
    {
        string[] plain = [.. chosen.Where(group => !BodyMods.IsBodyModName(group.Key)).SelectMany(group => group.Value)];
        var byName = Named([modName]);
        if (Named(plain).Length > 0 || byName.Length == 1 || byName.Length == 0 && Named([description]).Length == 1)
            return plain;
        return [.. plain, .. chosen.Where(group => BodyMods.IsBodyModName(group.Key)).SelectMany(group => group.Value).Where(BodyMods.IsBodyModName)];
    }

    // Whether one of the mod's options holding a model, or a group of them (names holds both), is named for the body mod
    // (a BodyMods label): the pack then has its own version for that body, and nothing needs fitting. The body option picking
    // (BodyMods.FittingOption) chooses a named option. A group can be the only place that names the body ("RueXB Sizes:"
    // with "Small" and "Innie"), and its version is then the player's to choose.
    public static bool HasVersion(IEnumerable<string> names, string bodyLabel)
        => names.Any(name => BodyMods.Fits(name, bodyLabel));

    // What the fit's name says it was made from: the deciding options naming the source body, else any worn option naming it
    // ("Bimbo+ Dress" set to "Bimbo+ Large", a group the mod's name settles without), else that body's label.
    public static string From(IEnumerable<string> chosenOptions, IEnumerable<string> wornOptions, string sourceBody)
    {
        var body = BodyMods.All.First(candidate => candidate.Label == sourceBody);
        string[] Naming(IEnumerable<string> options) => [.. options.Where(option => body.Name.IsMatch(option)).Distinct(StringComparer.Ordinal)];
        return (Naming(chosenOptions) is { Length: > 0 } deciding ? deciding : Naming(wornOptions)) is { Length: > 0 } named ? string.Join(", ", named) : sourceBody;
    }

    // The size a mod names for the body it was made on (sourceBody, a BodyMods label), as one size word: the first found
    // right after that body's name in texts, in order (the chosen options naming it, the mod's name, its description:
    // "[Pocky] Laced in Leather" says "Fit for RUE M WC" there only), else null. Proteus takes it only to settle a size
    // its reading of the model cannot tell from another (sourceHint, API 1.3); Laced in Leather sits between Rue+ Medium
    // and Large.
    public static string? SizeHint(string sourceBody, IEnumerable<string?> texts)
    {
        var body = BodyMods.All.First(candidate => candidate.Label == sourceBody);
        foreach (var text in texts)
        {
            if (string.IsNullOrEmpty(text))
                continue;
            foreach (Match name in body.Name.Matches(text))
            {
                if (SizeAfterName.Match(text, name.Index + name.Length) is { Success: true } size)
                    return size.Groups[1].Value;
            }
        }
        return null;
    }

    // How the mod names the size of one garment, for a Proteus that reads any words (API 1.43, ProteusRefit.ReadsSizeWords),
    // the most telling line first: the chosen option serving its file (served, ModOptionFiles), then that option's group,
    // each after the source body's name, since one body mod can hold two bodies' sizes; the name alone when no option serves
    // it. A size the mod names for itself (hint, SizeHint) is its main garment's: a dress's "M" says nothing of its garters.
    public static string SizeWords(string sourceBody, IReadOnlyCollection<Garment> garments, Garment garment, IEnumerable<ModOptionFiles.Served> served, string modFolder, string? hint)
    {
        var file = ModOptionFiles.Normal(Path.GetRelativePath(modFolder, garment.File));
        var option = served.FirstOrDefault(candidate => candidate.GamePath == garment.GamePath && candidate.File == file);
        string?[] lines = [option is null ? sourceBody : $"{sourceBody} {option.Option}", option is null ? null : $"{sourceBody} {option.Group}",
            garment.Slot == "_top" || garment.Slot == "_dwn" && garments.All(worn => worn.Slot != "_top") ? hint : null];
        return string.Join('\n', lines.OfType<string>());
    }

    // The body mods a fit of the mod may be made from besides its own (sourceBody): those the worn options or their groups
    // name, but the character's.
    public static string[] OtherSources(IReadOnlyDictionary<string, List<string>> worn, string sourceBody, string bodyLabel)
        => [.. Named([.. worn.SelectMany(group => group.Value.Prepend(group.Key))]).Where(label => label != sourceBody && label != bodyLabel && BodyMods.SameGender(label, bodyLabel))];

    // The body mod one garment was made on: the only one that the chosen option serving its file names, else its group's,
    // when it is among sources (the installed ones a fit may be made from), else the mod's own (sourceBody). A pack can put a
    // top for one body over bottoms for another ("[Anno] Frilly Bikini": "TF3" over "Tre"), and each is refitted from its own.
    public static string MadeOn(string sourceBody, IReadOnlyCollection<string> sources, Garment garment, IEnumerable<ModOptionFiles.Served> served, string modFolder)
    {
        var file = ModOptionFiles.Normal(Path.GetRelativePath(modFolder, garment.File));
        var option = served.FirstOrDefault(candidate => candidate.GamePath == garment.GamePath && candidate.File == file);
        var named = option is null ? [] : Named([option.Option]) is { Length: > 0 } own ? own : Named([option.Group]);
        return named is [var only] && sources.Contains(only) ? only : sourceBody;
    }

    // A mod's description from its meta.json, else empty.
    public static string Description(string modFolder) => MetaText(modFolder, "Description");

    // The version a mod's meta.json records, else empty: a fit's Stamp.
    public static string Version(string modFolder) => MetaText(modFolder, "Version");

    // A fit mod's version: the refit API of the Proteus that made it, whose minor rises with every change to the models a
    // refit makes (docs/refit-ipc.md in the Proteus fork).
    public static string Stamp((int Major, int Minor) api) => $"Proteus refit {api.Major}.{api.Minor}";

    // Whether a fit whose version is stamp was made by an older Proteus than current, so a refit would differ. A fit made
    // before fits were stamped has version 1.0, and counts as older.
    public static bool MadeByOlderProteus(string stamp, (int Major, int Minor) current)
    {
        if (StampPattern.Match(stamp) is not { Success: true } match)
            return true;
        var (major, minor) = (int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture),
            int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture));
        return major < current.Major || major == current.Major && minor < current.Minor;
    }

    private static string MetaText(string modFolder, string property)
    {
        try
        {
            using var meta = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(modFolder, "meta.json")));
            return meta.RootElement.ValueKind == JsonValueKind.Object && meta.RootElement.TryGetProperty(property, out var text)
                && text.ValueKind == JsonValueKind.String ? text.GetString() ?? string.Empty : string.Empty;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return string.Empty;
        }
    }

    // The slot whose sizes a garment is refitted onto: Proteus (refit API 1.6) keeps a shoe's foot and a glove's hand as
    // made and refits only the leg or arm they reach, so a shoe takes a legs size and a glove a chest size, whose arms
    // they are. An accessory takes a chest size, and its legs size besides (TakesLegs).
    public static string SizeSlot(string slot) => slot switch { "_sho" => "_dwn", "_glv" or "_nek" or "_ear" or "_wrs" or "_rir" or "_ril" => "_top", _ => slot };

    // The size of the character's body mod to refit onto: the listed size whose file its chosen options put on the bare
    // body (bare, BareBodyFiles), since that is the body the character shows without clothes; else the listed size whose
    // option its settings choose; else the only size listed; else null.
    public static Size? TargetSize(IReadOnlyList<Size> sizes, IReadOnlyDictionary<string, List<string>> chosen, IReadOnlySet<string> bare)
        => sizes.FirstOrDefault(size => bare.Contains(ModOptionFiles.Normal(size.Rel)))
            ?? sizes.FirstOrDefault(size => chosen.TryGetValue(size.Group, out var options) && options.Contains(size.Name, StringComparer.Ordinal))
            ?? (sizes.Count == 1 ? sizes[0] : null);

    // "[Veil] Mentally Unstable (Rue+ M on RueXB+ Small)": each variant of the original and each size gets its own fit, so
    // an installed one is reused only when it is that fit.
    public static string ModName(string modName, string from, string bodyLabel, IEnumerable<string> sizes)
        => $"{modName.Trim()} ({from} on {bodyLabel} {string.Join(", ", sizes.Distinct(StringComparer.Ordinal))})";

    // What a fit's name (ModName) says it fits onto, "RueXB+ Small, Gen A", when fitName names a fit of sourceName, else
    // null. A fit is told by its name alone, so a saved look's fit is still known as one: the stack shows a fit and its
    // source as one row, removing the source takes its fit along, and a look is not named after its fit.
    public static string? FittedTo(string fitName, string sourceName)
    {
        var prefix = sourceName.Trim() + " (";
        var name = fitName.Trim();
        if (!name.StartsWith(prefix, StringComparison.Ordinal) || !name.EndsWith(')'))
            return null;
        var inner = name[prefix.Length..^1];
        var on = inner.LastIndexOf(" on ", StringComparison.Ordinal);
        if (on <= 0)
            return null;
        var onto = inner[(on + " on ".Length)..];
        return BodyMods.Labels.Any(label => onto.StartsWith(label + " ", StringComparison.Ordinal)) || SkinFit.IsOnto(onto) ? onto : null;
    }

    // Whether a fit (ModName) goes onto that body mod, which the character may have changed since.
    public static bool IsOnto(string fitName, string sourceName, string bodyLabel)
        => FittedTo(fitName, sourceName)?.StartsWith(bodyLabel + " ", StringComparison.Ordinal) == true;

    // A bit for each gear or accessory slot a model game path is for; 0 for any other path.
    public static int SlotBit(string gamePath)
        => gamePath.Length > "_top.mdl".Length && Array.IndexOf(SlotOrder, gamePath[^"_top.mdl".Length..^".mdl".Length]) is >= 0 and var slot ? 1 << slot : 0;

    public static bool IsOnTrunk(int slots) => (slots & TrunkSlots) != 0;

    // Whether a clothing refit can take one of a mod's gear models (Garments): jewellery and hats alone go onto any body as
    // made. A mod whose models are unknown (none) may have one.
    public static bool HasGarment(IReadOnlyCollection<string> gearModels)
        => gearModels.Count == 0 || gearModels.Any(path => GearModel.Match(path) is { Success: true } model && !IsAccessory("_" + model.Groups["slot"].Value.ToLowerInvariant()));

    // Whether the refit refused every garment (notes, one each) only because it has nothing to refit: a plain shoe or glove
    // reaches no leg or arm and fits every body.
    public static bool NeedsNoFit(IReadOnlyCollection<string> notes)
        => notes.Count > 0 && notes.All(note => note.Contains("nothing to refit", StringComparison.OrdinalIgnoreCase));

    // Whether a mod with models for the slots over (SlotBit) hides one with models for the slots under: they share the chest
    // or the legs, or any slot when the one under has neither, as shoes do.
    public static bool Hides(int over, int under)
    {
        var body = under & TrunkSlots;
        return (over & (body != 0 ? body : under)) != 0;
    }

    // Whether a fit (ModName) was made from that variant of its original (From, or ModelOptions.Drawn for a piercing mod).
    public static bool IsFrom(string fitName, string sourceName, string from) => fitName.Trim().StartsWith($"{sourceName.Trim()} ({from} on ", StringComparison.Ordinal);

    // For each layer name, the index of the layer it is a fit of (FittedTo), else -1.
    public static int[] FitSources(IReadOnlyList<string> names)
    {
        var sources = new int[names.Count];
        for (var fit = 0; fit < names.Count; fit++)
        {
            sources[fit] = -1;
            for (var source = 0; source < names.Count && sources[fit] < 0; source++)
            {
                if (source != fit && FittedTo(names[fit], names[source]) is not null)
                    sources[fit] = source;
            }
        }
        return sources;
    }

    // The legs model drawn with a top, a shoe or an accessory, which Proteus reads the source legs size off (Request), else null.
    public static string? OutfitLegs(IEnumerable<Garment> garments, Garment worn)
        => TakesLegs(worn.Slot) || worn.Slot == "_sho" ? garments.FirstOrDefault(garment => garment.Slot == "_dwn" && garment.Race == worn.Race)?.File : null;

    // The top model drawn with an accessory, a glove or legs, which Proteus reads the source chest size off (Request), else null.
    public static string? OutfitTop(IEnumerable<Garment> garments, Garment worn)
        => IsAccessory(worn.Slot) || worn.Slot is "_glv" or "_dwn" ? garments.FirstOrDefault(garment => garment.Slot == "_top" && garment.Race == worn.Race)?.File : null;

    // Proteus.Refit.Start's request (docs/refit-ipc.md in the Proteus fork). The source sizes are left for Proteus to read
    // off the models' own body meshes (it reads them reliably), and the source body takes its defaults. A top's skirt,
    // belts and straps hang over the hips, so a top also names the legs size its hem moves onto (targetLegs, API 1.1),
    // and the outfit's legs model, whose hips Proteus reads far better than the top's hem. sourceHint is the size the mod
    // names (SizeHint), which Proteus 1.3 uses only when it cannot tell two sizes apart; an older Proteus ignores it. An
    // accessory (API 1.16) has no body mesh of its own, so it names the outfit's top (outfitTop) and legs, which Proteus
    // reads the sizes it was made on off, and the legs size besides its chest size. A piercing mod's names no outfit, which
    // tells Proteus to read it as piercings. A shoe names the outfit's legs and a
    // glove its top (API 1.27, ProteusRefit.ReadsEndsByOutfit; an older one refuses them): one with no body skin, such as a
    // thigh-high boot, is read by them, and a shoe is kept outside the stockings those legs draw. Legs name the chest size
    // their waistband moves onto (targetTop) and the outfit's top, and the outfit's legs bring their own size words
    // (outfitLegsHint, SizeWords): both API 1.43 (ProteusRefit.ReadsSizeWords). Legs then answer the top's request too, which
    // refits them beside it, as long as both name the same. An outfit whose top and legs were made on two body mods (MadeOn)
    // sends the legs' own body folder with them (outfitLegsBody, API 1.47, ProteusRefit.ReadsLegsBody), and no top with the legs.
    public static string Request(Garment garment, string sourceFolder, string targetFolder, string targetSize, IReadOnlyDictionary<string, List<string>> targetChosen,
        string? targetLegs = null, string? outfitLegs = null, string? sourceHint = null, string? outfitTop = null, string? outfitLegsHint = null, string? targetTop = null, string? outfitLegsBody = null)
        => JsonSerializer.Serialize(new
        {
            garment = garment.File,
            slot = garment.Slot,
            race = garment.Race,
            sourceBody = sourceFolder,
            sourceSize = (string?)null,
            sourceHint,
            sourceSelected = (object?)null,
            targetBody = targetFolder,
            targetSize,
            targetSelected = targetChosen,
            targetLegs = TakesLegs(garment.Slot) ? targetLegs : null,
            outfitLegs = garment.Slot == "_sho" || TakesLegs(garment.Slot) && targetLegs is not null ? outfitLegs : null,
            outfitLegsHint = garment.Slot == "_dwn" || outfitLegs is null ? null : outfitLegsHint,
            outfitLegsBody = garment.Slot == "_sho" || TakesLegs(garment.Slot) && targetLegs is not null ? outfitLegs is null ? null : outfitLegsBody : null,
            outfitTop = IsAccessory(garment.Slot) || garment.Slot == "_glv" || garment.Slot == "_dwn" && targetTop is not null ? outfitTop : null,
            targetTop = garment.Slot == "_dwn" ? targetTop : null,
        });

    // A Penumbra modpack whose only content is the models, each at its game path. stamp (Stamp) is its version. The files
    // are named after their content: the game keeps a loaded model by its path while any character draws it, so a fit made
    // again under the same names would still show the old shape. notes: what was said of each garment (FitNotes).
    public static void WritePack(string packPath, string modName, string description, string stamp, IReadOnlyList<string> notes,
        IReadOnlyList<(string GamePath, byte[] Model)> models)
    {
        if (models.Count == 0 || models.Any(model => !GearModel.IsMatch(model.GamePath) || model.Model.Length == 0)
            || models.DistinctBy(model => model.GamePath, StringComparer.OrdinalIgnoreCase).Count() != models.Count)
            throw new InvalidDataException("The fitted models could not be saved as a mod.");
        WriteFiles(packPath, modName, description, stamp, notes,
            [.. models.Select((model, index) => (model.GamePath, $"models/{index}-{Convert.ToHexStringLower(SHA256.HashData(model.Model))[..12]}.mdl", (Action<Stream>)(stream => stream.Write(model.Model))))]);
    }

    // A fit mod (a clothing fit's or a skin fit's, SkinFit.WritePack): each file at its game path from its entry, written by
    // its writer, in the layout TattooBuilder.WritePack uses (meta.json and default_mod.json), written whole or not at all.
    internal static void WriteFiles(string packPath, string modName, string description, string stamp, IReadOnlyList<string> notes,
        IReadOnlyList<(string GamePath, string Entry, Action<Stream> Write)> files)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(packPath)!);
        var partial = packPath + ".part";
        try
        {
            File.Delete(partial);
            using (var archive = ZipFile.Open(partial, ZipArchiveMode.Create))
            {
                WriteJson(archive, "meta.json", new
                {
                    FileVersion = 3,
                    Name = modName,
                    Author = "Sorcha",
                    Description = description,
                    Version = stamp,
                    Website = string.Empty,
                    ModTags = new[] { "body fit" },
                });
                WriteJson(archive, "default_mod.json", new
                {
                    Name = string.Empty,
                    Description = string.Empty,
                    Files = files.ToDictionary(file => file.GamePath, file => file.Entry.Replace('/', '\\')),
                    FileSwaps = new Dictionary<string, string>(),
                    Manipulations = Array.Empty<object>(),
                });
                FitNotes.Write(archive, notes);
                foreach (var file in files)
                {
                    using var stream = archive.CreateEntry(file.Entry, CompressionLevel.Fastest).Open();
                    file.Write(stream);
                }
            }
            File.Move(partial, packPath, overwrite: true);
        }
        finally
        {
            File.Delete(partial);
        }
    }

    private static string[] Named(IReadOnlyCollection<string> texts)
        => [.. BodyMods.All.Select(body => (body.Label, At: texts.Select((text, index) => (Index: index, body.Name.Match(text))).FirstOrDefault(text => text.Item2.Success)))
            .Where(body => body.At.Item2 is not null).OrderBy(body => body.At.Index).ThenBy(body => body.At.Item2.Index).Select(body => body.Label)];

    private static void WriteJson(ZipArchive archive, string entry, object value)
    {
        using var writer = new StreamWriter(archive.CreateEntry(entry).Open(), new UTF8Encoding(false));
        writer.Write(JsonSerializer.Serialize(value));
    }

#if DEBUG
    public static void SelfCheck()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"sorcha-fit-{Guid.NewGuid():N}");
        var mod = Path.Combine(folder, "Dress");
        var loaded = new Dictionary<string, HashSet<string>>
        {
            [Path.Combine(mod, "legs", "pants.mdl")] = ["chara/equipment/e6101/model/c0201e6101_dwn.mdl"],
            [Path.Combine(mod, "top", "rue_m.mdl")] = ["chara/equipment/e6100/model/c0201e6100_top.mdl", "chara/equipment/e6100/model/c0201e6100_top.mdl"],
            [Path.Combine(mod, "top", "fabric.tex")] = ["chara/equipment/e6100/texture/v01_c0201e6100_top_d.tex"],
            [Path.Combine(folder, "Dress Two", "top.mdl")] = ["chara/equipment/e6102/model/c0201e6102_top.mdl"],
            ["chara/equipment/e0001/model/c0201e0001_sho.mdl"] = ["chara/equipment/e0001/model/c0201e0001_sho.mdl"],
            // [Anno] Loco Moco Vacation draws its hip and thigh tattoos on the right ring.
            [Path.Combine(mod, "tattoo", "rir.mdl")] = ["chara/accessory/a0103/model/c0201a0103_rir.mdl"],
            [Path.Combine(mod, "ear.mdl")] = ["chara/accessory/a0001/model/c1101a0001_ear.mdl"],
        };
        var garments = Garments(loaded, mod + Path.DirectorySeparatorChar);
        if (garments.Length != 3 || garments[0] is not { Slot: "_top", Race: "0201", GamePath: "chara/equipment/e6100/model/c0201e6100_top.mdl" }
            || garments[1].Slot != "_dwn" || !garments[0].File.EndsWith("rue_m.mdl", StringComparison.Ordinal)
            || garments[2] is not { Slot: "_rir", Race: "0201", GamePath: "chara/accessory/a0103/model/c0201a0103_rir.mdl" })
            throw new InvalidOperationException("A fit must take only the gear models the actor draws from the mod's own folder, top first, and an accessory only with a top or legs of its race.");
        if (Garments(loaded, mod, piercings: true) is not [{ Slot: "_ear" }, { Slot: "_rir" }])
            throw new InvalidOperationException("A fit of a piercing mod must take its accessory models, and only those.");
        if (!IsAccessory("_rir") || IsAccessory("_top") || !TakesLegs("_ear") || TakesLegs("_dwn") || SizeSlot("_rir") != "_top")
            throw new InvalidOperationException("An accessory must be sized by the chest and the legs.");

        static string SourceBody(string modName, string[] chosen, string body, string description = "", string page = "", string picked = "")
            => BodyFit.SourceBody(MadeFor(modName, chosen, description, page), body, picked);
        // XMA 8069 and 5082 name their body only in the page's title.
        if (SourceBody("Maidslut", ["Red"], "RueXB+", page: "[Legacy Eve] Maidslut") != "Eve" || SourceBody("Dress for YAB", [], "RueXB+", page: "[Gen3] Dress") != "YAB"
            || SourceBody("Dress", [], "RueXB+", "For Rue+, a YAB port on my page", "[Gen3] Dress") != string.Empty
            || SourceBody("Dress", [], "RueXB+", page: "Dress [Bibo+, Gen3]") != string.Empty || SourceBody("Dress", [], "RueXB+", page: "Dress, RueXB+") != string.Empty)
            throw new InvalidOperationException("A site page may name a mod's body only when the mod itself names none.");
        if (SourceBody("Towel", [], "RueXB+", picked: "Gen3") != "Gen3" || SourceBody("Dress Rue-Yab", [], "RueXB+", picked: "YAB") != "YAB"
            || SourceBody("Dress for YAB", [], "RueXB+", picked: "Gen3") != "YAB" || SourceBody("Dress for YAB", [], "YAB", picked: "Gen3") != string.Empty
            || SourceBody("Dress Rue-Yab", [], "YAB", picked: "RUE+") != string.Empty || SourceBody("Towel", [], "YAB", picked: "YAB") != string.Empty)
            throw new InvalidOperationException("The player's pick must say a mod's body only when the mod leaves it open.");
        static string Guess(string body, string[] madeFor, string[]? options = null, string skin = "", string picked = "")
            => BodyFit.SourceBody(madeFor, body, picked, Likely(madeFor, body, options ?? [], skin));
        // Cultist's Confession has plain options for YAB beside its Rue and Lavabod ones; Lith's Hellbound draws Bibo+ shoes
        // under Rue+ clothes; Aviator Jacket is one model for Rue+ and YAB.
        string[] confession = ["Top", "Large", "Large Rue", "Lavabod Teardrop"];
        if (Guess("Bibo+", ["RUE+", "YAB", "Lavabod"], confession) != "YAB" || Guess("RueXB+", ["RUE+", "Bibo+"], ["Rue Medium", "Bibo"]) != "RUE+"
            || Guess("YAB", MadeFor("Hellbound", ["Rue Medium", "Rue WC", "Bibo"], string.Empty, string.Empty), ["Rue Medium", "Bibo"]) != "RUE+"
            || Guess("Bibo+", MadeFor("Aviator Jacket Rue-Yab", [], string.Empty, string.Empty)) != "RUE+" || Guess("YAB", ["RUE+", "YAB"]) != string.Empty)
            throw new InvalidOperationException("Clothes naming several bodies must start from the likeliest one.");
        if (Guess("RueXB+", [], skin: "Gen3") != "Gen3" || Guess("Gen3", [], skin: "Gen3") != string.Empty || Guess("RueXB+", []) != string.Empty
            || Guess("RueXB+", [], skin: "Gen3", picked: "Eve") != "Eve" || Guess("RueXB+", [], skin: "Gen3", picked: "RueXB+") != string.Empty
            || Guess("RueXB+", ["Eve"], skin: "Gen3") != "Eve")
            throw new InvalidOperationException("Clothes naming no body must start from their skin's, and the player's pick must win over it.");
        if (PageBodies("[Gen3] Dress", ["bibo"], string.Empty).Length != 0 || PageBodies("Dress", ["dress", "yab"], "For Rue+") is not ["YAB"]
            || PageBodies("Dress", ["dress"], "Made on Rue+, Bibo+ textures") is not ["RUE+", "Bibo+"] || PageBodies("Dress", [], string.Empty).Length != 0)
            throw new InvalidOperationException("A page's tags, else its description, must say a mod's body when its title does not.");
        // Nyaughty's Bloodspiller (XMA 4067) names Eve only in its options.
        if (SourceBody("[Veil] Mentally Unstable", ["Rue+ M", "Off"], "RueXB+") != "RUE+" || SourceBody("[Veil] Mentally Unstable", ["YAB M"], "YAB") != string.Empty
            || SourceBody("Hanzo Dojo - Platforms Rue", [], "RueXB+") != "RUE+" || SourceBody("[Pocky] Aviator Jacket Rue-Yab S-M-L", [], "RueXB+") != string.Empty
            || SourceBody("Plain Dress", ["Red"], "RueXB+") != string.Empty || SourceBody("Dress for YAB", ["Rue+ M"], "RueXB+") != "RUE+"
            || SourceBody("Dress", ["Rue+ M", "YAB heels"], "RueXB+") != string.Empty || SourceBody("Bloodspiller", ["Default Eve Chest"], "RueXB+") != "Eve"
            || SourceBody("TightAndFirm-Lingerie-3-2-1", [], "RueXB+", "Mod imported from TexTools mod pack.") != "Gen3"
            || SourceBody("Tight&Firm-Lingerie-HighCut", [], "RueXB+") != "Gen3"
            || SourceBody("TightAndFirmDominaNoctis", [], "RueXB+", "Mod imported from TexTools mod pack.") != "Gen3"
            || SourceBody("[Pocky] Laced in Leather", ["Dress"], "RueXB+", "Fit for RUE M WC | YAS needed!") != "RUE+"
            || SourceBody("Dress", [], "RueXB+", "For Rue+, a YAB port on my page") != string.Empty
            || SourceBody("Dress for YAB", [], "RueXB+", "Fit for Rue+") != "YAB" || SourceBody("Dress", [], "RueXB+", "Made for RueXB+") != string.Empty)
            throw new InvalidOperationException("A fit's source must be the one other body the chosen options, else the mod's name, name.");
        // Mentally Unstable on Rue+ M: its YAB legs group keeps YAB WC chosen.
        var layer = new Dictionary<string, List<string>>
        {
            ["01. Body"] = ["Rue+ M"],
            ["02. Legs · Rue+"] = ["Rue+ SC"],
            ["02. Legs · YAB"] = ["YAB WC"],
            ["Rue+ M · SC · Corset Squish"] = ["Dress"],
            ["11. Heels"] = ["Off"],
        };
        if (DecidingOptions(layer, "[Veil] Mentally Unstable", string.Empty) is not ["Rue+ M", "Off"]
            || SourceBody("[Veil] Mentally Unstable", DecidingOptions(layer, "[Veil] Mentally Unstable", string.Empty), "RueXB+") != "RUE+")
            throw new InvalidOperationException("Only the choices of groups not named for a body mod may say which body a mod is on.");
        // Tira's Basic Crop Top on RueXB+: one group per body, Rue M chosen, every body in its description.
        var cropTop = new Dictionary<string, List<string>>
        {
            ["BIBO - Perky"] = ["Nothing"],
            ["BIMBO 1.0"] = ["Nothing"],
            ["BIMBO 2.0"] = ["Nothing"],
            ["RUE"] = ["Rue M"],
            ["YAB"] = ["Nothing"],
        };
        const string cropTopName = "[TiraXIV] Tira's Basic Crop Top";
        const string cropTopSizes = "Sizes: Rue, Yab, Bibo, Bimbo";
        var cropTopChosen = DecidingOptions(cropTop, cropTopName, cropTopSizes);
        if (cropTopChosen is not ["Rue M"] || SourceBody(cropTopName, cropTopChosen, "RueXB+", cropTopSizes) != "RUE+"
            || From(cropTopChosen, [], "RUE+") != "Rue M"
            || DecidingOptions(cropTop, "Crop Top Rue", cropTopSizes) is not []
            || DecidingOptions(cropTop, cropTopName, "Fit for Rue+") is not []
            || DecidingOptions(new Dictionary<string, List<string>> { ["RUE"] = ["Rue M"], ["YAB"] = ["YAB M"] }, "Top", string.Empty) is not ["Rue M", "YAB M"])
            throw new InvalidOperationException("A pack with one group per body must be read from the body group set to a model, only when nothing else says.");
        // Mentally Unstable's Body group: a version for YAB, none for RueXB+.
        string[] veil = ["Rue+ S", "Rue+ M", "Rue+ L", "YAB S", "YAB M", "YAB L", "Off"];
        if (!HasVersion(veil, "YAB") || HasVersion(veil, "RueXB+") || HasVersion(["Rue+ M"], "LaRue") || HasVersion([], "YAB")
            || !HasVersion(["RueXB Sizes:", "Small", "Innie"], "RueXB+") || HasVersion(["Rue/Yab Sizes:", "Rue M", "Yab M"], "RueXB+"))
            throw new InvalidOperationException("A pack has a version for a body only when an option or a group names that body.");
        // [Lok] Jessie for Bimbo+: its one size group is named for the body, as its name is, whatever its page names.
        var jessie = new Dictionary<string, List<string>> { ["Bimbo+ Dress"] = ["Bimbo+ Large"] };
        var jessieChosen = DecidingOptions(jessie, "[Lok] Jessie for Bimbo+", string.Empty);
        if (SourceBody("[Lok] Jessie for Bimbo+", jessieChosen, "RueXB+", page: "Jessie [Bibo+]") != "Bimbo+"
            || From(jessieChosen, jessie.Values.SelectMany(options => options), "Bimbo+") != "Bimbo+ Large" || SizeHint("Bimbo+", ["Bimbo+ Large"]) != "Large"
            || SizeHint("Bimbo+", ["Bimbo 2.0 M"]) != "M")
            throw new InvalidOperationException("Clothes for Bimbo+ must be fitted from it, by the size their options name.");
        if (From(["Rue+ M", "Off"], ["Rue+ M", "Off", "Rue+ SC"], "RUE+") != "Rue+ M" || From(["Red"], ["Red"], "RUE+") != "RUE+")
            throw new InvalidOperationException("A fit's name must say which variant it was made from.");
        if (SizeHint("RUE+", ["Rue+ M", "[Veil] Mentally Unstable"]) != "M" || SizeHint("RUE+", ["RUE+", "[Pocky] Laced in Leather", "Fit for RUE M WC | YAS needed!"]) != "M"
            || SizeHint("RUE+", ["Dress (Rue+ Large)"]) != "Large" || SizeHint("RUE+", ["Sloppy Fiend- Rue SML", null]) is not null
            || SizeHint("RUE+", ["RueXB+ M", "YAB M"]) is not null || SizeHint("YAB", ["Rue+ M, YAB L"]) != "L")
            throw new InvalidOperationException("A fit's size hint must be the size word right after the source body's name.");
        // Chosen in two groups: the top, and a cheekier cut of the same legs that the actor does not draw.
        ModOptionFiles.Served[] served =
        [
            new("Chest size", "Medium_Buff", garments[0].GamePath, "top/rue_m.mdl"), new("Panties", "sc small", garments[1].GamePath, "legs/cheeky.mdl"),
            new("Panties", "wc", garments[1].GamePath, "legs/pants.mdl"),
        ];
        if (SizeWords("YAB", garments, garments[0], served, mod, "M") != "YAB Medium_Buff\nYAB Chest size\nM" || SizeWords("YAB", garments, garments[1], served, mod, "M") != "YAB wc\nYAB Panties"
            || SizeWords("YAB", garments[1..], garments[1], [], mod, "M") != "YAB\nM" || SizeWords("YAB", garments, garments[1], [], mod, "M") != "YAB")
            throw new InvalidOperationException("A garment's size words must be those of the option serving its file, and the mod's own size its main garment's.");

        // Frilly Bikini: a TF3 top over Tre bottoms, on a mod whose description names both.
        ModOptionFiles.Served[] mixed = [new("Top Size Options", "TF3", garments[0].GamePath, "top/rue_m.mdl"), new("Bottom Size Options", "Tre", garments[1].GamePath, "legs/pants.mdl")];
        if (MadeOn("Gen3", ["Gen3", "Tre"], garments[0], mixed, mod) != "Gen3" || MadeOn("Gen3", ["Gen3", "Tre"], garments[1], mixed, mod) != "Tre"
            || MadeOn("Gen3", ["Gen3"], garments[1], mixed, mod) != "Gen3" || MadeOn("YAB", ["YAB", "Tre"], garments[1], served, mod) != "YAB")
            throw new InvalidOperationException("A garment must be refitted from the installed body mod its own option names, else from the mod's.");
        var wornMixed = new Dictionary<string, List<string>> { ["Top Size Options"] = ["TF3"], ["Bottom Size Options"] = ["Tre"], ["RueXB+"] = ["None"] };
        if (!OtherSources(wornMixed, "Gen3", "RueXB+").SequenceEqual(["Tre"]) || OtherSources(new Dictionary<string, List<string>> { ["Size"] = ["Medium"] }, "Gen3", "RueXB+").Length != 0)
            throw new InvalidOperationException("Only the body mods the worn options name may be looked up as further sources.");
        using (var over = JsonDocument.Parse(Request(garments[0], "C:/mods/Gen3", "C:/mods/RUEXB+", "chest/small.mdl", new Dictionary<string, List<string>>(), "legs/a.mdl", garments[1].File, outfitLegsBody: "C:/mods/Tre")))
        using (var alone = JsonDocument.Parse(Request(garments[0], "C:/mods/Gen3", "C:/mods/RUEXB+", "chest/small.mdl", new Dictionary<string, List<string>>(), "legs/a.mdl", outfitLegsBody: "C:/mods/Tre")))
        {
            if (over.RootElement.GetProperty("outfitLegsBody").GetString() != "C:/mods/Tre" || alone.RootElement.GetProperty("outfitLegsBody").ValueKind != JsonValueKind.Null)
                throw new InvalidOperationException("The body of an outfit's legs must go with those legs only.");
        }

        Size[] sizes = [new("chest/small.mdl", "Chest", "Small"), new("Chest\\EXQB.mdl", "Chest", "EXQB")];
        var noBare = new HashSet<string>();
        if (TargetSize(sizes, new Dictionary<string, List<string>> { ["Chest"] = ["EXQB"] }, noBare) != sizes[1]
            || TargetSize(sizes, new Dictionary<string, List<string>> { ["Legs"] = ["Gen A"] }, noBare) is not null
            || TargetSize(sizes[..1], new Dictionary<string, List<string>>(), noBare) != sizes[0] || TargetSize([], new Dictionary<string, List<string>>(), noBare) is not null)
            throw new InvalidOperationException("A fit must go onto the size the body mod's settings choose.");
        if (SizeSlot("_sho") != "_dwn" || SizeSlot("_glv") != "_top" || SizeSlot("_top") != "_top" || SizeSlot("_dwn") != "_dwn")
            throw new InvalidOperationException("A shoe must be sized by its legs and a glove by its arms.");
        // RueXB+ with Small for the smallclothes and EXQB for the Emperor's New Clothes: the bare body's choice wins.
        if (TargetSize(sizes, new Dictionary<string, List<string>> { ["Chest"] = ["Small"] }, new HashSet<string> { "chest/exqb.mdl" }) != sizes[1]
            || TargetSize(sizes, new Dictionary<string, List<string>> { ["Chest"] = ["Small"] }, new HashSet<string> { "legs/a.mdl" }) != sizes[0])
            throw new InvalidOperationException("A fit must go onto the bare body's size first, then the smallclothes'.");
        if (MadeByOlderProteus(Stamp((1, 4)), (1, 4)) || MadeByOlderProteus(Stamp((1, 5)), (1, 4)) || MadeByOlderProteus(Stamp((2, 0)), (1, 4))
            || !MadeByOlderProteus(Stamp((1, 3)), (1, 4)) || !MadeByOlderProteus(Stamp((0, 9)), (1, 4)) || !MadeByOlderProteus("1.0", (1, 4))
            || !MadeByOlderProteus(string.Empty, (1, 4)))
            throw new InvalidOperationException("Only a fit an older or unknown Proteus made counts as older.");
        if (ModName(" Dress ", "Rue+ M", "RueXB+", ["Small", "Gen A", "Small"]) != "Dress (Rue+ M on RueXB+ Small, Gen A)")
            throw new InvalidOperationException("A fit's name must name its variant, body and sizes once each.");
        if (FittedTo(ModName("Dress", "Rue+ M", "RueXB+", ["Small", "Gen A"]), " Dress ") != "RueXB+ Small, Gen A"
            || FittedTo("Dress (Red)", "Dress") is not null || FittedTo("Dress Two (Rue+ M on RueXB+ Small)", "Dress") is not null
            || FittedTo("Dress (Rue+ M on Nobody Small)", "Dress") is not null || FittedTo("Dress", "Dress") is not null
            || FitSources(["Dress (Rue+ M on RueXB+ Small)", "Hat", "Dress"]) is not [2, -1, -1])
            throw new InvalidOperationException("A fit must be told by its name: its source's name, then the body it went onto.");
        var ontoRueXb = ModName("Dress", "Rue+ M", "RueXB+", ["Small"]);
        // Hanzo Dojo's Spiked Choker names Eve on its page and holds a necklace.
        const string choker = "chara/accessory/a0117/model/c0201a0117_nek.mdl";
        if (HasGarment([choker, "chara/equipment/e6089/model/c0101e6089_met.mdl"]) || !HasGarment([choker, "chara/equipment/e6100/model/c0201e6100_sho.mdl"]) || !HasGarment([]))
            throw new InvalidOperationException("A mod of jewellery or hats alone must not wait for a fit.");
        if (!IsOnto(ontoRueXb, "Dress", "RueXB+") || IsOnto(ontoRueXb, "Dress", "YAB") || IsOnto(ontoRueXb, "Dress", "RUE+") || IsOnto(ontoRueXb, "Skirt", "RueXB+"))
            throw new InvalidOperationException("A fit made for the body worn before must be told from one for the body worn now.");
        int chestBit = SlotBit("chara/equipment/e6100/model/c0201e6100_top.mdl"), legsBit = SlotBit("chara/equipment/e6100/model/c0201e6100_dwn.mdl"),
            shoesBit = SlotBit("chara/equipment/e6100/model/c0201e6100_sho.mdl");
        if (chestBit == 0 || chestBit == legsBit || SlotBit("chara/equipment/e6100/material/v0001/mt_c0201e6100_top_a.mtrl") != 0 || SlotBit("x") != 0
            || !Hides(chestBit, chestBit | legsBit | shoesBit) || Hides(legsBit, chestBit) || Hides(shoesBit, chestBit | legsBit | shoesBit)
            || !Hides(chestBit | legsBit | shoesBit, shoesBit) || Hides(0, chestBit) || Hides(chestBit, 0))
            throw new InvalidOperationException("Clothes must hide others only by the chest or the legs, or by the one slot the others have.");
        if (!IsOnTrunk(chestBit | shoesBit) || IsOnTrunk(shoesBit) || !NeedsNoFit(["_sho: It reaches no legs, so it keeps its own shape: nothing to refit."]) || NeedsNoFit([])
            || NeedsNoFit(["_sho: It reaches no legs, so it keeps its own shape: nothing to refit.", "_dwn: Its size could not be read."]))
            throw new InvalidOperationException("Only a mod the refit has nothing to change in may count as fitting every body.");
        if (!IsFrom(ModName("Dress ", "Rue+ M", "RueXB+", ["Small"]), "Dress", "Rue+ M") || IsFrom(ModName("Dress", "Rue+ M", "RueXB+", ["Small"]), "Dress", "Rue+ L"))
            throw new InvalidOperationException("A fit must say which variant of its original it was made from.");

        using (var request = JsonDocument.Parse(Request(garments[0], "C:/mods/Rue+", "C:/mods/RUEXB+", "chest/small.mdl", new Dictionary<string, List<string>> { ["Chest"] = ["Small"] })))
        {
            var root = request.RootElement;
            if (root.GetProperty("slot").GetString() != "_top" || root.GetProperty("race").GetString() != "0201"
                || root.GetProperty("sourceSize").ValueKind != JsonValueKind.Null || root.GetProperty("targetSelected").GetProperty("Chest")[0].GetString() != "Small"
                || root.GetProperty("targetLegs").ValueKind != JsonValueKind.Null || root.GetProperty("outfitLegs").ValueKind != JsonValueKind.Null
                || root.GetProperty("sourceHint").ValueKind != JsonValueKind.Null)
                throw new InvalidOperationException("A refit request must name the garment, its slot and race, and the chosen target size.");
        }
        using (var waist = JsonDocument.Parse(Request(garments[1], "C:/mods/Rue+", "C:/mods/RUEXB+", "legs/a.mdl", new Dictionary<string, List<string>>(), null, null, "YAB wc", OutfitTop(garments, garments[1]), "YAB wc", "chest/small.mdl")))
        using (var beneath = JsonDocument.Parse(Request(garments[0], "C:/mods/Rue+", "C:/mods/RUEXB+", "chest/small.mdl", new Dictionary<string, List<string>>(), "legs/a.mdl", garments[1].File, "M", null, "YAB wc", "chest/small.mdl")))
        using (var older = JsonDocument.Parse(Request(garments[1], "C:/mods/Rue+", "C:/mods/RUEXB+", "legs/a.mdl", new Dictionary<string, List<string>>(), outfitTop: garments[0].File)))
        {
            if (waist.RootElement.GetProperty("targetTop").GetString() != "chest/small.mdl" || waist.RootElement.GetProperty("outfitTop").GetString() != garments[0].File
                || waist.RootElement.GetProperty("outfitLegsHint").ValueKind != JsonValueKind.Null || beneath.RootElement.GetProperty("outfitLegsHint").GetString() != "YAB wc"
                || beneath.RootElement.GetProperty("targetTop").ValueKind != JsonValueKind.Null || older.RootElement.GetProperty("outfitTop").ValueKind != JsonValueKind.Null)
                throw new InvalidOperationException("Only legs may name the chest their waistband moves onto, and their outfit's top only with it.");
        }
        using (var hinted = JsonDocument.Parse(Request(garments[0], "C:/mods/Rue+", "C:/mods/RUEXB+", "chest/small.mdl", new Dictionary<string, List<string>>(), sourceHint: "M")))
        {
            if (hinted.RootElement.GetProperty("sourceHint").GetString() != "M")
                throw new InvalidOperationException("A refit request must carry the mod's size hint.");
        }
        // Mentally Unstable's dress over its garters: the dress takes the hips along, read off the garters' model.
        if (OutfitLegs(garments, garments[0]) != garments[1].File || OutfitLegs(garments, garments[1]) is not null
            || OutfitLegs(garments[..1], garments[0]) is not null)
            throw new InvalidOperationException("A top's outfit legs must be the legs model drawn with it, for that race.");
        if (OutfitTop(garments, garments[2]) != garments[0].File || OutfitLegs(garments, garments[2]) != garments[1].File || OutfitTop(garments, garments[0]) is not null)
            throw new InvalidOperationException("An accessory's outfit must be the top and legs models drawn with it.");
        using (var ring = JsonDocument.Parse(Request(garments[2], "C:/mods/Rue+", "C:/mods/RUEXB+", "chest/small.mdl", new Dictionary<string, List<string>>(), "legs/a.mdl",
            garments[1].File, outfitTop: garments[0].File)))
        using (var dress = JsonDocument.Parse(Request(garments[0], "C:/mods/Rue+", "C:/mods/RUEXB+", "chest/small.mdl", new Dictionary<string, List<string>>(), outfitTop: garments[0].File)))
        {
            if (ring.RootElement.GetProperty("targetLegs").GetString() != "legs/a.mdl" || ring.RootElement.GetProperty("outfitLegs").GetString() != garments[1].File
                || ring.RootElement.GetProperty("outfitTop").GetString() != garments[0].File || dress.RootElement.GetProperty("outfitTop").ValueKind != JsonValueKind.Null)
                throw new InvalidOperationException("An accessory's request must name its outfit's top and legs, and only an accessory's an outfit top.");
        }
        var piercing = Garments(loaded, mod, piercings: true);
        using (var alone = JsonDocument.Parse(Request(piercing[1], "C:/mods/RUEXB+", "C:/mods/Rue+", "chest/large.mdl", new Dictionary<string, List<string>>(), "legs/a.mdl",
            OutfitLegs(piercing, piercing[1]), outfitTop: OutfitTop(piercing, piercing[1]))))
        {
            if (alone.RootElement.GetProperty("targetLegs").GetString() != "legs/a.mdl" || alone.RootElement.GetProperty("outfitLegs").ValueKind != JsonValueKind.Null
                || alone.RootElement.GetProperty("outfitTop").ValueKind != JsonValueKind.Null)
                throw new InvalidOperationException("A piercing's request must name both sizes to move onto and no outfit.");
        }
        // Dragon Princess's thigh-high boots carry no skin: they go with the legs worn under them.
        Garment boots = new("C:/mods/Outfit/boots.mdl", garments[1].GamePath.Replace("_dwn", "_sho", StringComparison.Ordinal), "_sho", garments[1].Race);
        var gloves = boots with { Slot = "_glv" };
        if (OutfitLegs(garments, boots) != garments[1].File || OutfitTop(garments, boots) is not null || OutfitTop(garments, gloves) != garments[0].File
            || OutfitLegs(garments, gloves) is not null || !IsEnd("_sho") || !IsEnd("_glv") || IsEnd("_dwn"))
            throw new InvalidOperationException("A shoe's outfit must be the legs model drawn with it, and a glove's the top.");
        using (var shoe = JsonDocument.Parse(Request(boots, "C:/mods/Rue+", "C:/mods/RUEXB+", "legs/a.mdl", new Dictionary<string, List<string>>(), outfitLegs: garments[1].File)))
        {
            if (shoe.RootElement.GetProperty("outfitLegs").GetString() != garments[1].File || shoe.RootElement.GetProperty("targetLegs").ValueKind != JsonValueKind.Null)
                throw new InvalidOperationException("A shoe's request must name the outfit's legs, its own size being one already.");
        }
        using (var top = JsonDocument.Parse(Request(garments[0], "C:/mods/Rue+", "C:/mods/RUEXB+", "chest/small.mdl", new Dictionary<string, List<string>>(), "legs/a.mdl", garments[1].File)))
        using (var legs = JsonDocument.Parse(Request(garments[1], "C:/mods/Rue+", "C:/mods/RUEXB+", "legs/a.mdl", new Dictionary<string, List<string>>(), "legs/a.mdl", garments[1].File)))
        {
            if (top.RootElement.GetProperty("targetLegs").GetString() != "legs/a.mdl" || top.RootElement.GetProperty("outfitLegs").GetString() != garments[1].File
                || legs.RootElement.GetProperty("targetLegs").ValueKind != JsonValueKind.Null || legs.RootElement.GetProperty("outfitLegs").ValueKind != JsonValueKind.Null)
                throw new InvalidOperationException("Only a top's request may name the legs its hem moves onto.");
        }

        try
        {
            var pack = Path.Combine(folder, "fit.pmp");
            WritePack(pack, "Dress (Rue+ M on RueXB+ Small)", "d", Stamp((1, 4)), ["_top: Refitted.", "_dwn: Two\nlines."], [(garments[0].GamePath, [1, 2, 3]), (garments[1].GamePath, [4]), (garments[2].GamePath, [5])]);
            using (var archive = ZipFile.OpenRead(pack))
            {
                using (var metaReader = new StreamReader(archive.GetEntry("meta.json")!.Open()))
                using (var meta = JsonDocument.Parse(metaReader.ReadToEnd()))
                {
                    if (meta.RootElement.GetProperty("Version").GetString() != "Proteus refit 1.4")
                        throw new InvalidOperationException("A fit mod must record the Proteus that made it as its version.");
                }
                using var reader = new StreamReader(archive.GetEntry("default_mod.json")!.Open());
                using var manifest = JsonDocument.Parse(reader.ReadToEnd());
                var files = manifest.RootElement.GetProperty("Files");
                // SHA-256 of 01 02 03 and of 04.
                if (files.GetProperty(garments[0].GamePath).GetString() != "models\\0-039058c6f2c0.mdl" || archive.GetEntry("models/1-e52d9c508c50.mdl")?.Length != 1)
                    throw new InvalidOperationException("A fit mod must hold each model at its game path, in a file named after its content.");
                archive.GetEntry(FitNotes.Entry)!.ExtractToFile(Path.Combine(folder, FitNotes.Entry));
                if (!FitNotes.Read(folder).SequenceEqual(["_top: Refitted.", "_dwn: Two lines."]))
                    throw new InvalidOperationException("A fit mod must keep what was said of each garment, one line each.");
            }
            var refused = 0;
            foreach (var bad in new (string, byte[])[][] { [], [("chara/equipment/e6100/texture/x.tex", [1])], [(garments[0].GamePath, [1]), (garments[0].GamePath, [2])], [(garments[0].GamePath, [])] })
            {
                try
                {
                    WritePack(Path.Combine(folder, "bad.pmp"), "Bad", "d", Stamp((1, 4)), [], bad);
                }
                catch (InvalidDataException)
                {
                    refused++;
                }
            }
            if (refused != 4 || File.Exists(Path.Combine(folder, "bad.pmp")))
                throw new InvalidOperationException("A fit mod must refuse anything but distinct gear models.");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
#endif
}
