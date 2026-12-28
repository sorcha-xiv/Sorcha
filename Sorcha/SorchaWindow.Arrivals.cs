namespace Sorcha;

// Mods that land in Penumbra during a studio session or a shared download (importer, folder watcher, another plugin): the
// catalog reloads at once, so the mod's card is listed under its part, and a tryout or a body fit claims the mod it waits
// for.
// Sorcha does not preview any other arrival, because a mod can arrive for reasons the player did not just trigger, such
// as an update.
internal sealed partial class SorchaWindow
{
    private void AdvanceDownloads()
    {
        AdvanceTryout();
        // Before the source body: the mod waits for its base to look right, while a fit can still follow.
        AdvanceNeeded();
        AdvanceBodyFit();
        AdvanceBodyFitSource();
        AdvanceArrivals();
        AdvanceSharedDownload();
        AdvanceSharedDressing();
    }

    // An install can land without a GPose actor or exactly as one connects. Opening still forces a full reload
    // but must pass arrivals through the same matching step as a regular library change.
    private void AdvanceArrivals(bool opening = false)
    {
        if (!opening && !brio.IsActive && !SharedDownloadBusy)
            return;
        if (!preview.TakeLibraryChanges(out var arrived) && !opening)
            return;

        SlowStep.Measure(log, opening ? "open.penumbra-refresh" : "studio.library-refresh", () => preview.Refresh());
        FileLateTryouts();
        // Opening reads the saved looks' missing mods itself (SorchaWindow.cs).
        if (!opening && isOpen && preview.IsReady)
            SlowStep.Measure(log, "studio.recipe-health", RefreshRecipeHealth);
        if (arrived.Count == 0)
            return;
        // The open mod was installed again under its folder, perhaps with other options.
        if (arrived.Any(directory => IsSelectedMod(selectedModDirectory, directory)) && FindInstalled(selectedModDirectory) is { } reinstalled)
        {
            ClearSelectedMod();
            SelectMod(reinstalled);
        }
        var mods = arrived.Select(FindInstalled).OfType<ModChoice>().ToArray();
        ClaimTryoutArrival(mods);
        ClaimBodyFitArrival(mods);
        if (mods.LastOrDefault() is { } newest)
            Trace("library.arrival", true, $"An installed mod is listed under {ModCatalog.Label(newest.Categories)}.");
    }

    private ModChoice? FindInstalled(string directory)
        => preview.Mods.FirstOrDefault(mod => IsSelectedMod(mod.Directory, directory));
}
