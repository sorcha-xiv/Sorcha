using Newtonsoft.Json.Linq;

namespace Sorcha;

// The clan (the game's Tribe, such as Raen or Xaela), chosen in Body beside Race. Each clan has its own faces, skin and
// hair colors, so choosing one keeps every value the new clan still offers and gives the others the clan's default.
// Race and Gender instead start from the race's default look (ApplyIdentityPreset), as the character creator does.
internal sealed partial class GlamourerPreview
{
    private bool ApplyClan(JObject candidate, int clan)
    {
        if (candidate["Customize"] is not JObject customize)
            return false;
        var race = Value(candidate, "Race");
        var gender = Value(candidate, "Gender");
        if (MakeRow(race, clan, gender) is not { } make)
            return false;

        SetField(customize, "Clan", clan);
        KeepOffered(customize, BuildControls(candidate), CreatorDefaults(make, HairRow(race, clan, gender)));
        return true;
    }

    // Gives each control whose value the new clan does not offer the clan's default (defaults by customize byte index,
    // as CharaMakeType lists them). Race, clan and gender were chosen; on/off fields are valid for every clan.
    private static void KeepOffered(JObject customize, IReadOnlyList<NativeControl> offered, IReadOnlyDictionary<int, int> defaults)
    {
        foreach (var control in offered)
        {
            if (control.Field is "Race" or "Gender" or "Clan"
                || customize[control.Field]?["Value"] is not { Type: JTokenType.Integer } token
                || AllowsValue(control, token.Value<int>())
                || CustomizeFields.FirstOrDefault(field => field.Name == control.Field) is not { } field
                || !defaults.TryGetValue(field.ByteIndex, out var fallback))
                continue;
            SetField(customize, control.Field, fallback & field.Mask);
        }
    }

#if DEBUG
    private static void CheckClan()
    {
        var customize = JObject.Parse("{\"Clan\":{\"Value\":9},\"Face\":{\"Value\":6},\"Hairstyle\":{\"Value\":4},\"SkinColor\":{\"Value\":40},\"Highlights\":{\"Value\":true}}");
        NativeControl Choices(string field, params int[] values)
            => new(field, field, ModCategory.Body, NativeControlKind.Choices, 0, [.. values.Select(value => new NativeChoice($"{field} {value}", value))]);
        KeepOffered(customize,
        [
            Choices("Clan", 9, 10),
            Choices("Face", 1, 2, 3, 4),
            Choices("Hairstyle", 1, 4, 7),
            new("Skin color", "SkinColor", ModCategory.Skin, NativeControlKind.Colors, 191, [.. Enumerable.Range(0, 192).Select(value => new NativeChoice($"Skin {value}", value))]),
            Choices("Highlights", 0, 128),
        ], new Dictionary<int, int> { [5] = 2, [6] = 1, [8] = 0 });
        if (customize["Face"]?["Value"]?.Value<int>() != 2 || customize["Face"]?["Apply"]?.Value<bool>() != true
            || customize["Hairstyle"]?["Value"]?.Value<int>() != 4 || customize["Hairstyle"]?["Apply"] is not null
            || customize["SkinColor"]?["Value"]?.Value<int>() != 40
            || customize["Highlights"]?["Value"]?.Value<bool>() != true
            || customize["Clan"]?["Value"]?.Value<int>() != 9)
            throw new InvalidOperationException("A clan change must keep the values the new clan offers and default the others.");
    }
#endif
}
