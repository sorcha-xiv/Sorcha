namespace Sorcha;

// The bust size and height sliders past the creator's 100 (SizeBoost). Each boost's generated mod is handed to Penumbra
// once per plugin load, by the first studio session that finds it missing, and filed under "Sorcha" when it arrives;
// until then its slider stops at 100. Past 100 the slider previews that mod's one option as one more layer of the
// stack, and Glamourer's value places the character on the option's longer line; at 100 or below it takes that layer
// off. Both happen in one RunPreview, so a change is one undo step, and a drag past 100 touches Penumbra only when it
// crosses 100. The layer's row in Current appearance, "Bust size past 100" or "Height past 100" under Body, opens the
// sliders' page and takes the boost off like any mod's, and a saved look carries it like any mod.
internal sealed partial class SorchaWindow
{
    private const string BoostModFolder = "Sorcha";
    // Character > Body, where both sliders are.
    private static readonly int BodyPage = Array.FindIndex(AppearanceNavigation.AppearanceSections[AppearanceNavigation.CharacterSectionIndex].Children, part => part.Name == "Body");
    private readonly HashSet<SizeBoost> boostModsRequested = [];
    private readonly HashSet<SizeBoost> boostModsFiled = [];
    // human.cmp's racial scaling, read once per plugin load for heights past 100 (SizeBoost.HeightRange); empty when it
    // could not be read.
    private float[][]? heightScaling;

    private ModChoice? BoostMod(SizeBoost boost) => ModNamed(boost.ModName);

    private static SizeBoost? BoostFor(NativeControl control) => SizeBoost.For(control.Field);

    private static bool IsBustSize(NativeControl control) => control.Field == SizeBoost.Bust.Field;

    // A boost layer's row in Current appearance opens the sliders, since the mod has no card of its own.
    private void OpenBodyPage()
    {
        selectedSection = AppearanceNavigation.CharacterSectionIndex;
        selectedCategory = BodyPage;
        SelectCategory();
    }

    // Called every frame while the studio is open.
    private void EnsureBoostMods()
    {
        if (!preview.IsReady)
            return;
        heightScaling ??= ReadHeightScaling();
        foreach (var boost in SizeBoost.All)
            EnsureBoostMod(boost);
    }

    private byte[] HumanCmp()
        => dataManager.GetFile("chara/xls/charamake/human.cmp")?.Data ?? throw new InvalidDataException("The game has no human.cmp.");

    private float[][] ReadHeightScaling()
    {
        try
        {
            return SizeBoost.Height.ReadScaling(HumanCmp());
        }
        catch (Exception exception)
        {
            Trace("height.scaling", false, $"human.cmp's height scaling could not be read ({exception.GetType().Name}); height stops at 100.");
            return [];
        }
    }

    private void EnsureBoostMod(SizeBoost boost)
    {
        var label = boost.GroupName.ToLowerInvariant();
        if (BoostMod(boost) is { } mod)
        {
            // Filed only when this load installed it: a player who moved it elsewhere keeps it there.
            if (boostModsRequested.Contains(boost) && boostModsFiled.Add(boost))
            {
                var filed = preview.MoveInLibrary(mod, BoostModFolder);
                Trace($"{boost.Name}.installed", filed, filed
                    ? $"The {label} mod arrived and was filed under {BoostModFolder}."
                    : $"The {label} mod arrived, but Penumbra did not file it under {BoostModFolder}.");
            }
            return;
        }
        if (!boostModsRequested.Add(boost))
            return;
        try
        {
            var scaling = boost.ReadScaling(HumanCmp());
            var path = Path.Combine(pluginInterface.GetPluginConfigDirectory(), boost.Name, boost.ModName + ".pmp");
            if (File.Exists(path))
                File.Delete(path);
            boost.WritePackage(path, scaling);
            var queued = preview.InstallPackage(path);
            Trace($"{boost.Name}.install", queued, queued
                ? $"Penumbra queued the {label} mod."
                : $"Penumbra did not accept the {label} mod; {label} stops at 100 until Sorcha reloads.");
        }
        catch (Exception exception)
        {
            Trace($"{boost.Name}.install", false, $"The {label} mod could not be made ({exception.GetType().Name}); {label} stops at 100.");
        }
    }

