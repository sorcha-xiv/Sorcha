namespace Sorcha;

// Shared in-game diagnostics: /sorcha doctor, the installed fixture catalog, and live-test preconditions.
internal sealed partial class SorchaWindow
{
    private const ulong PresentationTestTimeoutFrames = 1800;
    private const ulong LongTestTimeoutFrames = 3600;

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

    public void RunDoctor()
    {
        var checks = new List<(string Label, bool Passed, string Detail)>();
        var plugins = pluginInterface.InstalledPlugins;

        foreach (var required in RequiredPlugins)
            AddPluginCheck(required.InternalName, required.Name);

        var chatApiAvailable = chatTwo.TryGetVisibility(out var chatVisible);
        // Chat 2 is optional: without it the studio opens with no chat, so its absence passes.
        checks.Add(("Chat 2 IPC", true, chatApiAvailable ? (chatVisible ? "visible" : "available, currently hidden") : "not running (optional)"));

        var brioDiagnostics = brio.Diagnose();
        checks.Add((
            "Brio IPC",
            !brio.IsGPosing || brioDiagnostics.ApiAvailable,
            brio.IsGPosing ? (brioDiagnostics.ApiAvailable ? "available" : "unavailable") : "deferred until GPose"));
        checks.Add((
            "Local GPose actor",
            !brio.IsGPosing || brioDiagnostics.LocalActorMatches == 1,
            brio.IsGPosing ? $"{brioDiagnostics.LocalActorMatches} match(es)" : "deferred until GPose"));

        var penumbraAvailable = preview.Refresh();
        checks.Add(("Penumbra catalog", penumbraAvailable, penumbraAvailable ? $"{preview.Mods.Count} installed mods" : "unavailable"));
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

        void AddPluginCheck(string internalName, string label)
        {
            var plugin = plugins.FirstOrDefault(candidate => candidate.InternalName == internalName);
            checks.Add((
                $"{label} plugin",
                plugin?.IsLoaded == true,
                plugin is null ? "not installed" : plugin.IsLoaded ? $"loaded ({plugin.Version})" : "installed, disabled"));
        }
    }

    // Update steps the tests only while this holds, so a test missing here never advances.
    private bool IsTestRunning =>
        presentationTestStep != PresentationTestStep.Idle ||
        guidedTestStep != GuidedTestStep.Idle ||
        recipeTestStep != RecipeTestStep.Idle ||
        poseTestStep != PoseTestStep.Idle ||
        openTestStep != OpenTestStep.Idle ||
        stageTestStep != StageTestStep.Idle ||
        wearTestStep != WearTestStep.Idle ||
        editTestStep != EditTestStep.Idle ||
        browseTestStep != BrowseTestStep.Idle ||
        arrivalTestStep != ArrivalTestStep.Idle ||
        tryoutTestStep != TryoutTestStep.Idle ||
        xmaTestStep != XmaTestStep.Idle ||
        requiredTestStep != RequiredTestStep.Idle ||
        heliosphereTestStep != HeliosphereTestStep.Idle ||
        megaTestStep != MegaTestStep.Idle ||
        driveTestStep != DriveTestStep.Idle ||
        patreonTestStep != PatreonTestStep.Idle ||
        hostSurvey is not null ||
        recolorTestStep != RecolorTestStep.Idle ||
        clothesTestStep != ClothesTestStep.Idle ||
        emoteTestStep != EmoteTestStep.Idle ||
        companionTest != CompanionTestStep.Idle ||
        animationTestStep != AnimationTestStep.Idle ||
        pairTestStep != PairTestStep.Idle ||
        coupleTestStep != CoupleTestStep.Idle ||
        bustTestStep != BustTestStep.Idle ||
        demoTestStep != DemoTestStep.Idle ||
        earsTestStep != EarsTestStep.Idle ||
        outfitTestStep != OutfitTestStep.Idle ||
        shareTestStep != ShareTestStep.Idle ||
        commandTestStep != CommandTestStep.Idle;

    private void AdvanceTests()
    {
        AdvancePresentationTest();
        AdvanceGuidedTest();
        AdvanceRecipeTest();
        AdvancePoseTest();
        AdvanceOpenTest();
        AdvanceStageTest();
        AdvanceWearTest();
        AdvanceEditTest();
        AdvanceBrowseTest();
        AdvanceArrivalTest();
        AdvanceTryoutTest();
        AdvanceXmaTest();
        AdvanceRequiredTest();
        AdvanceHeliosphereTest();
        AdvanceMegaTest();
        AdvanceDriveTest();
        AdvancePatreonTest();
        AdvanceHostSurveyTest();
        AdvanceRecolorTest();
        AdvanceClothesTest();
        AdvanceEmoteTest();
        AdvanceCompanionsTest();
        AdvanceAnimationTest();
        AdvancePairTest();
        AdvanceCoupleTest();
        AdvanceBustTest();
        AdvanceDemoTest();
        AdvanceEarsTest();
        AdvanceOutfitTest();
        AdvanceShareTest();
        AdvanceCommandTest();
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
}
