#if DEBUG
using System.IO.Compression;
using SharpCompress.Common;
using SharpCompress.Writers.SevenZip;
#endif
using System.Text;
using System.Text.Json;
using ArchiveType = SharpCompress.Common.ArchiveType;

namespace Sorcha;

internal enum PackageKind
{
    // A Penumbra modpack: an archive (.pmp, .zip, .7z, .rar) with meta.json at its root, installed as it is.
    Penumbra,
    // A TexTools modpack: a .ttmp2 zip with TTMPL.mpl and TTMPD.mpd at its root.
    TexTools,
    // A .zip, .7z or .rar that only wraps modpacks, often one per race or style; the player picks one and Sorcha
    // takes it out (PackageArchive.CopyEntry), since Penumbra installs only an archive holding meta.json. Also an old
    // TexTools pack (.ttmp) on its own, as its one variant without an archive entry, since Sorcha rewrites it before
    // Penumbra takes it (LegacyTexToolsPack).
    Bundle,
    // A game texture shared as a loose file (.png, .dds, .tex), alone or in a .zip, .7z or .rar without a modpack; each
    // texture is a variant. Only reported for a mod listed as a tattoo (Inspect's looseTextures): Sorcha lays the
    // chosen one over the character's body skin texture and builds the Penumbra modpack itself (TattooBuilder).
    Textures,
    // Pose files for posing tools (.pose, as Brio and Anamnesis save them, or CMTool's older .cmp), alone or in a .zip,
    // .7z or .rar; each file is a variant, and a .cmp beside a .pose of the same name is left out as its older copy.
    // Only reported for a mod listed as a pose (Inspect's poses). Never installed: Brio loads one onto a character
    // (PosePack, SorchaWindow.Poses.cs).
    Poses,
    // Anything Penumbra cannot install: loose files, password-protected or damaged files.
    Unsupported,
}

// One modpack inside a bundle. Entry is the archive path, only used to find the entry again; Label is what the
// player sees.
internal sealed record PackageVariant(string Entry, string Label, long Bytes);

internal sealed record PackageReport(
    PackageKind Kind,
    string ModName,
    IReadOnlyList<PackageVariant> Variants,
    string? ImageEntry,
    string Problem)
{
    public bool CanInstall => Kind is PackageKind.Penumbra or PackageKind.TexTools;
}

// Checks a downloaded mod package before anything reaches Penumbra. Packages come from mod sites and are
// untrusted: PackageArchive refuses links, encrypted entries and unsafe entry paths, and this reads only the
// archive directory and small metadata entries and refuses oversized archives.
// Penumbra picks its importer by file extension (TexTools for .ttmp2, which must be a zip; its own for .pmp, .zip,
// .7z and .rar), so the kind follows the extension and the content together.
internal static class ModPackage
{
    public const long MaxPackageBytes = 2L << 30;
    public const int MaxEntries = 20_000;
    public const long MaxExpandedBytes = 8L << 30;
    public const long MaxImageBytes = 8L << 20;
    private const int MaxMetadataBytes = 8 << 20;
    private const int MaxVariants = 64;
    // A loose texture: a 4096 x 4096 picture is 64 MB uncompressed, and a .png or compressed texture far smaller.
    public const long MaxTextureBytes = 128L << 20;
    // A pose file is a few hundred KB of JSON; pose collections hold a hundred or more.
    public const long MaxPoseBytes = 4L << 20;
    private const int MaxPoses = 256;
    // A package's declared mod name names its Penumbra folder and every label Sorcha draws for it; a saved look refuses
    // longer names too (RecipeStore), so a mod over it could be tried but never kept.
    public const int MaxModNameLength = 256;

    // The package formats Sorcha installs, by extension (Penumbra picks its importer the same way), .ttmp once rewritten.
    public static readonly string[] InstallableExtensions = [".pmp", ".ttmp2", ".ttmp", ".zip", ".7z", ".rar"];
    // The picture formats a card can draw, in the order a placed picture is looked for.
    public static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png"];

    // The loose texture formats a tattoo can come in; Penumbra reads all three (TattooBuilder).
    public static readonly string[] TextureExtensions = [".png", ".dds", ".tex"];
    // Normal, mask and specular maps, and the pictures creators add for show, are not what goes on the skin.
    private static readonly string[] OtherMapEndings = ["_n", "_norm", "_normal", "_s", "_m", "_mask", "_mult", "_spec", "_id"];
    private static readonly string[] OtherMapWords = ["normal", "mask", "specular", "preview", "showcase", "screenshot"];

