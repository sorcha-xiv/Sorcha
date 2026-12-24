using Dalamud.Bindings.ImGui;
using Glamourer.Api.Enums;
using static Sorcha.StudioTheme;

namespace Sorcha;

// Under a previewed mod: why it doesn't show on the character (PreviewCheck), and the button that fixes it when one
// can: a worn piece that hides it (GearCover) comes off and hidden headgear shows, both undone when the mod is taken off.
// Without it, a mod made as an accessory can be hidden entirely under a worn chest piece with nothing saying why.
// /sorcha test clothes reads the same PreviewProblemOf and presses the same fix.
internal sealed partial class SorchaWindow
{
    private (string Directory, object? Files, ulong Head, ulong Chest, ulong Hands, ulong Legs, int Slots, bool? Hat, bool Pierced, PreviewProblem? Problem)? previewProblem;

    private void DrawPreviewProblem(ModChoice mod)
    {
        // DrawRequirement already says what a mod needing another mod lacks.
        if (PreviewProblemOf(mod) is not { } problem || problem.Kind == PreviewProblemKind.NeedsOtherMod)
            return;
        ImGui.Spacing();
        WrappedText(Warning, problem.Text);
        if (FixLabel(problem) is not { } label)
            return;
        ImGui.BeginDisabled(!CanEdit);
        if (SecondaryButton($"{label}##PreviewProblem", ButtonHeight.Row))
            FixPreviewProblem(mod, problem);
        ImGui.EndDisabled();
    }

    private static string? FixLabel(PreviewProblem problem)
        => problem.Kind switch
        {
            PreviewProblemKind.Covered => $"Take off the {problem.TakeOffName}",
            PreviewProblemKind.HeadgearHidden => "Show headgear",
            _ => null,
        };

    // The button's action; false when the problem has none or it failed (actionStatus says why).
    private bool FixPreviewProblem(ModChoice mod, PreviewProblem problem)
    {
        switch (problem.Kind)
        {
            case PreviewProblemKind.Covered when problem.TakeOff is { Count: > 0 } slots:
                return TakeOffForMod(mod, slots, slots.Count == 1
                    ? $"The {problem.TakeOffName} is off. Taking this mod off puts it back."
                    : $"The {problem.TakeOffName} are off. Taking this mod off puts them back.");
            case PreviewProblemKind.HeadgearHidden:
                var status = string.Empty;
                var shown = RunPreview(() =>
                {
                    var done = glamourer.SetHeadgearShown(true);
                    status = done ? "Headgear shown. Taking this mod off hides it again." : glamourer.Status;
                    return done;
                }, () => status);
                if (shown)
                    RememberHeadgearShown(mod);
                return shown;
            default:
                return false;
        }
    }

    // Null unless the mod is previewed, its files are measured and something keeps it from showing in full. Read again
    // only when the measurement, the worn chest or pants, or the previewed gear changes.
    private PreviewProblem? PreviewProblemOf(ModChoice mod)
    {
        if (!IsPreviewed(mod) || preview.VisibleFiles is not { } visible || !visible.TryGetValue(mod.Directory, out var files))
            return null;
        if (mod.Companions.Length > 0)
            files = preview.CompanionFiles?.GetValueOrDefault(mod.Directory) ?? 0;
        var head = glamourer.WornItem(ApiEquipSlot.Head);
        var chest = glamourer.WornItem(ApiEquipSlot.Body);
        var hands = glamourer.WornItem(ApiEquipSlot.Hands);
        var legs = glamourer.WornItem(ApiEquipSlot.Legs);
        var hat = glamourer.HeadgearShown;
        var pierced = coveredPieces.HidesPiecesOf(preview.FolderOf(mod.Directory));
        if (previewProblem is { } cached && cached.Directory == mod.Directory && ReferenceEquals(cached.Files, visible)
            && cached.Head == (head?.Id ?? 0) && cached.Chest == (chest?.Id ?? 0) && cached.Hands == (hands?.Id ?? 0)
            && cached.Legs == (legs?.Id ?? 0) && cached.Slots == selectedEquipment.Count && cached.Hat == hat && cached.Pierced == pierced)
            return cached.Problem;

        // A hidden hat covers nothing.
        var covers = new Dictionary<ApiEquipSlot, (string Name, ulong Flags)>();
        foreach (var (slot, piece) in new[] { (ApiEquipSlot.Head, hat == false ? null : head), (ApiEquipSlot.Body, chest),
            (ApiEquipSlot.Hands, hands), (ApiEquipSlot.Legs, legs) })
            if (piece is { ModelFolder: ['e', .. var digits] } && int.TryParse(digits, out var set) && set > 0
                && preview.CoverFlags(slot, set) is { } flags)
                covers[slot] = (piece.Name, flags);
        var layers = preview.ActiveLayers;
        var index = layers.ToList().FindIndex(layer => layer.ModDirectory.Equals(mod.Directory, StringComparison.OrdinalIgnoreCase));
        var higher = AppearancePlan.Conflicts(layers, preview.Mods).Where(conflict => conflict.Loser == index)
            .Select(conflict => layers[conflict.Winner].ModName).ToArray();
        var requirement = RequirementOf(mod);
        var gear = selectedEquipment.ToDictionary(pair => pair.Key, pair => pair.Value.ModelFolder);
        var problem = PreviewCheck.Of(new PreviewFacts(files, requirement is { NeedsBase: true, Met: false }, gear,
            covers, hat == false, glamourer.IsMale, glamourer.Race, preview.GearModelsOf(mod), preview.ChangesGearMaterials(mod),
            preview.ChangesOnlyTextures(mod), preview.MeasuredGamePaths, higher, Companion: mod.Companions.Length > 0,
            Emote: (mod.Categories & ModCategory.Emotes) != 0, PiercingCovered: pierced));
        previewProblem = (mod.Directory, visible, head?.Id ?? 0, chest?.Id ?? 0, hands?.Id ?? 0, legs?.Id ?? 0, selectedEquipment.Count, hat, pierced, problem);
        return problem;
    }
}
