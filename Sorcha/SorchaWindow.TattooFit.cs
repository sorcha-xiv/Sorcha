using static Sorcha.StudioTheme;

namespace Sorcha;

// Tattoos' Installed tab lists only the tattoos that fit the body on screen, since another body's tattoo can never show.
// A tattoo fits when one of the textures it replaces is loaded on the studio actor, read once the actor has settled
// with the outfit hidden as Tattoos shows it (SorchaWindow.BareBody.cs), since some bodies load their torso skin only
// bare. Sorcha knows a mod's textures only when textures are all it replaces (ModFiles.OnlyTextures), so a tattoo that
// also replaces anything else stays listed. A tattoo in the stack or opened from elsewhere stays listed too. The others
// wait behind one button under the list. The same settled read plans the skin fits of the stack's tattoos
// (SorchaWindow.SkinFit.cs).
internal sealed partial class SorchaWindow
{
    // The Tattoos mods that replace only textures the actor does not load, from the last read; empty until the first.
    private HashSet<string> otherBodyTattoos = new(StringComparer.OrdinalIgnoreCase);
    // The actor change the last read was made for (actorChangedFrame), so each settled change is read once.
    private ulong? tattooFitReadFor;
    // Changes whenever the list's tattoos change (a new read, the button), so the list fixes its cards again.
    private int tattooFitVersion;
    private bool showOtherBodyTattoos;
    // How many of the part's mods matching the search are other bodies' tattoos, counted when the list fixed its cards.
    private int otherBodyTattooCount;

    private void ResetTattooFit()
    {
        otherBodyTattoos = new(StringComparer.OrdinalIgnoreCase);
        tattooFitReadFor = null;
        showOtherBodyTattoos = false;
        tattooFitVersion++;
        ResetSkinFit();
    }

    // Called every frame from Update; reads Penumbra's loaded files (about as cheap as the visible-files measurement)
    // only on Tattoos, once per settled change.
    private void AdvanceTattooFit()
    {
        if (!brio.IsActive || selectedSection < 0 || selectedSection == LooksSection || CurrentCategory.Category != ModCategory.Tattoos
            || glamourer.IsBare != WantsBareBody || tattooFitReadFor == actorChangedFrame
            || pluginInterface.UiBuilder.FrameCount < actorChangedFrame + VisibleFilesSettleFrames || brio.Actor is not { } actor)
            return;
        tattooFitReadFor = actorChangedFrame;
        var loaded = SlowStep.Measure(log, "studio.tattoo-fit", () => preview.LoadedGamePaths(actor));
        if (loaded.Count == 0)
            return;
        ReadSkinFit(actor);
        var others = preview.Mods
            .Where(mod => (mod.Categories & ModCategory.Tattoos) != 0 && FitsBody(mod, loaded) == false)
            .Select(mod => mod.Directory)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (others.SetEquals(otherBodyTattoos))
            return;
        otherBodyTattoos = others;
        tattooFitVersion++;
    }

    // True when the mod replaces a texture of the body these game paths show, false when it replaces only other
    // textures, null when Sorcha cannot tell (it replaces more than textures).
    private bool? FitsBody(ModChoice mod, IReadOnlySet<string> loaded)
        => preview.TexturesOf(mod) is { Count: > 0 } textures ? textures.Any(loaded.Contains) : null;

    private bool IsOtherBodyTattoo(ModChoice mod)
        => CurrentCategory.Category == ModCategory.Tattoos
            && otherBodyTattoos.Contains(mod.Directory)
            && !IsSelectedMod(selectedModDirectory, mod.Directory)
            && !preview.ActiveLayers.Any(layer => IsSelectedMod(layer.ModDirectory, mod.Directory));

    private bool HidesTattoo(ModChoice mod) => !showOtherBodyTattoos && IsOtherBodyTattoo(mod);

    // Under the Installed list of Tattoos while other bodies' tattoos exist.
    private void DrawOtherBodyTattoos()
    {
        if (ShownPartTab != PartTab.Installed || otherBodyTattooCount == 0)
            return;
        var label = showOtherBodyTattoos
            ? "Hide tattoos for other bodies"
            : $"Show {otherBodyTattooCount} {(otherBodyTattooCount == 1 ? "tattoo" : "tattoos")} for other bodies";
        if (SecondaryButton($"{label}##OtherBodyTattoos", ButtonHeight.Row, FitWidth(label)))
        {
            showOtherBodyTattoos = !showOtherBodyTattoos;
            tattooFitVersion++;
        }
    }
}
