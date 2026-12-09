using Lumina.Excel.Sheets;

namespace Sorcha;

// The character creator's default value for each customize byte, used when a race, gender or clan change resets a field.
// CharaMakeType's InitVal is the position of the default choice in its menu, not the value: a Viera's Face menu lists
// faces 1 to 4 with InitVal 0, so writing InitVal itself would give Face 0, a face the game does not have (it draws
// black triangles on the forehead). A position becomes a value the way the menus build their choices
// (MenuChoices, NumberedChoices); colors, sliders and the facial feature mask keep InitVal as it is.
internal sealed partial class GlamourerPreview
{
    // Customize bytes, as CharaMakeType numbers them. HairMakeType's entries override CharaMakeType's.
    private Dictionary<int, int> CreatorDefaults(CharaMakeType make, HairMakeType? hair)
    {
        var options = dataManager.GetExcelSheet<CharaMakeCustomize>();
        int? FeatureOf(uint parameter) => options.GetRowOrDefault(parameter)?.FeatureID;
        var defaults = new Dictionary<int, int>();
        foreach (var entry in make.CharaMakeStruct)
            defaults[(int)entry.Customize] = DefaultValue((int)entry.Customize, entry.SubMenuType, entry.SubMenuNum, entry.InitVal,
                [.. entry.SubMenuParam.Take(entry.SubMenuNum)], FeatureOf);
        if (hair is { } hairRow)
            foreach (var entry in hairRow.CharaMakeStruct)
                defaults[(int)entry.Customize] = DefaultValue((int)entry.Customize, entry.SubMenuType, entry.SubMenuNum, entry.InitVal,
                    [.. entry.SubMenuParam.Take(entry.SubMenuNum)], FeatureOf);
        return defaults;
    }

    private static int DefaultValue(int byteIndex, byte menuType, byte menuCount, byte initVal, uint[] parameters, Func<uint, int?> featureOf)
    {
        if (menuCount == 0)
            return initVal;
        return menuType switch
        {
            0 => initVal + FirstNumberedValue(byteIndex),
            1 when initVal < parameters.Length => featureOf(parameters[initVal]) ?? initVal + 1,
            _ => initVal,
        };
    }

    // A numbered menu's first value: Viera and Lalafell ears (TailShape, byte 22) count from 1, the others from 0.
    private static int FirstNumberedValue(int byteIndex) => byteIndex == 22 ? 1 : 0;

#if DEBUG
    private static void CheckCreatorDefaults()
    {
        int? NoFeature(uint parameter) => null;
        int? Feature(uint parameter) => parameter == 3953 ? 2 : null;
        if (DefaultValue(5, 1, 4, 0, [138801, 138802, 138803, 138804], NoFeature) != 1
            || DefaultValue(24, 1, 3, 2, [2401, 3952, 3953], Feature) != 2
            || DefaultValue(22, 0, 4, 0, [], NoFeature) != 1
            || DefaultValue(17, 0, 4, 2, [], NoFeature) != 2
            || DefaultValue(12, 4, 5, 17, [0, 0, 0, 0, 0], NoFeature) != 17
            || DefaultValue(8, 2, 192, 40, [], NoFeature) != 40
            || DefaultValue(2, 0, 0, 1, [], NoFeature) != 1)
            throw new InvalidOperationException("A creator default must be the value of the menu's default choice, never its position.");
    }
#endif
}
