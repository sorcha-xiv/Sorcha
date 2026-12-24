namespace Sorcha;

// A fit an older Proteus made is made again. Proteus raises its refit API's minor with every change to the models a
// refit makes, and each fit records the version that made it as its mod version (BodyFit.Stamp), so a fit made before a
// Proteus fix does not keep its old shape just because its name matches. Only a fit Sorcha may delete is renewed (a
// tryout still in "Sorcha tryouts", TryoutRemovalBlocker); one the player moved out is kept as it is. Shown over its
// original, it comes off when the card would start a fit (WaitToFit), so the actor draws the original's models for the
// refit; the finished refit then deletes it through Penumbra and installs the new fit under the same name, so its folder,
// and the saved looks that hold it, stay the same. A worn look then has nothing to save, and the player is redrawn when
// the studio's preview ends so the character shows the new fit.
// A fit made from another variant than the original's options now show (BodyFit.IsFrom) comes off the same way, but stays
// installed: the new one has its own name.
internal sealed partial class SorchaWindow
{
    // Each fit's mod version by mod directory, read from its meta.json once; forgotten when the fit is deleted.
    private readonly Dictionary<string, string> fitStamps = new(StringComparer.OrdinalIgnoreCase);
    // Whether each fit shows more skin than its original (FitReport.ShowsMoreSkin), read and forgotten the same way.
    private readonly Dictionary<string, bool> fitsShowingSkin = new(StringComparer.OrdinalIgnoreCase);

    private bool IsOutdatedFit(ModChoice fit)
    {
        if (proteusRefit.Version() is not { } current || TryoutRemovalBlocker(fit) is not null)
            return false;
        if (!fitStamps.TryGetValue(fit.Directory, out var stamp))
        {
            if (preview.FolderOf(fit.Directory) is not { } folder)
                return false;
            stamp = fitStamps[fit.Directory] = SlowStep.Measure(log, "studio.fit-stamp", () => BodyFit.Version(folder));
        }
        // A skin fit is no refit, so no Proteus makes it outdated (SkinFit.Stamp).
        return stamp != SkinFit.Stamp && BodyFit.MadeByOlderProteus(stamp, current);
    }

    private bool FitShowsSkin(string directory)
    {
        if (!fitsShowingSkin.TryGetValue(directory, out var shows) && preview.FolderOf(directory) is { } folder)
            shows = fitsShowingSkin[directory] = SlowStep.Measure(log, "studio.fit-notes", () => FitReport.ShowsMoreSkin(FitReport.ReadNotes(folder)));
        return shows;
    }

    // The names of the source's installed fits an older Proteus made, which a fit replaces rather than reuses.
    private HashSet<string> OutdatedFitNames(ModChoice source)
        => preview.Mods.Where(mod => BodyFit.FittedTo(mod.Name, source.Name) is not null && IsOutdatedFit(mod))
            .Select(mod => mod.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);

    // From Update, when the card would start a fit: the outdated fit comes off the original, whose models then show, and
    // the card starts the fit again once they do.
    private void TakeOffOutdatedFit(RecipeLayer fit)
    {
        Trace("fit.outdated", true, "The fit shown was made by an older Proteus or from another variant, so it is made again.");
        RemoveMod(fit.ModDirectory);
    }

    // Deletes the outdated fit a finished refit replaces; false when it may no longer be deleted or Penumbra refused.
    private bool DeleteOutdatedFit(ModChoice fit)
    {
        if (TryoutRemovalBlocker(fit) is not null || IsPreviewed(fit) && !RemoveMod(fit.Directory) || !preview.RemoveFromLibrary(fit))
            return false;
        fitStamps.Remove(fit.Directory);
        fitsShowingSkin.Remove(fit.Directory);
        preview.OweRedrawForReplacedMod(fit.Directory);
        // Penumbra raised its deletion during the call: the ledger forgets the directory now, before the new fit arrives
        // under it and is recorded.
        AdvanceTryoutLedger();
        Trace("fit.replace", true, "The fit an older Proteus made was deleted for the new one.");
        return true;
    }
}
