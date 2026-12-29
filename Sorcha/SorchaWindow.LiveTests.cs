namespace Sorcha;

// Shared in-game diagnostics: /sorcha doctor, the installed fixture catalog, and live-test preconditions.
internal sealed partial class SorchaWindow
{
    private const ulong PresentationTestTimeoutFrames = 1800;
    private const ulong LongTestTimeoutFrames = 3600;
    // Live probes leave the model time to redraw independently of the studio's fades.
    private const ulong TestPreviewFrames = 30;

    private const string PresentationTestMod = "Black Battel 2.0";
    private static readonly (string Name, string Role, ModCategory Expected)[] TestFixtures =
    [
        ("The Body SE", "body base", ModCategory.Body),
        ("The Body SE-X", "body add-on", ModCategory.Body),
        (PresentationTestMod, "tattoo", ModCategory.Tattoos),
        ("Mimi's Casual Set", "clothing", ModCategory.Clothing),
        ("Jae Cut for Male Au Ra", "hair", ModCategory.Hair),
        ("JawSurgeryMod", "chin", ModCategory.Chin),
        ("Au ra height", "body scale", ModCategory.Body),
        ("Educand's Slacks", "legs", ModCategory.Legs),
        ("Isle Vacationer's Shirt", "chest", ModCategory.Chest),
        ("Classic Paladin skill remake", "non-cosmetic skill", ModCategory.Other),
    ];

    // What every player's Sorcha needs, for the doctor and a problem report; penumbraAvailable: whether its mod list was read.
    private List<(string Label, bool Passed, string Detail)> Diagnose(bool penumbraAvailable)
    {
        var checks = new List<(string Label, bool Passed, string Detail)>();
        var plugins = pluginInterface.InstalledPlugins;

        foreach (var required in RequiredPlugins)
            AddPluginCheck(required.InternalName, required.Name);

        var chatApiAvailable = chatTwo.TryGetVisibility(out var chatVisible);
        // Chat 2 is optional: without it the studio opens with no chat, so its absence passes.
        checks.Add(("Chat 2 IPC", true, chatApiAvailable ? (chatVisible ? "visible" : "available, currently hidden") : "not running (optional)"));

        var refitInstalls = refitInstall.Probe();
        checks.Add(("Sorcha Refit installs", refitInstalls.Reachable, refitInstalls.Detail));

        var brioDiagnostics = brio.Diagnose();
        checks.Add((
            "Brio IPC",
            !brio.IsGPosing || brioDiagnostics.ApiAvailable,
            brio.IsGPosing ? (brioDiagnostics.ApiAvailable ? "available" : "unavailable") : "deferred until GPose"));
        checks.Add((
            "Local GPose actor",
            !brio.IsGPosing || brioDiagnostics.LocalActorMatches == 1,
            brio.IsGPosing ? $"{brioDiagnostics.LocalActorMatches} match(es)" : "deferred until GPose"));

        checks.Add(("Penumbra catalog", penumbraAvailable, penumbraAvailable ? $"{preview.Mods.Count} installed mods" : "unavailable"));
        return checks;

        void AddPluginCheck(string internalName, string label)
        {
            var plugin = plugins.FirstOrDefault(candidate => candidate.InternalName == internalName);
            checks.Add((
                $"{label} plugin",
                plugin?.IsLoaded == true,
                plugin is null ? "not installed" : plugin.IsLoaded ? $"loaded ({plugin.Version})" : "installed, disabled"));
        }
    }

    public void RunDoctor()
    {
        var checks = Diagnose(preview.Refresh());
        // The fixtures are a development machine's installed test mods; a published copy checks only what every player needs.
        foreach (var fixture in pluginInterface.IsDev ? TestFixtures : [])
        {
            var mod = FindTestMod(fixture.Name);
            var categorized = mod is not null && (mod.Categories & fixture.Expected) != 0;
            checks.Add((
                $"Fixture: {fixture.Role}",
                categorized,
                mod is null ? "missing" : $"{mod.Name} ({ModCatalog.Label(mod.Categories)})"));
        }

        foreach (var check in checks)
        {
            var outcome = check.Passed ? "PASS" : "FAIL";
            chatGui.Print($"[Sorcha doctor] {outcome} - {check.Label}: {check.Detail}");
            Trace($"doctor.{check.Label}", check.Passed, check.Detail);
        }

        var passed = checks.Count(check => check.Passed);
        chatGui.Print($"[Sorcha doctor] {passed}/{checks.Count} checks passed. Sanitized details were written to dalamud.log.");
        Trace("doctor.summary", passed == checks.Count, $"{passed}/{checks.Count} checks passed.");
    }

    // The same predicate gates the step and suppresses drafts and online searches during tests.
    // Bind once in dev builds. Calling idle steps would compile them on the first game frame.
    private sealed record LiveStep(Func<bool> Running, Action Advance);
    private readonly LiveStep[] testSteps;

