using System.Buffers.Binary;
using Newtonsoft.Json.Linq;

namespace Sorcha;

// The colors the game draws for a customization, in the form of Glamourer's advanced customizations ("Parameters" in
// its state), so Sorcha's edits show without anyone touching Glamourer.
//
// Why (a race change could keep the old race's skin tone): Glamourer draws its advanced colors over the
// palette ones. A look worn through Sorcha holds all of them (IpcFixed), and a state read back with GetState marks them
// all applied, so every edit would send the old colors back with the new customization and Glamourer would keep drawing
// them. With the API's key 0 nothing can hand a color back to the game, so Sorcha sends the game's own value for each
// color the edit decides (Follow), and leaves every other advanced customization as it is (Apply false).
//
// Glamourer keeps a color as the square root of the shader's value, which is the palette byte / 255. The shader reads
// other human.cmp entries than the creator's swatches (NativePalette); the layout below was measured with
// GlamourerPreview.ColorProbe.cs (/sorcha test presentation): every color matches to the byte, except face paint,
// which the game darkens by up to 3 steps of 255.
internal static class NativeColors
{
    // The advanced customizations each customization field decides. Race, clan and gender decide all of them.
    private static readonly Dictionary<string, string[]> Decides = new(StringComparer.Ordinal)
    {
        ["SkinColor"] = ["SkinDiffuse"],
        ["HairColor"] = ["HairDiffuse", "HairHighlight"],
        ["Highlights"] = ["HairHighlight"],
        ["HighlightsColor"] = ["HairHighlight"],
        ["EyeColorLeft"] = ["LeftEye"],
        ["EyeColorRight"] = ["RightEye"],
        ["TattooColor"] = ["FeatureColor"],
        ["Lipstick"] = ["LipDiffuse"],
        ["LipColor"] = ["LipDiffuse"],
        ["FacePaint"] = ["DecalColor"],
        ["FacePaintColor"] = ["DecalColor"],
        ["FacePaintReversed"] = ["FacePaintUvMultiplier", "FacePaintUvOffset"],
    };

    // Glamourer's JSON keys for a value of each length: a single number, RGB or RGBA.
    public static string[] Keys(int length) => length == 1 ? ["Value"] : [.. new[] { "Red", "Green", "Blue", "Alpha" }.Take(length)];

    private static readonly string[] Identity = ["Race", "Clan", "Gender"];

    // The advanced customizations the game draws for a state's customization, by Glamourer's parameter name: RGB, RGBA
    // for LipDiffuse and DecalColor, one number for the face paint's mirroring. Muscle tone and limbal rings stayed 1
    // whatever the probe changed, so they are not here. Empty when the palette did not load or the clan or gender is out
    // of range. Clan tables: skin at 0 + value, hair at 256 + 2 x value (each hair has two entries).
    // Shared tables: lips at 512 + value and face paint at 1024 + value (dark 0 to 95, light 128 to 223 alike), tattoo
    // and feature color at 768, eyes at 2304, highlights at 2560.
    public static Dictionary<string, float[]> Natural(byte[] palette, JObject customize)
    {
        var result = new Dictionary<string, float[]>(StringComparer.Ordinal);
        int Read(string field) => Value(customize, field);
        var clan = Read("Clan");
        var gender = Read("Gender");
        if (palette.Length != NativePalette.FileSize || clan is < 1 or > 16 || gender is < 0 or > 1)
            return result;
        var raceOffset = 4608 + ((clan - 1) * 2 + gender) * 1280;

        result["SkinDiffuse"] = Rgb(palette, raceOffset + Read("SkinColor"));
        result["HairDiffuse"] = Rgb(palette, raceOffset + 256 + 2 * Read("HairColor"));
        result["HairHighlight"] = Read("Highlights") != 0 ? Rgb(palette, 2560 + Read("HighlightsColor")) : result["HairDiffuse"];
        result["LeftEye"] = Rgb(palette, 2304 + Read("EyeColorLeft"));
        result["RightEye"] = Rgb(palette, 2304 + Read("EyeColorRight"));
        result["FeatureColor"] = Rgb(palette, 768 + Read("TattooColor"));
        result["LipDiffuse"] = Read("Lipstick") != 0 ? Rgba(palette, 512 + Read("LipColor")) : [0f, 0f, 0f, 0f];
        result["DecalColor"] = Rgba(palette, 1024 + Read("FacePaintColor"));
        var reversed = Read("FacePaintReversed") != 0;
        result["FacePaintUvMultiplier"] = [reversed ? -1f : 1f];
        result["FacePaintUvOffset"] = [reversed ? 1f : 0f];
        return result;
    }

