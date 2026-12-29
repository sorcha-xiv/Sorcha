using Dalamud.Bindings.ImGui;
using static Sorcha.StudioTheme;

namespace Sorcha;

// A fit whose source body is not installed: Proteus refits from the models of the body the clothes were made on, so
// Sorcha gets that body's own package from XIV Mod Archive (XmaSearch.IdForBody), or from Heliosphere for a body
// published there (BodyMods.BodyMod.Page), and installs it as an install-only
// tryout, like a shared look's mod: recorded and filed under "Sorcha tryouts" so the player can remove it, and never
// switched on, so the character keeps its own body. It starts where the fit would (WaitToFit, the switch). Taking the
// clothes off stops it only before its download starts: every later fit from that body needs it, so a download goes on until
// the switch is turned off or the studio closes. Once the body is installed the plan finds it, and the fit starts as
// usual. One body at a time, after any other tryout or shared download. A body that could not be got, or that arrived but
// is not read as that body, is not tried again by itself until the player signs in to XIV Mod Archive; the card says why,
// with a button to try again.
internal sealed partial class SorchaWindow
{
    private sealed class BodyFitSource(ModChoice clothes, BodyMods.BodyMod body)
    {
        public ModChoice Clothes { get; } = clothes;
        public BodyMods.BodyMod Body { get; } = body;
        public Task<OnlineEntry>? Resolving { get; set; }
        public bool Installing { get; set; }
    }

    private BodyFitSource? bodyFitSource;
    // Source bodies tried this session, by label, with why the plan still cannot fit from them and the XIV Mod Archive
    // sign-in they were tried under (XmaAccount.Version).
    private readonly Dictionary<string, (string Problem, int Account)> bodyFitSourceTried = new(StringComparer.Ordinal);

    // Why a source body tried under the sign-in as it is now could not be got, else null.
    private string? WhySourceMissing(string label)
        => bodyFitSourceTried.TryGetValue(label, out var tried) && tried.Account == xma.Account.Version ? tried.Problem : null;

    // Under why the body could not be got.
    private void DrawSourceRetry(ModChoice mod, string label)
    {
        ImGui.BeginDisabled(!CanEdit || bodyFit is not null || bodyFitSource is not null);
        if (SecondaryButton("Try again##BodyFitSource", ButtonHeight.Row, FitWidth("Try again")))
        {
            requestedAction = () =>
            {
                bodyFitSourceTried.Remove(label);
                bodyFitPlannedFor = null;
                SwitchBodyFitOn(mod);
            };
        }
        ImGui.EndDisabled();
    }

    private bool GettingSourceBody(string label) => bodyFitSource?.Body.Label == label;

    private void StartBodyFitSource(ModChoice clothes, string label)
    {
        // A test never gets a body, since finding one searches XMA (CurrentPartCards); the fit test gets one with a Page.
        if (IsTestRunning && fitTestStep != FitTestStep.WaitingForSource || bodyFitSource is not null || bodyFit is not null || WhySourceMissing(label) is not null)
            return;
        bodyFitSource = new BodyFitSource(clothes, BodyMods.All.First(body => body.Label == label));
        Trace("fit.source.start", true, $"Getting {label} for Proteus to fit from.");
    }

    // Runs every frame with the downloads.
    private void AdvanceBodyFitSource()
    {
        if (bodyFitSource is not { Installing: false } current)
            return;
        if (BodyFitLeft(current.Clothes))
        {
            StopBodyFitSource();
            return;
        }
        if (tryout is not null || sharedDownload is not null || neededFetch is not null)
            return;
        if (current.Resolving is null)
        {
            // False while XIV Mod Archive's sign-in check runs.
            if (current.Body.Page.Length > 0 || xmaSearch.AccountReady())
                current.Resolving = ResolveSourceBodyAsync(current.Body);
            return;
        }
        if (!current.Resolving.IsCompleted)
            return;
        if (!current.Resolving.IsCompletedSuccessfully)
        {
            var error = current.Resolving.Exception?.GetBaseException();
            EndBodyFitSource(current, error is InvalidDataException ? error.Message : "XIV Mod Archive could not be read.");
            return;
        }
        current.Installing = true;
        var label = current.Body.Label;
        // The body's label picks its version of a bundle, as a shared look's package name does.
        StartTryout(current.Resolving.Result, null, finish: new TryoutFinish(label, label, null,
            mod => EndBodyFitSource(current, current.Body.Name.IsMatch(mod.Name) ? null : $"Its package is named {mod.Name}, which Sorcha does not read as {label}."),
            message => EndBodyFitSource(current, message)));
    }

    private async Task<OnlineEntry> ResolveSourceBodyAsync(BodyMods.BodyMod body)
    {
        if (HeliosphereLink.Parse(body.Page) is { } link)
            return xmaSearch.OriginalEntry(link, body.Label);
        if (await xmaSearch.IdForBody(body).ConfigureAwait(false) is not { } id)
        {
            throw new InvalidDataException(xma.Account.IncludesNsfw ? "XIV Mod Archive lists no package of it."
                : "Sign in to XIV Mod Archive, with NSFW Content on, to get it.");
        }
        var page = await xmaSearch.PageFor(id).ConfigureAwait(false);
        return page is { Mod: not null, Card: { } card } ? card
            : throw new InvalidDataException("XIV Mod Archive has no file of it Sorcha can download in one click.");
    }

    // problem: why the body could not be got, null once it is installed.
    private void EndBodyFitSource(BodyFitSource current, string? problem)
    {
        if (!ReferenceEquals(bodyFitSource, current))
            return;
        bodyFitSource = null;
        var label = current.Body.Label;
        bodyFitSourceTried[label] = (problem is null ? $"{label} was installed, but Sorcha does not read it as a body mod yet"
            : $"{label} is not installed. {problem}", xma.Account.Version);
        // The plan reads bodyFitSourceTried.
        bodyFitPlannedFor = null;
        Trace("fit.source.end", problem is null, problem is null ? $"{label} is installed for Proteus to fit from." : $"{label} could not be got.");
        if (problem is not null)
            SetAction($"Sorcha could not get {label} to fit from. {problem}", false);
    }

    // Stops getting the body: the clothes came off or were covered, or the studio closes. A package Penumbra already has still
    // installs; FileLateTryouts files it later.
    private void StopBodyFitSource()
    {
        if (bodyFitSource is not { } current)
            return;
        bodyFitSource = null;
        if (current.Installing && tryout?.Finish is not null)
            CancelTryout();
        Trace("fit.source.cancel", true, $"Stopped getting {current.Body.Label}.");
    }
}
