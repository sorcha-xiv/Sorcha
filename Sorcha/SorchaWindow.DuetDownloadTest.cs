using System.IO.Compression;

namespace Sorcha;

// The duet test leaves one shared download waiting for its page when the studio closes: picking the saved look and the
// target queues none, and the saved look's Get missing mods (RequestSavedShare with downloads) queues it once. A local
// file of two versions stands in for that page's download only after GPose is restored. Preparation, the choice of the shared version,
// import, arrival, filing and the saved update are real. Then, as in a later session, the saved look loses that mod's
// file and gets it back from its own kept share (RequestSavedShare, without downloads, so nothing searches XMA).
internal sealed partial class SorchaWindow
{
    private PreparedPackage? duetExitPackage;
    private string duetExitFile = string.Empty;
    // The saved look's file count once the exit file was taken out; null until then.
    private int? duetLaterFiles;

    private bool QueueDuetExitDownload()
    {
        if (brio.ActorRaceSexId() is not { } race || studioTarget.PlanFor(preview.Mods) is not { Downloads: [{ Route: SharedModRoute.XmaByName } step] })
            return false;
        duetExitFile = SharedLook.EidPath(OtherGender(race));
        try
        {
            var package = WriteDuetPackage(step.Key, [duetExitFile]);
            duetExitPackage = package;
            // The page's file also holds a version for other races. Only the shared one may install.
            var other = WriteDuetPackage(step.Key.Replace("HAMVERL", "Hrothgals"), [duetExitFile]);
            var bundle = Path.Combine(pairTestFolder, "duet-exit.zip");
            File.Delete(bundle);
            using (var archive = ZipFile.Open(bundle, ZipArchiveMode.Create))
            {
                foreach (var version in new[] { other, package })
                    archive.CreateEntryFromFile(version.Path, Path.GetFileName(version.Path));
            }
            // Both picks refer to the same share and never download; two clicks on Get missing mods queue it once.
            PickPartnerLook(PartnerLookChoice.Saved, pairTestLookId);
            PickPartnerLook(PartnerLookChoice.Target, null);
            if (sharedRequests.Count != 0 || pairTestLookId is not { } savedId)
                return false;
            RequestSavedShare(savedId, download: true);
            RequestSavedShare(savedId, download: true);
            if (sharedRequests.Count != 1)
                return false;
            StartNextSharedDownload();
            if (sharedDownload is not { Steps.Length: 1 } download || download.Progress(0) != 0)
                return false;
            // Only the package metadata carries the original label. Both public names use its hair alias.
            download.Resolving = new Task<OnlineEntry>(() =>
            {
                var title = package.ModName.Replace("HAMVERL", "all Ladies");
                var entry = TryoutTestEntry(title, pairTestFolder, bundle);
                var file = entry.Mod.File with { Name = title + ".zip" };
                return entry with { Mod = entry.Mod with { Parts = ModCategory.Hair, Type = "Hair", File = file } };
            });
            Trace("test.pair.download.request", true, "Picking the look queued no download, and two clicks on Get missing mods queued it once.");
            Trace("test.pair.download", true, "Leaving the studio with a shared mod still waiting for its page.");
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private bool CheckDuetExitDownload()
    {
        if (sharedDownload?.Resolving is { Status: TaskStatus.Created } page)
            page.Start(TaskScheduler.Default);
        if (SharedDownloadBusy || RecipeBusy)
            return false;
        var recipe = pairTestLookId is { } id ? recipeStore.Recipes.SingleOrDefault(look => look.Id == id) : null;
        if (duetLaterFiles is { } count)
        {
            var filled = recipe is { Share: not null, Partner: { } later } && later.Files.Count == count + 1 && later.Files.ContainsKey(duetExitFile);
            Trace("test.pair.download.later", filled, "A later pick of the saved look filled the mod's file in from its kept share and kept its other files.");
            if (!filled)
                FailPairTest("The saved look's kept share did not fill in the file of a mod installed after it was saved.");
            return filled;
        }
        if (duetExitPackage is not { } package || PairTestModNamed(package.ModName) is not { } arrived
            || TryoutRemovalBlocker(arrived) is not null || recipe is not { Share: not null, Partner: { } saved }
            || !saved.Files.ContainsKey(duetExitFile))
        {
            FailPairTest("The shared mod did not install, file and reach the saved partner look, with its share, after exit.");
            return false;
        }
        Trace("test.pair.download.saved", true, "After exit, the renamed hair installed from its version of a two-version file and the saved copy has its file.");
        // The session's copy is gone, so the pick plans the look's own share; the share's first mod matches no installed
        // name now and must keep its file.
        var before = saved.Files.Where(file => !file.Key.Equals(duetExitFile, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(file => file.Key, file => file.Value, StringComparer.OrdinalIgnoreCase);
        try
        {
            recipeStore.RefreshPartnerLook(recipe.Id, before);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            FailPairTest($"The saved look could not lose the mod's file ({exception.GetType().Name}).");
            return false;
        }
        RequestSavedShare(recipe.Id, download: false);
        if (studioTarget.HasShare || sharedRequests.Count != 1)
        {
            FailPairTest("A later pick of the saved look did not queue its kept share.");
            return false;
        }
        duetLaterFiles = before.Count;
        return false;
    }
}