    // The actor's clan's shortest and tallest for its gender, or null while unknown.
    private (float Smallest, float Largest)? ActorHeightRange()
        => heightScaling is { } scaling && glamourer.Identity is { } identity ? SizeBoost.HeightRange(scaling, identity.Clan, identity.Gender) : null;

    // The option of the boost's layer in the stack, or null without one.
    private int? BoostOption(SizeBoost boost)
    {
        foreach (var layer in preview.ActiveLayers)
            if (boost.Percent(layer) is { } percent)
                return percent;
        return null;
    }

    // What the slider shows: with the boost layer in the stack, the size Glamourer's value gives under its option; else
    // Glamourer's value. Butt size is Customize+'s (SorchaWindow.ButtSize.cs).
    private int NativeSliderValue(NativeControl control)
    {
        if (IsButtSize(control))
            return butt.Shown;
        var value = glamourer.GetValue(control);
        return BoostFor(control) is { } boost && BoostOption(boost) is { } option
            ? boost.Shown(value, option, ActorHeightRange()) ?? value
            : value;
    }

    // Older saved looks may hold Glamourer values past 100; the slider still shows them.
    private int NativeSliderMaximum(NativeControl control, int value)
        => Math.Max(value, BoostFor(control) is { } boost && BoostMod(boost) is not null ? boost.Maximum : control.Maximum);

    // Each slider's size, in SizeBoost.All order, taken before a Race or Gender change (KeepBoostSizes).
    private int[] BoostSizes()
        => [.. SizeBoost.All.Select(boost => glamourer.Control(boost.Field) is { } control ? NativeSliderValue(control) : 0)];

    // Race and Gender start from the creator's defaults (GlamourerPreview.ApplyIdentityPreset), which put Glamourer's bust
    // and height below 100. A boost layer still in the stack would then stretch from that default while the slider showed
    // the size from before, so the identity change puts Glamourer back where that size lands for the new body (a height's
    // place depends on the clan) in the same preview step.
    private bool KeepBoostSizes(int[] before)
    {
        for (var index = 0; index < SizeBoost.All.Length; index++)
        {
            var boost = SizeBoost.All[index];
            if (before[index] <= SizeBoost.CreatorMaximum || BoostOption(boost) is not { } option
                || glamourer.Control(boost.Field) is not { } control || boost.Native(before[index], option, ActorHeightRange()) is not { } native
                || glamourer.GetValue(control) == native)
                continue;
            if (!glamourer.Preview(control, native))
                return false;
        }
        return true;
    }

    private bool PreviewBoosted(NativeControl control, SizeBoost boost, int value)
    {
        var size = boost.Snap(value);
        var label = boost.GroupName.ToLowerInvariant();
        var mod = BoostMod(boost);
        if (size > SizeBoost.CreatorMaximum && mod is null)
        {
            SetAction($"Sorcha's {label} mod is not in Penumbra yet, so {label} stops at 100. Open the studio again in a moment.", false);
            return false;
        }
        // Past 100 the layer has the mod's one option; an older look's other option is replaced on the first change.
        int? wanted = size > SizeBoost.CreatorMaximum ? boost.Maximum : null;
        if (boost.Native(size, wanted ?? boost.Maximum, ActorHeightRange()) is not { } native)
        {
            SetAction($"Sorcha could not read this clan's {label} range, so {label} stops at 100.", false);
            return false;
        }
        var hasLayer = preview.ActiveLayers.Any(boost.IsLayer);
        var current = BoostOption(boost);
        var status = string.Empty;
        return RunPreview(() =>
        {
            if (glamourer.GetValue(control) != native && !glamourer.Preview(control, native))
            {
                status = glamourer.Status;
                return false;
            }
            // Penumbra is touched (and the actor redrawn) only when the layer's option changes, so a drag past 100 is
            // Glamourer's value alone.
            var applied = wanted is null
                ? !hasLayer || preview.ApplyLayers(preview.ActiveLayers.Where(layer => !boost.IsLayer(layer)).ToArray(), brio.Actor)
                : current == wanted || preview.Preview(mod!, boost.Options(), brio.Actor);
            status = applied ? $"{boost.GroupName} {size}." : preview.Status;
            return applied;
        }, () => status);
    }
}
