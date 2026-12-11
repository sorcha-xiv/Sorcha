namespace Sorcha;

// The bust size slider past the creator's 100 (BustBoost). Sorcha's generated "Sorcha bust size" mod is handed to
// Penumbra once per plugin load, by the first studio session that finds it missing, and filed under "Sorcha" when it
// arrives; until then the slider stops at 100. Past 100 the slider keeps Glamourer at 100 and previews that mod with the
// option for its value, as one more layer of the stack; at 100 or below it takes that layer off. Both happen in one
// RunPreview, so a bust change is one undo step. The layer's row in Current appearance, "Bust size N%" under Body, opens
// this slider and takes the boost off like any mod's, and a saved look carries it like any mod.
internal sealed partial class SorchaWindow
{
    private const string BustModFolder = "Sorcha";
    // Character > Body, where the bust slider is.
    private static readonly int BustPage = Array.FindIndex(AppearanceNavigation.AppearanceSections[AppearanceNavigation.CharacterSectionIndex].Children, part => part.Name == "Body");
    private bool bustModRequested;
    private bool bustModFiled;

    private ModChoice? BustMod => ModNamed(BustBoost.ModName);

    private static bool IsBustSize(NativeControl control) => control.Field == "BustSize";

    // The bust size row of Current appearance opens the slider, since the mod has no card of its own.
    private void OpenBustPage()
    {
        selectedSection = AppearanceNavigation.CharacterSectionIndex;
        selectedCategory = BustPage;
        SelectCategory();
    }

    // Called every frame while the studio is open.
    private void EnsureBustMod()
    {
        if (!preview.IsReady)
            return;
        if (BustMod is { } mod)
        {
            // Filed only when this load installed it: a player who moved it elsewhere keeps it there.
            if (bustModRequested && !bustModFiled)
            {
                bustModFiled = true;
                var filed = preview.MoveInLibrary(mod, BustModFolder);
                Trace("bust.installed", filed, filed
                    ? $"The bust size mod arrived and was filed under {BustModFolder}."
                    : $"The bust size mod arrived, but Penumbra did not file it under {BustModFolder}.");
            }
            return;
        }
        if (bustModRequested)
            return;
        bustModRequested = true;
        try
        {
            var ranges = BustBoost.ReadRanges(dataManager.GetFile("chara/xls/charamake/human.cmp")?.Data
                ?? throw new InvalidDataException("The game has no human.cmp."));
            var path = Path.Combine(pluginInterface.GetPluginConfigDirectory(), "bust", BustBoost.ModName + ".pmp");
            if (File.Exists(path))
                File.Delete(path);
            BustBoost.WritePackage(path, ranges);
            var queued = preview.InstallPackage(path);
            Trace("bust.install", queued, queued
                ? "Penumbra queued the bust size mod."
                : "Penumbra did not accept the bust size mod; bust size stops at 100 until Sorcha reloads.");
        }
        catch (Exception exception)
        {
            Trace("bust.install", false, $"The bust size mod could not be made ({exception.GetType().Name}); bust size stops at 100.");
        }
    }

    // What the slider shows: the bust layer's size when the stack has one, else Glamourer's value; butt size is
    // Customize+'s (SorchaWindow.ButtSize.cs).
    private int NativeSliderValue(NativeControl control)
    {
        if (IsButtSize(control))
            return butt.Shown;
        var value = glamourer.GetValue(control);
        if (!IsBustSize(control))
            return value;
        foreach (var layer in preview.ActiveLayers)
            if (BustBoost.Percent(layer) is { } percent)
                return percent;
        return value;
    }

    // Older saved looks may hold up to 150 through Glamourer alone; the slider still shows that value.
    private int NativeSliderMaximum(NativeControl control, int value)
        => Math.Max(value, IsBustSize(control) && BustMod is not null ? BustBoost.Maximum : control.Maximum);

    // Race and Gender start from the creator's defaults (GlamourerPreview.ApplyIdentityPreset), which put Glamourer's bust
    // below 100. A bust layer still in the stack would then stretch from that default and look no larger than 100 while the
    // slider shows the layer's size, so the identity change puts Glamourer back at 100 in the same preview step.
    private bool KeepBustBoostBase()
    {
        if (!preview.ActiveLayers.Any(layer => BustBoost.Percent(layer) is not null) || glamourer.Control("BustSize") is not { } bust
            || glamourer.GetValue(bust) == BustBoost.CreatorMaximum)
            return true;
        return glamourer.Preview(bust, BustBoost.CreatorMaximum);
    }

    private bool PreviewBustSize(NativeControl control, int value)
    {
        var size = BustBoost.Snap(value);
        var withoutBoost = preview.ActiveLayers.Where(layer => !BustBoost.IsLayer(layer)).ToArray();
        var hasBoost = withoutBoost.Length != preview.ActiveLayers.Count;
        var mod = BustMod;
        if (size > BustBoost.CreatorMaximum && mod is null)
        {
            SetAction("Sorcha's bust size mod is not in Penumbra yet, so bust size stops at 100. Open the studio again in a moment.", false);
            return false;
        }
        var status = string.Empty;
        return RunPreview(() =>
        {
            var native = Math.Min(size, BustBoost.CreatorMaximum);
            if (glamourer.GetValue(control) != native && !glamourer.Preview(control, native))
            {
                status = glamourer.Status;
                return false;
            }
            var applied = size > BustBoost.CreatorMaximum ? preview.Preview(mod!, BustBoost.Options(size), brio.Actor)
                : !hasBoost || preview.ApplyLayers(withoutBoost, brio.Actor);
            status = applied ? $"Bust size {size}." : preview.Status;
            return applied;
        }, () => status);
    }
}
