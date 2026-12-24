using System.Security.Cryptography;
using Dalamud.Plugin.Services;

namespace Sorcha;

// The animation files a partner plays when its mod has none its body takes: copies fitted to the skeleton every race takes
// (AnimationRetarget), in a folder of Sorcha's own that is emptied once no partner is left. The mod's files stay as they
// are. A copy is named by its content, since the game keeps a file it has loaded by its path.
internal sealed class PartnerAnimations
{
    private const int MaxBytes = 32 * 1024 * 1024;

    private readonly string folder;
    private readonly IDataManager dataManager;
    private readonly IPluginLog log;
    // Race (1 to 18) -> the skeletons whose animations its own takes, and skeleton -> its bones, from the game's files,
    // which do not change.
    private readonly Dictionary<int, HashSet<int>> taken = [];
    private readonly Dictionary<int, SkeletonRest?> rests = [];
    // A file -> its fitted copy, or null when it cannot be fitted, while partners are on stage.
    private readonly Dictionary<string, string?> copies = new(StringComparer.OrdinalIgnoreCase);

    public PartnerAnimations(string folder, IDataManager dataManager, IPluginLog log)
    {
        this.folder = folder;
        this.dataManager = dataManager;
        this.log = log;
        // What a crash left.
        Clear();
    }

    // Whether a race's body takes a file as it is: a mod's file on disk, or the game's file a swap serves.
    public bool Fits(int race, string file)
    {
        if (MadeFor(file) is not { } made)
            return false;
        if (!taken.TryGetValue(race, out var skeletons))
            taken[race] = skeletons = AnimationSkeletons.TakenBy(race * 100 + 1, Skeleton(race * 100 + 1) ?? []);
        return skeletons.Contains(made);
    }

    // The skeleton an animation file was made for, or null when it is not one.
    public int? MadeFor(string file)
    {
        if (!Path.IsPathRooted(file))
            return AnimationSkeletons.MadeFor(dataManager.GetFile(file)?.Data ?? []);
        try
        {
            Span<byte> header = stackalloc byte[AnimationSkeletons.PapHeader];
            using var stream = File.OpenRead(file);
            return AnimationSkeletons.MadeFor(header[..stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false)]);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // Whether a file served to a partner is a fitted copy, for the pair tests.
    public bool IsCopy(string path) => copies.Values.Contains(path, StringComparer.OrdinalIgnoreCase);

    // A copy of a file that every race takes, or null when it cannot be fitted.
    public string? Fitted(string file)
    {
        if (!copies.TryGetValue(file, out var copy))
            copies[file] = copy = Fit(file);
        return copy;
    }

    private string? Fit(string file)
    {
        try
        {
            var data = !Path.IsPathRooted(file) ? dataManager.GetFile(file)?.Data
                : new FileInfo(file).Length <= MaxBytes ? File.ReadAllBytes(file) : null;
            if (data is null || AnimationSkeletons.MadeFor(data) is not { } made || RestOf(made) is not { } source || RestOf(AnimationSkeletons.SharedByAll) is not { } shared
                || AnimationRetarget.For(data, source, shared, AnimationSkeletons.SharedByAll) is not { } fitted)
                return null;
            var path = Path.Combine(folder, $"{Convert.ToHexString(SHA256.HashData(fitted).AsSpan(0, 16))}.pap");
            if (!File.Exists(path))
            {
                Directory.CreateDirectory(folder);
                RecipeStore.WriteAtomicBytes(path, fitted);
            }
            return path;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            log.Warning("Sorcha could not fit an animation for the partner ({ErrorType}).", exception.GetType().Name);
            return null;
        }
    }

    // Only a player race's skeleton: a mod's file may name any other.
    private SkeletonRest? RestOf(int code)
    {
        if (code % 100 != 1 || code is < 101 or > 1801)
            return null;
        if (!rests.TryGetValue(code, out var rest))
        {
            try
            {
                rest = Skeleton(code) is { } file ? SkeletonRest.Read(file) : null;
            }
            catch (Exception exception) when (exception is InvalidDataException or ArgumentException or OverflowException)
            {
                log.Warning("Sorcha could not read the skeleton of c{Code}.", code);
            }
            rests[code] = rest;
        }
        return rest;
    }

    private byte[]? Skeleton(int code) => dataManager.GetFile($"chara/human/c{code:D4}/skeleton/base/b0001/skl_c{code:D4}b0001.sklb")?.Data;

    // Once no partner is left.
    public void Clear()
    {
        copies.Clear();
        try
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            log.Warning("Sorcha could not delete the partner's fitted animations ({ErrorType}).", exception.GetType().Name);
        }
    }
}
