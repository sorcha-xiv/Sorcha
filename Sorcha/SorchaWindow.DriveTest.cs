using System.Diagnostics;

namespace Sorcha;

// /sorcha test drive: a mod XIV Mod Archive does not host, whose primary download is a Google Drive folder, against both
// real sites. Reads the mod's ?json=true page (through XmaClient, /modid/ only), requires XmaSearch's Drive mapping
// (ReadLinkedModAsync: the folder's listing and one probe of its modpack) to make it a one-click card named after the
// modpack with its real size, then prepares it the way a card click does in a test folder (OnlineLibrary.PrepareAsync:
// DriveClient's download past Drive's "can't scan for viruses" page, then ModPackage's checks). It requires the progress
// bar to only move forward and deletes the test folder. Nothing reaches Penumbra; the install path after PrepareAsync is
// the tryout test's. It downloads a real mod (about 27 MB), so the harness runs it only by name, never in "all".
internal sealed partial class SorchaWindow
{
    private enum DriveTestStep
    {
        Idle,
        LoadingPage,
        Choosing,
        Downloading,
    }

    // Asymmetrical Eyes Framework, an SFW face mod whose Drive folder holds one .pmp (27.8 MB, over Drive's virus-scan
    // size) beside a guide.
    private const string DriveTestModId = "20415";
    private static readonly TimeSpan DriveTestLimit = TimeSpan.FromMinutes(4);

    private DriveTestStep driveTestStep;
    private long driveTestStarted;
    private long driveTestStepStarted;
    private Task<string>? driveTestPage;
    private Task<OnlineMod?>? driveTestChoice;
    private Task<PreparedPackage>? driveTestPrepare;
    private string driveTestFolder = string.Empty;
    // Written by the download's thread: the last progress reported and whether it ever went back.
    private double driveTestProgress;
    private int driveTestBackwards;

    public void StartDriveTest()
    {
        if (!CanStartTest("[Sorcha Drive]", "drive"))
            return;
        driveTestFolder = Path.Combine(online.Root, "drive-test");
        driveTestProgress = 0;
        driveTestBackwards = 0;
        Trace("test.drive.start", true, $"Reading mod {DriveTestModId}'s page from XIV Mod Archive.");
        chatGui.Print("[Sorcha Drive] Reading one XIV Mod Archive mod page and downloading its file from Google Drive, then deleting it.");
        driveTestStarted = Stopwatch.GetTimestamp();
        driveTestPage = xma.GetJsonAsync($"/modid/{DriveTestModId}?json=true", CancellationToken.None);
        SetDriveTestStep(DriveTestStep.LoadingPage);
    }

    private void AdvanceDriveTest()
    {
        if (driveTestStep == DriveTestStep.Idle)
            return;
        if (Stopwatch.GetElapsedTime(driveTestStarted) > DriveTestLimit)
        {
            FinishDriveTest(false, $"Timed out during {driveTestStep} (progress {driveTestProgress * 100:0}%).");
            return;
        }

        switch (driveTestStep)
        {
            case DriveTestStep.LoadingPage:
                if (driveTestPage is not { IsCompleted: true } page)
                    return;
                if (!page.IsCompletedSuccessfully)
                {
                    FinishDriveTest(false, $"The mod page did not load: {Describe(page.Exception)}");
                    return;
                }
                if (DriveLink.Parse(XmaSearch.LinkedOf(page.Result) ?? string.Empty) is not { IsFolder: true })
                {
                    FinishDriveTest(false, $"The mod page links to no Google Drive folder ({XmaPageFacts(page.Result)}; links: {DownloadLinkFacts(page.Result)}).");
                    return;
                }
                driveTestChoice = XmaSearch.ReadLinkedModAsync(page.Result, nsfw: true, xma.Mega, xma.Drive, xma.Patreon, CancellationToken.None);
                SetDriveTestStep(DriveTestStep.Choosing);
                break;

            case DriveTestStep.Choosing:
                if (driveTestChoice is not { IsCompleted: true } choice)
                    return;
                if (!choice.IsCompletedSuccessfully || choice.Result is not { } mod || mod.Id != DriveTestModId
                    || mod.FileSite != DriveLink.Name || !mod.File.Name.EndsWith(".pmp", StringComparison.Ordinal) || mod.File.Bytes <= 0)
                {
                    FinishDriveTest(false, choice.IsCompletedSuccessfully
                        ? $"The Drive folder did not map onto a one-click card with a known size (file {choice.Result?.File.Name ?? "none"}, "
                            + $"{OnlineCatalog.Size(choice.Result?.File.Bytes ?? 0)}, from {choice.Result?.FileSite ?? "nowhere"})."
                        : $"Reading the Drive folder failed: {Describe(choice.Exception)}");
                    return;
                }
                // The link stays out of the log: the trace names the file, its size and its site only.
                Trace("test.drive.listed", true, $"Drive folder read in {Stopwatch.GetElapsedTime(driveTestStepStarted).TotalSeconds:F1} s: {mod.Type} under "
                    + $"{ModCatalog.Label(mod.Parts)}, its package {mod.File.Name} ({OnlineCatalog.Size(mod.File.Bytes)}) from {mod.FileSite}.");
                driveTestPrepare = online.PrepareAsync(online.Entry(driveTestFolder, mod with { Id = $"test-{mod.Id}" }), null, DriveTestProgress, CancellationToken.None);
                SetDriveTestStep(DriveTestStep.Downloading);
                break;

            case DriveTestStep.Downloading:
                if (driveTestPrepare is not { IsCompleted: true } prepare)
                    return;
                if (!prepare.IsCompletedSuccessfully)
                {
                    FinishDriveTest(false, $"The click's download and checks failed at {driveTestProgress * 100:0}%: {Describe(prepare.Exception)}");
                    return;
                }
                var backwards = Volatile.Read(ref driveTestBackwards);
                Trace("test.drive.prepared", backwards == 0, $"Downloaded {OnlineCatalog.Size(prepare.Result.Bytes)} ({prepare.Result.ModName}) and checked it in "
                    + $"{Stopwatch.GetElapsedTime(driveTestStepStarted).TotalSeconds:F1} s; Penumbra could install it. The progress bar went back {backwards} time(s).");
                FinishDriveTest(backwards == 0, backwards == 0
                    ? "An XMA mod linking to a Google Drive folder mapped onto a one-click card, and its modpack was downloaded and passed the package checks."
                    : "The package was prepared, but the progress bar went backwards.");
                break;
        }
    }

    private void DriveTestProgress(double value)
    {
        if (value + 1e-9 < Volatile.Read(ref driveTestProgress))
            Interlocked.Increment(ref driveTestBackwards);
        Volatile.Write(ref driveTestProgress, value);
    }

    private void SetDriveTestStep(DriveTestStep step)
    {
        driveTestStep = step;
        driveTestStepStarted = Stopwatch.GetTimestamp();
    }

    private void FinishDriveTest(bool passed, string detail)
    {
        xma.Stop();
        try
        {
            if (Directory.Exists(driveTestFolder))
                Directory.Delete(driveTestFolder, true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            passed = false;
            detail += " The test folder could not be deleted.";
        }
        Trace("test.drive.finish", passed, detail);
        chatGui.Print($"[Sorcha Drive] {(passed ? "PASS" : "FAIL")} - {detail} See dalamud.log for the sanitized trace.");
        driveTestStep = DriveTestStep.Idle;
        driveTestPage = null;
        driveTestChoice = null;
        driveTestPrepare = null;
    }
}
