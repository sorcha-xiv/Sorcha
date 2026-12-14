namespace Sorcha;

// The bust size and height sliders past the creator's 100 (SizeBoost). Each boost's generated mod is handed to Penumbra
// once per plugin load, by the first studio session that finds it missing, and filed under "Sorcha" when it arrives;
// until then its slider stops at 100. Past 100 the slider previews the option for the size's hundred as one more layer
// of the stack, and Glamourer's value places the character on the option's line; at 100 or below it takes that layer
// off. Both happen in one RunPreview, so a change is one undo step, and a drag touches Penumbra only when it crosses a
// hundred, without a redraw (ApplySize). Any change also takes off an older version's size layer. A size layer's row in Current appearance, "Bust size
// past 100" or "Height past 100" under Body, opens the sliders' page and takes it off like any mod's, and a saved look
// carries it like any mod.
internal sealed partial class SorchaWindow
{
    private const string BoostModFolder = "Sorcha";
    // Character > Body, where both sliders are.
    private static readonly int BodyPage = Array.FindIndex(AppearanceNavigation.AppearanceSections[AppearanceNavigation.CharacterSectionIndex].Children, part => part.Name == "Body");
    private readonly HashSet<SizeBoost> boostModsRequested = [];
    private readonly HashSet<SizeBoost> boostModsFiled = [];
    // human.cmp's racial scaling, read once per plugin load for the mods' packages and older height layers
    // (SizeBoost.HeightRange); empty when it could not be read.
    private float[][]? racialScaling;

    private ModChoice? BoostMod(SizeBoost boost) => ModNamed(boost.ModName);

    private static SizeBoost? BoostFor(NativeControl control) => SizeBoost.For(control.Field);

    private static bool IsBustSize(NativeControl control) => control.Field == SizeBoost.Bust.Field;

    // A size layer's row in Current appearance opens the sliders, since the mod has no card of its own.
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
        racialScaling ??= ReadRacialScaling();
        foreach (var boost in SizeBoost.All)
            EnsureBoostMod(boost);
    }

    private float[][] ReadRacialScaling()
    {
        try
        {
            return SizeBoost.ReadScaling(dataManager.GetFile("chara/xls/charamake/human.cmp")?.Data ?? throw new InvalidDataException("The game has no human.cmp."));
        }
        catch (Exception exception)
        {
            Trace("size.scaling", false, $"human.cmp's racial scaling could not be read ({exception.GetType().Name}); bust size and height stop at 100.");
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
        if (racialScaling is not { Length: > 0 } scaling || !boostModsRequested.Add(boost))
            return;
        try
        {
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
        => racialScaling is { } scaling && glamourer.Identity is { } identity ? SizeBoost.HeightRange(scaling, identity.Clan, identity.Gender) : null;

    // What the slider shows: the size Glamourer's value gives under the stack's size layers. Butt size is Customize+'s
    // (SorchaWindow.ButtSize.cs).
    private int NativeSliderValue(NativeControl control)
    {
        if (IsButtSize(control))
            return butt.Shown;
        var value = glamourer.GetValue(control);
        return BoostFor(control) is { } boost ? boost.Shown(value, preview.ActiveLayers, ActorHeightRange()) ?? value : value;
    }

    // A size slider stops at 100 until its mod is in Penumbra. Older saved looks may show more than the maximum; the
    // slider still shows them.
    private int NativeSliderMaximum(NativeControl control, int value)
        => Math.Max(value, BoostFor(control) is { } boost && BoostMod(boost) is not null ? boost.Maximum : control.Maximum);

    // Each slider's size, in SizeBoost.All order, taken before a Race or Gender change (KeepBoostSizes).
    private int[] BoostSizes()
        => [.. SizeBoost.All.Select(boost => glamourer.Control(boost.Field) is { } control ? NativeSliderValue(control) : 0)];

    // Race and Gender start from the creator's defaults (GlamourerPreview.ApplyIdentityPreset), which put Glamourer's bust
    // and height below 100. A size past 100 is put back in the same preview step, so the slider keeps what it showed.
    private bool KeepBoostSizes(int[] before)
    {
        for (var index = 0; index < SizeBoost.All.Length; index++)
        {
            var boost = SizeBoost.All[index];
            if (before[index] > SizeBoost.CreatorMaximum && glamourer.Control(boost.Field) is { } control
                && !ApplySize(control, boost, Math.Min(before[index], boost.Maximum), out _))
                return false;
        }
        return true;
    }

    private bool PreviewBoosted(NativeControl control, SizeBoost boost, int value)
    {
        var size = boost.Snap(value);
        if (SizeBoost.Block(size) > 0 && BoostMod(boost) is null)
        {
            var label = boost.GroupName.ToLowerInvariant();
            SetAction($"Sorcha's {label} mod is not in Penumbra yet, so {label} stops at 100. Open the studio again in a moment.", false);
            return false;
        }
        var status = string.Empty;
        return RunPreview(() => ApplySize(control, boost, size, out status), () => status);
    }

    // Glamourer's value for the size, and the boost's mod layer on past 100 with the size's hundred and off otherwise, with
    // any older size layer taken off. A drag within a hundred is Glamourer's value alone. Crossing a hundred changes the
    // size layer alone (PenumbraPreview.ChangeLayerInPlace) and then Glamourer's value, whose in-place change makes the
    // game read the new RSP edits, so there is no redraw (which blanks the actor for a few frames); crossing always moves
    // the value between 100 and 1. Only a jump between sizes with the same Glamourer value (100 and 300) redraws. Runs
    // inside a RunPreview.
    private bool ApplySize(NativeControl control, SizeBoost boost, int size, out string status)
    {
        var native = SizeBoost.Native(size);
        var wanted = SizeBoost.Block(size);
        var layer = preview.ActiveLayers.FirstOrDefault(candidate => boost.LayerBlock(candidate) is not null);
        var current = layer is null ? 0 : boost.LayerBlock(layer) ?? 0;
        var layersChanged = false;
        if (preview.ActiveLayers.Any(boost.IsOldLayer))
        {
            if (!preview.ApplyLayers(preview.ActiveLayers.Where(candidate => !boost.IsOldLayer(candidate)).ToArray(), brio.Actor, redraw: false))
            {
                status = preview.Status;
                return false;
            }
            layersChanged = true;
        }
        if (current != wanted)
        {
            var changed = wanted == 0
                ? layer! with { Enabled = false }
                : BoostMod(boost) is { } mod
                    ? new RecipeLayer(mod.Directory, mod.Name, true, boost.Options(wanted).ToDictionary(pair => pair.Key, pair => pair.Value.ToArray()))
                    : null;
            if (changed is null || !preview.ChangeLayerInPlace(changed, brio.Actor))
            {
                status = preview.Status;
                return false;
            }
            layersChanged = true;
        }
        if (glamourer.GetValue(control) != native)
        {
            if (!glamourer.Preview(control, native))
            {
                status = glamourer.Status;
                return false;
            }
        }
        else if (layersChanged && brio.Actor is { } actor)
        {
            preview.Redraw(actor);
        }
        status = $"{boost.GroupName} {size}.";
        return true;
    }
}
