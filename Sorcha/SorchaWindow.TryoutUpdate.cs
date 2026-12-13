using System.Diagnostics;

namespace Sorcha;

// A tryout made before Dawntrail is updated before it is first shown, since old ear, tail and hair mods draw grey.
// Penumbra installs the package as usual; once it arrives (recorded and filed like any tryout), a worker reads what
// Penumbra unpacked and, when it holds Endwalker hair materials, writes an updated pack (DawntrailUpgrade). Sorcha then
// deletes the arrival it just installed, under the same rules as Remove from Penumbra, and hands the pack to Penumbra's
// importer; that second arrival is the one shown. A mod with nothing to update is shown at once. When the update
// fails, the mod is shown as it came, with a warning that it may draw grey.
// A tryout installed before Sorcha updated mods goes through the same steps the first time its card puts it on in a
// plugin load (UpdateInstalledTryout), since a click on an installed mod otherwise previews it as it is. A mod
// installed by hand is not updated.
internal sealed partial class SorchaWindow
{
    private readonly DawntrailUpgrade dawntrailUpgrade;
    // The base game hair material an update takes its constants from (DawntrailHair.SampleMaterial), read once.
    private byte[]? dawntrailSample;
    private bool dawntrailSampleRead;
    // Installed mods whose files were looked at for an update in this plugin load, so a card's click checks a mod once.
    private readonly HashSet<string> dawntrailChecked = new(StringComparer.OrdinalIgnoreCase);

    // From ClaimTryoutArrival and UpdateInstalledTryout: starts looking at the mod's files on a worker. False when they
    // cannot be looked at, and the mod is then shown as it is.
    private bool StartTryoutUpdate(Tryout current, ModChoice mod)
    {
        dawntrailChecked.Add(mod.Directory);
        if (preview.FolderOf(mod.Directory) is not { } folder || DawntrailSample() is not { } sample)
            return false;
        // Beside the package it was installed from, so OnlineCache prunes it with that package's folder if it stays.
        var pack = Path.ChangeExtension(current.Package!.Path, ".dawntrail.pmp");
        current.Arrived = mod.Directory;
        current.Stage = TryoutStage.Updating;
        current.StageStarted = Stopwatch.GetTimestamp();
        var cancellation = current.Cancellation.Token;
        current.Update = Task.Run(() => dawntrailUpgrade.BuildAsync(folder, pack, sample, () => Volatile.Write(ref current.Updating, true), cancellation), cancellation);
        return true;
    }

    // From a card's click that would put its installed mod on: a tryout Sorcha has not looked at in this plugin load, and
    // may delete (TryoutRemovalBlocker), is checked and, when made before Dawntrail, updated before it is shown, like an
    // arrival. False when it is shown as it is.
    private bool UpdateInstalledTryout(OnlineEntry entry, ModChoice mod, string? over)
    {
        if (tryout is not null || dawntrailChecked.Contains(mod.Directory) || IsPreviewed(mod) || TryoutRemovalBlocker(mod) is not null)
            return false;
        // The updated pack goes in the card's packages folder, which OnlineCache prunes, as it does beside a download.
        var current = new Tryout(entry, over)
        {
            Package = new PreparedPackage(Path.Combine(entry.Folder, "packages", entry.Mod.Id, "installed.pmp"), mod.Name.Trim(), 0),
        };
        if (!StartTryoutUpdate(current, mod))
            return false;
        tryout = current;
        SelectMod(mod);
        SetAction($"Checking {entry.Title}...", true);
        Trace("tryout.recheck", true, $"Mod {entry.Mod.Key}: checking an earlier tryout for the Dawntrail update.");
        return true;
    }