    // Makes the advanced customizations of candidate follow its customization: the colors whose fields differ from
    // before (all of them when race, clan or gender differs) take the game's value and are applied; every other one is
    // left alone (Apply false), so a color the player set in Glamourer stays.
    public static void Follow(JObject candidate, JObject? before, byte[] palette)
    {
        if (candidate["Parameters"] is not JObject parameters || candidate["Customize"] is not JObject customize)
            return;
        foreach (var parameter in parameters.Properties().Select(property => property.Value).OfType<JObject>())
            if (parameter["Apply"] is not null)
                parameter["Apply"] = false;

        var old = before?["Customize"] as JObject;
        bool Changed(string field) => old is null || Value(old, field) != Value(customize, field);
        var decided = Identity.Any(Changed)
            ? Decides.Values.SelectMany(names => names).ToHashSet(StringComparer.Ordinal)
            : Decides.Where(entry => Changed(entry.Key)).SelectMany(entry => entry.Value).ToHashSet(StringComparer.Ordinal);
        foreach (var (name, value) in Natural(palette, customize))
        {
            if (!decided.Contains(name) || parameters[name] is not JObject target)
                continue;
            foreach (var (key, channel) in Keys(value.Length).Zip(value))
                target[key] = channel;
            target["Apply"] = true;
        }
    }

    private static float[] Rgb(byte[] palette, int index)
    {
        var color = Color(palette, index);
        return [(color & 0xFF) / 255f, ((color >> 8) & 0xFF) / 255f, ((color >> 16) & 0xFF) / 255f];
    }

    // The tone's alpha is how strongly it shows.
    private static float[] Rgba(byte[] palette, int index)
    {
        var color = Color(palette, index);
        return [(color & 0xFF) / 255f, ((color >> 8) & 0xFF) / 255f, ((color >> 16) & 0xFF) / 255f, ((color >> 24) & 0xFF) / 255f];
    }

    internal static uint Color(byte[] palette, int index)
        => index >= 0 && (index + 1) * 4 <= palette.Length ? BinaryPrimitives.ReadUInt32LittleEndian(palette.AsSpan(index * 4, 4)) : 0;

    private static int Value(JObject customize, string field)
    {
        var token = customize[field]?["Value"];
        return token?.Type == JTokenType.Boolean ? token.Value<bool>() ? 1 : 0 : token?.Value<int>() ?? 0;
    }

#if DEBUG
    public static void SelfCheck()
    {
        var palette = new byte[NativePalette.FileSize];
        // Xaela (clan 12) male's skin 132.
        BinaryPrimitives.WriteUInt32LittleEndian(palette.AsSpan((4608 + 22 * 1280 + 132) * 4), 0xFF59739E);
        BinaryPrimitives.WriteUInt32LittleEndian(palette.AsSpan((512 + 130) * 4), 0x80FF0000);
        var state = JObject.Parse("""
            { "Customize": { "Clan": { "Value": 12 }, "Gender": { "Value": 0 }, "SkinColor": { "Value": 132 },
                             "Lipstick": { "Value": true }, "LipColor": { "Value": 130 }, "HairColor": { "Value": 1 } },
              "Parameters": { "SkinDiffuse": { "Red": 0.1, "Green": 0.1, "Blue": 0.1, "Apply": true },
                              "HairDiffuse": { "Red": 0.2, "Green": 0.2, "Blue": 0.2, "Apply": true },
                              "LipDiffuse": { "Red": 0, "Green": 0, "Blue": 0, "Alpha": 0, "Apply": true },
                              "MuscleTone": { "Percentage": 0.5, "Apply": true } } }
            """);
        var before = (JObject)state.DeepClone();
        before["Customize"]!["SkinColor"]!["Value"] = 5;
        before["Customize"]!["LipColor"]!["Value"] = 3;
        Follow(state, before, palette);
        var skin = state["Parameters"]!["SkinDiffuse"]!;
        var lip = state["Parameters"]!["LipDiffuse"]!;
        if (Math.Abs(skin["Red"]!.Value<float>() - 158f / 255f) > 0.0001f || Math.Abs(skin["Blue"]!.Value<float>() - 89f / 255f) > 0.0001f
            || skin["Apply"]!.Value<bool>() != true
            || state["Parameters"]!["HairDiffuse"]!["Apply"]!.Value<bool>() || state["Parameters"]!["MuscleTone"]!["Apply"]!.Value<bool>()
            || lip["Apply"]!.Value<bool>() != true || Math.Abs(lip["Blue"]!.Value<float>() - 1f) > 0.0001f
            || Math.Abs(lip["Alpha"]!.Value<float>() - 128f / 255f) > 0.0001f)
            throw new InvalidOperationException("Native colors must follow only the changed fields, with the palette's values.");
        before["Customize"]!["Clan"]!["Value"] = 11;
        Follow(state, before, palette);
        if (!state["Parameters"]!["HairDiffuse"]!["Apply"]!.Value<bool>() || state["Parameters"]!["MuscleTone"]!["Apply"]!.Value<bool>())
            throw new InvalidOperationException("A clan change must set every native color and nothing else.");
    }
#endif
}
