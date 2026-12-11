using Dalamud.Interface;
using static Sorcha.AppearanceNavigation;
using static Sorcha.StudioTheme;

namespace Sorcha;

// A part judged on the body (Body, Tattoos, Piercings and Character > Body,
// AppearanceCategory.ShowsBareBody) shows the body without its chest, hand, leg and foot gear by default, the way the
// game's character creator shows body features, so clothes do not hide what is tried; every other part shows the
// outfit. It changes the view only: the look keeps its outfit (GlamourerPreview.Bare.cs), so Keep this look and Undo every change
// are unaffected, and leaving the studio puts the outfit back. Tattoos built while it shows also find every skin texture
// the bare body loads. The shirt icon in the inspector's header shows whether the outfit is on there, and a click flips
// that part (or Saved looks, which counts as one) away from its default, remembered per part across sessions
// (StudioSettings).
internal sealed partial class SorchaWindow
{
    private readonly StudioSettings settings;
    // The last wish AdvanceBareBody acted on, and whether Glamourer refused it: a refusal is not retried every frame,
    // only once the wish changes (another part, the shirt icon) or the studio opens again.
    private bool? bareBodyWish;
    private bool bareBodyFailed;

    // Each part's name in studio-settings.json, built once so the per-frame check allocates nothing. Character > Body and
    // the Body mod section are separate parts.
    private static readonly string[][] OutfitParts = AppearanceSections
        .Select(section => section.Children.Select(category => $"{section.Name}/{category.Name}").ToArray())
        .ToArray();
    // Saved looks' name there; it has no "/", so no part can share it. It shows the outfit by default.
    private const string LooksOutfitPart = "Saved looks";

    private string OutfitPart
        => selectedSection == LooksSection ? LooksOutfitPart : OutfitParts[selectedSection][selectedCategory];

    // A keep waiting to save shows the outfit, then hides it, so the files of the look's gear and of the body under it are
    // both loaded when they are recorded (QueueKeepLook).
    private bool WantsBareBody
        => pendingKeep is { } keep ? keep.Clothed is not null
            : (selectedSection != LooksSection && CurrentCategory.ShowsBareBody) != settings.IsOutfitFlipped(OutfitPart);

    private void ResetBareBody()
    {
        bareBodyWish = null;
        bareBodyFailed = false;
    }

    // Called every frame from Update. Undo every change and a failed preview's rollback put the outfit back with the rest of the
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

    // The header icon on every page; gold while the outfit is on.
    private void DrawOutfitToggle()
    {
        var shown = !WantsBareBody;
        var tooltip = shown
            ? "Hide your clothes here\n\nShows your body without its top, gloves, pants and shoes while this part is open.\nEach part remembers its own choice, and only the view changes: a look you keep keeps your clothes."
            : "Show your clothes here\n\nYour top, gloves, pants and shoes are hidden while this part is open, so your body is easier to see.\nEach part remembers its own choice, and only the view changes: a look you keep keeps your clothes.";
        if (IconButton(FontAwesomeIcon.Tshirt, tooltip, shown ? AccentGoldBright : null))
            settings.FlipOutfit(OutfitPart);
    }
}
