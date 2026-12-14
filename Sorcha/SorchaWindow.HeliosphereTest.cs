using System.Diagnostics;
using System.Text.Json;

namespace Sorcha;

// /sorcha test heliosphere: a mod XIV Mod Archive does not host, whose page links to Heliosphere, against both real
// sites. Reads the mod's ?json=true page (through XmaClient, like the xma test; /modid/ only) and requires XmaSearch's
// rules to map it onto a one-click card whose package is its Heliosphere page, then prepares it the way a card click
// does, then builds a named, non-first variant as a shared download in the same browser. Both packages go through
// OnlineLibrary.PrepareAsync in a test folder, with forward-only progress. The folder is removed at the end.
// Nothing reaches Penumbra; the shared install path after PrepareAsync is covered by the tryout test. It downloads a
// real mod (about 6 MB), so the harness runs it only by name, never in "all".
internal sealed partial class SorchaWindow
{
    private enum HeliosphereTestStep
    {
        Idle,
        LoadingPage,
        Building,
        BuildingVariant,
    }

    // An NSFW chest piece whose primary download is its Heliosphere page. Only its
    // mapping is read as NSFW; nothing of it is shown.
    private const string HeliosphereTestModId = "126951";
    private static readonly TimeSpan HeliosphereTestLimit = TimeSpan.FromMinutes(4);

    private HeliosphereTestStep heliosphereTestStep;
    private long heliosphereTestStarted;
    private long heliosphereTestStepStarted;
    private Task<string>? heliosphereTestPage;
    private Task<PreparedPackage>? heliosphereTestBuild;
    private string heliosphereTestFolder = string.Empty;
    // Written by the build's thread: the last progress reported and whether it ever went back.
    private double heliosphereTestProgress;
    private int heliosphereTestBackwards;

    public void StartHeliosphereTest()
    {
        if (!CanStartTest("[Sorcha Heliosphere]", "heliosphere"))
            return;
        heliosphereTestFolder = Path.Combine(online.Root, "heliosphere-test");
        heliosphereTestProgress = 0;
        heliosphereTestBackwards = 0;
        Trace("test.heliosphere.start", true, $"Reading mod {HeliosphereTestModId}'s page from XIV Mod Archive.");
        chatGui.Print("[Sorcha Heliosphere] Building a linked package and a shared variant on Heliosphere, then deleting both.");
        heliosphereTestStarted = Stopwatch.GetTimestamp();
        heliosphereTestPage = xma.GetJsonAsync($"/modid/{HeliosphereTestModId}?json=true", CancellationToken.None);
        SetHeliosphereTestStep(HeliosphereTestStep.LoadingPage);
    }

    private void AdvanceHeliosphereTest()
    {
        if (heliosphereTestStep == HeliosphereTestStep.Idle)
            return;
        if (Stopwatch.GetElapsedTime(heliosphereTestStarted) > HeliosphereTestLimit)
        {
            FinishHeliosphereTest(false, $"Timed out during {heliosphereTestStep} (progress {heliosphereTestProgress * 100:0}%).");
            return;
        }

        switch (heliosphereTestStep)
        {
            case HeliosphereTestStep.LoadingPage:
                if (heliosphereTestPage is not { IsCompleted: true } page)
                    return;
                if (!page.IsCompletedSuccessfully)
                {
                    FinishHeliosphereTest(false, $"The mod page did not load: {Describe(page.Exception)}");
                    return;
                }
                if (XmaSearch.ReadMod(page.Result, nsfw: true) is not { } mod || mod.Id != HeliosphereTestModId || HeliosphereLink.Parse(mod.File.Url) is null)
                {
                    FinishHeliosphereTest(false, $"The mod page did not map onto a card built from Heliosphere ({XmaPageFacts(page.Result)}; links: {DownloadLinkFacts(page.Result)}).");
                    return;
                }
                Trace("test.heliosphere.page", true, $"Mod page read and mapped ({mod.Type} under {ModCatalog.Label(mod.Parts)}), its package {mod.File.Url} as {mod.File.Name}.");
                mod = mod with { Id = $"test-{mod.Id}" };
                BuildTestPackage(mod, HeliosphereTestStep.Building);
                break;

            case HeliosphereTestStep.Building:
            case HeliosphereTestStep.BuildingVariant:
                if (heliosphereTestBuild is not { IsCompleted: true } build)
                    return;
                if (!build.IsCompletedSuccessfully)
                {
                    FinishHeliosphereTest(false, $"The click's build and checks failed at {heliosphereTestProgress * 100:0}%: {Describe(build.Exception)}");
                    return;
                }
                var backwards = Volatile.Read(ref heliosphereTestBackwards);
                Trace("test.heliosphere.built", backwards == 0, $"Built {OnlineCatalog.Size(build.Result.Bytes)} ({build.Result.ModName}) and checked; Penumbra could install it "
                    + $"{Stopwatch.GetElapsedTime(heliosphereTestStepStarted).TotalSeconds:F1} s after the click. The progress bar went back {backwards} time(s).");
                if (backwards != 0)
                    FinishHeliosphereTest(false, "The package was built, but the progress bar went backwards.");
                else if (heliosphereTestStep == HeliosphereTestStep.Building)
                {
                    const string pageUrl = "https://heliosphere.app/mod/v302m8gtcd0rh05dsqvbt7m3wr";
                    var shared = new SharedMod("[HS] Yet Another Body+ (Skeleton)", pageUrl, []);
                    var step = SharedLookPlan.For(new SharedLook(SharedLook.CurrentVersion, [shared]), []).Downloads.Single();
                    var link = HeliosphereLink.Parse(step.Key)! with { Variant = step.Variant };
                    BuildTestPackage(XmaSearch.OriginalMod(link), HeliosphereTestStep.BuildingVariant);
                }
                else if (!build.Result.ModName.Contains("Skeleton", StringComparison.OrdinalIgnoreCase))
                    FinishHeliosphereTest(false, "The shared build did not return the selected Skeleton variant.");
                else
                    FinishHeliosphereTest(true, "The linked package and the shared Skeleton variant both passed the package checks.");
                break;
        }
    }

