using System.Diagnostics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using static Sorcha.StudioTheme;

namespace Sorcha;

// The clothing card's one button for a Sorcha Refit that cannot fit (SorchaWindow.BodyFitAuto.cs), cleared without
// leaving the studio. Turned off: Sorcha turns it on (ProteusRefit.TurnOn). Not installed or too old: Sorcha installs or
// updates it in place (SorchaRefitInstall). When that is not offered or fails, the card opens Dalamud's installer on Sorcha
// Refit instead, or says Sorcha's repository is missing when Dalamud does not read it, since nothing lists Sorcha Refit
// then. Dalamud draws its windows only while the game's UI shows, which the studio hides
// (BrioPreview.ShowHudForDalamud), so the studio shows the game's UI while that installer is open and hides it again once
// Sorcha Refit runs, the player leaves the card, or goes back to the studio. Once Sorcha Refit runs, the card's fit starts
// on its own (WaitToFit).
internal sealed partial class SorchaWindow
{
    private enum RefitSetupStep
    {
        TurningOn,
        Installing,
        // Installed or updated; waiting for Check to see it running.
        Starting,
        Installer,
    }

    // The blocker being cleared, how, since when (for Starting, since the install ended), whether the studio showed the
    // game's UI for Dalamud's installer, and the install under way.
    private sealed record RefitSetup(ProteusRefit.Status For, RefitSetupStep Step, long Since, bool ShowedHud = false, Task<string?>? Install = null);

    // Dalamud loads a turned-on or freshly installed plugin in a few seconds; past this the card says it did not.
    private static readonly TimeSpan RefitStartLimit = TimeSpan.FromSeconds(15);
    // The card draws after UpdateFrame, so Dalamud's installer counts as left once the card missed more than this many frames.
    private const ulong RefitSetupCardFrames = 2;

    private readonly SorchaRefitInstall refitInstall;
    private RefitSetup? refitSetup;
    private ulong refitSetupCardFrame;
    // Why the last try did not clear the blocker, shown until the next try or session.
    private string refitSetupProblem = string.Empty;

    // What stands in the way of a refit, as the card says it, and the button that clears it.
    private static (string Blocker, string Action) ProteusStep(ProteusRefit.Status status) => status switch
    {
        ProteusRefit.Status.Missing => ($"{ProteusRefit.Name} is not installed", $"Install {ProteusRefit.Name}"),
        ProteusRefit.Status.Stopped => ($"{ProteusRefit.Name} is turned off", $"Turn on {ProteusRefit.Name}"),
        ProteusRefit.Status.Old => ($"{ProteusRefit.Name} is too old", $"Update {ProteusRefit.Name}"),
        _ => (string.Empty, string.Empty),
    };

    private void ResetRefitSetup()
    {
        // A session closed during a setup leaves the game's UI to the studio's exit, which shows it. An install under way
        // still finishes in Dalamud.
        refitSetup = null;
        refitSetupProblem = string.Empty;
    }

    private void DrawProteusStep(ProteusRefit.Status status)
    {
        ImGui.Spacing();
        refitSetupCardFrame = pluginInterface.UiBuilder.FrameCount;
        if (refitSetup is { } setup)
        {
            DrawRefitSetup(setup);
            return;
        }
        var action = ProteusStep(status).Action;
        if (SecondaryButton($"{action}##ProteusStep", ButtonHeight.Row, FitWidth(action)))
            StartRefitSetup(status);
        if (refitSetupProblem.Length > 0)
            WrappedText(Warning, refitSetupProblem);
    }

    private void DrawRefitSetup(RefitSetup setup)
    {
        var installing = setup.For == ProteusRefit.Status.Missing;
        switch (setup.Step)
        {
            case RefitSetupStep.TurningOn:
                WorkingText($"Turning on {ProteusRefit.Name}");
                return;
            case RefitSetupStep.Installing or RefitSetupStep.Starting:
                WorkingText($"{(installing ? "Installing" : "Updating")} {ProteusRefit.Name}");
                return;
        }
        if (refitSetupProblem.Length > 0)
            WrappedText(Warning, refitSetupProblem);
        WrappedText(Muted, $"In Dalamud's plugin installer, click {(installing ? "Install" : "Update")} on {ProteusRefit.Name}. The fit starts once it runs.");
        ImGui.Spacing();
        if (SecondaryButton("Back to the studio##RefitSetup", ButtonHeight.Row, FitWidth("Back to the studio")))
            EndRefitSetup();
    }

