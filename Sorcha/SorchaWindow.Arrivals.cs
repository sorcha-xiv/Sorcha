namespace Sorcha;

// Mods that land in Penumbra while the studio is open (its importer, its folder watcher, another plugin): the
// catalog reloads at once, so the mod's card is listed under its part, and a tryout claims the mod it waits for.
// Sorcha does not preview any other arrival, because a mod can arrive for reasons the player did not just trigger, such
// as an update.
internal sealed partial class SorchaWindow
{
    // Runs every studio frame; costs one flag read unless Penumbra's library changed.
    private void AdvanceArrivals()
    {
        // Changes stay recorded until an actor is connected; StartActor then discards them with its own reload.
        if (!brio.IsActive || !preview.TakeLibraryChanges(out var arrived))
            return;

        SlowStep.Measure(log, "studio.library-refresh", () => preview.Refresh());
        FileLateTryouts();
        var mods = arrived.Select(FindInstalled).OfType<ModChoice>().ToArray();
        ClaimTryoutArrival(mods);
        if (mods.LastOrDefault() is { } newest)
            Trace("library.arrival", true, $"A mod installed during the session is listed under {ModCatalog.Label(newest.Categories)}.");
    }

    private ModChoice? FindInstalled(string directory)
        => preview.Mods.FirstOrDefault(mod => IsSelectedMod(mod.Directory, directory));
}
