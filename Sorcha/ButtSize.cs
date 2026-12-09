using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Sorcha;

// Butt size. The game has no butt value and Penumbra's racial
// scaling covers only height, tail and bust, so Sorcha scales the butt bones that IVCS-rigged body mods add (Bibo+, YAB,
// RUE+, TBSE and others: iv_shiri_l and iv_shiri_r) through a Customize+ temporary profile (CustomizePlusButt). A vanilla
// body has only the whole pelvis (j_kosi), which would widen the hips and legs too, so the slider shows only on a skeleton
// with these bones. A size is a percent of the body as made: 100 changes nothing and sends no profile.
// Customize+ applies one profile per character, the highest priority, and a temporary one always wins, so the profile
// Sorcha sends is the character's own regular profile with the butt bones scaled on top of it.
internal static class ButtSize
{
    public const int Minimum = 50;
    public const int Default = 100;
    public const int Maximum = 200;
    public static readonly string[] Bones = ["iv_shiri_l", "iv_shiri_r"];
    private static readonly string[] Axes = ["X", "Y", "Z"];

    public static bool IsValid(int percent) => percent is >= Minimum and <= Maximum;

    // The temporary profile for a size (Customize+'s IPC JSON: Bones by name, each with Translation, Rotation and Scaling
    // as {X, Y, Z}; a field left out is zero) over the character's regular profile, or over none. A butt bone the regular
    // profile already scales keeps its own proportions and is multiplied.
    public static string Profile(string? regularProfile, int percent)
    {
        if (!IsValid(percent))
            throw new ArgumentOutOfRangeException(nameof(percent));
        var profile = string.IsNullOrWhiteSpace(regularProfile) ? new JObject() : JObject.Parse(regularProfile);
        if (profile["Bones"] is not JObject bones)
            profile["Bones"] = bones = new JObject();
        var factor = percent / 100f;
        foreach (var name in Bones)
        {
            if (bones[name] is JObject bone)
            {
                var scaling = bone["Scaling"] as JObject ?? new JObject();
                foreach (var axis in Axes)
                    scaling[axis] = (scaling[axis]?.Value<float>() ?? 0f) * factor;
                bone["Scaling"] = scaling;
            }
            else
            {
                bones[name] = new JObject
                {
                    ["Scaling"] = Vector(factor),
                    ["ChildScaling"] = Vector(1f),
                };
            }
        }
        return profile.ToString(Formatting.None);
    }

    private static JObject Vector(float value) => new() { ["X"] = value, ["Y"] = value, ["Z"] = value };

    public static void SelfCheck()
    {
        if (IsValid(Minimum - 1) || !IsValid(Minimum) || !IsValid(Default) || !IsValid(Maximum) || IsValid(Maximum + 1))
            throw new InvalidOperationException("Butt size must stay between its minimum and maximum.");

        var alone = JObject.Parse(Profile(null, 150));
        if (alone["Bones"]?["iv_shiri_l"]?["Scaling"]?["Y"]?.Value<float>() != 1.5f
            || alone["Bones"]?["iv_shiri_r"]?["ChildScaling"]?["X"]?.Value<float>() != 1f
            || ((JObject)alone["Bones"]!).Count != 2)
            throw new InvalidOperationException("Without a regular profile, butt size must scale both butt bones alone.");

        var regular = "{\"Bones\":{\"j_kosi\":{\"Scaling\":{\"X\":1.1,\"Y\":1.0,\"Z\":1.0}},"
            + "\"iv_shiri_l\":{\"Translation\":{\"X\":0.01},\"Scaling\":{\"X\":1.2,\"Y\":1.0,\"Z\":1.0}}}}";
        var merged = JObject.Parse(Profile(regular, 150));
        var left = merged["Bones"]?["iv_shiri_l"];
        if (merged["Bones"]?["j_kosi"]?["Scaling"]?["X"]?.Value<float>() != 1.1f
            || MathF.Abs((left?["Scaling"]?["X"]?.Value<float>() ?? 0f) - 1.8f) > 1e-5f
            || left?["Scaling"]?["Z"]?.Value<float>() != 1.5f
            || left?["Translation"]?["X"]?.Value<float>() != 0.01f
            || merged["Bones"]?["iv_shiri_r"]?["Scaling"]?["X"]?.Value<float>() != 1.5f)
            throw new InvalidOperationException("Butt size must keep the regular profile and multiply the butt bones it already scales.");
    }
}
