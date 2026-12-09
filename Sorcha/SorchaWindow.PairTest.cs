using System.Collections.Concurrent;
using System.Diagnostics;

namespace Sorcha;

// /sorcha test pair: an emote made for two, with a partner (SorchaWindow.Partner.cs). Reads XIV Mod Archive's page for
// "Waltz Dance for Couples" (PairTestModId: /tdance for a male and a female dancer), downloads its package the way a card
// click does into a test folder, and, unless the player already has it, installs it through Penumbra with the studio
// open. Previews it from its card, which plays its emote, then presses Add partner and requires: a partner of the other
// gender with the actor's gender unchanged, the partner on its own temporary collection with the actor still on its
// own, both actors on the emote's loop, the partner on the actor's spot and facing, and the partner loading animation
// files from the mod. It holds the dance 12 s for a recording (tools\Record-Sorcha.ps1 -Test pair), removes the
// partner, exits, and deletes the mod again if the test installed it. It downloads a real mod, so it runs only by name.
// /sorcha test parts runs the same steps on "Making out" (PartsTestModId), whose two parts are options of one group of
// the chair-sitting pose (AnimationLayout.Parts): the actor previews the group's first option with animations, the
// partner gets the second the way the details panel's dropdown sets it (partnerParts), and the test requires the actor
// served its option's file and the partner loading its own option's files and none of the actor's. /sorcha test duet
// runs them on two generated mods, a dance and a pose, the partner holding the second's pose (SorchaWindow.DuetTest.cs).
internal sealed partial class SorchaWindow
{
    private enum PairTestKind
    {
        Waltz,
        Parts,
        Duet,
    }

    private enum PairTestStep
    {
        Idle,
        ReadingPage,
        Preparing,
        WaitingForStudio,
        WaitingForArrival,
        WaitingForPlay,
        WaitingForPartner,
        Dancing,
        WaitingForExit,
        WaitingForRemoval,
    }

    private const string PairTestModId = "43160";
    private const string PartsTestModId = "90691";
    private static readonly TimeSpan PairTestLimit = TimeSpan.FromMinutes(4);
    private static readonly TimeSpan PairTestWait = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan PairTestHold = TimeSpan.FromSeconds(12);
    // The partner stands on the actor's spot: its model may be off by no more than this.
    private const float PairTestMaxMeters = 0.01f;
    private const float PairTestMaxDegrees = 1f;

    private PairTestStep pairTestStep;
    private long pairTestStarted;
    private long pairTestWaitStarted;
    private Task<string>? pairTestPage;
    private Task<PreparedPackage>? pairTestPrepare;
    private PreparedPackage? pairTestPackage;
    private string pairTestFolder = string.Empty;
    // Whether the test installed the mod, and so deletes it at the end.
    private bool pairTestInstalls;
    private int? pairTestActorGender;
    private IDisposable? pairTestWatch;
    // Animation files Penumbra resolved for the partner: game path and where it was served from.
    private readonly ConcurrentQueue<(string GamePath, string FullPath)> pairTestResolves = new();
    private readonly List<string> pairTestFindings = [];
    private PairTestKind pairTestKind;
    // The parts test: the full paths of the actor's and the partner's option files.
    private HashSet<string> pairTestActorFiles = [];
    private HashSet<string> pairTestPartnerFiles = [];

    private bool IsPartsTest => pairTestKind == PairTestKind.Parts;

    private string PairTestLabel => PairTestLabelOf(pairTestKind);

    private static string PairTestLabelOf(PairTestKind kind)
        => kind switch { PairTestKind.Parts => "[Sorcha parts]", PairTestKind.Duet => "[Sorcha duet]", _ => "[Sorcha pair]" };

    public void StartPairTest() => BeginPairTest(PairTestKind.Waltz);

    public void StartPartsTest() => BeginPairTest(PairTestKind.Parts);

    public void StartDuetTest() => BeginPairTest(PairTestKind.Duet);

