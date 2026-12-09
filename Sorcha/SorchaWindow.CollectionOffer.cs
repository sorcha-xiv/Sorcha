using Dalamud.Bindings.ImGui;
using static Sorcha.StudioTheme;

namespace Sorcha;

// A look refused because the character shares its Penumbra collection with other players and NPCs: when one of the
// player's collections could be the character's own, the failure line gets one button that assigns it to Your
// Character and wears the look (PenumbraPreview.Collections.cs). The offer belongs to that failure line, so the next
// action (SetAction) clears it.
internal sealed partial class SorchaWindow
{
    private sealed record CollectionOffer(Guid CollectionId, string CollectionName, AppearanceRecipe Look, bool LeavesStudio);

    private CollectionOffer? collectionOffer;

    // Saved looks' Wear. Keep this look wears through KeepSavedLook, which leaves the studio once the look is worn.
    private void WearSavedLook(AppearanceRecipe recipe)
    {
        EndLookEdit();
        RunWearAction(() => wear.Wear(recipe));
        OfferCollection(recipe, leavesStudio: false);
        NoteWornLookPicture(recipe);
    }

    // After a failed wear's SetAction, which cleared any earlier offer.
    private void OfferCollection(AppearanceRecipe recipe, bool leavesStudio)
        => collectionOffer = wear.CollectionOffer is { } own ? new CollectionOffer(own.Id, own.Name, recipe, leavesStudio) : null;

    // Under the failure line (DrawInspector).
    private void DrawCollectionOffer()
    {
        if (collectionOffer is not { } offer)
            return;
        ImGui.Spacing();
        var label = FitText($"Use {offer.CollectionName} for your character", ImGui.GetContentRegionAvail().X - 2f * ImGui.GetStyle().FramePadding.X);
        if (PrimaryButton(label, ButtonHeight.Row))
            requestedAction = () => UseOfferedCollection(offer);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"Assigns {offer.CollectionName} to Your Character in Penumbra, then wears the look.\nOther players and NPCs keep the shared collection.");
    }

    private void UseOfferedCollection(CollectionOffer offer)
    {
        if (!preview.UseForYourCharacter(offer.CollectionId))
        {
            SetAction(preview.Status, false);
            return;
        }
        Trace("look.collection", true, "Assigned a collection to Your Character at the player's click.");
        // The studio's previews sit on the collection the actor used until now; Penumbra now draws the actor with the
        // new one, so the previews move there to stay on screen, and Exit then takes them off that collection.
        if (preview.IsActive && !preview.ApplyLayers(preview.ActiveLayers, brio.Actor))
        {
            SetAction(preview.Status, false);
            return;
        }
        if (offer.LeavesStudio)
            KeepSavedLook(offer.Look);
        else
            WearSavedLook(offer.Look);
    }
}
