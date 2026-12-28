using Dalamud.Bindings.ImGui;
using static Sorcha.StudioTheme;

namespace Sorcha;

// A mod that only recolors or reshapes another mod (ModRequirements) shows nothing on its own, or shows with the game's
// textures. Under the details panel's main
// button a warning says so, with a "Preview over" button for each installed base, which previews the base right under
// it (PenumbraPreview.PreviewOver) with the base's gear for a gear recolor.
// The warning stays away while a base already sits under it: a studio layer (ApplyLayers keeps every base under its
// recolors, AppearancePlan.RecolorsOverBases; the worn look's mods are studio layers, PenumbraPreview.ActiveLayers), or
// a mod on in the actor's collection, which ranks below every studio layer. With a base under it, a gear recolor's Gear
// row is the base's gear (LoadModGear, AppearancePlan.GearSource; a skin or tattoo recolor keeps its own, since its base
// is a body mod) and its hairstyle the base's (RequiredHairstyle), since its own items are Penumbra's guess from its
// texture paths and can name another game item, which dyeing would then put on instead of the base's. Current
// look adds a hint to a hidden recolor's tooltip.
// A model-only mod (ModRequirements) is offered its base the same way. When no base is installed and its description
// links the original on Heliosphere, as model-only mods do, "Install it from Heliosphere" installs that original
// through a tryout (XmaSearch.OriginalEntry) and previews the mod over it on arrival.
internal sealed partial class SorchaWindow
{
    private const string NeedNote = "This mod needs another mod to look right. It goes over:";
    private const string NeedMissingNote = "This mod needs another mod, which you don't have. Its description names it.";
    private const string NeedOnHeliosphereNote = "This mod needs another mod, which you don't have. Its description links it on Heliosphere.";
    private const string NeedLayerHint = "It needs another mod to look right: open it to preview that mod under it.";

    // Bases and Labels are empty for a mod that needs no other. ShownBase: the base under it, a studio layer first,
    // then a mod on in the actor's collection; null when none is (Met false).
    private sealed record Requirement(
        string Directory,
        IReadOnlyList<RecipeLayer> Active,
        IReadOnlyDictionary<string, string[]> Found,
        bool NeedsBase,
        ModChoice[] Bases,
        string[] Labels,
        ModChoice? ShownBase)
    {
        public bool Met => !NeedsBase || ShownBase is not null;
    }

    private Requirement? requirement;
    // The requirements the studio's stack was last ordered by (KeepRecolorsOverBases).
    private IReadOnlyDictionary<string, string[]>? stackOrderedBy;
    // The studio layers the selected mod's Gear row was loaded for (LoadModGear).
    private IReadOnlyList<RecipeLayer>? gearLayers;

