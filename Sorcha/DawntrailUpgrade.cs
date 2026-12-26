using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dalamud.Plugin.Services;
using Penumbra.Api.Enums;

namespace Sorcha;

// Writes the Dawntrail version of an installed mod made before Dawntrail (DawntrailPlan) as a Penumbra modpack: the mod's
// folder zipped the way Penumbra's own backup does (every file but .bak, '/' entry names; Penumbra 1.7.2.1
// ArchiveUtility.CreateFromDirectoryNoBackupFiles), with its old hair and gear materials and their textures replaced, and
// the index maps its gear lacks added. It only reads the mod's folder, since Sorcha never writes into Penumbra's library;
// the pack goes back through Penumbra's importer (SorchaWindow.TryoutUpdate.cs). Reading what Penumbra unpacked, rather
// than the download, covers every package format Penumbra takes, .ttmp2 included. Textures are decoded and written by
// Penumbra (PenumbraTextureCodec): hair maps as BC7, index maps as BC5 like the game's, and gear masks as BC3, since a mod
// may hold dozens and BC7 takes Penumbra about ten seconds for a large one.
// A mod of any age also gets its animation files that would crash the game repaired where they can be (PropSlots.Repaired).
// The mod's files are untrusted: only files inside its folder are read (links skipped), with the sizes bounded.
internal sealed class DawntrailUpgrade(PenumbraTextureCodec codec, IDataManager gameFiles, IPluginLog log)
{
    private const int MaxFiles = 20_000;
    private const long MaxMetaBytes = 4 * 1024 * 1024;
    private const long MaxMaterialBytes = 64 * 1024;
    private const string MetaFile = "meta.json";
    private static readonly JsonDocumentOptions MetaOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };
    private static readonly EnumerationOptions Walk = new()
    {
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = false,
    };

    // The pack's path, or null when the mod holds nothing to update. updating is called once the update starts (it
    // takes seconds). Throws InvalidDataException with a message for the player, IOException when the disk refuses.
    public async Task<string?> BuildAsync(string modFolder, string packPath, byte[] sample, Action updating, CancellationToken cancellation)
    {
        var started = Stopwatch.GetTimestamp();
        if (ListFiles(modFolder) is not { } files)
        {
            log.Warning("Sorcha did not check a mod with more than {Count} files for an update.", MaxFiles);
            return null;
        }
        var (plan, meta) = ReadPlan(files);
        var props = RepairedProps(modFolder, files);
        if (plan.Materials.Count == 0 && props.Count == 0)
            return null;
        updating();

        var work = packPath + ".work";
        try
        {
            Directory.CreateDirectory(work);
            var replaced = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (animation, repaired) in props)
            {
                replaced[animation] = Path.Combine(work, $"{replaced.Count}.repaired");
                await File.WriteAllBytesAsync(replaced[animation], repaired, cancellation).ConfigureAwait(false);
            }
            foreach (var (material, index) in plan.Materials)
            {
                var old = File.ReadAllBytes(files[material]);
                var updated = (index is null ? DawntrailHair.Update(old, sample) : DawntrailGear.Update(old, index))
                    ?? throw new InvalidDataException("Sorcha could not read one of this mod's materials.");
                replaced[material] = Path.Combine(work, $"{replaced.Count}.mtrl");
                await File.WriteAllBytesAsync(replaced[material], updated, cancellation).ConfigureAwait(false);
            }

            // One picture is held at a time (a normal map beside its mask at most), since a gear mod may hold dozens of
            // large ones.
            int masks = 0, normals = 0;
            foreach (var (mask, gear) in plan.Masks.Where(mask => files.ContainsKey(mask.File)))
            {
                var old = await DecodeAsync(mask).ConfigureAwait(false);
                var (rgba, width, _) = gear ? DawntrailGear.Mask(old) : DawntrailHair.Mask(old);
                await WriteAsync(mask, rgba, width, gear ? TextureType.Bc3Tex : TextureType.Bc7Tex).ConfigureAwait(false);
                masks++;
            }
            foreach (var (normal, mask) in plan.Normals.Where(pair => files.ContainsKey(pair.Key) && files.ContainsKey(pair.Value)))
            {
                var (rgba, width, _) = DawntrailHair.Normal(await DecodeAsync(normal).ConfigureAwait(false), await DecodeAsync(mask).ConfigureAwait(false));
                await WriteAsync(normal, rgba, width, TextureType.Bc7Tex).ConfigureAwait(false);
                normals++;
            }
            foreach (var (index, normal) in plan.Indexes)
            {
                var (rgba, width, _) = DawntrailGear.Index(await DecodeAsync(normal).ConfigureAwait(false));
                await WriteAsync(index, rgba, width, TextureType.Bc5Tex).ConfigureAwait(false);
            }
            if (plan.Indexes.Count > 0)
            {
                replaced[MetaFile] = Path.Combine(work, MetaFile);
                await File.WriteAllTextAsync(replaced[MetaFile], meta!.ToJsonString(), cancellation).ConfigureAwait(false);
            }

            WritePack(modFolder, files, replaced, packPath);
            log.Information("Sorcha updated a mod: {Materials} material(s), {Masks} mask(s), {Normals} normal map(s) and {Indexes} new index map(s) for Dawntrail, and {Props} crashing animation(s), in {Milliseconds:F0} ms.",
                plan.Materials.Count, masks, normals, plan.Indexes.Count, props.Count, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            return packPath;

            async Task<TattooBuilder.Image> DecodeAsync(string file)
            {
                if (TattooBuilder.ReadSize(files[file]) is not { } size || size.Width > TattooBuilder.MaxSide || size.Height > TattooBuilder.MaxSide)
                    throw new InvalidDataException("One of this mod's textures is not a texture Sorcha can update.");
                var read = Path.Combine(work, "read.tex");
                var image = await codec.DecodeAsync(files[file], read, "read an old texture", cancellation).ConfigureAwait(false);
                File.Delete(read);
                return image;
            }

            async Task WriteAsync(string file, byte[] rgba, int width, TextureType type)
            {
                var output = Path.Combine(work, $"{replaced.Count}.tex");
                await codec.WriteAsync(rgba, width, output, "write an updated texture", cancellation, type).ConfigureAwait(false);
                replaced[file] = output;
            }
        }
        finally
        {
            try
            {
                if (Directory.Exists(work))
                    Directory.Delete(work, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                log.Warning("Sorcha could not delete its update work files ({ErrorType}).", exception.GetType().Name);
            }
        }
    }

    // The mod's files by plan path (DawntrailPlan.PathOf of the path inside the folder), or null past MaxFiles.
    private static Dictionary<string, string>? ListFiles(string modFolder)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(modFolder, "*", Walk))
        {
            if (files.Count == MaxFiles)
                return null;
            files.TryAdd(DawntrailPlan.PathOf(Path.GetRelativePath(modFolder, file)), file);
        }
        return files;
    }

    // The mod's animation files that would crash the game and can be repaired, by plan path, with their repaired bytes.
    private static Dictionary<string, byte[]> RepairedProps(string modFolder, Dictionary<string, string> files)
    {
        var repaired = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var crashing in ReshapedModels.Read(modFolder).CrashingFiles ?? new HashSet<string>())
            if (DawntrailPlan.PathOf(Path.GetRelativePath(modFolder, crashing)) is var file && files.ContainsKey(file) && PropSlots.Repaired(crashing) is { } bytes)
                repaired[file] = bytes;
        return repaired;
    }

    // The plan, and the mod's meta.json with the index maps it adds. An unreadable meta.json (one naming a file twice
    // included) has nothing Sorcha could update.
    private (DawntrailPlan.Plan Plan, JsonNode? Meta) ReadPlan(Dictionary<string, string> files)
    {
        var nothing = new DawntrailPlan.Plan(new Dictionary<string, string?>(), [], new Dictionary<string, string>(), new Dictionary<string, string>());
        if (!files.TryGetValue(MetaFile, out var metaPath) || new FileInfo(metaPath).Length > MaxMetaBytes)
            return (nothing, null);
        try
        {
            var meta = JsonNode.Parse(File.ReadAllBytes(metaPath), documentOptions: MetaOptions);
            return (DawntrailPlan.PlanFor(meta, new(files.ContainsKey,
                file => files.TryGetValue(file, out var path) && new FileInfo(path).Length <= MaxMaterialBytes ? File.ReadAllBytes(path) : null,
                gameFiles.FileExists,
                path => gameFiles.FileExists(path) ? gameFiles.GetFile(path)?.Data : null)), meta);
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException)
        {
            return (nothing, null);
        }
    }

    // Every file of the mod, its replacement when it has one, and the files the update adds.
    private static void WritePack(string modFolder, Dictionary<string, string> files, Dictionary<string, string> replaced, string packPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(packPath)!);
        var partial = packPath + ".part";
        try
        {
            File.Delete(partial);
            using (var archive = ZipFile.Open(partial, ZipArchiveMode.Create))
            {
                foreach (var (file, path) in files.OrderBy(file => file.Key, StringComparer.Ordinal))
                {
                    if (string.Equals(Path.GetExtension(path), ".bak", StringComparison.OrdinalIgnoreCase))
                        continue;
                    archive.CreateEntryFromFile(replaced.GetValueOrDefault(file) ?? path, Path.GetRelativePath(modFolder, path).Replace('\\', '/'), CompressionLevel.Fastest);
                }
                foreach (var (file, path) in replaced.Where(file => !files.ContainsKey(file.Key)))
                    archive.CreateEntryFromFile(path, file, CompressionLevel.Fastest);
            }
            File.Move(partial, packPath, overwrite: true);
        }
        finally
        {
            File.Delete(partial);
        }
    }
}
