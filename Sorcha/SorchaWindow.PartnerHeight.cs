using Dalamud.Bindings.ImGui;
using static Sorcha.StudioTheme;

namespace Sorcha;

// "Partner height" in an emote mod's details, under Partner looks like: the partner at the actor's height (the default)
// or at its own. Couple animations are authored on two characters of one height, so hands, faces and waists meet only
// when both stand as tall; a mod made for a height gap (XMA 108384's tall-short hug) wants the partner's own height.
// The scale is the actor's height over the partner's own, both measured by CharacterHeight once the partner dances in
// its final look (its race, gender and creator height set its skeleton), and Brio holds it on the partner's model
// (BrioPreview.ScalePartner). The pick lasts the session and changes the partner on stage without bringing a new one.
internal sealed partial class SorchaWindow
{
    private bool partnerOwnHeight;

    // The actor's height over the partner's at scale 1 (CastPartner.SameHeight), or 1 when either cannot be measured.
    // Called before the partner is first scaled: Brio's model scale shows on the model at once but on the render skeleton
    // a frame later, so a reading taken right after a scale change counts it twice (a 1.6 scale became 2.6). The render
    // skeleton's scale includes any model scale Brio set, hence the division.
    private void MeasurePartnerHeight(CastPartner partner)
        => partner.SameHeight = brio.Actor is { } actor
            && CharacterHeight.Read(actor.Address) is { } mine
            && CharacterHeight.Read(partner.Character.Address) is { Meters: > 0, ModelScale: > 0 } theirs
                ? mine.Meters / (theirs.Meters / theirs.ModelScale)
                : 1f;

    // The partner's model scale: the actor's height, or 1 for its own height; a pose partner's is the actor's height
    // times its placement's share of it (SorchaWindow.PosePlacement.cs).
    private float PartnerScale(CastPartner partner)
        => PosePartnerHeight(partner) is { } share ? partner.SameHeight * share
            : partnerOwnHeight ? 1f
            : partner.SameHeight;

    private void FitPartnerHeight(CastPartner partner) => brio.ScalePartner(partner.Character, PartnerScale(partner));

    private void DrawPartnerHeight()
    {
        ImGui.Spacing();
        WrappedText(Muted, "Partner height");
        static string Label(bool own) => own ? "Their own height" : "Same as you";
        bool? picked = null;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##SorchaPartnerHeight", Label(partnerOwnHeight)))
        {
            CloseOnEscape();
            foreach (var own in (ReadOnlySpan<bool>)[false, true])
                if (ImGui.Selectable(Label(own), own == partnerOwnHeight) && own != partnerOwnHeight)
                    picked = own;
            ImGui.EndCombo();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Couple animations expect one height.\nPick Their own height for height-gap mods.");
        if (picked is not { } pick)
            return;
        partnerOwnHeight = pick;
        if (FirstPartner is { Stage: PartnerStage.Dancing } partner)
            FitPartnerHeight(partner);
    }
}