    private void StartRefitSetup(ProteusRefit.Status status)
    {
        refitSetupProblem = string.Empty;
        var now = Stopwatch.GetTimestamp();
        if (status == ProteusRefit.Status.Stopped)
        {
            if (proteusRefit.TurnOn())
                refitSetup = new(status, RefitSetupStep.TurningOn, now);
            else
                refitSetupProblem = $"Dalamud did not take the command to turn on {ProteusRefit.Name}.";
            return;
        }
        var update = status == ProteusRefit.Status.Old;
        if (refitInstall.Start(update) is { } install)
            refitSetup = new(status, RefitSetupStep.Installing, now, Install: install);
        else if (!refitInstall.RepositoryAdded())
            refitSetupProblem = $"To {(update ? "update" : "install")} {ProteusRefit.Name}, add Sorcha's repository to Dalamud's custom plugin repositories.";
        else
            OpenRefitInstaller(status);
    }

    // The fallback: Dalamud's installer on Sorcha Refit, drawn over the studio with the game's UI shown.
    private void OpenRefitInstaller(ProteusRefit.Status status)
    {
        var showedHud = brio.ShowHudForDalamud();
        var kind = status == ProteusRefit.Status.Missing ? PluginInstallerOpenKind.AllPlugins : PluginInstallerOpenKind.InstalledPlugins;
        if (pluginInterface.OpenPluginInstallerTo(kind, ProteusRefit.Name))
        {
            refitSetup = new(status, RefitSetupStep.Installer, Stopwatch.GetTimestamp(), showedHud);
            return;
        }
        if (showedHud)
            brio.HideHudAfterDalamud();
        refitSetup = null;
        refitSetupProblem = "Dalamud's plugin installer did not open.";
    }

    // Each studio frame: the setup ends once the blocker it was for is gone (Sorcha Refit runs, or installed and turned
    // off it now needs Turn on), or Dalamud's installer was left. An install is not judged by the blocker until it ends,
    // since an update unloads Sorcha Refit on the way.
    private void AdvanceRefitSetup()
    {
        if (refitSetup is not { } setup)
            return;
        var frame = pluginInterface.UiBuilder.FrameCount;
        if (setup.Step != RefitSetupStep.Installing && proteusRefit.Check(frame) != setup.For
            || setup.Step == RefitSetupStep.Installer && frame > refitSetupCardFrame + RefitSetupCardFrames)
        {
            EndRefitSetup();
            return;
        }
        switch (setup.Step)
        {
            case RefitSetupStep.Installing when setup.Install is { IsCompleted: true } install:
                if (install.Result is { } failure)
                {
                    var change = setup.For == ProteusRefit.Status.Missing ? "install" : "update";
                    log.Warning("Sorcha could not {Change} Sorcha Refit in place: {Failure}", change, failure);
                    refitSetupProblem = $"Sorcha could not {change} it: {failure}";
                    OpenRefitInstaller(setup.For);
                }
                else
                {
                    refitSetup = setup with { Step = RefitSetupStep.Starting, Since = Stopwatch.GetTimestamp() };
                }
                return;
            case RefitSetupStep.TurningOn or RefitSetupStep.Starting when Stopwatch.GetElapsedTime(setup.Since) >= RefitStartLimit:
                EndRefitSetup();
                refitSetupProblem = setup.Step == RefitSetupStep.TurningOn
                    ? $"Dalamud did not turn on {ProteusRefit.Name}. Its message in chat says why."
                    : $"{ProteusRefit.Name} was installed but did not start.";
                return;
        }
    }

    private void EndRefitSetup()
    {
        if (refitSetup is { ShowedHud: true })
            brio.HideHudAfterDalamud();
        refitSetup = null;
    }
}
