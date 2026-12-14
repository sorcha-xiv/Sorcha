namespace Sorcha;

// /sorcha test fit: a survey, not a whole fit, of what Fit to my body (SorchaWindow.BodyFit.cs) depends on: whether
// Proteus offers its refit IPC in the version Sorcha calls, and how many chest sizes it lists for the player's model race
// in each installed body mod. It changes nothing; it fails when Proteus offers no refit or lists no body's sizes.
internal sealed partial class SorchaWindow
{
    public void StartFitTest()
    {
        var version = proteusRefit.Version();
        Trace("test.fit.api", version is { Major: 1 }, version is { } offered ? $"Proteus offers refit API {offered.Major}.{offered.Minor}." : "Proteus offers no refit IPC.");
        if (version is not { Major: 1 } || objectTable.LocalPlayer is not { } player || BrioPreview.RaceSexId(player) is not { } raceSex)
        {
            FinishFitTest(false, version is not { Major: 1 } ? "Load a Proteus build with the refit IPC (API 1)." : "No character is logged in.");
            return;
        }
        if (!preview.Refresh())
        {
            FinishFitTest(false, "Penumbra's mod list could not be read.");
            return;
        }
        var race = raceSex.ToString("D4", System.Globalization.CultureInfo.InvariantCulture);
        var listed = 0;
        foreach (var body in preview.Mods.Where(mod => (mod.Categories & ModCategory.Body) != 0).Select(mod => (Mod: mod, Body: BodyMods.OfTitle(mod.Name))))
        {
            if (body.Body is null || preview.FolderOf(body.Mod.Directory) is not { } folder)
                continue;
            var sizes = proteusRefit.Sizes(folder, "_top", race);
            listed += sizes.Length > 0 ? 1 : 0;
            Trace("test.fit.body", true, $"{body.Body.Label}: {sizes.Length} chest size(s) for model c{race}.");
        }
        FinishFitTest(listed > 0, $"Proteus lists chest sizes for {listed} installed body mod(s).");
    }

    private void FinishFitTest(bool passed, string detail)
    {
        Trace("test.fit.finish", passed, detail);
        chatGui.Print($"[Sorcha fit] {(passed ? "PASS" : "FAIL")} - {detail} See dalamud.log for the sanitized trace.");
    }
}
