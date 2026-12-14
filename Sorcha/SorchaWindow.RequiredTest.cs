using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Sorcha;

// /sorcha test required [<XIV Mod Archive id>]: reads a mod page through XmaClient the way its details panel does
// (plain request, else Sorcha's browser) once the session's sign-in check is done, waits for its linked pages, and traces each line of its description that links
// a mod with what Sorcha makes of it: required or not (XmaSearch.RequiredIds), and whether the main button would install
// it with the mod (RequiredToGet's rule: one click, not installed). Without an id it reads Happy Crimmas Sweaters, a
// recolor whose description links the bases it fits as compatible mods, any one of them, and body upscales, and requires
// none of them read as required: the player picks a base among its linked cards. Words that call a link required are
// covered by XmaSearch's SelfCheck. It reads real pages and installs nothing, so the harness runs it only by name.
internal sealed partial class SorchaWindow
{
    private enum RequiredTestStep
    {
        Idle,
        CheckingAccount,
        ReadingPage,
        Linking,
    }

    private static readonly TimeSpan RequiredTestLimit = TimeSpan.FromMinutes(3);
    // A traced description line is cut to this many characters.
    private const int RequiredTestLineLength = 140;

    private RequiredTestStep requiredTestStep;
    private long requiredTestStarted;
    private string requiredTestModId = XmaLinkingModId;
    private Task<XmaSearch.ModPage>? requiredTestPage;

    public void StartRequiredTest() => StartRequiredTest(XmaLinkingModId);

    public void StartRequiredTest(string modId)
    {
        if (!CanStartTest("[Sorcha required]", "required"))
            return;
        requiredTestModId = modId;
        requiredTestStarted = Stopwatch.GetTimestamp();
        Trace("test.required.start", true, $"Reading mod {modId}'s page from XIV Mod Archive.");
        chatGui.Print("[Sorcha required] Reading one XIV Mod Archive mod page and the pages it links to.");
        // The studio's list starts the account's check for the session; without the studio open, an NSFW page would
        // read as hidden until it is done.
        xma.Account.EnsureChecked();
        requiredTestStep = RequiredTestStep.CheckingAccount;
    }

    private void AdvanceRequiredTest()
    {
        if (requiredTestStep == RequiredTestStep.Idle)
            return;
        if (Stopwatch.GetElapsedTime(requiredTestStarted) > RequiredTestLimit)
        {
            FinishRequiredTest(false, $"Timed out during {requiredTestStep}.");
            return;
        }
        if (requiredTestStep == RequiredTestStep.CheckingAccount)
        {
            if (xma.Account.State is XmaSignIn.Checking or XmaSignIn.SigningIn)
                return;
            Trace("test.required.account", true, $"XIV Mod Archive account: {xma.Account.State}.");
            requiredTestPage = xmaSearch.PageFor(requiredTestModId);
            requiredTestStep = RequiredTestStep.ReadingPage;
        }
        if (requiredTestPage is not { IsCompleted: true } page)
            return;
        if (!page.IsCompletedSuccessfully)
        {
            FinishRequiredTest(false, $"The mod page did not load: {Describe(page.Exception)}");
            return;
        }
        var details = page.Result.Details;
        var card = page.Result.Card;
        if (requiredTestStep == RequiredTestStep.ReadingPage)
        {
            Trace("test.required.page", true, $"Read; {details.Linked.Length} linked mod(s), {details.Required.Length} required ({string.Join(", ", details.Required)}); "
                + (card is null ? "no card." : card.Mod.File.IsPending ? "a card that opens on XMA." : "a one-click card."));
            requiredTestStep = RequiredTestStep.Linking;
        }
        if (card is not null)
            xmaSearch.LinkedFor(card, details);
        if (!xmaSearch.LinkedRead(details))
            return;

        var linkedCards = card is null ? [] : xmaSearch.LinkedFor(card, details);
        var withMod = card is null ? [] : RequiredToGet(card, details).Required;
        // The last line without a link above each link line, which RequiredIds may read as its heading.
        var above = string.Empty;
        foreach (var line in details.Description.Split('\n').Select(text => text.Trim()).Where(text => text.Length > 0))
        {
            if (!line.Contains("xivmodarchive.com/modid/", StringComparison.OrdinalIgnoreCase))
            {
                above = line;
                continue;
            }
            var ids = details.Linked.Where(id => Regex.IsMatch(line, $@"modid/0*{id}\b")).ToArray();
            var facts = ids.Select(id => $"{id} {(details.Required.Contains(id) ? "required" : "not required")}, "
                + (linkedCards.FirstOrDefault(linked => linked.Mod.Id == id) is not { } linked ? "no card"
                    : withMod.Any(required => required.Mod.Id == id) ? "installed with the mod"
                    : InstalledOnline(linked, null) is not null ? "already installed"
                    : linked.Mod.File.IsPending ? "opens on XMA" : "one click"));
            Trace("test.required.line", true, $"{string.Join("; ", facts)}: {Cut(line)} (under: {Cut(above)})");
        }
        if (requiredTestModId == XmaLinkingModId && (details.Linked.Length == 0 || details.Required.Length > 0))
        {
            FinishRequiredTest(false, $"Happy Crimmas Sweaters' {details.Linked.Length} compatible links gave {details.Required.Length} required mod(s), not none.");
            return;
        }
        FinishRequiredTest(true, $"Mod {requiredTestModId}: {details.Required.Length} of {details.Linked.Length} linked mod(s) read as required, {withMod.Length} would install with it.");
    }

    private static string Cut(string line) => line.Length > RequiredTestLineLength ? line[..RequiredTestLineLength] + "..." : line;

    private void FinishRequiredTest(bool passed, string detail)
    {
        xmaSearch.Stop();
        Trace("test.required.finish", passed, detail);
        chatGui.Print($"[Sorcha required] {(passed ? "PASS" : "FAIL")} - {detail} See dalamud.log for the sanitized trace.");
        requiredTestStep = RequiredTestStep.Idle;
        requiredTestPage = null;
    }
}
