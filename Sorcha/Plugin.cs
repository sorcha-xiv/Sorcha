using Dalamud.Game.Command;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace Sorcha;

public sealed class Plugin : IDalamudPlugin
{
    private const string CommandName = "/sorcha";

    /// <summary>Opens the studio like its Open button; Sorcha Refit's installer buttons call it (its RefitPlugin).</summary>
    private const string OpenLabel = "Sorcha.Open";

    [PluginService]
    private static IDalamudPluginInterface PluginInterface { get; set; } = null!;

    [PluginService]
    private static ICommandManager CommandManager { get; set; } = null!;

    [PluginService]
    private static IClientState ClientState { get; set; } = null!;

    [PluginService]
    private static IObjectTable ObjectTable { get; set; } = null!;

    [PluginService]
    private static IGameGui GameGui { get; set; } = null!;

    [PluginService]
    private static IChatGui ChatGui { get; set; } = null!;

    [PluginService]
    private static IPluginLog Log { get; set; } = null!;

    [PluginService]
    private static ITextureProvider TextureProvider { get; set; } = null!;

    [PluginService]
    private static ITextureReadbackProvider TextureReadback { get; set; } = null!;

    [PluginService]
    private static IDataManager DataManager { get; set; } = null!;

    [PluginService]
    private static IFramework Framework { get; set; } = null!;

    [PluginService]
    private static IKeyState KeyState { get; set; } = null!;

    private readonly BrioPreview brio;
    private readonly ChatTwoBridge chatTwo;
    private readonly GlamourerPreview glamourer;
    private readonly PenumbraPreview preview;
    private readonly SorchaWindow window;
    private readonly ICallGateProvider<object> openProvider;
    // Every live test by its /sorcha test name, in the order the help lists them; tools\Invoke-SorchaHarness.ps1 runs
    // them by these names.
    private readonly (string Name, Action Start)[] tests;
    private readonly CancellationTokenSource warmupCancellation = new();
    private readonly Task warmup;

