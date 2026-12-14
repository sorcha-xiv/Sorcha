using System.Diagnostics;
using System.Text.Json;

namespace Sorcha;

// /sorcha test xma: XIV Mod Archive against the real site through XmaClient (plain requests while XMA answers them,
// else Sorcha's browser, XmaBrowser), using only mod pages: robots.txt leaves /modid/ open, while /search is the
// player's own browsing and is not driven by a test. Reads a small mod's ?json=true page and maps it with XmaSearch's
// rules (the read a card's click makes), fetches its card picture from XMA's picture server and waits until a card
// could draw it (size check and texture load, the stages after the fetch where a card's spinner can wait), then
// prepares it the way a card click does (OnlineLibrary.PrepareAsync: download, then ModPackage's checks) in a test
// folder, and deletes that folder. Then it reads Happy Crimmas Sweaters' page the way its details panel does and
// requires its description's links to become cards (XmaSearch.Linked.cs), Yawn's Cropped Turtleneck among them; like
// the player opening those details, this records what the pages hold in Sorcha's XMA files. Then, when the player is
// signed in with NSFW Content on (XmaAccount, checked here as a session would), it reads RUE+'s page, an NSFW body, and
// requires it to map onto a one-click Body card; its trace names the page's fields that decide whether XMA's search and
// Sorcha list it (type, genders, NSFW, NSFL, Dawntrail compatibility, hosted file). Last, it shows the browser's window
// over the game for about three seconds on XMA's home page, the way Sign in shows it, and requires the page to draw
// there (XmaBrowser.WindowCheck.cs). Nothing reaches Penumbra; the shared install path after PrepareAsync is covered by
// the tryout test.
// It downloads a real mod, so the harness runs it only by name, never in "all".
internal sealed partial class SorchaWindow
{
    private enum XmaTestStep
    {
        Idle,
        LoadingPage,
        WaitingForPicture,
        WaitingForTexture,
        Preparing,
        Linking,
        CheckingAccount,
        ReadingNsfwPage,
        ShowingWindow,
    }

    // "Height Up (all races)", a 28 KB .pmp hosted on XMA, with a picture.
    private const string XmaTestModId = "114703";
    // Happy Crimmas Sweaters, a recolor whose description links six mods, and the base it names first.
    private const string XmaLinkingModId = "173526";
    private const string XmaLinkedBaseKey = "xma/173399";
    // RUE+ by elegy, an NSFW female body hosted on XMA as Rue+.pmp.
    private const string XmaNsfwModId = "72978";
    private static readonly TimeSpan XmaTestLimit = TimeSpan.FromMinutes(4);
    private static readonly TimeSpan XmaPictureLimit = TimeSpan.FromSeconds(30);

    private XmaTestStep xmaTestStep;
    private long xmaTestStarted;
    private long xmaTestStepStarted;
    private Task<string>? xmaTestPage;
    private Task<PreparedPackage>? xmaTestPrepare;
    private Task<XmaSearch.ModPage>? xmaTestLinking;
    private Task<string>? xmaTestNsfwPage;
    private Task<XmaBrowser.WindowDrawing>? xmaTestWindow;
    private OnlineEntry? xmaTestEntry;
    private string xmaTestFolder = string.Empty;

    public void StartXmaTest()
    {
        if (!CanStartTest("[Sorcha XMA]", "xma"))
            return;
        xmaTestFolder = Path.Combine(online.Root, "xma-test");
        xmaTestEntry = null;
        xmaTestPrepare = null;
        Trace("test.xma.start", true, $"Reading mod {XmaTestModId}'s page from XIV Mod Archive.");
        chatGui.Print("[Sorcha XMA] Reading one XIV Mod Archive mod page and downloading its small file, then deleting it.");
        xmaTestStarted = Stopwatch.GetTimestamp();
        xmaTestPage = xma.GetJsonAsync($"/modid/{XmaTestModId}?json=true", CancellationToken.None);
        SetXmaTestStep(XmaTestStep.LoadingPage);
    }

