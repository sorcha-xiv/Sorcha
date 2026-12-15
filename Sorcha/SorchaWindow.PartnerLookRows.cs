using Dalamud.Bindings.ImGui;

namespace Sorcha;

// A saved partner look's shared mods on its Saved looks row (SorchaWindow.SavedLooks.cs). While they download, or wait
// for another look's, a line under its name says so (SorchaWindow.SharedProgress.cs), with a bar while they download; the
// name stays centered in the row and the line hangs below it. Most shares miss a few mods, so a
// missing one is no warning on the row: its menu's Get missing mods lists them in its tooltip, each named with why when
// this session tried it (SharedTarget.Missing), and gets them again while any can still be downloaded or searched. The
// menu also takes a newer copy of the same character from the player's target (Update from), so there is no download
// button above the list.
internal sealed partial class SorchaWindow
{
    // The session's shared target for each saved partner look: the target copy it was saved or updated from, the last
    // one RequestSavedShare queued, or one planned from its kept share alone. Rows count from it, so they keep the
    // packages a download recognized under another name and why the others failed.
    private readonly Dictionary<string, SharedTarget> savedTargets = new(StringComparer.Ordinal);

    private SharedTarget? SavedTargetOf(AppearanceRecipe recipe)
    {
        if (savedTargets.TryGetValue(recipe.Id, out var target))
            return target;
        if (recipe is not { PartnerOnly: true, Share: { } share })
            return null;
        target = new SharedTarget(null, share.Look);
        savedTargets[recipe.Id] = target;
        return target;
    }

    private static readonly SharedLine WaitingLine = new("Waiting to get mods", null, null);

    // The line under a partner look's name while its mods download or wait for another look's, or null.
    private SharedLine? SharedRowLine(AppearanceRecipe recipe)
        => sharedDownload is { } download && download.Target.MatchesSaved(recipe.Id) ? SharedLineOf(download)
            : SharedQueued(recipe.Id, download: true) ? WaitingLine
            : null;

    // A partner look's menu items between Rename and Delete.
    private void DrawSharedLookMenuItems(AppearanceRecipe recipe)
    {
        // The look saved from this session's copy already is that copy.
        if (targetLook is { } target && !studioTarget.MatchesSaved(recipe.Id) && PartnerLookNamed(target.Name)?.Id == recipe.Id)
        {
            ImGui.BeginDisabled(!CanEdit);
            if (ImGui.Selectable($"Update from {target.Name}"))
                UpdateFromTarget(recipe, target);
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Replaces this look with their current one");
        }
        // Not while its mods download or wait to, which the row shows instead (SharedRowLine), or while Penumbra's page
        // links are still read, which can still match some.
        if (preview.ReadingModFiles || SharedQueued(recipe.Id, download: true)
            || SavedTargetOf(recipe) is not { } shared || shared.PlanFor(preview.Mods) is not { } plan
            || shared.Missing(preview.Mods) is not { Length: > 0 } missing)
            return;
        // Shown while any mod is missing, so its tooltip can list them; it runs while any can be downloaded or searched.
        ImGui.BeginDisabled(!CanEdit || plan.Downloads.Length == 0);
        // ### keeps one id while the count changes.
        if (ImGui.Selectable($"Get missing mods ({plan.Installed}/{plan.Steps.Length})###GetMissingMods"))
            RequestSavedShare(recipe.Id, download: true);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(missing);
    }

    // A deleted look's row state goes with it, and the target it was saved from can be saved again.
    private void ForgetSharedLook(string id)
    {
        savedTargets.Remove(id);
        if (studioTarget.MatchesSaved(id))
            studioTarget.SavedLookId = null;
    }
}
