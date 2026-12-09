using Dalamud.Interface;
using static Sorcha.StudioTheme;

namespace Sorcha;

// A part judged on the body (Body > Shape, Body > Skin, Tattoos, Piercings and Character > Body,
// AppearanceCategory.ShowsBareBody) shows the body without its chest, hand, leg and foot gear, the way the game's
// character creator shows body features, so clothes do not hide what is tried. It changes the view only: the look
// keeps its outfit (GlamourerPreview.Bare.cs), so Keep this look and Reset are unaffected, and leaving the part or the
// studio puts the outfit back. Tattoos built while it shows also find every skin texture the bare body loads. The shirt
// icon in the part's header shows the outfit again, remembered across sessions (StudioSettings).
internal sealed partial class SorchaWindow
{
    private readonly StudioSettings settings;
    // The last wish AdvanceBareBody acted on, and whether Glamourer refused it: a refusal is not retried every frame,
    // only once the wish changes (another part, the shirt icon) or the studio opens again.
    private bool? bareBodyWish;
    private bool bareBodyFailed;

    private bool WantsBareBody
        => selectedSection != LooksSection && CurrentCategory.ShowsBareBody && !settings.ShowOutfitOnBareParts;

    private void ResetBareBody()
    {
        bareBodyWish = null;
        bareBodyFailed = false;
    }

    // Called every frame from Update. Reset and a failed preview's rollback put the outfit back with the rest of the
    // look; the next frame hides it again while the part still wants it.
    private void AdvanceBareBody()
    {
        if (!brio.IsActive || !glamourer.IsReady || !glamourer.CanBare)
            return;
        var wish = WantsBareBody;
        if (wish != bareBodyWish)
        {
            bareBodyWish = wish;
            bareBodyFailed = false;
        }
        if (bareBodyFailed || wish == glamourer.IsBare)
            return;
        if (glamourer.SetBare(wish))
        {
            preview.InvalidateVisibleFiles();
            NoteActorChanged();
            Trace("studio.outfit", true, wish ? "Outfit hidden to show the body." : "Outfit shown again.");
            return;
        }
        bareBodyFailed = true;
        SetAction(glamourer.Status, false);
        Trace("studio.outfit", false, glamourer.Status);
    }

    // The header icon on a part that shows the body bare; gold while the outfit is shown.
    private void DrawOutfitToggle()
    {
        var shown = settings.ShowOutfitOnBareParts;
        var tooltip = shown
            ? "Hide your outfit\n\nShows your body without clothes, so its shape, skin, tattoos and piercings are easier to see.\nOnly the view changes: a look you keep keeps your clothes."
            : "Show your outfit\n\nYour clothes are hidden here so your body's shape, skin, tattoos and piercings are easier to see.\nOnly the view changes: a look you keep keeps your clothes.";
        if (IconButton(FontAwesomeIcon.Tshirt, tooltip, shown ? AccentGoldBright : null))
            settings.ShowOutfitOnBareParts = !shown;
    }
}