    private void AdvanceXmaTest()
    {
        if (xmaTestStep == XmaTestStep.Idle)
            return;
        if (Stopwatch.GetElapsedTime(xmaTestStarted) > XmaTestLimit)
        {
            FinishXmaTest(false, $"Timed out during {xmaTestStep}.");
            return;
        }

        switch (xmaTestStep)
        {
            case XmaTestStep.LoadingPage:
                if (xmaTestPage is not { IsCompleted: true } page)
                    return;
                if (!page.IsCompletedSuccessfully)
                {
                    FinishXmaTest(false, $"The mod page did not load: {Describe(page.Exception)}");
                    return;
                }
                if (XmaSearch.ReadMod(page.Result) is not { } mod || mod.Id != XmaTestModId)
                {
                    FinishXmaTest(false, "The mod page did not map onto a listed one-click mod.");
                    return;
                }
                Trace("test.xma.page", true, $"Mod page read and mapped ({mod.Type} under {ModCatalog.Label(mod.Parts)}) {Stopwatch.GetElapsedTime(xmaTestStepStarted).TotalSeconds:F1} s after the request.");
                // Its own key, so the picture fetched into the test folder is never shown for the real listing's card.
                mod = mod with { Id = $"test-{mod.Id}" };
                var packagePath = Path.Combine(xmaTestFolder, "packages", mod.Id, mod.File.Name);
                xmaTestEntry = new OnlineEntry(mod, OnlineCatalog.DisplayText(mod.Name), xmaTestFolder, packagePath, false,
                    new PackageReport(PackageKind.Unsupported, string.Empty, [], null, "Not downloaded yet."), null);
                SetXmaTestStep(XmaTestStep.WaitingForPicture);
                break;

            case XmaTestStep.WaitingForPicture:
                var entry = xmaTestEntry!;
                if (entry.Mod.ImageUrl.Length == 0)
                {
                    FinishXmaTest(false, "The mod page named no card picture on XMA's picture server.");
                    return;
                }
                if (online.Picture(entry) is null)
                {
                    if (Stopwatch.GetElapsedTime(xmaTestStepStarted) > XmaPictureLimit)
                        FinishXmaTest(false, "The card's picture was not fetched.");
                    return;
                }
                Trace("test.xma.picture", true, $"The card's picture was fetched from XMA's picture server {Stopwatch.GetElapsedTime(xmaTestStepStarted).TotalSeconds:F1} s after it was asked for.");
                SetXmaTestStep(XmaTestStep.WaitingForTexture);
                break;

            case XmaTestStep.WaitingForTexture:
                var path = online.Picture(xmaTestEntry!);
                if (GetTexture(path)?.GetWrapOrDefault() is null)
                {
                    if (Stopwatch.GetElapsedTime(xmaTestStepStarted) > XmaPictureLimit)
                    {
                        var texture = GetTexture(path);
                        Exception? failure = null;
                        texture?.TryGetWrap(out _, out failure);
                        FinishXmaTest(false, $"The card's picture never became drawable (size check {(path is null ? "none" : drawablePictures.State(path))}, texture {(texture is null ? "not asked for" : failure is null ? "still loading" : failure.GetType().Name)}).");
                    }
                    return;
                }
                Trace("test.xma.drawable", true, $"The card's picture passed its size check and loaded as a texture {Stopwatch.GetElapsedTime(xmaTestStepStarted).TotalSeconds:F1} s after it arrived.");
                xmaTestPrepare = online.PrepareAsync(xmaTestEntry!, null, _ => { }, CancellationToken.None);
                SetXmaTestStep(XmaTestStep.Preparing);
                break;

            case XmaTestStep.Preparing:
                if (xmaTestPrepare is not { IsCompleted: true } prepare)
                    return;
                if (!prepare.IsCompletedSuccessfully)
                {
                    FinishXmaTest(false, $"The click's download and checks failed: {Describe(prepare.Exception)}");
                    return;
                }
                Trace("test.xma.prepared", true, $"Downloaded {OnlineCatalog.Size(prepare.Result.Bytes)} and checked; Penumbra could install it {Stopwatch.GetElapsedTime(xmaTestStepStarted).TotalSeconds:F1} s after the click.");
                xmaTestLinking = xmaSearch.PageFor(XmaLinkingModId);
                SetXmaTestStep(XmaTestStep.Linking);
                break;

            case XmaTestStep.Linking:
                if (xmaTestLinking is not { IsCompleted: true } linking)
                    return;
                if (!linking.IsCompletedSuccessfully || linking.Result.Card is not { } card)
                {
                    FinishXmaTest(false, $"Happy Crimmas Sweaters' page did not load as a card: {Describe(linking.Exception)}");
                    return;
                }
                // What the details panel asks every frame: it reads the next linked page when the last one is done.
                var linked = xmaSearch.LinkedFor(card, linking.Result.Details);
                if (!xmaSearch.LinkedRead(linking.Result.Details))
                    return;
                var links = linking.Result.Details.Linked.Length;
                if (!linked.Any(shown => shown.Mod.Key == XmaLinkedBaseKey))
                {
                    FinishXmaTest(false, $"Its {links} links gave {linked.Count} cards, without Yawn's Cropped Turtleneck.");
                    return;
                }
                Trace("test.xma.linked", true, $"Its {links} links became {linked.Count} cards ({linked.Count(shown => !shown.Mod.File.IsPending)} one click) {Stopwatch.GetElapsedTime(xmaTestStepStarted).TotalSeconds:F1} s after its page was asked for.");
                xma.Account.EnsureChecked();
                SetXmaTestStep(XmaTestStep.CheckingAccount);
                break;

            case XmaTestStep.CheckingAccount:
                var state = xma.Account.State;
                if (state is XmaSignIn.Checking or XmaSignIn.SigningIn)
                    return;
                if (!xma.Account.IncludesNsfw)
                {
                    Trace("test.xma.nsfw", true, $"Not checked: the account is {state}, so Sorcha shows no NSFW mod.");
                    StartXmaWindowCheck();
                    return;
                }
                xmaTestNsfwPage = xma.GetJsonAsync($"/modid/{XmaNsfwModId}?json=true", CancellationToken.None);
                SetXmaTestStep(XmaTestStep.ReadingNsfwPage);
                break;

            case XmaTestStep.ReadingNsfwPage:
                if (xmaTestNsfwPage is not { IsCompleted: true } nsfwPage)
                    return;
                if (!nsfwPage.IsCompletedSuccessfully || XmaSearch.ModPageProblem(nsfwPage.Result, XmaNsfwModId) is not null)
                {
                    FinishXmaTest(false, $"RUE+'s page did not load as a mod page: {Describe(nsfwPage.Exception)}");
                    return;
                }
                var listed = XmaSearch.ReadMod(nsfwPage.Result, nsfw: true);
                var nsfwCard = listed is { } body && body.Parts.HasFlag(ModCategory.Body) && XmaSearch.IsNsfwPage(nsfwPage.Result);
                Trace("test.xma.nsfw", nsfwCard, $"RUE+'s page ({XmaPageFacts(nsfwPage.Result)}) "
                    + (nsfwCard ? $"maps to a one-click NSFW card under {ModCatalog.Label(listed!.Parts)} ({listed.File.Name})."
                        : listed is null ? "maps to no one-click card." : $"maps to {ModCatalog.Label(listed.Parts)}, not to an NSFW Body card."));
                if (!nsfwCard)
                {
                    FinishXmaTest(false, "A signed-in player's NSFW body did not map onto a one-click Body card.");
                    return;
                }
                StartXmaWindowCheck();
                break;

            case XmaTestStep.ShowingWindow:
                if (xmaTestWindow is not { IsCompleted: true } window)
                    return;
                if (!window.IsCompletedSuccessfully)
                {
                    FinishXmaTest(false, $"The browser's window could not be shown: {Describe(window.Exception)}");
                    return;
                }
                var drawing = window.Result;
                var drawn = drawing.Loaded && drawing.Visibility == "visible";
                Trace("test.xma.window", drawn, $"Shown like Sign in: page loaded {drawing.Loaded}, page visibility {drawing.Visibility}.");
                if (!drawn)
                {
                    FinishXmaTest(false, "The browser's window showed without drawing its page.");
                    return;
                }
                FinishXmaTest(true, "An XMA mod page was read and mapped, its picture fetched and drawable, a card click's download and package checks passed, a description's links became cards, a signed-in player's NSFW body mapped onto a Body card (or no NSFW sign-in), and the browser's window drew its page when shown.");
                break;
        }
    }