    private void BeginPairTest(PairTestKind kind)
    {
        // The kind is set only once the test may start: a refused start leaves a running test's label alone.
        if (!CanStartTest(PairTestLabelOf(kind), "pair"))
            return;
        pairTestKind = kind;
        pairTestActorFiles = [];
        pairTestPartnerFiles = [];
        pairTestStarted = Stopwatch.GetTimestamp();
        pairTestFolder = Path.Combine(pluginInterface.GetPluginConfigDirectory(), "pair-test");
        pairTestPackage = null;
        duetTestPartnerPackage = null;
        pairTestInstalls = false;
        pairTestActorGender = null;
        pairTestFindings.Clear();
        pairTestResolves.Clear();
        if (kind == PairTestKind.Duet)
        {
            // Its mod is written for the studio actor's race, so the studio opens first.
            pairTestInstalls = true;
            Trace("test.pair.start", true, "Opening the studio to write a dance mod and a pose mod for the actor's race.");
            chatGui.Print($"{PairTestLabel} Trying a couple split into two mods, the partner playing from the second, then removing what the test added.");
            Open();
            pairTestStep = PairTestStep.WaitingForStudio;
            return;
        }
        var parts = kind == PairTestKind.Parts;
        var modId = parts ? PartsTestModId : PairTestModId;
        pairTestPage = xma.GetJsonAsync($"/modid/{modId}?json=true", CancellationToken.None);
        Trace("test.pair.start", true, $"Reading mod {modId}'s page from XIV Mod Archive.");
        chatGui.Print(parts
            ? $"{PairTestLabel} Trying a two-part pose from XIV Mod Archive with the partner on the other part, then removing what the test added."
            : $"{PairTestLabel} Trying a couple dance from XIV Mod Archive with a partner, then removing what the test added.");
        pairTestStep = PairTestStep.ReadingPage;
    }

