using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using Dalamud.Plugin.Services;

namespace Sorcha;

// Writes the Dawntrail version of an installed mod made before Dawntrail (DawntrailHair) as a Penumbra modpack: the mod's
// folder zipped the way Penumbra's own backup does (every file but .bak, '/' entry names; Penumbra 1.7.2.1
// ArchiveUtility.CreateFromDirectoryNoBackupFiles), with its old hair materials and their textures replaced. It only reads
// the mod's folder, since Sorcha never writes into Penumbra's library; the pack goes back through Penumbra's
// importer (SorchaWindow.TryoutUpgrade.cs). Reading what Penumbra unpacked, rather than the download, covers every package
// format Penumbra takes, .ttmp2 included. Textures are decoded and written by Penumbra (PenumbraTextureCodec), as BC7.
// The mod's files are untrusted: only files inside its folder are read (links skipped), with the sizes bounded.
internal sealed class DawntrailUpgrade(PenumbraTextureCodec codec, IPluginLog log)
{
    private const int MaxFiles = 20_000;
    private const long MaxMetaBytes = 4 * 1024 * 1024;
    private const long MaxMaterialBytes = 64 * 1024;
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
        var plan = ReadPlan(files);
        if (plan.Materials.Length == 0)
            return null;
        updating();

        var work = packPath + ".work";
        try
        {
            Directory.CreateDirectory(work);
            var replaced = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var material in plan.Materials)
            {
                var updated = DawntrailHair.Update(File.ReadAllBytes(files[material]), sample)
                    ?? throw new InvalidDataException("Sorcha could not read one of this mod's hair materials.");
                replaced[material] = Path.Combine(work, $"{replaced.Count}.mtrl");
                await File.WriteAllBytesAsync(replaced[material], updated, cancellation).ConfigureAwait(false);
            }

            var decoded = new Dictionary<string, TattooBuilder.Image>(StringComparer.Ordinal);
            int masks = 0, normals = 0;
            foreach (var mask in plan.Masks.Where(files.ContainsKey))
            {
                var (rgba, width, _) = DawntrailHair.Mask(await DecodeAsync(mask).ConfigureAwait(false));
                await WriteAsync(mask, rgba, width).ConfigureAwait(false);
                masks++;
            }
            foreach (var (normal, mask) in plan.Normals.Where(pair => files.ContainsKey(pair.Key) && files.ContainsKey(pair.Value)))
            {
                var (rgba, width, _) = DawntrailHair.Normal(await DecodeAsync(normal).ConfigureAwait(false), await DecodeAsync(mask).ConfigureAwait(false));
                await WriteAsync(normal, rgba, width).ConfigureAwait(false);
                normals++;
            }

            WritePack(modFolder, files, replaced, packPath);
            log.Information("Sorcha updated a mod made before Dawntrail: {Materials} hair material(s), {Masks} mask(s) and {Normals} normal map(s) in {Milliseconds:F0} ms.",
                plan.Materials.Length, masks, normals, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            return packPath;

            async Task<TattooBuilder.Image> DecodeAsync(string file)
            {
                if (decoded.TryGetValue(file, out var image))
                    return image;
                if (TattooBuilder.ReadSize(files[file]) is not { } size || size.Width > TattooBuilder.MaxSide || size.Height > TattooBuilder.MaxSide)
                    throw new InvalidDataException("One of this mod's hair textures is not a texture Sorcha can update.");
                return decoded[file] = await codec.DecodeAsync(files[file], Path.Combine(work, $"read-{decoded.Count}.tex"), "read an old hair texture", cancellation).ConfigureAwait(false);
            }

            async Task WriteAsync(string file, byte[] rgba, int width)
            {
                var output = Path.Combine(work, $"{replaced.Count}.tex");
                await codec.WriteAsync(rgba, width, output, "write an updated hair texture", cancellation).ConfigureAwait(false);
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

    // The mod's files by plan path (DawntrailHair.PlanPath of the path inside the folder), or null past MaxFiles.
    private static Dictionary<string, string>? ListFiles(string modFolder)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(modFolder, "*", Walk))
        {
            if (files.Count == MaxFiles)
                return null;
            files.TryAdd(DawntrailHair.PlanPath(Path.GetRelativePath(modFolder, file)), file);
        }
        return files;
    }

    // An unreadable meta.json has nothing Sorcha could update.
    private static DawntrailHair.Plan ReadPlan(Dictionary<string, string> files)
    {
        var none = new DawntrailHair.Plan([], [], new Dictionary<string, string>());
        if (!files.TryGetValue("meta.json", out var metaPath) || new FileInfo(metaPath).Length > MaxMetaBytes)
            return none;
        try
        {
            using var stream = File.OpenRead(metaPath);
            using var meta = JsonDocument.Parse(stream, MetaOptions);
            return DawntrailHair.PlanFor(meta.RootElement,
                file => files.TryGetValue(file, out var path) && new FileInfo(path).Length <= MaxMaterialBytes ? File.ReadAllBytes(path) : null);
        }
        catch (JsonException)
        {
            return none;
        }
    }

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
            }
            File.Move(partial, packPath, overwrite: true);
        }
        finally
        {
            File.Delete(partial);
        }
    }
}