    private void StartXmaWindowCheck()
    {
        xmaTestWindow = xma.CheckBrowserWindowDrawsAsync(CancellationToken.None);
        SetXmaTestStep(XmaTestStep.ShowingWindow);
    }

    // The mod page's fields that decide whether XMA's search returns it and Sorcha lists it: its type and the part it
    // maps to, genders, races, NSFW and NSFL, downloads, every compatibility field (XMA's search leaves out mods below
    // fully or TexTools compatible with Dawntrail by default, XmaSearch.Query) and its primary download's file type.
    private static string XmaPageFacts(string json)
    {
        using var document = JsonDocument.Parse(json);
        var mod = document.RootElement.GetProperty("mod");
        var facts = new List<string>();
        foreach (var field in mod.EnumerateObject())
        {
            if (field.Name is not ("type" or "genders" or "nsfw" or "nsfl" or "downloads")
                && !field.Name.Contains("compat", StringComparison.OrdinalIgnoreCase))
                continue;
            var value = field.Value.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null
                || field.Value.ValueKind == JsonValueKind.String && field.Value.GetString()!.Length <= 40
                ? field.Value.GetRawText() : field.Value.ValueKind.ToString();
            facts.Add($"{field.Name} {value}");
        }
        if (mod.TryGetProperty("type", out var type) && type.TryGetInt32(out var typeNumber))
        {
            var affects = mod.TryGetProperty("affects", out var affected) && affected.ValueKind == JsonValueKind.String ? affected.GetString() : string.Empty;
            var name = mod.TryGetProperty("name", out var named) && named.ValueKind == JsonValueKind.String ? named.GetString() : string.Empty;
            facts.Add($"part {ModCatalog.Label(XmaSearch.Parts(typeNumber, $"{name} {affects}"))}");
        }
        facts.Add($"races {(mod.TryGetProperty("races", out var races) && races.ValueKind == JsonValueKind.Array ? races.GetArrayLength() : 0)}");
        var primary = mod.TryGetProperty("primary_download", out var download) && download.ValueKind == JsonValueKind.Object
            && download.TryGetProperty("link", out var link) && link.ValueKind == JsonValueKind.String ? link.GetString()! : string.Empty;
        facts.Add(primary.Length == 0 ? "no primary download"
            : $"primary download {(primary.StartsWith($"/modid/{XmaNsfwModId}/files/", StringComparison.Ordinal) ? "on XMA" : "elsewhere")} {Path.GetExtension(Uri.UnescapeDataString(primary.Split('?')[0]))}");
        return string.Join(", ", facts);
    }

    private static string Describe(AggregateException? exception)
        => exception?.GetBaseException() is { } error ? $"{error.GetType().Name} {error.Message}" : "unknown error";

    private void SetXmaTestStep(XmaTestStep step)
    {
        xmaTestStep = step;
        xmaTestStepStarted = Stopwatch.GetTimestamp();
    }

    private void FinishXmaTest(bool passed, string detail)
    {
        xmaSearch.Stop();
        xma.Stop();
        try
        {
            if (Directory.Exists(xmaTestFolder))
                Directory.Delete(xmaTestFolder, true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            passed = false;
            detail += " The test folder could not be deleted.";
        }
        Trace("test.xma.finish", passed, detail);
        chatGui.Print($"[Sorcha XMA] {(passed ? "PASS" : "FAIL")} - {detail} See dalamud.log for the sanitized trace.");
        xmaTestStep = XmaTestStep.Idle;
        xmaTestPage = null;
        xmaTestPrepare = null;
        xmaTestLinking = null;
        xmaTestNsfwPage = null;
        xmaTestWindow = null;
        xmaTestEntry = null;
    }
}
