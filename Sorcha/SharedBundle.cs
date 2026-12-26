using System.Text.RegularExpressions;
using SharpCompress.Common;

namespace Sorcha;

// Which version of a bundle a shared look asks for, by the name of its mod (BundleVersion decides for a card's click).
// One race-specific modpack can be listed only under its creator's bundle. A numbered face distinguishes
// the vanilla bundle from the same creator's named sculpts. It doesn't identify the individual modpack.
internal static partial class SharedBundle
{
    public static bool NumberedFace(SharedMod mod)
        => mod.Options.Any(group => group.Key.Equals("face", StringComparison.OrdinalIgnoreCase)
            && group.Value is [var choice] && FaceNumber().IsMatch(choice));

    [GeneratedRegex(@"^(?:face\s+)?[1-9]\d?(?:\s*-\s*.+)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex FaceNumber();

    public static bool HasRaceVersion(string name) => VersionLabel().IsMatch(name);

    public static string? VanillaPrefix(string phrase)
        => VersionLabel().Match(phrase) is { Success: true, Index: > 0 } match ? phrase[..match.Index] + " " : null;

    [GeneratedRegex(@"\s+ver\.?\s+\d+\s+\([a-z ]+\)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex VersionLabel();

    // A local body mod cannot decide a partner's race or piercing version. Some ZIP bundles
    // put the race only in a folder and give the actual modpack an unrelated filename.
    public static int Version(string path, PackageReport report, string name, string bodyMod, CancellationToken cancellation)
    {
        string[] labels = [.. report.Variants.Select(item => item.Label)];
        var version = SharedModMatch.Version(labels, name);
        if (version >= 0)
            return version;
        if (!HasRaceVersion(name))
            return BodyMods.FittingVersion(labels, bodyMod);
        if (report.Kind != PackageKind.Bundle)
            return -1;
        using var file = File.OpenRead(path);
        return ByMetadata(file, report.Variants, name, cancellation);
    }

    // Inspect only small ZIP bundles in memory. Solid archives would have to decompress repeatedly.
    // Require one match across the set and check the chosen file again before installation.
    internal static int ByMetadata(Stream file, IReadOnlyList<PackageVariant> variants, string name, CancellationToken cancellation)
    {
        const int maxPack = 16 << 20;
        if (variants.Any(item => item.Bytes is <= 0 or > maxPack) || variants.Sum(item => item.Bytes) > (64L << 20))
            return -1;
        using var archive = PackageArchive.Open(file, ModPackage.MaxEntries);
        if (archive.Type != ArchiveType.Zip)
            return -1;
        var found = -1;
        for (var i = 0; i < variants.Count; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            var item = variants[i];
            if (archive.ReadSmall(item.Entry, (int)item.Bytes) is not { } bytes || bytes.Length != item.Bytes)
                return -1;
            using var stream = new MemoryStream(bytes, writable: false);
            var package = ModPackage.Inspect(stream, item.Entry);
            if (!package.CanInstall)
                return -1;
            if (!SharedModMatch.AcceptsPackage(name, package.ModName))
                continue;
            if (found >= 0)
                return -1;
            found = i;
        }
        return found;
    }
}
