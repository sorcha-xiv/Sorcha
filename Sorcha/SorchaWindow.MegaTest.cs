using System.Diagnostics;

namespace Sorcha;

// /sorcha test mega: a mod XIV Mod Archive does not host, whose primary download is a Mega folder, against both real
// sites. Reads the mod's ?json=true page (through XmaClient, /modid/ only), requires XmaSearch's Mega mapping
// (ReadLinkedModAsync: one Mega folder listing) to make it a one-click card whose package is a bundle of the folder's
// modpacks, then prepares it the way a card click does in a test folder (OnlineLibrary.PrepareAsync: MegaClient's
// download, decryption and MAC check of every modpack, packed into one .zip), which must stop at the version choice,
// then prepares the first version the way the details panel's version button does (taken out of the bundle and passed
// through ModPackage's checks). It requires the progress bar to only move forward and deletes the test folder. Nothing
// reaches Penumbra; the install path after PrepareAsync is the tryout test's. It downloads a real mod (about 3 MB), so the
// harness runs it only by name, never in "all".
internal sealed partial class SorchaWindow
{
    private enum MegaTestStep
    {
        Idle,
        LoadingPage,
        Choosing,
        Downloading,
        Preparing,
    }

    // Lashes and brows for paid face sculpts, seven .pmp files in a Mega folder.
    private const string MegaTestModId = "133526";
    private static readonly TimeSpan MegaTestLimit = TimeSpan.FromMinutes(4);

    private MegaTestStep megaTestStep;
    private long megaTestStarted;
    private long megaTestStepStarted;
    private Task<string>? megaTestPage;
    private Task<OnlineMod?>? megaTestChoice;
    private Task<PreparedPackage>? megaTestPrepare;
    private OnlineMod? megaTestMod;
    private string megaTestFolder = string.Empty;
    // Written by the download's thread: the last progress reported and whether it ever went back.
    private double megaTestProgress;
    private int megaTestBackwards;

    public void StartMegaTest()
    {
        if (!CanStartTest("[Sorcha Mega]", "mega"))
            return;
        megaTestFolder = Path.Combine(online.Root, "mega-test");
        megaTestMod = null;
        Trace("test.mega.start", true, $"Reading mod {MegaTestModId}'s page from XIV Mod Archive.");
        chatGui.Print("[Sorcha Mega] Reading one XIV Mod Archive mod page and downloading its files from Mega, then deleting them.");
        megaTestStarted = Stopwatch.GetTimestamp();
        megaTestPage = xma.GetJsonAsync($"/modid/{MegaTestModId}?json=true", CancellationToken.None);
        SetMegaTestStep(MegaTestStep.LoadingPage);
    }

