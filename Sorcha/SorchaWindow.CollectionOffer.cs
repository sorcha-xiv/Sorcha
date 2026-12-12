using Dalamud.Bindings.ImGui;
using static Sorcha.StudioTheme;

namespace Sorcha;

// A look refused because the character shares its Penumbra collection with other players and NPCs gets one button
// under the failure line (PenumbraPreview.Collections.cs): when one of the player's collections could be the
// character's own, it assigns that collection to Your Character and wears the look; otherwise it opens Penumbra on its
// Collections tab, where the steps in the failure line are done. The offer belongs to that failure line, so the next
// action (SetAction) clears it.
internal sealed partial class SorchaWindow
{
    private sealed record CollectionOffer((Guid Id, string Name)? Collection, AppearanceRecipe Look, bool LeavesStudio);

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
        => collectionOffer = wear.SharedCollectionRefusal is { } refusal ? new CollectionOffer(refusal.Offer, recipe, leavesStudio) : null;

    // Under the failure line (DrawInspector).
    private void DrawCollectionOffer()
    {
        if (collectionOffer is not { } offer)
            return;
        ImGui.Spacing();
        var width = ImGui.GetContentRegionAvail().X - 2f * ImGui.GetStyle().FramePadding.X;
        if (offer.Collection is not { } own)
        {
            if (PrimaryButton(FitText("Open Penumbra's Collections tab", width), ButtonHeight.Row))
                requestedAction = OpenPenumbraCollections;
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Opens Penumbra where your character can get its own collection.\nWear the look again once it has one.");
            return;
        }
        if (PrimaryButton(FitText($"Use {own.Name} for your character", width), ButtonHeight.Row))
            requestedAction = () => UseOfferedCollection(own.Id, offer);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"Sets {own.Name} for Your Character in Penumbra, then wears the look.\nOthers keep the shared collection.");
    }

    // Keeps the failure line and its steps on screen, since the player follows them in Penumbra's window.
    private void OpenPenumbraCollections()
    {
        if (preview.OpenCollectionsTab())
            Trace("look.collection-tab", true, "Opened Penumbra's Collections tab at the player's click.");
        else
            SetAction(preview.Status, false);
    }

    private void UseOfferedCollection(Guid collectionId, CollectionOffer offer)
    {
        if (!preview.UseForYourCharacter(collectionId))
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