    private void AdvancePairTest()
    {
        if (pairTestStep == PairTestStep.Idle)
            return;
        if (Stopwatch.GetElapsedTime(pairTestStarted) > PairTestLimit)
        {
            FailPairTest($"Timed out ({pairTestStep}). {actionStatus}");
            return;
        }

        var frame = pluginInterface.UiBuilder.FrameCount;
        switch (pairTestStep)
        {
            case PairTestStep.ReadingPage:
                if (pairTestPage is not { IsCompleted: true } page)
                    return;
                pairTestPage = null;
                if (!page.IsCompletedSuccessfully || XmaSearch.ReadMod(page.Result) is not { } listed)
                {
                    FailPairTest(page.IsCompletedSuccessfully
                        ? "The mod page did not map onto a one-click mod."
                        : $"The mod page could not be read: {page.Exception?.GetBaseException().GetType().Name}.");
                    return;
                }
                // Its own id and folder, so the player's copy of the mod's file and record stay untouched.
                var testMod = listed with { Id = $"test-{listed.Id}" };
                var entry = new OnlineEntry(testMod, OnlineCatalog.DisplayText(testMod.Name), pairTestFolder,
                    Path.Combine(pairTestFolder, "packages", testMod.Id, testMod.File.Name), false,
                    new PackageReport(PackageKind.Unsupported, string.Empty, [], null, "Not downloaded yet."), null);
                pairTestPrepare = online.PrepareAsync(entry, null, _ => { }, CancellationToken.None);
                Trace("test.pair.page", true, $"Mod page read: {Path.GetExtension(testMod.File.Name).ToLowerInvariant()} file under {ModCatalog.Label(testMod.Parts)}.");
                pairTestStep = PairTestStep.Preparing;
                break;

            case PairTestStep.Preparing:
                if (pairTestPrepare is not { IsCompleted: true } prepare)
                    return;
                pairTestPrepare = null;
                if (!prepare.IsCompletedSuccessfully)
                {
                    FailPairTest($"The package could not be prepared: {prepare.Exception?.GetBaseException().GetType().Name}.");
                    return;
                }
                pairTestPackage = prepare.Result;
                preview.Refresh();
                pairTestInstalls = FindPairTestMod() is null;
                Trace("test.pair.package", true, pairTestInstalls
                    ? $"Downloaded and checked ({pairTestPackage.Bytes / 1024} KB); the test installs it."
                    : "Downloaded and checked; the mod is already installed, so the test uses it and leaves it.");
                Open();
                pairTestStep = PairTestStep.WaitingForStudio;
                break;

            case PairTestStep.WaitingForStudio:
                if (!brio.IsActive || studioSettledFrame == 0 || frame < studioSettledFrame + 30)
                    return;
                if (pairTestKind == PairTestKind.Duet && !WriteDuetTestPackage())
                    return;
                if (pairTestInstalls && !PairTestPackages().All(package => preview.InstallPackage(package.Path)))
                {
                    FailPairTest("Penumbra did not accept the package.");
                    return;
                }
                pairTestWaitStarted = Stopwatch.GetTimestamp();
                pairTestStep = PairTestStep.WaitingForArrival;
                break;

            case PairTestStep.WaitingForArrival:
                if (FindPairTestMod() is not { } mod || PairTestMods().Count() < PairTestPackages().Count())
                {
                    if (Stopwatch.GetElapsedTime(pairTestWaitStarted) > PairTestWait)
                        FailPairTest("The mod did not arrive in the studio within 30 s.");
                    return;
                }
                // A pose mod plays its pose (ReplacedPose), which only the preview's redraw tells.
                var listedEmote = emotes.For(mod);
                if (mod.Categories != ModCategory.Emotes || listedEmote is null && !IsPartsTest)
                {
                    FailPairTest($"The mod was listed under {ModCatalog.Label(mod.Categories)} with emote rows [{string.Join(", ", mod.EmoteIds)}], not as an emote mod.");
                    return;
                }
                Trace("test.pair.listed", true, $"Listed under Emotes; Penumbra names {listedEmote?.Command ?? "no emote"} (emote rows [{string.Join(", ", mod.EmoteIds)}]).");
                OpenModCard(mod);
                if (IsPartsTest && !PickPartsTestOptions(mod) || pairTestKind == PairTestKind.Duet && !PickDuetTestEmote(mod))
                    return;
                if (!PreviewMod(mod) || !IsPreviewed(mod))
                {
                    FailPairTest($"The mod's preview failed: {actionStatus}");
                    return;
                }
                pairTestWaitStarted = Stopwatch.GetTimestamp();
                pairTestStep = PairTestStep.WaitingForPlay;
                break;

            case PairTestStep.WaitingForPlay:
                if (playingEmote is null)
                {
                    if (Stopwatch.GetElapsedTime(pairTestWaitStarted) > TimeSpan.FromSeconds(6))
                        FailPairTest($"The preview did not play its emote ({DescribeStance(brio.ReadLocalActorStance())}).");
                    return;
                }
                pairTestActorGender = brio.Actor is { } actor ? glamourer.ValueOf((int)actor.ObjectIndex, "Gender") : null;
                if (!AddPartner(FindPairTestMod()!) || brio.Partner is not { } partner)
                {
                    FailPairTest($"Add partner failed: {actionStatus}");
                    return;
                }
                var address = partner.Address;
                pairTestWatch = preview.WatchResolves((gameObject, gamePath, fullPath) =>
                {
                    if (gameObject == address && gamePath.EndsWith(".pap", StringComparison.OrdinalIgnoreCase))
                        pairTestResolves.Enqueue((gamePath, fullPath));
                });
                Trace("test.pair.added", true, $"Partner spawned; Penumbra's cutscene parent for it was {(preview.PartnerParentBefore == -1 ? "none" : preview.PartnerParentBefore == 0 ? "the player" : "another actor")} before Sorcha cut it loose.");
                pairTestWaitStarted = Stopwatch.GetTimestamp();
                pairTestStep = PairTestStep.WaitingForPartner;
                break;

            case PairTestStep.WaitingForPartner:
                if (partnerStage != PartnerStage.Dancing)
                {
                    if (partnerMod is null)
                        FailPairTest($"The partner was removed: {actionStatus}");
                    else if (Stopwatch.GetElapsedTime(pairTestWaitStarted) > TimeSpan.FromSeconds(10))
                        FailPairTest($"The partner did not start the emote ({partnerStage}, drawn {brio.IsPartnerDrawn()}, {DescribeStance(brio.ReadPartnerStance())}).");
                    return;
                }
                if (CheckPairTestPartner() is { } problem)
                {
                    FailPairTest(problem);
                    return;
                }
                Trace("test.pair.view", true, $"Both dance; holding {PairTestHold.TotalSeconds:F0} s for a recording.");
                pairTestWaitStarted = Stopwatch.GetTimestamp();
                pairTestStep = PairTestStep.Dancing;
                break;

            case PairTestStep.Dancing:
                if (Stopwatch.GetElapsedTime(pairTestWaitStarted) < PairTestHold)
                {
                    if (brio.PartnerOffset() is { } drift && (drift.Meters > PairTestMaxMeters || drift.Degrees > PairTestMaxDegrees))
                        FailPairTest($"The partner drifted off the actor's spot while dancing ({drift.Meters:F3} m, {drift.Degrees:F1} degrees).");
                    return;
                }
                var served = DrainPairResolves();
                // A game file resolves to its own game path; a mod's file to a path on disk.
                var fromMod = served.Count(resolve => !resolve.FullPath.Replace('\\', '/').Equals(resolve.GamePath, StringComparison.OrdinalIgnoreCase));
                if (fromMod == 0)
                {
                    FailPairTest($"Penumbra served the partner {served.Count} animation file(s), none from the mod.");
                    return;
                }
                pairTestFindings.Add($"{fromMod} of the partner's {served.Count} animation loads came from the mod");
                if (IsPartsTest)
                {
                    var own = served.Count(resolve => pairTestPartnerFiles.Contains(FullPathOf(resolve.FullPath)));
                    var actors = served.Count(resolve => pairTestActorFiles.Contains(FullPathOf(resolve.FullPath)));
                    if (own == 0 || actors > 0)
                    {
                        FailPairTest($"The partner loaded {own} file(s) of its own option and {actors} of the actor's; it needs its own only.");
                        return;
                    }
                    pairTestFindings.Add($"{own} of them from the partner's own option, none from the actor's");
                }
                if (pairTestKind == PairTestKind.Duet && CheckDuetTestResolves(served) is { } missing)
                {
                    FailPairTest(missing);
                    return;
                }
                StopPairWatch();
                if (!RemovePartner() || brio.Partner is not null)
                {
                    FailPairTest("Remove partner left the partner or its collection.");
                    return;
                }
                Trace("test.pair.removed", true, "The partner and its collection are gone.");
                Close();
                pairTestStep = PairTestStep.WaitingForExit;
                break;

            case PairTestStep.WaitingForExit:
                if (isOpen || !IsSessionRestored || brio.IsGPosing)
                    return;
                if (!pairTestInstalls)
                {
                    FinishPairTest();
                    return;
                }
                preview.Refresh();
                if (!PairTestMods().Any() || !PairTestMods().ToArray().All(preview.RemoveFromLibrary))
                {
                    FailPairTest("Penumbra did not accept deleting the mod.");
                    return;
                }
                pairTestStep = PairTestStep.WaitingForRemoval;
                break;

            case PairTestStep.WaitingForRemoval:
                if (frame % 30 != 0)
                    return;
                preview.Refresh();
                if (!PairTestMods().Any())
                    FinishPairTest();
                break;
        }
    }