    private void BuildTestPackage(OnlineMod mod, HeliosphereTestStep step)
    {
        var entry = new OnlineEntry(mod, OnlineCatalog.DisplayText(mod.Name), heliosphereTestFolder,
            Path.Combine(heliosphereTestFolder, "packages", mod.Id, mod.File.Name), false,
            new PackageReport(PackageKind.Unsupported, string.Empty, [], null, "Not downloaded yet."), null);
        heliosphereTestProgress = 0;
        heliosphereTestBuild = online.PrepareAsync(entry, null, value =>
        {
            if (value + 1e-9 < Volatile.Read(ref heliosphereTestProgress))
                Interlocked.Increment(ref heliosphereTestBackwards);
            Volatile.Write(ref heliosphereTestProgress, value);
        }, CancellationToken.None);
        SetHeliosphereTestStep(step);
    }

    // Where a mod page's download links point, without their full addresses: host, first path segment, and whether XMA
    // marks it as its own upload.
    private static string DownloadLinkFacts(string json)
    {
        using var document = JsonDocument.Parse(json);
        var mod = document.RootElement.GetProperty("mod");
        var links = new List<JsonElement>();
        if (mod.TryGetProperty("primary_download", out var primary) && primary.ValueKind == JsonValueKind.Object)
            links.Add(primary);
        if (mod.TryGetProperty("links", out var others) && others.ValueKind == JsonValueKind.Object)
            links.AddRange(others.EnumerateObject().Select(link => link.Value).Where(link => link.ValueKind == JsonValueKind.Object));
        return string.Join(", ", links.Select(link =>
        {
            var address = link.TryGetProperty("link", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : string.Empty;
            var upload = link.TryGetProperty("upload_id", out var id) && id.ValueKind == JsonValueKind.Number ? " upload" : string.Empty;
            return Uri.TryCreate(address, UriKind.Absolute, out var uri)
                ? $"{uri.Scheme}://{uri.Host}/{uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()}/({uri.AbsolutePath.Length} chars){upload}"
                : $"relative /{address.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()}{upload}";
        }));
    }

    private void SetHeliosphereTestStep(HeliosphereTestStep step)
    {
        heliosphereTestStep = step;
        heliosphereTestStepStarted = Stopwatch.GetTimestamp();
    }

    private void FinishHeliosphereTest(bool passed, string detail)
    {
        xma.Stop();
        try
        {
            if (Directory.Exists(heliosphereTestFolder))
                Directory.Delete(heliosphereTestFolder, true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            passed = false;
            detail += " The test folder could not be deleted.";
        }
        Trace("test.heliosphere.finish", passed, detail);
        chatGui.Print($"[Sorcha Heliosphere] {(passed ? "PASS" : "FAIL")} - {detail} See dalamud.log for the sanitized trace.");
        heliosphereTestStep = HeliosphereTestStep.Idle;
        heliosphereTestPage = null;
        heliosphereTestBuild = null;
    }
}
