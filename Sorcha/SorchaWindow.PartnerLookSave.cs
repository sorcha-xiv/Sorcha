using Dalamud.Bindings.ImGui;
using Newtonsoft.Json;
using static Sorcha.StudioTheme;

namespace Sorcha;

// Saving a copied character, often a friend's, as a partner look (RecipeStore.SavePartnerLook), so the studio's partner
// can wear it while they are offline. The Saved looks page offers the player's target, copied when the studio opened
// (CopyTargetLook), as one button above the list until a look saved from it is in the list; no emote or pose is needed.
internal sealed partial class SorchaWindow
{
    // The partner look saved from targetLook this session; the button comes back once that look is deleted.
    private string? targetSavedLookId;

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

    private void DrawSaveTargetLook()
    {
        if (targetLook is not { } target
            || targetSavedLookId is { } savedId && recipeStore.Recipes.Any(recipe => recipe.Id == savedId))
            return;
        if (SecondaryButton($"Save {target.Name} as a partner look", ButtonHeight.Row))
            QueuePartnerLookSave(target, recipe =>
            {
                targetSavedLookId = recipe.Id;
                Trace("partner.look.saved", true, $"A copied look was saved for the partner with {target.Files.Count} files.");
            });
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Your target when the studio opened, with their mods, for a couple emote or pose while they are offline.\nIt keeps the paths to their files, so it lasts as long as those files stay on your PC.");
    }
}
