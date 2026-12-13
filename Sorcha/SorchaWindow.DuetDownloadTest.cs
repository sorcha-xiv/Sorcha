namespace Sorcha;

// The duet test leaves one shared download waiting for its page when the studio closes. A local package stands
// in for that page only after GPose is restored. Preparation, import, arrival, filing and the saved update are real.
internal sealed partial class SorchaWindow
{
    private PreparedPackage? duetExitPackage;
    private string duetExitFile = string.Empty;

    private bool QueueDuetExitDownload()
    {
        if (brio.ActorRaceSexId() is not { } race || studioTarget.PlanFor(preview.Mods) is not { Downloads.Length: 1 } plan)
            return false;
        duetExitFile = SharedLook.EidPath(OtherGender(race));
        try
        {
            var package = WriteDuetPackage($"Sorcha duet exit {Guid.NewGuid():N}", [duetExitFile]);
            duetExitPackage = package;
            StartSharedDownload(plan);
            sharedDownload!.Resolving = new Task<OnlineEntry>(() => TryoutTestEntry(package.ModName, pairTestFolder, package.Path));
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
        if (duetExitPackage is not { } package || PairTestModNamed(package.ModName) is not { } arrived
            || TryoutRemovalBlocker(arrived) is not null || pairTestLookId is not { } id
            || recipeStore.Recipes.SingleOrDefault(recipe => recipe.Id == id)?.Partner is not { } saved
            || !saved.Files.ContainsKey(duetExitFile))
        {
            FailPairTest("The shared mod did not install, file and reach the saved partner look after exit.");
            return false;
        }
        Trace("test.pair.download.saved", true, "The shared mod installed after exit and the saved copy has its file.");
        return true;
    }
}
