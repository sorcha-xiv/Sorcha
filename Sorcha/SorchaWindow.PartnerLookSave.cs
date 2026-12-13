using Dalamud.Bindings.ImGui;
using Newtonsoft.Json;
using static Sorcha.StudioTheme;

namespace Sorcha;

// Saving a copied character, often a friend's, as a partner look (RecipeStore.SavePartnerLook), so the studio's partner
// can wear it while they are offline. Saved looks' Partners tab offers the player's target, copied when the studio opened
// (CopyTargetLook), as one button above its list until a look saved from it is in the list; no emote or pose is needed.
// The look gets its picture the first time the studio's partner wears it (SorchaWindow.LookPictures.cs).
internal sealed partial class SorchaWindow
{
    // Saves look in the background as a partner look; AdvanceRecipeIo hands the saved look to afterSave.
    private bool QueuePartnerLookSave(PartnerLook look, Action<AppearanceRecipe> afterSave)
    {
        if (RecipeBusy)
        {
            SetAction("Wait for the current save to finish.", false);
            return false;
        }
        var state = look.State.ToString(Formatting.None);
        var files = look.ToSaved();
        afterRecipeSave = afterSave;
        pendingRecipeSave = Task.Run(() => recipeStore.SavePartnerLook(look.Name, state, files));
        return true;
    }

    private void TargetLookSaved(AppearanceRecipe recipe)
    {
        studioTarget.SavedLookId = recipe.Id;
        Trace("partner.look.saved", true, $"A copied look was saved for the partner with {recipe.Partner!.Files.Count} files.");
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

    private void DrawSaveTargetLook()
    {
        if (targetLook is not { } target
            || studioTarget.SavedLookId is { } savedId && recipeStore.Recipes.Any(recipe => recipe.Id == savedId))
            return;
        if (SecondaryButton($"Save {target.Name} as a partner look", ButtonHeight.Row))
            QueuePartnerLookSave(target, TargetLookSaved);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Keeps your target's look for couple emotes and poses.\nWorks offline while their mod files stay on your PC.");
    }
}