    // What Add partner must have done, or why not.
    private string? CheckPairTestPartner()
    {
        if (brio.Actor is not { } actor || brio.Partner is not { } partner)
            return "The partner or the actor is gone.";
        var actorIndex = (int)actor.ObjectIndex;
        var partnerIndex = (int)partner.ObjectIndex;
        var partnerGender = glamourer.ValueOf(partnerIndex, "Gender");
        var actorGender = glamourer.ValueOf(actorIndex, "Gender");
        if (partnerGender is null || actorGender is null || partnerGender == actorGender || actorGender != pairTestActorGender)
            return $"Genders: actor {actorGender} (was {pairTestActorGender}), partner {partnerGender}; the partner must be the other one and the actor unchanged.";
        var (own, kept) = preview.PartnerCollections(partnerIndex, actorIndex);
        if (!own || !kept)
            return $"Collections: the partner on its own {own}, the actor kept its own {kept}.";
        var emote = playingEmote!.Emote;
        var partnerEmote = PartnerMotion(playingEmote.ModDirectory, emote);
        if (pairTestKind == PairTestKind.Duet && partnerEmote.Loop == emote.Loop)
            return $"Partner plays was set, yet the partner plays the actor's {emote.Command}.";
        if (brio.ReadPartnerStance() is not { } stance || stance.BaseOverride != partnerEmote.Loop
            || brio.ReadLocalActorStance() is not { } actorStance || actorStance.BaseOverride != emote.Loop)
            return $"Not on actor {emote.Command} and partner {partnerEmote.Command}: actor {DescribeStance(brio.ReadLocalActorStance())}, partner {DescribeStance(brio.ReadPartnerStance())}.";
        if (brio.PartnerOffset() is not { } offset || offset.Meters > PairTestMaxMeters || offset.Degrees > PairTestMaxDegrees)
            return $"The partner is not on the actor's spot ({(brio.PartnerOffset() is { } gap ? $"{gap.Meters:F3} m, {gap.Degrees:F1} degrees" : "unreadable")}).";
        if (IsPartsTest && (brio.ActorRaceSexId() is not { } race || emotes.LoopFile(emote, race) is not { } loop
            || preview.ServedToPreviewActor(loop) is not { } actorServed || !pairTestActorFiles.Contains(FullPathOf(actorServed))))
            return $"The actor is not served its own option's file for {emote.Name}.";
        pairTestFindings.Add(partnerEmote == emote
            ? $"actor model c{brio.ActorRaceSexId():D4}, partner c{brio.PartnerRaceSexId():D4}, both on {emote.Command}"
            : $"actor model c{brio.ActorRaceSexId():D4} on {emote.Command}, partner c{brio.PartnerRaceSexId():D4} on {partnerEmote.Command}");
        return null;
    }

