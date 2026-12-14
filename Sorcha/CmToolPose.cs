using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Sorcha;

// CMTool's pose files (.cmp): a flat JSON object of Anamnesis bone names (Waist, SpineA) holding rotations as hex bytes
// of four little-endian floats, plus the race the pose was made on. Brio loads one from a file like every pose
// (BrioPreview.Poses.cs, LoadPoseFromFile), which imports its rotations alone. Its JSON route cannot: the legacy flag
// applies the upgraded file's zero positions and scales too, and the character vanishes; a regular pose built from
// the character's export with the file's rotations deformed shoulders, hips and hands (both seen on XMA 16704).
// LoadPoseFromFile reports success even when Brio cannot read the file, so IsPose checks what Brio's reader and
// upgrade (CMToolPoseFile) need first.
internal static class CmToolPose
{
    // A CMTool pose Brio can read: a race that parses as a byte (Brio's upgrade throws without it), values that are all
    // strings or null (its reader fails on any other), and at least one readable rotation.
    public static bool IsPose(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Race", out var race) || race.ValueKind != JsonValueKind.String
            || !byte.TryParse(race.GetString(), out _))
            return false;
        var rotations = 0;
        foreach (var property in root.EnumerateObject())
        {
            if (property.Value.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
                return false;
            if (property.Value.ValueKind == JsonValueKind.String && HexRotation(property.Value.GetString()!) is not null)
                rotations++;
        }
        return rotations > 0;
    }

    // The rotation a CMTool pose gives one of its bones by its Anamnesis name, else null.
    public static Quaternion? Rotation(string json, string name)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty(name, out var value)
                && value.ValueKind == JsonValueKind.String
                ? HexRotation(value.GetString()!)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // A CMTool rotation ("00 00 00 00 00 00 00 00 00 00 00 00 00 00 80 3F"), else null.
    private static Quaternion? HexRotation(string text)
    {
        var parts = text.Trim().Split(' ');
        if (parts.Length != 16)
            return null;
        Span<byte> bytes = stackalloc byte[16];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!byte.TryParse(parts[i], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out bytes[i]))
                return null;
        }
        var floats = MemoryMarshal.Cast<byte, float>(bytes);
        var rotation = new Quaternion(floats[0], floats[1], floats[2], floats[3]);
        return float.IsFinite(rotation.LengthSquared()) && rotation.LengthSquared() > 0.0001f ? Quaternion.Normalize(rotation) : null;
    }

#if DEBUG
    public static void SelfCheck()
    {
        const string Quarter = "00 00 00 00 F3 04 35 3F 00 00 00 00 F3 04 35 3F";
        var pose = $"{{\"CMPVersion\":\"2.0\",\"Race\":\"04\",\"Waist\":\"{Quarter}\",\"Neck\":null,\"SpineA\":\"00 zz\"}}";
        using (var document = JsonDocument.Parse(pose))
        {
            if (!IsPose(document.RootElement) || Rotation(pose, "Waist") is not { } waist
                || BrioPoseJson.RotationDistance(waist, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2)) > 0.00001f
                || Rotation(pose, "SpineA") is not null || Rotation(pose, "Neck") is not null || Rotation("not json", "Waist") is not null)
                throw new InvalidOperationException("A CMTool pose's rotations are read from its hex values.");
        }
        foreach (var refused in (string[])[
            $"{{\"Waist\":\"{Quarter}\"}}",
            $"{{\"Race\":\"Miqo'te\",\"Waist\":\"{Quarter}\"}}",
            $"{{\"Race\":\"04\",\"Waist\":\"{Quarter}\",\"Body\":1}}",
            "{\"Race\":\"04\",\"Waist\":null}",
            "[]"])
        {
            using var document = JsonDocument.Parse(refused);
            if (IsPose(document.RootElement))
                throw new InvalidOperationException($"A file Brio's CMTool reader would refuse must not be a pose: {refused}");
        }
    }
#endif
}
