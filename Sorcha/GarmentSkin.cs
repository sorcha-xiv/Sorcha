using System.Text;
using System.Text.RegularExpressions;

namespace Sorcha;

// The body clothes that name none were most likely made on, told by the body skin their models draw. Gen3 and Eve kept
// the game's own skin materials ("_a", "_b"), where Bibo+ and every body made from it draw "_bibo", so clothes on the game's
// skin are Gen3's, or Eve's when they also draw one of the skins only it has. Clothes on Bibo+'s skin stay open: a dozen
// bodies share it. It is only a likely start, since clothes for the game's own body draw the same skin: the card's menu
// (SorchaWindow.BodyFitMadeFor.cs) shows it and lets the player pick another.
internal static partial class GarmentSkin
{
    // A model names its materials near its start, before its meshes.
    private const int HeadBytes = 64 * 1024;
    private const int MostModels = 64;
    private static readonly EnumerationOptions ModelSearch = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
    };

    // The body's label (BodyMods), else empty. Reads the start of the mod's models, so off the framework thread.
    public static string In(string modFolder)
    {
        try
        {
            var skins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var head = new byte[HeadBytes];
            foreach (var file in new DirectoryInfo(modFolder).EnumerateFiles("*.mdl", ModelSearch).Take(MostModels))
            {
                using var stream = file.OpenRead();
                skins.UnionWith(Skins(Encoding.Latin1.GetString(head, 0, stream.ReadAtLeast(head, HeadBytes, throwOnEndOfStream: false))));
            }
            return BodyOf(skins);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    private static IEnumerable<string> Skins(string text) => SkinMaterial().Matches(text).Select(match => match.Groups[1].Value);

    private static string BodyOf(IReadOnlySet<string> skins)
        => skins.Any(skin => skin.StartsWith("bibo", StringComparison.OrdinalIgnoreCase)) ? string.Empty
            : skins.Any(skin => skin.StartsWith("eve", StringComparison.OrdinalIgnoreCase) || skin.Equals("secretgarden", StringComparison.OrdinalIgnoreCase)) ? "Eve"
            : skins.Contains("a") || skins.Contains("b") ? "Gen3" : string.Empty;

    [GeneratedRegex(@"mt_c\d{4}b\d{4}_([a-z0-9_]+)\.mtrl", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SkinMaterial();

#if DEBUG
    public static void SelfCheck()
    {
        static string Body(string materials) => BodyOf(Skins(materials).ToHashSet(StringComparer.OrdinalIgnoreCase));
        // The materials of Wintertide Sweater, Mai Tai, Cowkini, Laced in Leather and Frilly Bikini, and a coat with no skin.
        if (Body("/mt_c0201e6001_top_a.mtrl\0/mt_c0201b0001_a.mtrl\0") != "Gen3" || Body("/mt_c0201b0001_a.mtrl\0/mt_c0201b0001_b.mtrl\0") != "Gen3"
            || Body("/mt_c0201b0001_b.mtrl\0/mt_c0201b0001_secretgarden.mtrl\0") != "Eve" || Body("/mt_c0201b0001_bibo.mtrl\0") != string.Empty
            || Body("/mt_c0201b0001_b.mtrl\0/mt_c0201b0001_bibo.mtrl\0") != string.Empty || Body("/mt_c0101e6116_top_a.mtrl\0") != string.Empty)
            throw new InvalidOperationException("Only clothes on the game's own skin may start as Gen3's or Eve's.");
        if (!BodyMods.Labels.Contains("Gen3") || !BodyMods.Labels.Contains("Eve") || In(Path.Combine(Path.GetTempPath(), "sorcha-missing-mod-" + Guid.NewGuid())).Length != 0)
            throw new InvalidOperationException("A mod whose models cannot be read must say no body.");
    }
#endif
}
