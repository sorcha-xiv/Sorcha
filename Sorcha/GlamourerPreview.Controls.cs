using Glamourer.Api.Enums;
using Lumina.Excel.Sheets;
using Newtonsoft.Json.Linq;

namespace Sorcha;

// The character creator's options as studio controls (from the game's CharaMakeType and HairMakeType sheets), the
// identity presets a race, clan or gender change applies, and the game's equipment as NativeItems.
internal sealed partial class GlamourerPreview
{
    private IReadOnlyList<NativeControl> BuildControls() => BuildControls(workingState);

    // The controls for a state's race, clan and gender, with the choices the game offers them.
    private IReadOnlyList<NativeControl> BuildControls(JObject? state)
    {
        if (state?["Customize"] is not JObject customize)
            return [];

        var race = Value(state, "Race");
        var clan = Value(state, "Clan");
        var gender = Value(state, "Gender");
        var menus = BuildMenus(race, clan, gender, Value(state, "Face"), out var featureIcons);
        var result = new List<NativeControl>();
        var makeRows = dataManager.GetExcelSheet<CharaMakeType>()
            .Where(row => row.Race.RowId > 0 && row.Tribe.RowId > 0 && row.Gender is 0 or 1)
            .ToArray();
        var raceSheet = dataManager.GetExcelSheet<Race>();
        // Pickers list their choices by name: the sheets' row order means nothing to a player.
        var raceChoices = makeRows
            .Select(row => row.Race.RowId)
            .Distinct()
            .Select(rowId => new NativeChoice(RaceName(rowId), (int)rowId))
            .OrderBy(choice => choice.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var genderChoices = makeRows
            .Where(row => row.Race.RowId == race)
            .Select(row => (int)row.Gender)
            .Distinct()
            .Select(value => new NativeChoice(value == 1 ? "Female" : "Male", value))
            .OrderBy(choice => choice.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var tribeSheet = dataManager.GetExcelSheet<Tribe>();
        var clanChoices = makeRows
            .Where(row => row.Race.RowId == race && row.Gender == gender)
            .Select(row => row.Tribe.RowId)
            .Distinct()
            .Select(rowId => new NativeChoice(TribeName(rowId), (int)rowId))
            .OrderBy(choice => choice.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var isHrothgar = race == 7;
        var hasEarOptions = race is 2 or 3 or 8;

        // Listed in the character creator's order. A control's categories pick its Character page (AppearanceNavigation):
        // Body and Skin go on Body; the face preset and its features, Chin, Nose and Ears on Face; Eyebrows and Eyes on
        // Eyes; Lips on Mouth; Hair on Hair; face paint, a HeadDetails control, on Paint.
        AddChoices("Race", "Race", ModCategory.Body, raceChoices);
        AddChoices("Clan", "Clan", ModCategory.Body, clanChoices);
        AddChoices("Gender", "Gender", ModCategory.Body, genderChoices);
        AddMenu("Height", "Height", ModCategory.Body);
        AddMenu("Bust size", "BustSize", ModCategory.Body);
        AddMenu("Skin color", "SkinColor", ModCategory.Skin);
        if (isHrothgar)
            AddMenu("Fur pattern", "LipColor", ModCategory.Skin, useGameLabel: true);

        AddMenu("Face", "Face", ModCategory.Face);
        for (var index = 0; index < 7; index++)
            if (featureIcons.ElementAtOrDefault(index) is var icon && icon != 0)
                AddToggle($"Facial feature {index + 1}", $"FacialFeature{index + 1}", ModCategory.Face, 1 << index, icon);
        // Legacy tattoo and Wetness have no toggle: rarely used rows would crowd the panel. A look
        // that already has the legacy tattoo keeps it and its Tattoo color row; Glamourer can still change both.
        if (Value(state, "LegacyTattoo") != 0 || Enumerable.Range(1, 7).Any(index => Value(state, $"FacialFeature{index}") != 0))
            AddMenu("Tattoo color", "TattooColor", ModCategory.Face);
        AddMenu("Hairstyle", "Hairstyle", ModCategory.Hair);
        AddMenu("Hair color", "HairColor", ModCategory.Hair);
        AddToggle("Highlights", "Highlights", ModCategory.Hair, 128);
        if (Value(state, "Highlights") != 0)
            AddMenu("Highlight color", "HighlightsColor", ModCategory.Hair);
        AddMenu("Eyebrows", "Eyebrows", ModCategory.Eyebrows);
        AddMenu("Eye shape", "EyeShape", ModCategory.Eyes);
        AddMenu("Right eye color", "EyeColorRight", ModCategory.Eyes);
        AddMenu("Left eye color", "EyeColorLeft", ModCategory.Eyes);
        AddToggle("Small irises", "SmallIris", ModCategory.Eyes, 128);
        AddMenu("Nose", "Nose", ModCategory.Nose);
        AddMenu("Jaw", "Jaw", ModCategory.Chin);
        AddMenu("Mouth", "Mouth", ModCategory.Lips);
        if (!isHrothgar)
        {
            AddToggle("Lipstick", "Lipstick", ModCategory.Lips, 128);
            if (Value(state, "Lipstick") != 0)
                AddMenu("Lip color", "LipColor", ModCategory.Lips);
        }
        // Ears for Elezen, Lalafell and Viera (on Head), the body's muscles and tail for the others (on Body).
        AddMenu("Muscle mass", "MuscleMass", hasEarOptions ? ModCategory.Ears : ModCategory.Body, useGameLabel: true);
        AddMenu("Tail shape", "TailShape", hasEarOptions ? ModCategory.Ears : ModCategory.Body, useGameLabel: true);
        AddMenu("Face paint", "FacePaint", ModCategory.HeadDetails);
        if (Value(state, "FacePaint") != 0)
        {
            AddToggle("Reverse face paint", "FacePaintReversed", ModCategory.HeadDetails, 128);
            AddMenu("Face paint color", "FacePaintColor", ModCategory.HeadDetails);
        }
        return result;

        string RaceName(uint rowId)
        {
            var row = raceSheet.GetRowOrDefault(rowId);
            var name = (gender == 1 ? row?.Feminine : row?.Masculine)?.ToString();
            return string.IsNullOrWhiteSpace(name) ? $"Race {rowId}" : name;
        }

        string TribeName(uint rowId)
        {
            var row = tribeSheet.GetRowOrDefault(rowId);
            var name = (gender == 1 ? row?.Feminine : row?.Masculine)?.ToString();
            return string.IsNullOrWhiteSpace(name) ? $"Clan {rowId}" : name;
        }

        void AddChoices(string name, string field, ModCategory categories, IReadOnlyList<NativeChoice> choices)
        {
            if (customize[field] is not null && choices.Count > 0)
                result.Add(new NativeControl(name, field, categories, NativeControlKind.Choices, 0, choices));
        }

        void AddToggle(string name, string field, ModCategory categories, int enabledValue, uint icon = 0)
            => AddChoices(name, field, categories, [new("Off", 0), new("On", enabledValue, icon)]);

        void AddMenu(string name, string field, ModCategory categories, bool useGameLabel = false)
        {
            var rawIndex = field switch
            {
                "EyeColorLeft" => 9,
                "HighlightsColor" => 10,
                _ => CustomizeFields.FirstOrDefault(candidate => candidate.Name == field)?.ByteIndex ?? -1,
            };
            if (customize[field] is null || !menus.TryGetValue(rawIndex, out var menu))
                return;

            if (menu.Count == 0)
                return;
            if (useGameLabel && !string.IsNullOrWhiteSpace(menu.Label))
                name = menu.Label;

            if (menu.Type == 5)
            {
                // Bust size and height past the creator's range are Sorcha's generated mods, not Glamourer (SizeBoost):
                // the game draws a Glamourer bust past 100 as 100, and Penumbra's height hook turns a height past 100 into
                // 0, the race's shortest.
                result.Add(new NativeControl(name, field, categories, NativeControlKind.Slider, menu.Count, []));
                return;
            }

            if (menu.Type is 2 or 3)
            {
                var choices = NativePalette.Choices(palette, name, field, clan, gender);
                result.Add(new NativeControl(name, field, categories, NativeControlKind.Colors, Math.Max(0, menu.Count - 1), choices));
                return;
            }

            var menuChoices = menu.Type == 0
                ? NumberedChoices(name, menu.Count, FirstNumberedValue(rawIndex))
                : MenuChoices(name, menu);
            AddChoices(name, field, categories, field == "FacePaint" ? [new("None", 0), .. menuChoices.Where(choice => choice.Value != 0)] : menuChoices);
        }
    }

    private bool ApplyIdentityPreset(JObject candidate, string field, int value)
    {
        if (candidate["Customize"] is not JObject customize)
            return false;

        var currentRace = Read("Race");
        var currentClan = Read("Clan");
        var currentGender = Read("Gender");
        var targetRace = field == "Race" ? value : currentRace;
        var targetGender = field == "Gender" ? value : currentGender;
        if (dataManager.GetExcelSheet<CharaMakeType>()
                .Where(row => row.Race.RowId == targetRace && row.Gender == targetGender)
                .OrderBy(row => row.Tribe.RowId == currentClan ? 0 : 1)
                .ThenBy(row => row.Tribe.RowId)
                .Cast<CharaMakeType?>()
                .FirstOrDefault() is not { } make)
            return false;

        foreach (var customizeField in CustomizeFields)
            Set(customizeField.Name, 0);

        foreach (var (byteIndex, defaultValue) in CreatorDefaults(make, HairRow((int)make.Race.RowId, (int)make.Tribe.RowId, make.Gender)))
            SetDefault(byteIndex, defaultValue);

        Set("Race", (int)make.Race.RowId);
        Set("Gender", make.Gender);
        Set("BodyType", 1);
        Set("Clan", (int)make.Tribe.RowId);
        return true;

        int Read(string name)
            => customize[name]?["Value"]?.Value<int>() ?? 0;

        void SetDefault(int rawIndex, int defaultValue)
        {
            foreach (var customizeField in CustomizeFields.Where(candidate => candidate.ByteIndex == rawIndex))
                Set(customizeField.Name, defaultValue & customizeField.Mask);
        }

        void Set(string name, int newValue) => SetField(customize, name, newValue);
    }

    // Sets one customization field of a state's Customize object, marked for applying; a boolean field takes on/off.
    private static void SetField(JObject customize, string name, int newValue)
    {
        if (customize[name] is not JObject target || target["Value"] is not { } oldValue)
            return;

        target["Value"] = oldValue.Type == JTokenType.Boolean ? newValue != 0 : newValue;
        target["Apply"] = true;
    }

    private Dictionary<int, MenuData> BuildMenus(int race, int clan, int gender, int faceValue, out uint[] featureIcons)
    {
        var menus = new Dictionary<int, MenuData>();
        if (MakeRow(race, clan, gender) is { } make)
        {
            foreach (var entry in make.CharaMakeStruct)
                if (entry.SubMenuNum > 0)
                    menus[(int)entry.Customize] = new MenuData(entry.SubMenuType, entry.SubMenuNum, entry.SubMenuParam.Take(entry.SubMenuNum).ToArray(), entry.Menu.ValueNullable?.Text.ToString() ?? string.Empty);
        }

        var hair = HairRow(race, clan, gender);
        if (hair is { } hairRow)
        {
            foreach (var entry in hairRow.CharaMakeStruct)
                if (entry.SubMenuNum > 0)
                    menus[(int)entry.Customize] = new MenuData(entry.SubMenuType, entry.SubMenuNum, entry.SubMenuParam.Take(entry.SubMenuNum).ToArray(), entry.Menu.ValueNullable?.Text.ToString() ?? string.Empty);

            // The generated HairMakeType collection stops at 100 entries. Read the complete
            // sheet columns for styles/paint, as Glamourer does, including later unlockable styles.
            var raw = dataManager.GetExcelSheet<Lumina.Excel.RawRow>(name: "HairMakeType").GetRow(hairRow.RowId);
            foreach (var (field, countColumn, firstColumn) in new[] { (6, 30, 66), (24, 37, 73) })
            {
                if (!menus.TryGetValue(field, out var menu))
                    continue;
                var parameters = Enumerable.Range(0, raw.ReadUInt8Column(countColumn))
                    .Select(index => raw.ReadUInt32Column(firstColumn + index * 9))
                    .ToArray();
                menus[field] = menu with { Parameters = parameters };
            }
        }

        var face = Math.Max(0, faceValue - 1);
        if (hair is not { FacialFeatureOption.Count: > 0 } featureRow)
        {
            featureIcons = [];
        }
        else
        {
            var features = featureRow.FacialFeatureOption[Math.Min(face, featureRow.FacialFeatureOption.Count - 1)];
            featureIcons = [(uint)features.Option1, (uint)features.Option2, (uint)features.Option3, (uint)features.Option4, (uint)features.Option5, (uint)features.Option6, (uint)features.Option7];
        }

        return menus;
    }

    // Row 0 of CharaMakeType and HairMakeType is Midlander male, so RowId 0 cannot mean "missing": these return null
    // when the game has no row for the race, clan and gender.
    private CharaMakeType? MakeRow(int race, int clan, int gender)
        => dataManager.GetExcelSheet<CharaMakeType>().Cast<CharaMakeType?>()
            .FirstOrDefault(row => row!.Value.Race.RowId == race && row.Value.Tribe.RowId == clan && row.Value.Gender == gender);

    private HairMakeType? HairRow(int race, int clan, int gender)
        => dataManager.GetExcelSheet<HairMakeType>().Cast<HairMakeType?>()
            .FirstOrDefault(row => row!.Value.Race.RowId == race && row.Value.Tribe.RowId == clan && row.Value.Gender == gender);

    // An icon menu's choices by number, which is their name order ("Hairstyle 9" before "Hairstyle 10"). The game lists
    // them in the creator's order instead, with unlockable hairstyles and face paints mixed among the base ones.
    private IReadOnlyList<NativeChoice> MenuChoices(string name, MenuData menu)
    {
        var options = dataManager.GetExcelSheet<CharaMakeCustomize>();
        return menu.Parameters.Select((parameter, index) =>
        {
            if (options.GetRowOrDefault(parameter) is { } option)
                return new NativeChoice($"{name} {option.FeatureID}", option.FeatureID, option.Icon);
            return new NativeChoice($"{name} {index + 1}", index + 1, parameter);
        }).Where(choice => choice.IconId is > 0 and < uint.MaxValue).DistinctBy(choice => choice.Value).OrderBy(choice => choice.Value).ToArray();
    }

    private static NativeChoice[] NumberedChoices(string name, int count, int firstValue)
        => Enumerable.Range(0, count).Select(index => new NativeChoice($"{name} {index + 1}", index + firstValue)).ToArray();

    // Runs on a background thread: it must not touch Status or other state read by the render thread.
    private IReadOnlyList<NativeItem> LoadItems()
    {
        try
        {
            return dataManager.GetExcelSheet<Item>()
                .Where(item => item.RowId > 0 && item.Icon > 0 && item.ModelMain != 0 && item.EquipSlotCategory.RowId > 0)
                .SelectMany(item => Slots(item.EquipSlotCategory.Value).Select(slot => new NativeItem(
                    item.RowId,
                    item.Name.ToString(),
                    item.Icon,
                    CategoryFor(slot),
                    slot,
                    ReshapedModels.Folder(slot, item.ModelMain),
                    item.DyeCount,
                    (byte)(item.ModelMain >> 16))))
                .Where(item => !string.IsNullOrWhiteSpace(item.Name) && item.Categories != ModCategory.None)
                .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not build the native equipment catalog ({ErrorType}).", exception.GetType().Name);
            return [];
        }
    }

    private static IEnumerable<ApiEquipSlot> Slots(EquipSlotCategory slots)
    {
        if (slots.MainHand > 0) yield return ApiEquipSlot.MainHand;
        if (slots.OffHand > 0) yield return ApiEquipSlot.OffHand;
        if (slots.Head > 0) yield return ApiEquipSlot.Head;
        if (slots.Body > 0) yield return ApiEquipSlot.Body;
        if (slots.Gloves > 0) yield return ApiEquipSlot.Hands;
        if (slots.Legs > 0) yield return ApiEquipSlot.Legs;
        if (slots.Feet > 0) yield return ApiEquipSlot.Feet;
        if (slots.Ears > 0) yield return ApiEquipSlot.Ears;
        if (slots.Neck > 0) yield return ApiEquipSlot.Neck;
        if (slots.Wrists > 0) yield return ApiEquipSlot.Wrists;
        if (slots.FingerR > 0) yield return ApiEquipSlot.RFinger;
        if (slots.FingerL > 0) yield return ApiEquipSlot.LFinger;
    }

    private static ModCategory CategoryFor(ApiEquipSlot slot)
        => slot switch
        {
            ApiEquipSlot.MainHand or ApiEquipSlot.OffHand => ModCategory.Other,
            ApiEquipSlot.Head => ModCategory.Clothing | ModCategory.Headwear,
            ApiEquipSlot.Body => ModCategory.Clothing | ModCategory.Chest,
            ApiEquipSlot.Hands => ModCategory.Clothing | ModCategory.Hands,
            ApiEquipSlot.Legs => ModCategory.Clothing | ModCategory.Legs,
            ApiEquipSlot.Feet => ModCategory.Clothing | ModCategory.Feet,
            ApiEquipSlot.Ears or ApiEquipSlot.Neck or ApiEquipSlot.Wrists or ApiEquipSlot.RFinger or ApiEquipSlot.LFinger
                => ModCategory.Clothing | ModCategory.Accessories,
            _ => ModCategory.None,
        };

    private static int Value(JObject? state, string field)
    {
        var token = state?["Customize"]?[field]?["Value"];
        return token?.Type == JTokenType.Boolean ? token.Value<bool>() ? 1 : 0 : token?.Value<int>() ?? 0;
    }

    private static bool AllowsValue(NativeControl control, int value)
        => control.Kind == NativeControlKind.Slider
            ? value >= 0 && value <= control.Maximum
            : control.Choices.Any(choice => choice.Value == value);
}
