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
            ImGui.SetTooltip("Keeps your target's look for couple emotes and poses.\nWorks offline while their mod files stay on your PC.");
    }
}