    public Plugin()
    {
#if DEBUG
        SelfChecks.RunAll();
#endif
        var log = new RecentLog(Log);
        brio = new BrioPreview(PluginInterface, ClientState, ObjectTable, GameGui, log);
        chatTwo = new ChatTwoBridge(PluginInterface, CommandManager, log);
        glamourer = new GlamourerPreview(PluginInterface, DataManager, log);
        preview = new PenumbraPreview(PluginInterface, DataManager, log);
        window = new SorchaWindow(PluginInterface, preview, glamourer, brio, chatTwo, ObjectTable, TextureProvider, TextureReadback, ChatGui, CommandManager, KeyState, DataManager, log);
        tests = PluginInterface.IsDev ?
        [
            ("presentation", window.StartPresentationTest),
            ("guided", window.StartGuidedTest),
            ("recipe", window.StartRecipeTest),
            ("pose", window.StartPoseTest),
            ("open", window.StartOpenTest),
            ("stage", window.StartStageTest),
            ("wear", window.StartWearTest),
            ("edit", window.StartEditTest),
            ("command", window.StartWearCommandTest),
            ("browse", window.StartBrowseTest),
            ("arrival", window.StartArrivalTest),
            ("tryout", window.StartTryoutTest),
            ("texture", window.StartTextureTest),
            ("dawntrail", window.StartDawntrailTest),
            ("ears", window.StartEarsTest),
            ("outfit", window.StartOutfitTest),
            ("covered", window.StartCoveredTest),
            ("tattoo", window.StartTattooTest),
            ("xma", window.StartXmaTest),
            ("required", window.StartRequiredTest),
            ("heliosphere", window.StartHeliosphereTest),
            ("mega", window.StartMegaTest),
            ("drive", window.StartDriveTest),
            ("patreon", window.StartPatreonTest),
            ("hosts", window.StartHostSurveyTest),
            ("files", window.StartFilesTest),
            ("clone", window.StartCloneTest),
            ("height", window.StartHeightTest),
            ("fit", window.StartFitTest),
            ("firstfit", window.StartFirstFitTest),
            ("recolor", window.StartRecolorTest),
            ("clothes", window.StartClothesTest),
            ("clothes 2", () => window.StartClothesTest(2)),
            ("emote", window.StartEmoteTest),
            ("companions", window.StartCompanionsTest),
            ("animation", window.StartAnimationTest),
            ("idle", window.StartIdleTest),
            ("effect", window.StartEffectTest),
            ("pair", window.StartPairTest),
            ("parts", window.StartPartsTest),
            ("duet", window.StartDuetTest),
            ("couple", window.StartCoupleTest),
            ("bust", window.StartBustTest),
            ("demo", window.StartDemoTest),
            ("share", window.StartShareTest),
        ] : [];
        PluginInterface.UiBuilder.DisableGposeUiHide = true;
        PluginInterface.UiBuilder.DisableUserUiHide = true;

        CommandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = PluginInterface.IsDev
                ? "Open Sorcha, wear a saved look (wear <look name>), take off a worn look (takeoff), share your looks with sync pairs (share on|off) or read your target's (share check), restore the native UI, copy a problem report (report), run doctor and live tests, or report frame costs (audit)."
                : "Open Sorcha, wear a saved look (wear <look name>), take off a worn look (takeoff), share your looks with sync pairs (share on|off) or read your target's (share check), restore the native UI, check its dependencies (doctor), or copy a problem report (report).",
        });

        PluginInterface.UiBuilder.Draw += window.Draw;
        Framework.Update += window.Update;
        PluginInterface.UiBuilder.OpenConfigUi += window.Open;
        PluginInterface.UiBuilder.OpenMainUi += window.Open;
        openProvider = PluginInterface.GetIpcProvider<object>(OpenLabel);
        openProvider.RegisterAction(window.Open);
        warmup = CodeWarmup.Start(Log, warmupCancellation.Token);
        Log.Information("Sorcha loaded.");
    }

    public void Dispose()
    {
        // Stop compiling before the plugin's code is unloaded.
        warmupCancellation.Cancel();
        try
        {
            warmup.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
            // A cancelled warmup has nothing to report.
        }
        warmupCancellation.Dispose();
        PluginInterface.UiBuilder.Draw -= window.Draw;
        Framework.Update -= window.Update;
        PluginInterface.UiBuilder.OpenConfigUi -= window.Open;
        PluginInterface.UiBuilder.OpenMainUi -= window.Open;
        openProvider.UnregisterAction();
        CommandManager.RemoveHandler(CommandName);
        window.Dispose();
        preview.Dispose();
    }

    private void OnCommand(string command, string arguments)
    {
        var argument = arguments.Trim().ToLowerInvariant();
        // The live tests change the real character and install or delete mods, and they expect the fixture mods, so
        // only a dev plugin (the local build tools\Invoke-SorchaHarness.ps1 drives) runs them.
        if (argument == "test" || argument.StartsWith("test ", StringComparison.Ordinal))
        {
            if (PluginInterface.IsDev && FindTest(argument["test".Length..].Trim()) is { } start)
            {
                start();
                return;
            }
            argument = "help";
        }
        // The look's name keeps its case for the messages; matching ignores it (LookByName).
        if (argument == "wear" || argument.StartsWith("wear ", StringComparison.Ordinal))
        {
            window.WearLookByCommand(arguments.Trim()["wear".Length..]);
            return;
        }
        switch (argument)
        {
            case "":
                window.Toggle();
                break;
            case "doctor":
                window.RunDoctor();
                break;
            case "report":
                window.ReportByCommand();
                break;
            case "takeoff":
            case "take off":
                window.TakeOffWornRecipe();
                break;
            case "share on":
                window.SetLookSharing(true);
                break;
            case "share off":
                window.SetLookSharing(false);
                break;
            case "share check":
                window.CheckTargetShare();
                break;
            case "audit" when PluginInterface.IsDev:
                window.ReportAudit();
                break;
            case "restore ui":
                ChatGui.Print(brio.ShowNativeUi()
                    ? "[Sorcha] Native UI restored."
                    : "[Sorcha] Native UI restoration failed.");
                break;
            default:
                var testCommands = PluginInterface.IsDev ? string.Concat(tests.Select(test => $", /sorcha test {test.Name}")) + ", /sorcha audit" : string.Empty;
                ChatGui.Print($"[Sorcha] Use /sorcha, /sorcha wear <look name>, /sorcha takeoff, /sorcha share on|off|check, /sorcha doctor, /sorcha report{testCommands}, or /sorcha restore ui.");
                break;
        }
    }

    // "test" alone is the presentation test; "pair <XIV Mod Archive id>" runs the pair test on that mod and
    // "pair <words> with <words>" on two installed mods, "required <XIV Mod
    // Archive id>" the required test on that mod's page, and "couple <XIV Mod Archive id> [...]" the couple test with the
    // options CoupleTestOptions reads.
    private Action? FindTest(string name)
    {
        name = name.Length == 0 ? "presentation" : name;
        if (ModIdAfter(name, "pair ") is { } pairModId)
            return () => window.StartPairTest(pairModId);
        if (name.StartsWith("pair ", StringComparison.Ordinal) && SorchaWindow.InstalledPairOf(name["pair ".Length..]) is { } installed)
            return () => window.StartPairTest(installed.Actor, installed.Partner);
        if (ModIdAfter(name, "required ") is { } requiredModId)
            return () => window.StartRequiredTest(requiredModId);
        if (name.StartsWith("couple ", StringComparison.Ordinal) && CoupleTestOptions.Parse(name["couple ".Length..]) is { } coupleOptions)
            return () => window.StartCoupleTest(coupleOptions);
        if (name.StartsWith("fit ", StringComparison.Ordinal))
            return () => window.StartFitTest(name["fit ".Length..].Trim());
        if (name.StartsWith("firstfit ", StringComparison.Ordinal))
            return () => window.StartFirstFitTest(name["firstfit ".Length..].Trim());
        if (name.StartsWith("skinfit ", StringComparison.Ordinal))
            return () => window.StartSkinFitTest(name["skinfit ".Length..].Trim());
        return tests.FirstOrDefault(test => test.Name == name).Start;
    }

    private static string? ModIdAfter(string name, string prefix)
        => name.StartsWith(prefix, StringComparison.Ordinal) && name[prefix.Length..].Trim() is { Length: > 0 and <= 9 } modId && modId.All(char.IsAsciiDigit)
            ? modId
            : null;
}