    private void AdvanceMegaTest()
    {
        if (megaTestStep == MegaTestStep.Idle)
            return;
        if (Stopwatch.GetElapsedTime(megaTestStarted) > MegaTestLimit)
        {
            FinishMegaTest(false, $"Timed out during {megaTestStep} (progress {megaTestProgress * 100:0}%).");
            return;
        }

        switch (megaTestStep)
        {
            case MegaTestStep.LoadingPage:
                if (megaTestPage is not { IsCompleted: true } page)
                    return;
                if (!page.IsCompletedSuccessfully)
                {
                    FinishMegaTest(false, $"The mod page did not load: {Describe(page.Exception)}");
                    return;
                }
                if (MegaLink.Parse(XmaSearch.LinkedOf(page.Result) ?? string.Empty) is not { IsFolder: true })
                {
                    FinishMegaTest(false, $"The mod page links to no Mega folder ({XmaPageFacts(page.Result)}; links: {DownloadLinkFacts(page.Result)}).");
                    return;
                }
                megaTestChoice = XmaSearch.ReadLinkedModAsync(page.Result, nsfw: true, xma.Mega, xma.Drive, xma.Patreon, CancellationToken.None);
                SetMegaTestStep(MegaTestStep.Choosing);
                break;

            case MegaTestStep.Choosing:
                if (megaTestChoice is not { IsCompleted: true } choice)
                    return;
                if (!choice.IsCompletedSuccessfully || choice.Result is not { } mod || mod.Id != MegaTestModId
                    || mod.FileSite != MegaLink.Name || !mod.File.Name.EndsWith(".zip", StringComparison.Ordinal) || mod.File.Bytes <= 0)
                {
                    FinishMegaTest(false, choice.IsCompletedSuccessfully
                        ? $"The Mega folder did not map onto a one-click bundle card (file {choice.Result?.File.Name ?? "none"} from {choice.Result?.FileSite ?? "nowhere"})."
                        : $"Mega's folder listing failed: {Describe(choice.Exception)}");
                    return;
                }
                // The link's key stays out of the log: the trace names the file, its size and its site only.
                Trace("test.mega.listed", true, $"Mega folder read in {Stopwatch.GetElapsedTime(megaTestStepStarted).TotalSeconds:F1} s: {mod.Type} under "
                    + $"{ModCatalog.Label(mod.Parts)}, its package {mod.File.Name} ({OnlineCatalog.Size(mod.File.Bytes)}) from {mod.FileSite}.");
                megaTestMod = mod with { Id = $"test-{mod.Id}" };
                megaTestPrepare = online.PrepareAsync(online.Entry(megaTestFolder, megaTestMod), null, MegaTestProgress, CancellationToken.None);
                SetMegaTestStep(MegaTestStep.Downloading);
                break;

            case MegaTestStep.Downloading:
                if (megaTestPrepare is not { IsCompleted: true } download)
                    return;
                // A bundle of several versions stops at the choice, which is what a card click shows the player.
                if (download.IsCompletedSuccessfully || download.Exception?.GetBaseException() is not InvalidDataException { Message: var asked }
                    || !asked.Contains("versions", StringComparison.Ordinal))
                {
                    FinishMegaTest(false, download.IsCompletedSuccessfully
                        ? "The bundle installed without a version choice, so it held one modpack only."
                        : $"The click's download and checks failed at {megaTestProgress * 100:0}%: {Describe(download.Exception)}");
                    return;
                }
                var downloaded = online.Entry(megaTestFolder, megaTestMod!);
                if (downloaded.Package is not { Kind: PackageKind.Bundle, Variants: [var first, ..] } bundle)
                {
                    FinishMegaTest(false, $"The downloaded file is not a bundle: {downloaded.Package.Kind}, {downloaded.Package.Problem}");
                    return;
                }
                Trace("test.mega.downloaded", true, $"Downloaded, decrypted and MAC-checked {bundle.Variants.Count} modpacks in "
                    + $"{Stopwatch.GetElapsedTime(megaTestStepStarted).TotalSeconds:F1} s; the click asked for a version choice.");
                megaTestProgress = 0;
                megaTestPrepare = online.PrepareAsync(downloaded, first, MegaTestProgress, CancellationToken.None);
                SetMegaTestStep(MegaTestStep.Preparing);
                break;

            case MegaTestStep.Preparing:
                if (megaTestPrepare is not { IsCompleted: true } prepare)
                    return;
                if (!prepare.IsCompletedSuccessfully)
                {
                    FinishMegaTest(false, $"The first version did not pass the package checks: {Describe(prepare.Exception)}");
                    return;
                }
                var backwards = Volatile.Read(ref megaTestBackwards);
                Trace("test.mega.prepared", backwards == 0, $"Version 1 ({prepare.Result.ModName}, {OnlineCatalog.Size(prepare.Result.Bytes)}) taken out and checked; "
                    + $"Penumbra could install it. The progress bar went back {backwards} time(s).");
                FinishMegaTest(backwards == 0, backwards == 0
                    ? "An XMA mod linking to a Mega folder mapped onto a one-click card, and its modpacks were downloaded, decrypted, checked and offered as versions."
                    : "The package was prepared, but the progress bar went backwards.");
                break;
        }
    }

    private void MegaTestProgress(double value)
    {
        if (value + 1e-9 < Volatile.Read(ref megaTestProgress))
            Interlocked.Increment(ref megaTestBackwards);
        Volatile.Write(ref megaTestProgress, value);
    }

    private void SetMegaTestStep(MegaTestStep step)
    {
        megaTestStep = step;
        megaTestStepStarted = Stopwatch.GetTimestamp();
    }

    private void FinishMegaTest(bool passed, string detail)
    {
        xma.Stop();
        try
        {
            if (Directory.Exists(megaTestFolder))
                Directory.Delete(megaTestFolder, true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            passed = false;
            detail += " The test folder could not be deleted.";
        }
        Trace("test.mega.finish", passed, detail);
        chatGui.Print($"[Sorcha Mega] {(passed ? "PASS" : "FAIL")} - {detail} See dalamud.log for the sanitized trace.");
        megaTestStep = MegaTestStep.Idle;
        megaTestPage = null;
        megaTestChoice = null;
        megaTestPrepare = null;
        megaTestMod = null;
    }
}