    // The parts test's options: the actor on the first option of the mod's part group that has animations, the partner
    // on the second, set as the details panel's dropdowns set them.
    private bool PickPartsTestOptions(ModChoice mod)
    {
        if (preview.PartsOf(mod) is not [var group, ..]
            || group.Options.Where(option => option.Animations.Count > 0).Take(2).ToArray() is not [var actorPart, var partnerPart]
            || preview.FolderOf(mod.Directory) is not { } folder)
        {
            FailPairTest("The mod has no option group with two parts.");
            return false;
        }
        selectedOptions[group.Name] = new HashSet<string>([actorPart.Name], StringComparer.Ordinal);
        partnerParts[mod.Directory] = new Dictionary<string, string>(StringComparer.Ordinal) { [group.Name] = partnerPart.Name };
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        HashSet<string> Files(AnimationOption option)
            => new(option.Animations.Values.Select(relative => AnimationLayout.FileIn(root, relative)).OfType<string>(), StringComparer.OrdinalIgnoreCase);
        pairTestActorFiles = Files(actorPart);
        pairTestPartnerFiles = Files(partnerPart);
        if (pairTestActorFiles.Overlaps(pairTestPartnerFiles))
        {
            FailPairTest("The mod's two parts share files, so the test cannot tell them apart.");
            return false;
        }
        Trace("test.pair.parts", true, $"The actor previews \"{actorPart.Name}\" and the partner gets \"{partnerPart.Name}\" of \"{group.Name}\".");
        return true;
    }

    private static string FullPathOf(string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }

    private ModChoice? FindPairTestMod() => pairTestPackage is { } package ? PairTestModNamed(package.ModName) : null;

    // An installed mod by the name its package gives it.
    private ModChoice? PairTestModNamed(string name)
        => preview.Mods.FirstOrDefault(mod => mod.Name.Trim().Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

    // The test's packages: the mod, and for the duet the partner's second mod.
    private IEnumerable<PreparedPackage> PairTestPackages()
        => new[] { pairTestPackage, pairTestKind == PairTestKind.Duet ? duetTestPartnerPackage : null }.OfType<PreparedPackage>();

    // Their installed mods.
    private IEnumerable<ModChoice> PairTestMods()
        => PairTestPackages().Select(package => PairTestModNamed(package.ModName)).OfType<ModChoice>();

    private List<(string GamePath, string FullPath)> DrainPairResolves()
    {
        var drained = new List<(string, string)>();
        while (pairTestResolves.TryDequeue(out var resolve))
            drained.Add(resolve);
        return drained;
    }

    private void StopPairWatch()
    {
        pairTestWatch?.Dispose();
        pairTestWatch = null;
    }

    private void FailPairTest(string detail)
    {
        StopPairWatch();
        var cleaned = !isOpen || RestoreAndStop();
        if (cleaned)
            isOpen = false;
        var removed = true;
        if (pairTestInstalls)
        {
            preview.Refresh();
            removed = PairTestMods().ToArray().All(preview.RemoveFromLibrary);
        }
        Trace("test.pair.finish", false, cleaned && removed ? detail : $"{detail} Cleanup also failed; use Exit, and delete the test's mod in Penumbra if the test installed it.");
        chatGui.Print($"{PairTestLabel} FAIL - {detail} See dalamud.log for the sanitized trace.");
        EndPairTest();
    }

    private void FinishPairTest()
    {
        var detail = $"A partner of the other gender played its part on the actor's spot ({string.Join("; ", pairTestFindings)}); "
            + (pairTestInstalls ? "what the test installed was deleted again." : "the player's copy of the mod was left installed.");
        Trace("test.pair.finish", true, detail);
        chatGui.Print($"{PairTestLabel} PASS - {detail} See dalamud.log for the sanitized trace.");
        EndPairTest();
    }

    private void EndPairTest()
    {
        pairTestStep = PairTestStep.Idle;
        pairTestPage = null;
        pairTestPrepare = null;
        try
        {
            if (Directory.Exists(pairTestFolder))
                Directory.Delete(pairTestFolder, true);
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not delete its pair test files ({ErrorType}).", exception.GetType().Name);
        }
    }
}
