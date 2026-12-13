using System.Globalization;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using static Sorcha.StudioTheme;

namespace Sorcha;

// The cast row in a pose card's details while the actor holds one of its poses: who is on stage, as chips, and who the
// details' controls act on. "You", then each partner by its number (the order they came in). Picking one makes the pose
// rows give their pose to it and the Partner options fold show its look and placement; with You picked, the fold shows
// the look the next partner comes in. After the chips: add a partner in that look; add everyone, for a pack of more than
// two poses: a partner for each of its other poses, up to BrioPreview.MaxPartners, first in the player's saved partner
// looks no partner wears yet, then in the next partner's look; and at the row's end, remove the picked partner. One row
// serves any group, so a couple takes no more room than the Add partner button it replaced.
internal sealed partial class SorchaWindow
{
    private static readonly string[] CastNumbers = [.. Enumerable.Range(1, BrioPreview.MaxPartners).Select(number => number.ToString(CultureInfo.InvariantCulture))];
    private static readonly string[] CastChipIds = [.. CastNumbers.Select(number => $"{number}##SorchaCast")];
    // Icon tooltips are also their ids, so they are built once.
    private static readonly string AddPartnerTip = $"Add a partner\nIn the look under Partner options, up to {BrioPreview.MaxPartners}";
    private static readonly string AddEveryoneTip = $"Add everyone\nA partner for each of the pack's other poses, up to {BrioPreview.MaxPartners}";
    private const string RemovePartnerTip = "Remove this partner";

    // The cast row's pick: -1 for the actor, else a partner's place in cast.
    private int selectedCast = -1;

    private CastPartner? SelectedPartner => selectedCast >= 0 && selectedCast < cast.Count ? cast[selectedCast] : null;

    // castHere: the partners on stage are this card's.
    private void DrawPoseCast(string key, PosePack pack, bool castHere)
    {
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var count = castHere ? cast.Count : 0;
        if (CastChip("You##SorchaCast", "You", selectedCast < 0 || !castHere))
            selectedCast = -1;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("You\nThe pose rows pose your character");
        for (var index = 0; index < count; index++)
        {
            ImGui.SameLine(0, spacing);
            var partner = cast[index];
            if (CastChip(CastChipIds[index], CastNumbers[index], selectedCast == index))
                selectedCast = index;
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"Partner {index + 1}: {PartnerLookLabel(partner.LookChoice, partner.SavedLookId)}"
                    + (partner.Stage == PartnerStage.Dancing ? string.Empty : "\nOn the way") + "\nThe pose rows pose this partner");
        }

        ImGui.SameLine(0, spacing);
        ImGui.BeginDisabled(!brio.CanSpawnPartner || count >= BrioPreview.MaxPartners);
        if (IconButton(FontAwesomeIcon.UserPlus, AddPartnerTip) && AddPosePartner(key) is { } added)
            selectedCast = cast.IndexOf(added);
        ImGui.EndDisabled();
        if (pack.Poses.Count > 2 && count < Math.Min(pack.Poses.Count - 1, BrioPreview.MaxPartners))
        {
            ImGui.SameLine(0, spacing);
            ImGui.BeginDisabled(!brio.CanSpawnPartner);
            if (IconButton(FontAwesomeIcon.Users, AddEveryoneTip))
                AddEveryone(key, pack);
            ImGui.EndDisabled();
        }

        if (!castHere || SelectedPartner is not { } selected)
            return;
        ImGui.SameLine(0, spacing);
        var room = ImGui.GetContentRegionAvail().X - HeightOf(ButtonHeight.Row);
        if (room > 0f)
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + room);
        if (IconButton(FontAwesomeIcon.UserMinus, RemovePartnerTip))
            RemoveCastPartner(selected);
    }

    // A chip: its label centered, as wide as the row is high unless the label needs more.
    private static bool CastChip(string id, string label, bool selected)
    {
        var height = HeightOf(ButtonHeight.Row);
        var width = MathF.Max(height, ImGui.CalcTextSize(label).X + 2f * ImGui.GetStyle().FramePadding.X);
        return NavigationButton(id, width, ButtonHeight.Row, selected, new Vector2(0.5f, 0.5f));
    }

    // Partners until each of the pack's poses but the actor's has a character, at most BrioPreview.MaxPartners: first in
    // the player's saved partner looks that no partner on stage wears, then in the next partner's look. Each takes the
    // file its name suits among those no one holds once it is drawn (PosePartnerNow).
    private void AddEveryone(string key, PosePack pack)
    {
        if (!ActorHoldsPose(key))
        {
            SetAction("Pose your character before adding partners.", false);
            return;
        }
        if (partnerPose != key)
            RemovePartners();
        var wanted = Math.Min(pack.Poses.Count - 1, BrioPreview.MaxPartners);
        var worn = cast.Where(partner => partner.LookChoice == PartnerLookChoice.Saved).Select(partner => partner.SavedLookId).ToHashSet();
        var looks = new Queue<string>(recipeStore.Recipes.Where(recipe => recipe is { PartnerOnly: true, Partner: not null } && !worn.Contains(recipe.Id))
            .Select(recipe => recipe.Id));
        while (cast.Count < wanted)
        {
            var (choice, savedLookId) = looks.TryDequeue(out var look) ? (PartnerLookChoice.Saved, look) : (partnerLookChoice, partnerSavedLookId);
            if (BringPosePartner(key, choice, savedLookId, cast.Count) is null)
                break;
        }
    }
}