    public static bool IsInstallable(string fileName) => HasExtension(fileName, InstallableExtensions);

    public static bool IsTextureName(string fileName) => HasExtension(fileName, TextureExtensions);

    public static bool IsImageName(string fileName) => HasExtension(fileName, ImageExtensions);

    public static bool IsPoseName(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() is ".pose" or ".cmp";

    // looseTextures: the mod is listed as a tattoo, so loose textures are reported as PackageKind.Textures instead
    // of refused. Loose files of any other mod (a hairstyle's, a piece of gear's) are not something to lay on the skin.
    // poses: the mod is listed as a pose, so pose files are reported as PackageKind.Poses.
    public static PackageReport Inspect(string path, bool looseTextures = false, bool poses = false)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return Inspect(stream, Path.GetFileName(path), looseTextures, poses);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Unsupported("Sorcha could not read the downloaded file.");
        }
    }

    public static PackageReport Inspect(Stream stream, string fileName, bool looseTextures = false, bool poses = false)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        if (poses && IsPoseName(fileName))
        {
            return stream.Length is > 0 and <= MaxPoseBytes
                ? new PackageReport(PackageKind.Poses, string.Empty, [new PackageVariant(string.Empty, Path.GetFileNameWithoutExtension(fileName), stream.Length)], null, string.Empty)
                : Unsupported("The pose file is empty or larger than 4 MB.");
        }
        // A texture on its own: its one variant has no archive entry.
        if (looseTextures && IsTextureName(fileName))
        {
            return stream.Length is > 0 and <= MaxTextureBytes
                ? new PackageReport(PackageKind.Textures, string.Empty, [new PackageVariant(string.Empty, Path.GetFileNameWithoutExtension(fileName), stream.Length)], null, string.Empty)
                : Unsupported("The texture is empty or larger than 128 MB.");
        }
        if (!IsInstallable(fileName))
            return Unsupported("This file is not a mod package Sorcha can install.");
        if (stream.Length > MaxPackageBytes)
            return Unsupported("The package is larger than 2 GB.");

        PackageArchive archive;
        try
        {
            archive = PackageArchive.Open(stream, MaxEntries);
        }
        catch (InvalidDataException exception)
        {
            return Unsupported(exception.Message);
        }

        using (archive)
        {
            long expanded = 0;
            foreach (var entry in archive.Entries)
            {
                // Each length is checked before adding, so a forged size cannot overflow the sum.
                if (entry.Length > MaxExpandedBytes - expanded)
                    return Unsupported("The package unpacks to more than 8 GB.");
                expanded += entry.Length;
            }

            if (LegacyTexToolsPack.IsName(fileName))
            {
                return archive.Type == ArchiveType.Zip && LegacyTexToolsPack.IsComplete(archive)
                    ? new PackageReport(PackageKind.Bundle, string.Empty, [new PackageVariant(string.Empty, Path.GetFileNameWithoutExtension(fileName), stream.Length)], null, string.Empty)
                    : Unsupported("The TexTools package is incomplete.");
            }

            var meta = RootEntry(archive, "meta.json");
            if (meta is not null && extension != ".ttmp2")
            {
                if (ReadJson(archive, meta) is not { } metaJson)
                    return Unsupported("The package's meta.json is missing or invalid.");
                using (metaJson)
                {
                    if (StringProperty(metaJson.RootElement, "Name") is not { } name)
                        return Unsupported("The package does not name its mod.");
                    if (name.Length > MaxModNameLength)
                        return Unsupported(LongName);
                    var image = StringProperty(metaJson.RootElement, "Image") is { } declared
                        && archive.Entries.FirstOrDefault(entry => entry.Name == declared) is { } declaredEntry && IsImage(declaredEntry)
                        ? declared
                        : FirstImage(archive);
                    return new PackageReport(PackageKind.Penumbra, name, [], image, string.Empty);
                }
            }

            if (extension == ".ttmp2")
            {
                // Penumbra opens a .ttmp2 as a zip whatever it holds (TexToolsImporter), so another format fails there.
                if (archive.Type != ArchiveType.Zip)
                    return Unsupported("The TexTools package is not a zip file.");
                if (RootEntry(archive, "TTMPL.mpl") is not { } list || RootEntry(archive, "TTMPD.mpd") is null)
                    return Unsupported("The TexTools package is incomplete.");
                if (ReadJson(archive, list) is not { } listJson)
                    return Unsupported("The TexTools package list is invalid.");
                using (listJson)
                {
                    return StringProperty(listJson.RootElement, "Name") switch
                    {
                        null => Unsupported("The TexTools package does not name its mod."),
                        { Length: > MaxModNameLength } => Unsupported(LongName),
                        var name => new PackageReport(PackageKind.TexTools, name, [], null, string.Empty),
                    };
                }
            }

            if (extension is ".zip" or ".7z" or ".rar" && Modpacks(archive) is { Count: > 0 } variants)
            {
                return variants.Count > MaxVariants
                    ? Unsupported("The archive holds too many modpacks.")
                    : new PackageReport(PackageKind.Bundle, string.Empty, variants, FirstImage(archive), string.Empty);
            }

            // No card picture from the archive: its pictures are the textures themselves.
            if (looseTextures && extension is ".zip" or ".7z" or ".rar" && Variants(archive, IsSkinTexture) is { Count: > 0 } textures)
            {
                return textures.Count > MaxVariants
                    ? Unsupported("The archive holds too many textures to choose from.")
                    : new PackageReport(PackageKind.Textures, string.Empty, textures, null, string.Empty);
            }

            if (poses && extension is ".zip" or ".7z" or ".rar" && Variants(archive, PoseFiles(archive)) is { Count: > 0 } poseFiles)
            {
                return poseFiles.Count > MaxPoses
                    ? Unsupported($"The archive holds more than {MaxPoses} poses.")
                    : new PackageReport(PackageKind.Poses, string.Empty, poseFiles, FirstImage(archive), string.Empty);
            }

            return Unsupported(poses ? "The archive holds no .pose or .cmp files." : "The archive holds loose files, not a Penumbra or TexTools package.");
        }
    }

    private static readonly string LongName = $"The package's mod name is longer than {MaxModNameLength} characters.";

    private static PackageReport Unsupported(string problem)
        => new(PackageKind.Unsupported, string.Empty, [], null, problem);

    private static PackageArchiveEntry? RootEntry(PackageArchive archive, string name)
        => archive.Entries.FirstOrDefault(entry => string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase));

    private static JsonDocument? ReadJson(PackageArchive archive, PackageArchiveEntry entry)
    {
        if (archive.ReadSmall(entry.Name, MaxMetadataBytes) is not { } bytes)
            return null;
        try
        {
            // Many packages start their JSON with a UTF-8 byte order mark (as .NET's File.WriteAllText with
            // Encoding.UTF8 writes it), which Penumbra accepts and System.Text.Json does not.
            var json = bytes.AsMemory();
            if (json.Span.StartsWith(Encoding.UTF8.Preamble))
                json = json[Encoding.UTF8.Preamble.Length..];
            return JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? StringProperty(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return null;
        foreach (var property in element.EnumerateObject())
        {
            if (!string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase) || property.Value.ValueKind != JsonValueKind.String)
                continue;
            var value = property.Value.GetString()?.Trim();
            return string.IsNullOrEmpty(value) ? null : value;
        }
        return null;
    }

    // The archive's pose files, without a .cmp that has a .pose of the same path: the same pose saved again by Brio.
    private static Func<PackageArchiveEntry, bool> PoseFiles(PackageArchive archive)
    {
        var saved = archive.Entries
            .Where(entry => IsPoseFile(entry) && !IsCmToolName(entry.Name))
            .Select(entry => Path.ChangeExtension(entry.Name, null))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return entry => IsPoseFile(entry) && !(IsCmToolName(entry.Name) && saved.Contains(Path.ChangeExtension(entry.Name, null)));
    }

    private static bool IsPoseFile(PackageArchiveEntry entry)
        => entry.Length is > 0 and <= MaxPoseBytes && IsPoseName(entry.Name);

    private static bool IsCmToolName(string fileName) => Path.GetExtension(fileName).Equals(".cmp", StringComparison.OrdinalIgnoreCase);

    private static bool IsModpack(PackageArchiveEntry entry)
        => entry.Length > 0 && Path.GetExtension(entry.Name).ToLowerInvariant() is ".pmp" or ".ttmp2";

    // The archive's modpacks; old TexTools packs only when it holds nothing newer, which is then the same mod saved again.
    private static List<PackageVariant> Modpacks(PackageArchive archive)
        => Variants(archive, IsModpack) is { Count: > 0 } modpacks ? modpacks
            : Variants(archive, entry => entry.Length > 0 && LegacyTexToolsPack.IsName(entry.Name));

    // A texture that may be the skin's base colour, going by its name; TattooBuilder checks the file itself.
    private static bool IsSkinTexture(PackageArchiveEntry entry)
    {
        if (entry.Length is <= 0 or > MaxTextureBytes || !IsTextureName(entry.Name))
            return false;
        var name = Path.GetFileNameWithoutExtension(entry.Name).ToLowerInvariant();
        return !OtherMapEndings.Any(ending => name.EndsWith(ending, StringComparison.Ordinal))
            && !OtherMapWords.Any(word => name.Contains(word, StringComparison.Ordinal));
    }

    // The archive's modpacks, textures or poses as variants, in name order.
    private static List<PackageVariant> Variants(PackageArchive archive, Func<PackageArchiveEntry, bool> wanted)
    {
        var packages = archive.Entries
            .Where(wanted)
            .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        // Bundles often repeat a file name in sibling folders ("Modpacks/Shiny Eyes.pmp" and
        // "Vivi Sculpt Compatible Modpacks/Shiny Eyes.pmp"), so a repeated name is labelled with its folder.
        var repeated = packages
            .GroupBy(entry => Path.GetFileNameWithoutExtension(entry.Name), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return packages
            .Select(entry =>
            {
                var label = Path.GetFileNameWithoutExtension(entry.Name);
                var folder = Path.GetFileName(Path.GetDirectoryName(entry.Name.Replace('\\', '/')) ?? string.Empty);
                return new PackageVariant(entry.Name, repeated.Contains(label) && folder.Length > 0 ? $"{label} ({folder})" : label, entry.Length);
            })
            .ToList();
    }

    private static string? FirstImage(PackageArchive archive)
        => archive.Entries
            .Where(IsImage)
            .OrderBy(entry => entry.Name.Count(character => character is '/' or '\\'))
            .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault()?.Name;

    private static bool IsImage(PackageArchiveEntry entry)
        => entry.Length is > 0 and <= MaxImageBytes && IsImageName(entry.Name);

    private static bool HasExtension(string fileName, string[] extensions)
        => extensions.Contains(Path.GetExtension(fileName).ToLowerInvariant());

#if DEBUG
    public static void SelfCheck()
    {
        var penumbra = Check("Mod.pmp", ("meta.json", "{\"FileVersion\":3,\"Name\":\" Shark Hat \",\"Image\":\"images/cover.png\"}"), ("images/cover.png", "png"), ("default_mod.json", "{}"));
        if (penumbra is not { Kind: PackageKind.Penumbra, ModName: "Shark Hat", ImageEntry: "images/cover.png", CanInstall: true })
            throw new InvalidOperationException("A Penumbra package must report its mod name and image.");
        if (Check("Mod.zip", ("meta.json", "{\"Name\":\"Zipped\"}"), ("preview.jpg", "jpg")) is not { Kind: PackageKind.Penumbra, ModName: "Zipped", ImageEntry: "preview.jpg" })
            throw new InvalidOperationException("A .zip holding meta.json is a Penumbra package.");
        var byteOrderMark = ((char)0xFEFF).ToString();
        if (Check("Mod.pmp", ("meta.json", byteOrderMark + "{\r\n  \"FileVersion\": 3,\r\n  \"Name\": \"[DVNO] 5:15\",\r\n  \"Image\": \"\"\r\n}")) is not { Kind: PackageKind.Penumbra, ModName: "[DVNO] 5:15", ImageEntry: null }
            || Check("Brows.ttmp2", ("TTMPL.mpl", byteOrderMark + "{\"Name\":\"Marked\"}"), ("TTMPD.mpd", "data")) is not { Kind: PackageKind.TexTools, ModName: "Marked" })
            throw new InvalidOperationException("Package JSON that starts with a UTF-8 byte order mark must be read.");
        if (Check("Brows.ttmp2", ("TTMPL.mpl", "{\"TTMPVersion\":\"1.3s\",\"Name\":\"Darkened Eyebrows\"}"), ("TTMPD.mpd", "data")) is not { Kind: PackageKind.TexTools, ModName: "Darkened Eyebrows" })
            throw new InvalidOperationException("A TexTools package must report its mod name.");
        if (Check("Brows.ttmp2", ("TTMPL.mpl", "{\"Name\":\"No data\"}")).Kind != PackageKind.Unsupported
            || Check("Brows.zip", ("TTMPL.mpl", "{\"Name\":\"Wrong extension\"}"), ("TTMPD.mpd", "data")).Kind != PackageKind.Unsupported)
            throw new InvalidOperationException("TexTools packages need both files and the .ttmp2 extension, which Penumbra's importer requires.");
        var longName = new string('a', MaxModNameLength + 1);
        if (Check("Mod.pmp", ("meta.json", "{\"Name\":\"\"}")).Kind != PackageKind.Unsupported
            || Check("Mod.pmp", ("meta.json", "not json")).Kind != PackageKind.Unsupported
            || Check("Mod.pmp", ("meta.json", $"{{\"Name\":\"{longName}\"}}")).Kind != PackageKind.Unsupported
            || Check("Brows.ttmp2", ("TTMPL.mpl", $"{{\"Name\":\"{longName}\"}}"), ("TTMPD.mpd", "data")).Kind != PackageKind.Unsupported
            || Check("Mod.pmp", ("meta.json", $"{{\"Name\":\"{longName[1..]}\"}}")).Kind != PackageKind.Penumbra)
            throw new InvalidOperationException("A package without a readable mod name must be refused.");

        var bundle = Check("Eyes.zip", ("Eyes/Modpacks/Shiny Eyes.pmp", "a"), ("Eyes/Vivi/Shiny Eyes.pmp", "b"), ("Eyes/Modpacks/Wet Eyes.pmp", "c"), ("Eyes/Preview.jpg", "jpg"), ("Eyes/Info.txt", "x"));
        if (bundle.Kind != PackageKind.Bundle || bundle.CanInstall || bundle.ImageEntry != "Eyes/Preview.jpg"
            || !bundle.Variants.Select(variant => variant.Label).SequenceEqual(["Shiny Eyes (Modpacks)", "Wet Eyes", "Shiny Eyes (Vivi)"]))
            throw new InvalidOperationException("A bundle must list its modpacks with distinct labels.");
        // XMA mod 7036's shape, and an old TexTools pack on its own.
        if (Check("Happis.zip", ("Happis/Model Only.ttmp", "a"), ("Happis/Everything.ttmp", "b"), ("Happis/Readme.txt", "x")) is not { Kind: PackageKind.Bundle, Variants: [{ Label: "Everything" }, { Label: "Model Only" }] }
            || Check("Mod.zip", ("Mod.ttmp", "a"), ("Mod.ttmp2", "b")) is not { Kind: PackageKind.Bundle, Variants: [{ Entry: "Mod.ttmp2" }] }
            || Check("Happis.ttmp", ("TTMPL.mpl", "{}"), ("TTMPD.mpd", "data")) is not { Kind: PackageKind.Bundle, CanInstall: false, Variants: [{ Entry: "", Label: "Happis" }] }
            || Check("Happis.ttmp", ("TTMPL.mpl", "{}")).Kind != PackageKind.Unsupported)
            throw new InvalidOperationException("Old TexTools packs must be offered when nothing newer is beside them.");
        // Loose textures count only for a mod listed as a tattoo: the skin's own, without the other maps and pictures.
        var textures = Check("Tat.zip", Zip(("Tat/TBSE/Overlay.png", "a"), ("Tat/Bibo/Overlay.png", "b"), ("Tat/TBSE/Overlay_n.png", "c"), ("Tat/Normal overlay.dds", "d"),
            ("Tat/preview.png", "e"), ("Tat/Legs.TEX", "f"), ("Tat/readme.txt", "g"), ("Tat/empty.png", string.Empty)), looseTextures: true);
        if (textures.Kind != PackageKind.Textures || textures.CanInstall || textures.ImageEntry is not null
            || !textures.Variants.Select(variant => variant.Label).SequenceEqual(["Overlay (Bibo)", "Legs", "Overlay (TBSE)"]))
            throw new InvalidOperationException("A tattoo's loose textures must be listed without the other maps and pictures.");
        if (Check("Tattoo Overlay.png", [1, 2, 3], looseTextures: true) is not { Kind: PackageKind.Textures, Variants: [{ Entry: "", Label: "Tattoo Overlay", Bytes: 3 }] }
            || Check("Tattoo Overlay.png", [1, 2, 3]).Kind != PackageKind.Unsupported
            || Check("Tattoo Overlay.png", [], looseTextures: true).Kind != PackageKind.Unsupported
            || Check("Tat.zip", Zip(("Tat/TBSE/Overlay.png", "a"))).Kind != PackageKind.Unsupported
            || Check("Tat.zip", Zip(("Tat/Overlay.png", "a"), ("Tat/Tat.pmp", "b")), looseTextures: true).Kind != PackageKind.Bundle)
            throw new InvalidOperationException("Loose textures are a package only for a tattoo, and a modpack beside them comes first.");
        // Pose files count only for a mod listed as a pose; a CMTool .cmp counts unless a .pose of its name repeats it.
        var poses = Check("Duo.zip", Zip(("Duo/Him.pose", "{}"), ("Duo/Her.pose", "{}"), ("Duo/Her.cmp", "x"), ("Duo/Old.cmp", "x"), ("Duo/preview.png", "p")), poses: true);
        if (poses is not { Kind: PackageKind.Poses, CanInstall: false, ImageEntry: "Duo/preview.png" }
            || !poses.Variants.Select(variant => variant.Entry).SequenceEqual(["Duo/Her.pose", "Duo/Him.pose", "Duo/Old.cmp"]))
            throw new InvalidOperationException("A pose's archive must list its .pose and .cmp files, without a .cmp a .pose repeats.");
        if (Check("Wall.zip", Zip(("Wall - f.cmp", "x"), ("Wall - m.cmp", "x")), poses: true) is not { Kind: PackageKind.Poses, Variants: [{ Label: "Wall - f" }, { Label: "Wall - m" }] }
            || Check("Wall.cmp", [1], poses: true) is not { Kind: PackageKind.Poses, Variants: [{ Entry: "", Label: "Wall" }] })
            throw new InvalidOperationException("CMTool's .cmp files are poses, alone or in an archive.");
        if (Check("Duo.pose", [1, 2], poses: true) is not { Kind: PackageKind.Poses, Variants: [{ Entry: "", Label: "Duo", Bytes: 2 }] }
            || Check("Duo.pose", [1, 2]).Kind != PackageKind.Unsupported
            || Check("Duo.pose", [], poses: true).Kind != PackageKind.Unsupported
            || Check("Duo.zip", Zip(("Duo/Him.pose", "{}"))).Kind != PackageKind.Unsupported
            || Check("Duo.zip", Zip(("Duo/readme.txt", "x")), poses: true).Kind != PackageKind.Unsupported)
            throw new InvalidOperationException("Pose files are a package only for a pose.");
        if (Check("Loose.zip", ("chara/human/c0101/obj/hair/h0001/texture/a.tex", "x")).Kind != PackageKind.Unsupported
            || Check("Old.ttmp").Kind != PackageKind.Unsupported
            || Check("Mod.pmp", ("../escape.json", "x"), ("meta.json", "{\"Name\":\"A\"}")).Kind != PackageKind.Unsupported)
            throw new InvalidOperationException("Archives Penumbra cannot install, and unsafe paths, must be refused.");
        foreach (var name in new[] { "Mod.pmp", "Mod.7z", "Mod.rar" })
        {
            using var damaged = new MemoryStream(Encoding.UTF8.GetBytes("not an archive"));
            if (Inspect(damaged, name).Kind != PackageKind.Unsupported)
                throw new InvalidOperationException("A damaged package must be refused.");
        }

        // 7z archives, generated solid the way 7-Zip writes them by default: a bundle like XMA's
        // "gleeby eyes.7z" (one .pmp next to loose textures), a Penumbra mod Penumbra installs from the 7z itself,
        // an unsafe path, and a .ttmp2 that is not a zip.
        var innerModpack = Zip(("meta.json", "{\"Name\":\"Gleeby\"}"), ("default_mod.json", "{}"));
        var sevenZipBundle = SevenZip(("gleeby eyes/loose textures/base.png", Encoding.UTF8.GetBytes("png")), ("gleeby eyes/gleeby eyes.pmp", innerModpack));
        if (Check("gleeby eyes.7z", sevenZipBundle) is not { Kind: PackageKind.Bundle, ImageEntry: "gleeby eyes/loose textures/base.png" } sevenZipReport
            || !sevenZipReport.Variants.Select(variant => (variant.Label, variant.Bytes)).SequenceEqual([("gleeby eyes", (long)innerModpack.Length)]))
            throw new InvalidOperationException("A 7z that wraps a modpack must be a bundle listing it.");
        if (Check("Mod.7z", SevenZip(("meta.json", Encoding.UTF8.GetBytes("{\"Name\":\"Seven\"}")), ("default_mod.json", Encoding.UTF8.GetBytes("{}")))) is not { Kind: PackageKind.Penumbra, ModName: "Seven", CanInstall: true })
            throw new InvalidOperationException("A 7z holding meta.json is a Penumbra package.");
        if (Check("Mod.7z", SevenZip(("../escape.pmp", innerModpack))).Kind != PackageKind.Unsupported
            || Check("Brows.ttmp2", SevenZip(("TTMPL.mpl", Encoding.UTF8.GetBytes("{\"Name\":\"B\"}")), ("TTMPD.mpd", Encoding.UTF8.GetBytes("d")))).Kind != PackageKind.Unsupported)
            throw new InvalidOperationException("A 7z with an unsafe path, or a .ttmp2 that is not a zip, must be refused.");

        if (!PackageArchive.IsSafeEntryName("items/a b/c.mdl") || PackageArchive.IsSafeEntryName("/rooted") || PackageArchive.IsSafeEntryName("C:/drive")
            || PackageArchive.IsSafeEntryName("a/../b") || PackageArchive.IsSafeEntryName("a\\..\\b") || PackageArchive.IsSafeEntryName("file.tex:stream")
            || PackageArchive.IsSafeEntryName(string.Empty))
            throw new InvalidOperationException("Archive entry names are not validated correctly.");

        var folder = Path.Combine(Path.GetTempPath(), "sorcha-selfcheck-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(folder);
            var archivePath = Path.Combine(folder, "bundle.zip");
            File.WriteAllBytes(archivePath, Zip(("pack/Inner.pmp", "0123456789")));
            var progress = 0d;
            PackageArchive.CopyEntry(archivePath, "pack/Inner.pmp", Path.Combine(folder, "inner.pmp"), 100, value => progress = value, CancellationToken.None);
            if (File.ReadAllText(Path.Combine(folder, "inner.pmp")) != "0123456789" || progress != 1d)
                throw new InvalidOperationException("Extracting a bundle entry must copy it exactly and report progress.");
            var refused = false;
            try
            {
                PackageArchive.CopyEntry(archivePath, "pack/Inner.pmp", Path.Combine(folder, "small.pmp"), 5, null, CancellationToken.None);
            }
            catch (InvalidDataException)
            {
                refused = true;
            }
            if (!refused || File.Exists(Path.Combine(folder, "small.pmp")) || File.Exists(Path.Combine(folder, "small.pmp.part")))
                throw new InvalidOperationException("An entry over the size limit must be refused without leaving files.");

            // The modpack comes out of the solid 7z byte for byte and is then a package Penumbra installs.
            var sevenZipPath = Path.Combine(folder, "gleeby eyes.7z");
            File.WriteAllBytes(sevenZipPath, sevenZipBundle);
            var unpacked = Path.Combine(folder, "0.pmp");
            PackageArchive.CopyEntry(sevenZipPath, "gleeby eyes/gleeby eyes.pmp", unpacked, MaxPackageBytes, null, CancellationToken.None);
            if (!File.ReadAllBytes(unpacked).AsSpan().SequenceEqual(innerModpack) || Inspect(unpacked) is not { Kind: PackageKind.Penumbra, ModName: "Gleeby" })
                throw new InvalidOperationException("A modpack taken out of a 7z must be copied exactly.");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static PackageReport Check(string fileName, params (string Name, string Content)[] entries)
        => Check(fileName, Zip(entries));

    private static PackageReport Check(string fileName, byte[] archive, bool looseTextures = false, bool poses = false)
    {
        using var stream = new MemoryStream(archive);
        return Inspect(stream, fileName, looseTextures, poses);
    }

    private static byte[] SevenZip(params (string Name, byte[] Content)[] entries)
    {
        using var memory = new MemoryStream();
        using (var writer = new SevenZipWriter(memory, new SevenZipWriterOptions(CompressionType.LZMA) { LeaveStreamOpen = true }))
        {
            foreach (var (name, content) in entries)
                writer.Write(name, new MemoryStream(content), null);
        }
        return memory.ToArray();
    }

    private static byte[] Zip(params (string Name, string Content)[] entries)
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open(), new UTF8Encoding(false));
                writer.Write(content);
            }
        }
        return memory.ToArray();
    }
#endif
}
