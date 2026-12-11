using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;

namespace Sorcha;

// Reads and edits bone rotations in Brio's pose export ("Bones": { "j_kao": { "Rotation": "x, y, z, w" } }). The pose
// live test uses it to give the player's actor a recognizable pose and to check it is kept; PosePack reads a pose file's
// vectors with Values.
internal static class BrioPoseJson
{
    public const string HeadBone = "j_kao";

    public static Quaternion? BoneRotation(string poseJson, string bone)
        => JsonNode.Parse(poseJson)?["Bones"]?[bone]?["Rotation"]?.GetValue<string>() is { } text && TryParse(text, out var rotation)
            ? rotation
            : null;

    public static Vector3? BoneScale(string poseJson, string bone)
        => JsonNode.Parse(poseJson)?["Bones"]?[bone]?["Scale"]?.GetValue<string>() is { } text && Values(text, 3) is { } values
            ? new Vector3(values[0], values[1], values[2])
            : null;

    public static string WithBoneRotation(string poseJson, string bone, Quaternion rotation)
    {
        var root = JsonNode.Parse(poseJson) ?? throw new InvalidDataException("The pose export is empty.");
        var target = root["Bones"]?[bone] ?? throw new InvalidDataException($"The pose export has no {bone} bone.");
        target["Rotation"] = string.Join(", ", new[] { rotation.X, rotation.Y, rotation.Z, rotation.W }.Select(value => value.ToString(CultureInfo.InvariantCulture)));
        return root.ToJsonString();
    }

    // 0 for the same orientation, up to 1 for opposite ones; q and -q are the same rotation.
    public static float RotationDistance(Quaternion first, Quaternion second)
        => 1f - MathF.Abs(Quaternion.Dot(Quaternion.Normalize(first), Quaternion.Normalize(second)));

    private static bool TryParse(string text, out Quaternion rotation)
    {
        rotation = default;
        if (Values(text, 4) is not { } values)
            return false;
        rotation = new Quaternion(values[0], values[1], values[2], values[3]);
        return rotation.LengthSquared() > 0.0001f;
    }

    // A vector as Brio and Anamnesis write one ("x, y, z" or "x, y, z, w", invariant culture) with exactly count finite
    // values, else null.
    public static float[]? Values(string text, int count)
    {
        var parts = text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != count)
            return null;
        var values = new float[count];
        for (var index = 0; index < count; index++)
            if (!float.TryParse(parts[index], NumberStyles.Float, CultureInfo.InvariantCulture, out values[index]) || !float.IsFinite(values[index]))
                return null;
        return values;
    }

#if DEBUG
    public static void SelfCheck()
    {
        const string pose = "{\"Bones\":{\"j_kao\":{\"Position\":\"0, 1, 0\",\"Rotation\":\"0, 0, 0, 1\"}},\"FileVersion\":3}";
        var turned = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.6f);
        var edited = WithBoneRotation(pose, HeadBone, turned);
        if (BoneRotation(pose, HeadBone) is not { } original || RotationDistance(original, Quaternion.Identity) > 0.000001f
            || BoneRotation(edited, HeadBone) is not { } readBack || RotationDistance(readBack, turned) > 0.000001f
            || RotationDistance(turned, -turned) > 0.000001f || RotationDistance(turned, Quaternion.Identity) < 0.01f
            || BoneRotation(edited, "missing") is not null || !edited.Contains("\"Position\":\"0, 1, 0\"", StringComparison.Ordinal)
            || BoneRotation("{\"Bones\":{\"j_kao\":{\"Rotation\":\"0, 0, 0\"}}}", HeadBone) is not null
            || BoneScale("{\"Bones\":{\"j_kao\":{\"Scale\":\"1, 0.5, 2\"}}}", HeadBone) != new Vector3(1, 0.5f, 2) || BoneScale(pose, HeadBone) is not null)
            throw new InvalidOperationException("Brio pose JSON self-check failed.");
    }
#endif
}
