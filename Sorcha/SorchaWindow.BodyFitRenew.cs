namespace Sorcha;

// A fit an older Proteus made is made again. Proteus raises its refit API's minor with every change to the models a
// refit makes, and each fit records the version that made it as its mod version (BodyFit.Stamp), so a fit made before a
// Proteus fix does not keep its old shape just because its name matches. Only a fit Sorcha may delete is renewed (a
// tryout still in "Sorcha tryouts", TryoutRemovalBlocker); one the player moved out is kept as it is. Shown over its
// original, it comes off when the card would start a fit (WaitToFit), so the actor draws the original's models for the
// refit; the finished refit then deletes it through Penumbra and installs the new fit under the same name, so its folder,
// and the saved looks that hold it, stay the same. A worn look then has nothing to save, and the player is redrawn when
// the studio's preview ends so the character shows the new fit.
// A fit made from another variant than the original's options now show (BodyFit.IsFrom), or onto another body mod or size
// than the character's now (BodyFit.IsOnto, HasBodySizeChanged), comes off the same way, but stays installed: the new one has
// its own name.
internal sealed partial class SorchaWindow
{
    // Each fit's mod version by mod directory, read from its meta.json once; forgotten when the mod is deleted or
    // moved (AdvanceTryoutLedger).
    private readonly Dictionary<string, string> fitStamps = new(StringComparer.OrdinalIgnoreCase);
    // Whether each fit shows more skin than its original (FitNotes.ShowsMoreSkin), read and forgotten the same way.
    private readonly Dictionary<string, bool> fitsShowingSkin = new(StringComparer.OrdinalIgnoreCase);

    // The size options of the character's body mod each fit was last shown with, by its mod directory, this session.
    private readonly Dictionary<string, string> fitBodySizes = new(StringComparer.OrdinalIgnoreCase);

    // Whether the body mod's size options changed since the fit showed. A fit shown before this session is taken as it is.
    private bool HasBodySizeChanged(string fitDirectory, ModChoice body, Dictionary<string, List<string>> chosen)
    {
        var size = string.Join('\n', preview.ModelOptionsOf(body)?.NamesOn(chosen) ?? []);
        return !fitBodySizes.TryAdd(fitDirectory, size) && fitBodySizes[fitDirectory] != size;
    }

    // As a fit shows, so a size changed before its card is drawn again counts.
    private void NoteBodySize(string fitDirectory)
    {
        fitBodySizes.Remove(fitDirectory);
        if (CharacterBodyMod is { Length: > 0 } label && InstalledBodyMod(label, onlyWorn: true) is { } body)
            HasBodySizeChanged(fitDirectory, body, ActorOptions(body, preview.ActiveLayers.FirstOrDefault(layer => IsSelectedMod(layer.ModDirectory, body.Directory))));
    }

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
            shows = fitsShowingSkin[directory] = SlowStep.Measure(log, "studio.fit-notes", () => FitNotes.ShowsMoreSkin(FitNotes.Read(folder)));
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
        Trace("fit.outdated", true, "The fit shown was made by an older Proteus, or from or for another variant, so it is made again.");
        fitBodySizes.Remove(fit.ModDirectory);
        RemoveMod(fit.ModDirectory);
    }

    // Deletes the outdated fit a finished refit replaces; false when it may no longer be deleted or Penumbra refused.
    private bool DeleteOutdatedFit(ModChoice fit)
    {
        if (TryoutRemovalBlocker(fit) is not null || IsPreviewed(fit) && !RemoveMod(fit.Directory) || !preview.RemoveFromLibrary(fit))
            return false;
        preview.OweRedrawForReplacedMod(fit.Directory);
        // Penumbra raised its deletion during the call: the ledger and fitStamps forget the directory now, before the new fit arrives
        // under it and is recorded.
        AdvanceTryoutLedger();
        Trace("fit.replace", true, "The fit an older Proteus made was deleted for the new one.");
        return true;
    }
}
