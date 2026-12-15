using Dalamud.Bindings.ImGui;
using Newtonsoft.Json;
using static Sorcha.StudioTheme;

namespace Sorcha;

// Saving a copied character, often a friend's, as a partner look (RecipeStore.SavePartnerLook), so the studio's partner
// can wear it while they are offline. Saved looks' Partners tab offers the player's target, copied when the studio opened
// (CopyTargetLook), as one button above its list while no partner look has its name; no emote or pose is needed. A look
// that has it is updated from the target instead, from its row's menu (RecipeStore.ReplacePartnerLook), so a newer copy
// replaces an older one rather than adding a second. The look gets its picture the first time the studio's partner wears
// it (SorchaWindow.LookPictures.cs). A target that shares its look also leaves its share in the saved look, and saving or
// updating gets the share's missing mods, so picking it later fills in what was installed since
// (SorchaWindow.SharedDownloads.cs, RequestSavedShare).
internal sealed partial class SorchaWindow
{
    // Saves look in the background as a partner look, with its character's share when it has one (SharedTarget.ToSaved);
    // AdvanceRecipeIo hands the saved look to afterSave.
    private bool QueuePartnerLookSave(PartnerLook look, SavedShare? share, Action<AppearanceRecipe> afterSave)
        => QueuePartnerLookWrite(look, afterSave, (state, files) => recipeStore.SavePartnerLook(look.Name, state, files, share));

    // replace: the saved partner look the copy replaces, keeping its id, name, picture and place in the list.
    private bool QueuePartnerLookUpdate(string replace, PartnerLook look, SavedShare? share, Action<AppearanceRecipe> afterSave)
        => QueuePartnerLookWrite(look, afterSave, (state, files) => recipeStore.ReplacePartnerLook(replace, state, files, share));

    private bool QueuePartnerLookWrite(PartnerLook look, Action<AppearanceRecipe> afterSave, Func<string, LookFiles, AppearanceRecipe> write)
    {
        if (RecipeBusy)
        {
            SetAction("Wait for the current save to finish.", false);
            return false;
        }
        var state = look.State.ToString(Formatting.None);
        var files = look.ToSaved();
        afterRecipeSave = afterSave;
        pendingRecipeSave = Task.Run(() => write(state, files));
        return true;
    }

    // The session's copy is now this saved look: downloads and dressing update it, and its row counts its mods from this
    // target (SorchaWindow.PartnerLookRows.cs), or from the share the look kept when the copy has none.
    private void TargetLookSaved(AppearanceRecipe recipe)
    {
        studioTarget.SavedLookId = recipe.Id;
        if (studioTarget.HasShare)
            savedTargets[recipe.Id] = studioTarget;
        else
            savedTargets.Remove(recipe.Id);
        Trace("partner.look.saved", true, $"A copied look was saved for the partner with {recipe.Partner!.Files.Count} files.");
    }

    // A partner look with the target's name, which its menu updates from the target, or null. Asked every frame, so the
    // name is cleaned the way a save names the look once per target.
    private AppearanceRecipe? PartnerLookNamed(string name)
    {
        if (!ReferenceEquals(name, partnerNameSource))
        {
            partnerNameSource = name;
            partnerName = RecipeStore.CleanName(name);
        }
        foreach (var recipe in recipeStore.Recipes)
            if (recipe.PartnerOnly && string.Equals(recipe.Name, partnerName, StringComparison.OrdinalIgnoreCase))
                return recipe;
        return null;
    }

    private string? partnerNameSource;
    private string partnerName = string.Empty;

    private void UpdateFromTarget(AppearanceRecipe recipe, PartnerLook target)
    {
        if (QueuePartnerLookUpdate(recipe.Id, target, studioTarget.ToSaved(), TargetLookSaved))
            RequestSharedMods();
    }

    // AdvanceSharedDressing waits for the original save, rename or deletion to finish before checking this id.
    private void RefreshSavedTarget(SharedTarget target, PartnerLook look)
    {
        if (target.SavedLookId is not { } id
            || recipeStore.Recipes.FirstOrDefault(recipe => recipe.Id == id) is not { PartnerOnly: true, Partner: { } saved }
            || look.HasSameFiles(saved.Files))
            return;

        afterRecipeSave = _ => Trace("partner.look.updated", true, $"The saved partner look now has {look.Files.Count} files.");
        pendingRecipeSave = Task.Run(() => recipeStore.RefreshPartnerLook(id, look.Files));
    }

    // The button stays, with the working mark, until its save is done and the look's row replaces it; other saved-look
    // work only disables it.
    private void DrawSaveTargetLook()
    {
        if (targetLook is not { } target || studioTarget.SavedLookId is not null || PartnerLookNamed(target.Name) is not null)
            return;
        ImGui.BeginDisabled(RecipeBusy);
        var clicked = SecondaryButton($"Save {target.Name} as a partner look", ButtonHeight.Row,
            working: RecipeSaveRuns(nameof(TargetLookSaved)) ? Saving : null);
        ImGui.EndDisabled();
        if (clicked && QueuePartnerLookSave(target, studioTarget.ToSaved(), TargetLookSaved))
            RequestSharedMods();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(studioTarget.HasShare ? "For couple emotes and poses, with their mods" : "For couple emotes and poses");
    }
}