    // Made again only when the mod, the layers or the found requirements change: the details panel draws every frame
    // and the collection check is a Penumbra call per base.
    private Requirement RequirementOf(ModChoice mod)
    {
        var (active, found) = (preview.ActiveLayers, preview.Requirements);
        if (requirement is { } known && known.Directory.Equals(mod.Directory, StringComparison.OrdinalIgnoreCase)
            && ReferenceEquals(known.Active, active) && ReferenceEquals(known.Found, found))
            return known;
        if (!found.TryGetValue(mod.Directory, out var directories))
            return requirement = new(mod.Directory, active, found, false, [], [], null);

        var bases = directories.Select(FindInstalled).OfType<ModChoice>().OrderBy(choice => choice.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        var shownBase = bases.FirstOrDefault(choice => IndexOfLayer(active, choice.Directory) >= 0)
            ?? bases.FirstOrDefault(choice => preview.IsEnabledFor(brio.Actor, choice.Directory));
        return requirement = new(mod.Directory, active, found, true, bases,
            bases.Select(choice => $"Preview over {choice.Name}").ToArray(), shownBase);
    }

    private static int IndexOfLayer(IReadOnlyList<RecipeLayer> layers, string directory)
    {
        for (var index = 0; index < layers.Count; index++)
            if (layers[index].ModDirectory.Equals(directory, StringComparison.OrdinalIgnoreCase))
                return index;
        return -1;
    }

    // Under the details panel's main button, for an installed mod.
    private void DrawRequirement(ModChoice mod)
    {
        if (RequirementOf(mod) is not { NeedsBase: true, Met: false } need)
            return;
        ImGui.Spacing();
        if (need.Bases.Length == 0)
        {
            DrawMissingBase(mod);
            return;
        }
        WrappedText(Warning, NeedNote);
        var labelWidth = ImGui.GetContentRegionAvail().X - 2f * ImGui.GetStyle().FramePadding.X;
        for (var index = 0; index < need.Bases.Length; index++)
        {
            ImGui.PushID(need.Bases[index].Directory);
            var label = FitText(need.Labels[index], labelWidth);
            if (SecondaryButton(label, ButtonHeight.Row))
                PreviewOver(mod, need.Bases[index]);
            if (label != need.Labels[index] && ImGui.IsItemHovered())
                ImGui.SetTooltip(need.Bases[index].Name);
            ImGui.PopID();
        }
    }

    private void DrawMissingBase(ModChoice mod)
    {
        if (preview.OriginalsOf(mod) is not [var original, ..])
        {
            WrappedText(Warning, NeedMissingNote);
            return;
        }
        WrappedText(Warning, NeedOnHeliosphereNote);
        // While it installs the button stays, working and disabled with the mark alone, so nothing under it moves.
        var installing = tryout is { Over: { } waiting } && waiting.Equals(mod.Directory, StringComparison.OrdinalIgnoreCase);
        ImGui.BeginDisabled(installing);
        if (SecondaryButton("Install it from Heliosphere", ButtonHeight.Row, working: installing ? new Working($"{TryoutStageText} it") : null))
            StartTryout(xmaSearch.OriginalEntry(original), null, mod.Directory);
        ImGui.EndDisabled();
    }

    // The base's gear goes on, since the recolor's own items (Penumbra's guess from its texture paths) can be another
    // item than the one the base reshapes.
    private bool PreviewOver(ModChoice recolor, ModChoice baseMod)
    {
        SelectMod(recolor);
        var gear = AppearancePlan.ChooseEquipment(PreviewableGear(AppearancePlan.GearSource(recolor, baseMod)), glamourer.IsSelected,
            keptGear.GetValueOrDefault(recolor.Directory));
        var options = BuildSelectedOptions();
        var status = string.Empty;
        var applied = RunPreview(() =>
        {
            foreach (var item in gear.Values)
            {
                if (glamourer.Preview(item))
                    continue;
                status = glamourer.Status;
                return false;
            }
            var applied = preview.PreviewOver(recolor, options, baseMod, brio.Actor);
            status = preview.Status;
            return applied;
        }, () => status);
        LoadModGear(recolor);
        return applied;
    }

    // The Gear row's items: the base's for a recolor with a base under it, else the mod's own. Loaded again when the
    // studio's layers change under a selected recolor (DrawModDetail), since its base can join or leave them.
    private void LoadModGear(ModChoice mod)
    {
        var gearOf = AppearancePlan.GearSource(mod, RequirementOf(mod).ShownBase);
        // A body mod has no Gear rows: its items are the smallclothes and Emperor's New pieces it reshapes, and putting
        // them on would take the look's clothing off, leaving nothing of the clothes to fit after a switch to another
        // body. The Body part already shows the bare body, and every other part shows the body under the outfit.
        modEquipment = mod.Companions.Length == 0 && !IsBodyMod(mod) ? PreviewableGear(gearOf) : [];
        selectedEquipment = AppearancePlan.ChooseEquipment(modEquipment, glamourer.IsSelected, keptGear.GetValueOrDefault(mod.Directory));
        gearLayers = preview.ActiveLayers;
    }

    private static bool IsBodyMod(ModChoice mod) => (mod.Categories & ModCategory.Body) != 0;

    // The items a mod's preview can put on (AppearancePlan.PreviewableEquipment), from Penumbra's list and the mod's files.
    private NativeItem[] PreviewableGear(ModChoice mod)
        => mod.EquipmentItemIds.Length == 0 ? []
            : AppearancePlan.PreviewableEquipment(glamourer.EquipmentFor(mod), preview.ReshapedBy(mod), preview.MaterialsOf(mod), glamourer.MaterialSet);

    // Recolors and their bases are found by the refresh's background pass, so a base installed and previewed in one click
    // (a tryout from the recolor's linked mods) goes on top before Sorcha knows it is a base. Once they are published,
    // the stack is applied again in their order, still as part of that click; it changes nothing when already in order.
    private void KeepRecolorsOverBases()
    {
        var found = preview.Requirements;
        if (ReferenceEquals(found, stackOrderedBy) || !isOpen || !brio.IsActive || RecipeBusy)
            return;
        stackOrderedBy = found;
        var layers = preview.ActiveLayers;
        if (layers.Count == 0 || preview.StudioOrder(layers).SequenceEqual(layers))
            return;
        if (!preview.ApplyLayers(layers, brio.Actor))
            SetAction(preview.Status, false);
    }

    // The hint a hidden layer's tooltip adds when that layer is a recolor.
    private string? NeedHint(string directory)
        => preview.Requirements.ContainsKey(directory) ? NeedLayerHint : null;
}
