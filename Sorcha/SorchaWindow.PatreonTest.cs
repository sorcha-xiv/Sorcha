using System.Diagnostics;

namespace Sorcha;

// /sorcha test patreon: a mod XIV Mod Archive does not host, whose primary download is a public Patreon post, against
// both real sites. Reads the mod's ?json=true page (through XmaClient, /modid/ only), requires XmaSearch's Patreon mapping
// (ReadLinkedModAsync: one read of the post) to make it a one-click card named after the post's modpack with its real
// size, then prepares it the way a card click does in a test folder (OnlineLibrary.PrepareAsync: PatreonClient reads the
// post again for a fresh signed address and downloads the attachment, then ModPackage's checks). It requires the
// progress bar to only move forward and deletes the test folder. Nothing reaches Penumbra; the install path after
// PrepareAsync is the tryout test's. It downloads a real mod (about 7 MB), so the harness runs it only by name, never in
// "all".
internal sealed partial class SorchaWindow
{
    private enum PatreonTestStep
    {
        Idle,
        LoadingPage,
        Choosing,
        Downloading,
    }

    // Douce Lune, a clothing mod whose Patreon post holds one public .pmp (7.2 MB).
    private const string PatreonTestModId = "100992";
    private static readonly TimeSpan PatreonTestLimit = TimeSpan.FromMinutes(4);

    private PatreonTestStep patreonTestStep;
    private long patreonTestStarted;
    private long patreonTestStepStarted;
    private Task<string>? patreonTestPage;
    private Task<OnlineMod?>? patreonTestChoice;
    private Task<PreparedPackage>? patreonTestPrepare;
    private string patreonTestFolder = string.Empty;
    // Written by the download's thread: the last progress reported and whether it ever went back.
    private double patreonTestProgress;
    private int patreonTestBackwards;

    public void StartPatreonTest()
    {
        if (!CanStartTest("[Sorcha Patreon]", "patreon"))
            return;
        patreonTestFolder = Path.Combine(online.Root, "patreon-test");
        patreonTestProgress = 0;
        patreonTestBackwards = 0;
        Trace("test.patreon.start", true, $"Reading mod {PatreonTestModId}'s page from XIV Mod Archive.");
        chatGui.Print("[Sorcha Patreon] Reading one XIV Mod Archive mod page and downloading its file from Patreon, then deleting it.");
        patreonTestStarted = Stopwatch.GetTimestamp();
        patreonTestPage = xma.GetJsonAsync($"/modid/{PatreonTestModId}?json=true", CancellationToken.None);
        SetPatreonTestStep(PatreonTestStep.LoadingPage);
    }

    private void AdvancePatreonTest()
    {
        if (patreonTestStep == PatreonTestStep.Idle)
            return;
        if (Stopwatch.GetElapsedTime(patreonTestStarted) > PatreonTestLimit)
        {
            FinishPatreonTest(false, $"Timed out during {patreonTestStep} (progress {patreonTestProgress * 100:0}%).");
            return;
        }

        switch (patreonTestStep)
        {
            case PatreonTestStep.LoadingPage:
                if (patreonTestPage is not { IsCompleted: true } page)
                    return;
                if (!page.IsCompletedSuccessfully)
                {
                    FinishPatreonTest(false, $"The mod page did not load: {Describe(page.Exception)}");
                    return;
                }
                if (PatreonLink.Parse(XmaSearch.LinkedOf(page.Result) ?? string.Empty) is null)
                {
                    FinishPatreonTest(false, $"The mod page links to no Patreon post ({XmaPageFacts(page.Result)}; links: {DownloadLinkFacts(page.Result)}).");
                    return;
                }
                patreonTestChoice = XmaSearch.ReadLinkedModAsync(page.Result, nsfw: true, xma.Mega, xma.Drive, xma.Patreon, CancellationToken.None);
                SetPatreonTestStep(PatreonTestStep.Choosing);
                break;

            case PatreonTestStep.Choosing:
                if (patreonTestChoice is not { IsCompleted: true } choice)
                    return;
                if (!choice.IsCompletedSuccessfully || choice.Result is not { } mod || mod.Id != PatreonTestModId
                    || mod.FileSite != PatreonLink.Name || !mod.File.Name.EndsWith(".pmp", StringComparison.Ordinal) || mod.File.Bytes <= 0)
                {
                    FinishPatreonTest(false, choice.IsCompletedSuccessfully
                        ? $"The Patreon post did not map onto a one-click card with a known size (file {choice.Result?.File.Name ?? "none"}, "
                            + $"{OnlineCatalog.Size(choice.Result?.File.Bytes ?? 0)}, from {choice.Result?.FileSite ?? "nowhere"})."
                        : $"Reading the Patreon post failed: {Describe(choice.Exception)}");
                    return;
                }
                // The link stays out of the log: the trace names the file, its size and its site only.
                Trace("test.patreon.listed", true, $"Patreon post read in {Stopwatch.GetElapsedTime(patreonTestStepStarted).TotalSeconds:F1} s: {mod.Type} under "
                    + $"{ModCatalog.Label(mod.Parts)}, its package {mod.File.Name} ({OnlineCatalog.Size(mod.File.Bytes)}) from {mod.FileSite}.");
                patreonTestPrepare = online.PrepareAsync(online.Entry(patreonTestFolder, mod with { Id = $"test-{mod.Id}" }), null, PatreonTestProgress, CancellationToken.None);
                SetPatreonTestStep(PatreonTestStep.Downloading);
                break;

            case PatreonTestStep.Downloading:
                if (patreonTestPrepare is not { IsCompleted: true } prepare)
                    return;
                if (!prepare.IsCompletedSuccessfully)
                {
                    FinishPatreonTest(false, $"The click's download and checks failed at {patreonTestProgress * 100:0}%: {Describe(prepare.Exception)}");
                    return;
                }
                var backwards = Volatile.Read(ref patreonTestBackwards);
                Trace("test.patreon.prepared", backwards == 0, $"Downloaded {OnlineCatalog.Size(prepare.Result.Bytes)} ({prepare.Result.ModName}) and checked it in "
                    + $"{Stopwatch.GetElapsedTime(patreonTestStepStarted).TotalSeconds:F1} s; Penumbra could install it. The progress bar went back {backwards} time(s).");
                FinishPatreonTest(backwards == 0, backwards == 0
                    ? "An XMA mod linking to a Patreon post mapped onto a one-click card, and its modpack was downloaded and passed the package checks."
                    : "The package was prepared, but the progress bar went backwards.");
                break;
        }
    }

    private void PatreonTestProgress(double value)
    {
        if (value + 1e-9 < Volatile.Read(ref patreonTestProgress))
            Interlocked.Increment(ref patreonTestBackwards);
        Volatile.Write(ref patreonTestProgress, value);
    }

    private void SetPatreonTestStep(PatreonTestStep step)
    {
        patreonTestStep = step;
        patreonTestStepStarted = Stopwatch.GetTimestamp();
    }

    private void FinishPatreonTest(bool passed, string detail)
    {
        xma.Stop();
        try
        {
            if (Directory.Exists(patreonTestFolder))
                Directory.Delete(patreonTestFolder, true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            passed = false;
            detail += " The test folder could not be deleted.";
        }
        Trace("test.patreon.finish", passed, detail);
        chatGui.Print($"[Sorcha Patreon] {(passed ? "PASS" : "FAIL")} - {detail} See dalamud.log for the sanitized trace.");
        patreonTestStep = PatreonTestStep.Idle;
        patreonTestPage = null;
        patreonTestChoice = null;
        patreonTestPrepare = null;
    }
}