    // Runs each frame while a tryout is in the Updating stage.
    private void AdvanceTryoutUpdate(Tryout current)
    {
        var update = current.Update!;
        if (!update.IsCompleted)
        {
            if (Volatile.Read(ref current.Updating) && !current.UpdatingShown)
            {
                current.UpdatingShown = true;
                SetTryoutAction(current, $"Updating {current.Entry.Title} for Dawntrail...", true);
            }
            return;
        }

        var mod = FindInstalled(current.Arrived);
        if (!update.IsCompletedSuccessfully)
        {
            var error = update.Exception?.GetBaseException();
            log.Warning("Sorcha could not update a mod made before Dawntrail ({ErrorType}).", error?.GetType().Name ?? "Canceled");
            ShowUnupdated(current, mod, error is InvalidDataException
                ? $"{error.Message} {current.Entry.Title} may look grey."
                : $"Sorcha could not update {current.Entry.Title} for Dawntrail, so it may look grey.");
            return;
        }
        if (update.Result is not { } pack)
        {
            ShowUnupdated(current, mod, null);
            return;
        }
        // The arrival was recorded and filed a moment ago; the removal rules still decide whether Sorcha may delete it.
        // An interactive tryout may take off a preview first. A shared install must never touch a preview or
        // a worn layer, which can be the active layer when the studio is closed.
        if (mod is null || TryoutRemovalBlocker(mod) is not null
            || IsPreviewed(mod) && (current.Finish is not null || !RemoveMod(mod.Directory)) || !preview.RemoveFromLibrary(mod))
        {
            DeleteUpdatePack(pack);
            ShowUnupdated(current, mod, $"Sorcha could not replace {current.Entry.Title} with its update, so it may look grey.");
            return;
        }
        if (!tryoutLedger.Forget(mod.Directory))
            log.Warning("Sorcha could not update its record of installed tryouts: {Problem}", tryoutLedger.Problem);
        if (!preview.InstallPackage(pack))
        {
            DeleteUpdatePack(pack);
            FailTryout($"Penumbra did not accept {current.Entry.Title}'s update. Click it again to retry.", "InstallMod refused the update");
            return;
        }
        Trace("tryout.update", true, $"Mod {current.Entry.Mod.Key}: updated for Dawntrail in {Stopwatch.GetElapsedTime(current.StageStarted).TotalMilliseconds:F0} ms; Penumbra queued the update.");
        current.Package = current.Package! with { Path = pack, Bytes = new FileInfo(pack).Length };
        current.Updated = true;
        current.Stage = TryoutStage.Installing;
        current.StageStarted = Stopwatch.GetTimestamp();
        SetTryoutAction(current, $"Installing {current.Entry.Title}'s update...", true);
    }

    // Ends the tryout with the mod as Penumbra installed it, and why it was not updated when that matters to the player.
    private void ShowUnupdated(Tryout current, ModChoice? mod, string? warning)
    {
        tryout = null;
        if (mod is null)
        {
            SetTryoutAction(current, $"{current.Entry.Title} is no longer installed.", false);
            current.Finish?.Failed($"{current.Entry.Title} is no longer installed.");
            return;
        }
        FinishTryout(current, mod);
        if (warning is not null)
            SetTryoutAction(current, warning, false);
    }

    private byte[]? DawntrailSample()
    {
        if (!dawntrailSampleRead)
        {
            dawntrailSampleRead = true;
            var data = SlowStep.Measure(log, "tryout.dawntrail-sample", () => dataManager.GetFile(DawntrailHair.SampleMaterial)?.Data);
            if (data is not null && DawntrailHair.Parse(data) is { Shader: DawntrailHair.ShaderName } sample && !DawntrailHair.NeedsUpdate(sample))
                dawntrailSample = data;
            else
                log.Warning("Sorcha cannot update mods made before Dawntrail: the game's sample hair material was not what it expects.");
        }
        return dawntrailSample;
    }

    private void DeleteUpdatePack(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            log.Warning("Sorcha could not delete an updated pack after installing it ({ErrorType}).", exception.GetType().Name);
        }
    }
}
