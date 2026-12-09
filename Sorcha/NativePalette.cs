using System.Buffers.Binary;

namespace Sorcha;

internal static class NativePalette
{
    // human.cmp: two 2,304-color tables, then 32 gender/clan tables of 1,280 colors.
    // Use the interface colors for eyes, features, skin and hair, and the tone tables for paint.
    public const int FileSize = 186752;

    public static NativeChoice[] Choices(byte[] data, string name, string field, int clan, int gender)
    {
        var raceOffset = 4608 + ((clan - 1) * 2 + gender) * 1280;
        var offset = field switch
        {
            "EyeColorLeft" or "EyeColorRight" => 2304,
            "HighlightsColor" => 2560,
            "TattooColor" => 3072,
            "SkinColor" => raceOffset + 768,
            "HairColor" => raceOffset + 1024,
            "LipColor" => 512,
            "FacePaintColor" => 640,
            _ => -1,
        };
        if (offset < 0 || clan is < 1 or > 16 || gender is < 0 or > 1)
            return [];
        var tones = field is "LipColor" or "FacePaintColor";
        return Enumerable.Range(0, 192).Select(index =>
        {
            var light = tones && index >= 96;
            var value = light ? index + 32 : index;
            var colorOffset = offset + (light ? 512 + index - 96 : index);
            uint? color = data.Length == FileSize ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(colorOffset * 4, 4)) | 0xFF000000 : null;
            var label = tones ? $"{(light ? "Light" : "Dark")} {name.ToLowerInvariant()} {index % 96 + 1}" : $"{name} {index + 1}";
            return new NativeChoice(label, value, Color: color);
        }).ToArray();
    }

#if DEBUG
    public static void SelfCheck()
    {
        var bytes = new byte[FileSize];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(1024 * 4), 0xFF563412);
        var lips = Choices(bytes, "Lip color", "LipColor", 11, 0);
        var eyes = Choices(bytes, "Eye color", "EyeColorLeft", 11, 0);
        if (lips.Length != 192 || lips[95].Value != 95 || lips[96].Value != 128 || lips[^1].Value != 223
            || lips[96].Color != 0xFF563412 || eyes.Length != 192 || eyes[^1].Value != 191
            || Choices([], "Hair", "HairColor", 11, 0).Any(choice => choice.Color is not null)
            || Choices(bytes, "Skin", "SkinColor", 0, 0).Length != 0)
            throw new InvalidOperationException("Native color palette mapping failed.");
    }
#endif
}
