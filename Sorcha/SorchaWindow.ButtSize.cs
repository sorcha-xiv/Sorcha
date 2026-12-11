namespace Sorcha;

// The Butt size row of Character > Body (ButtSize.cs, CustomizePlusButt.cs), under Bust size. It shows while Customize+ is
// ready and the GPose actor's skeleton has a body mod's butt bones, or while a size other than 100 is on. Like every
// slider it follows the drag, through RunPreview, so a drag is one undo step, and Undo every change, Exit, saved looks and wearing
// carry it (RunPreview, RestorePreview, RestoreAppearance, QueueLookSave, RecipeWear).
internal sealed partial class SorchaWindow
{
    private static readonly NativeControl ButtControl = new("Butt size", "ButtSize", ModCategory.Body, NativeControlKind.Slider, ButtSize.Maximum, []);

    private static bool IsButtSize(NativeControl control) => control.Field == ButtControl.Field;

    private bool ShowsButtSize => butt.ShowsSlider(brio.Actor, pluginInterface.UiBuilder.FrameCount);

    // A Body page's controls with the butt row after Bust size (a male body has none: after the last slider).
    private IReadOnlyList<NativeControl> WithButtSize(IReadOnlyList<NativeControl> controls, ModCategory category)
    {
        if ((category & ModCategory.Body) == 0 || !ShowsButtSize)
            return controls;
        var withButt = controls.ToList();
        var after = withButt.FindIndex(IsBustSize);
        if (after < 0)
            after = withButt.FindLastIndex(control => control.Kind == NativeControlKind.Slider);
        withButt.Insert(after + 1, ButtControl);
        return withButt;
    }

    private bool PreviewButtSize(int value)
    {
        var size = Math.Clamp(value, ButtSize.Minimum, ButtSize.Maximum);
        var status = string.Empty;
        return RunPreview(() =>
        {
            var applied = brio.Actor is { } actor && butt.Preview(actor, size);
            status = applied ? $"Butt size {size}." : butt.Status;
            return applied;
        }, () => status);
    }
}