    private LiveStep[] CreateTestSteps() =>
    [
        new(() => presentationTestStep != PresentationTestStep.Idle, AdvancePresentationTest),
        new(() => guidedTestStep != GuidedTestStep.Idle, AdvanceGuidedTest),
        new(() => recipeTestStep != RecipeTestStep.Idle, AdvanceRecipeTest),
        new(() => poseTestStep != PoseTestStep.Idle, AdvancePoseTest),
        new(() => openTestStep != OpenTestStep.Idle, AdvanceOpenTest),
        new(() => stageTestStep != StageTestStep.Idle, AdvanceStageTest),
        new(() => wearTestStep != WearTestStep.Idle, AdvanceWearTest),
        new(() => editTestStep != EditTestStep.Idle, AdvanceEditTest),
        new(() => browseTestStep != BrowseTestStep.Idle, AdvanceBrowseTest),
        new(() => arrivalTestStep != ArrivalTestStep.Idle, AdvanceArrivalTest),
        new(() => tryoutTestStep != TryoutTestStep.Idle, AdvanceTryoutTest),
        new(() => xmaTestStep != XmaTestStep.Idle, AdvanceXmaTest),
        new(() => requiredTestStep != RequiredTestStep.Idle, AdvanceRequiredTest),
        new(() => heliosphereTestStep != HeliosphereTestStep.Idle, AdvanceHeliosphereTest),
        new(() => megaTestStep != MegaTestStep.Idle, AdvanceMegaTest),
        new(() => driveTestStep != DriveTestStep.Idle, AdvanceDriveTest),
        new(() => patreonTestStep != PatreonTestStep.Idle, AdvancePatreonTest),
        new(() => hostSurvey is not null, AdvanceHostSurveyTest),
        new(() => recolorTestStep != RecolorTestStep.Idle, AdvanceRecolorTest),
        new(() => clothesTestStep != ClothesTestStep.Idle, AdvanceClothesTest),
        new(() => emoteTestStep != EmoteTestStep.Idle, AdvanceEmoteTest),
        new(() => companionTest != CompanionTestStep.Idle, AdvanceCompanionsTest),
        new(() => animationTestStep != AnimationTestStep.Idle, AdvanceAnimationTest),
        new(() => pairTestStep != PairTestStep.Idle, AdvancePairTest),
        new(() => coupleTestStep != CoupleTestStep.Idle, AdvanceCoupleTest),
        new(() => bustTestStep != BustTestStep.Idle, AdvanceBustTest),
        new(() => demoTestStep != DemoTestStep.Idle, AdvanceDemoTest),
        new(() => earsTestStep != EarsTestStep.Idle, AdvanceEarsTest),
        new(() => outfitTestStep != OutfitTestStep.Idle, AdvanceOutfitTest),
        new(() => coveredTestStep != CoveredTestStep.Idle, AdvanceCoveredTest),
        new(() => shareTestStep != ShareTestStep.Idle, AdvanceShareTest),
        new(() => commandTestStep != CommandTestStep.Idle, AdvanceCommandTest),
        new(() => fitTestStep != FitTestStep.Idle, AdvanceFitTest),
        new(() => skinFitTestStep != SkinFitTestStep.Idle, AdvanceSkinFitTest),
        new(() => firstFitTestStep != FirstFitTestStep.Idle, AdvanceFirstFitTest),
    ];

    private bool IsTestRunning => Array.Exists(testSteps, static step => step.Running());

    private void AdvanceTests()
    {
        foreach (var step in testSteps)
            if (step.Running())
                step.Advance();
    }

    // The studio layers a test previewed, top first: a worn look's mods are studio layers too (PenumbraPreview.ActiveLayers).
    private RecipeLayer[] TestPreviewedLayers()
        => [.. preview.ActiveLayers.Where(layer => !preview.WornLayers.Any(worn => IsSelectedMod(worn.ModDirectory, layer.ModDirectory)))];

    // Every live test starts from a closed studio outside GPose with the HUD visible, so it can verify that
    // state comes back. A refusal is printed and traced as the test's FAIL finish, which tools\Invoke-SorchaHarness.ps1 reads.
    private bool CanStartTest(string prefix, string traceName)
    {
        var refusal =
            IsTestRunning
                ? "A Sorcha test is already running."
            : SharedDownloadBusy || RecipeBusy
                ? "Wait for the current download or save to finish before starting a clean test."
            : savedDraft is not null
                ? "Restore or discard the unsaved look in the studio before starting a clean test."
            : isOpen || brio.IsGPosing || preview.IsActive || glamourer.IsActive
                ? "Close the current Sorcha/GPose session before starting a clean test."
            : brio.NativeUiHidden
                ? "Show the native UI before starting so restoration can be verified."
            : null;
        if (refusal is null)
            return true;

        chatGui.Print($"{prefix} FAIL - {refusal}");
        Trace($"test.{traceName}.finish", false, refusal);
        return false;
    }

    // Fixtures match by name fragment because creators rename packages ("[HS] The Body SE (Default)").
    // "The Body SE" is also a prefix of the separate "The Body SE-X" fixture, which it must not match.
    private ModChoice? FindTestMod(string name)
        => preview.Mods.FirstOrDefault(mod =>
            (mod.Name.Contains(name, StringComparison.OrdinalIgnoreCase) || mod.Directory.Contains(name, StringComparison.OrdinalIgnoreCase)) &&
            (name != "The Body SE" || !mod.Name.Contains("The Body SE-", StringComparison.OrdinalIgnoreCase)));

    // A tattoo whose textures the studio actor loads now (FitsBody, the Installed list's rule), the tattoo fixture first.
    // The fixture only replaces male bodies' bare-torso textures in The Body SE, and the player's body mod or a worn look
    // can change race and body so that the fixture never loads (the pose and wear tests). A worn look's own mods are left
    // out: the tests count only their own layers.
    private ModChoice? FittingTestTattoo()
    {
        if (brio.Actor is not { } actor)
            return null;
        var loaded = preview.LoadedGamePaths(actor);
        return preview.Mods
            .Where(mod => (mod.Categories & ModCategory.Tattoos) != 0
                && !preview.WornLayers.Any(worn => IsSelectedMod(worn.ModDirectory, mod.Directory)))
            .OrderByDescending(mod => mod.Name.Contains(PresentationTestMod, StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault(mod => FitsBody(mod, loaded) == true);
    }
}
