using System.Collections.Concurrent;
using System.Diagnostics;
using Dalamud.Game.ClientState.Objects.Types;

namespace Sorcha;

// /sorcha test pair: an emote made for two, with a partner (SorchaWindow.Partner.cs). Reads XIV Mod Archive's page for
// "Waltz Dance for Couples" (PairTestModId: /tdance for a male and a female dancer), downloads its package the way a card
// click does into a test folder, and, unless the player already has it, installs it through Penumbra with the studio
// open. Previews it from its card, which plays its emote, then presses Add partner and requires: a partner of the other
// gender with the actor's gender unchanged, the partner on its own temporary collection with the actor still on its
// own, both actors on the emote's loop, the partner on the actor's spot and facing, and the partner loading animation
// files from the mod. It holds the dance 12 s for a recording (tools\Record-Sorcha.ps1 -Test pair), then tries the
// copied looks of Partner looks like (SorchaWindow.PairCopyTest.cs), removes the partner, exits, and deletes the mod
// again if the test installed it. It downloads a real mod, so it runs only by name.
// /sorcha test parts runs the same steps on "Making out" (PartsTestModId), whose two parts are options of one group of
// the chair-sitting pose (AnimationLayout.Parts): the actor previews the group's first option with animations, the
// partner gets the second the way the details panel's dropdown sets it (partnerParts), and the test requires the actor
// served its option's file and the partner loading its own option's files and none of the actor's. /sorcha test duet
// runs them on two generated mods, a dance and a pose, the partner holding the second's pose (SorchaWindow.DuetTest.cs).
// /sorcha test pair <XIV Mod Archive id> runs the same steps on any couple mod, as a player would try it: the partner
// gets the other option when the mod has a part group of two animated options (as in parts), and an emote or a pose
// both pass. The gender part check of the copies stays the waltz's. /sorcha test pair <words> with <words> runs them on two
// installed mods (SorchaWindow.InstalledPairTest.cs).
internal sealed partial class SorchaWindow
{
    private enum PairTestKind
    {
        Waltz,
        Parts,
        Duet,
        Listed,
        Installed,
    }

    private enum PairTestStep
    {
        Idle,
        ReadingPage,
        ReadingLink,
        Preparing,
        WaitingForStudio,
        WaitingForArrival,
        WaitingForPlay,
        WaitingForPartner,
        Dancing,
        // The saved partner look's background save (SorchaWindow.PairCopyTest.cs).
        SavingCopy,
        WaitingForCopy,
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
    // The game may move a model as its emote starts; the studio puts the partner back on the next frames
    // (BrioPreview.KeepPartnersWithActor), so only a gap that stays is a drift.
    private const int PairTestMaxFramesOff = 3;
    // Scaled to the actor's height, the partner's head may be off by this share of the actor's height.
    private const float PairTestHeightShare = 0.02f;
    // A limb bone may stand off its rest distance from its parent by this share: an animation may move a shoulder a little.
    private const float PairTestLimbShare = 0.1f;

    private PairTestStep pairTestStep;
    private long pairTestStarted;
    private long pairTestWaitStarted;
    private int pairTestFramesOff;
    private Task<string>? pairTestPage;
    // A mod whose file is on Mega, Drive or Patreon, read from the link on its page as the studio reads it.
    private Task<OnlineMod?>? pairTestLinked;
    private Task<PreparedPackage>? pairTestPrepare;
    // The entry being prepared, and whether the test already picked a version of a bundle for it.
    private OnlineEntry? pairTestEntry;
    private bool pairTestPickedVersion;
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
    private string pairTestModId = PairTestModId;
    // Whether the actor and the partner were put on two options of one part group (parts, and a listed mod that has one).
    private bool pairTestParts;
    // The parts test: the full paths of the actor's and the partner's option files.
    private HashSet<string> pairTestActorFiles = [];
    private HashSet<string> pairTestPartnerFiles = [];

    private bool IsPartsTest => pairTestParts;

    private string PairTestLabel => PairTestLabelOf(pairTestKind);

    private static string PairTestLabelOf(PairTestKind kind)
        => kind switch { PairTestKind.Parts => "[Sorcha parts]", PairTestKind.Duet => "[Sorcha duet]", _ => "[Sorcha pair]" };

    public void StartPairTest() => BeginPairTest(PairTestKind.Waltz);

    public void StartPairTest(string modId)
        => BeginPairTest(modId == PairTestModId ? PairTestKind.Waltz : PairTestKind.Listed, modId);

    public void StartPartsTest() => BeginPairTest(PairTestKind.Parts);

    public void StartDuetTest() => BeginPairTest(PairTestKind.Duet);

    private void BeginPairTest(PairTestKind kind, string? listedModId = null)
    {
        // The kind is set only once the test may start: a refused start leaves a running test's label alone.
        if (!CanStartTest(PairTestLabelOf(kind), "pair"))
            return;
        pairTestKind = kind;
        pairTestParts = false;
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
        if (kind == PairTestKind.Installed)
        {
            Trace("test.pair.start", true, "Opening the studio to play two installed mods together.");
            chatGui.Print($"{PairTestLabel} Trying two installed mods together, the partner playing from the second.");
            Open();
            pairTestStep = PairTestStep.WaitingForStudio;
            return;
        }
        pairTestModId = kind == PairTestKind.Parts ? PartsTestModId : listedModId ?? PairTestModId;
        pairTestPage = xma.GetJsonAsync($"/modid/{pairTestModId}?json=true", CancellationToken.None);
        xma.Account.EnsureChecked();
        Trace("test.pair.start", true, $"Reading mod {pairTestModId}'s page from XIV Mod Archive.");
        chatGui.Print(kind switch
        {
            PairTestKind.Parts => $"{PairTestLabel} Trying a two-part pose from XIV Mod Archive with the partner on the other part, then removing what the test added.",
            PairTestKind.Listed => $"{PairTestLabel} Trying XIV Mod Archive mod {pairTestModId} with a partner, then removing what the test added.",
            _ => $"{PairTestLabel} Trying a couple dance from XIV Mod Archive with a partner, then removing what the test added.",
        });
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
                // The account's check for the session, as the studio's list starts it, decides whether NSFW mods show.
                if (pairTestPage is not { IsCompleted: true } page || xma.Account.State is XmaSignIn.Checking or XmaSignIn.SigningIn)
                    return;
                pairTestPage = null;
                if (!page.IsCompletedSuccessfully)
                {
                    FailPairTest($"The mod page could not be read: {page.Exception?.GetBaseException().GetType().Name}.");
                    return;
                }
                // As the studio's own browsing reads a page (XmaSearch.ReadModPageAsync): NSFW mods only for an account
                // that shows them, and a file on Mega, Drive or Patreon through the page's link.
                var nsfw = xma.Account.IncludesNsfw;
                if (!nsfw && XmaSearch.IsNsfwPage(page.Result))
                {
                    FailPairTest("The mod is marked NSFW and the XIV Mod Archive account in Sorcha does not show NSFW mods, so the studio would not list it.");
                    return;
                }
                if (XmaSearch.ReadMod(page.Result, nsfw) is { } listed)
                {
                    PreparePairTestMod(listed);
                    return;
                }
                pairTestLinked = XmaSearch.ReadLinkedModAsync(page.Result, nsfw, xma.Mega, xma.Drive, xma.Patreon, CancellationToken.None);
                pairTestStep = PairTestStep.ReadingLink;
                break;

            case PairTestStep.ReadingLink:
                if (pairTestLinked is not { IsCompleted: true } linked)
                    return;
                pairTestLinked = null;
                if (!linked.IsCompletedSuccessfully || linked.Result is not { } linkedMod)
                {
                    FailPairTest(linked.IsCompletedSuccessfully
                        ? "The mod page did not map onto a one-click mod (no file on XIV Mod Archive, Heliosphere, Mega, Drive or Patreon that Sorcha installs)."
                        : $"The mod's linked file could not be read: {linked.Exception?.GetBaseException().GetType().Name}.");
                    return;
                }
                PreparePairTestMod(linkedMod);
                break;

            case PairTestStep.Preparing:
                if (pairTestPrepare is not { IsCompleted: true } prepare)
                    return;
                pairTestPrepare = null;
                if (!prepare.IsCompletedSuccessfully && PickPairTestVersion())
                    return;
                if (!prepare.IsCompletedSuccessfully)
                {
                    // PrepareAsync's InvalidDataException carries the message the player would see (no names).
                    FailPairTest($"The package could not be prepared: {(prepare.Exception?.GetBaseException() is InvalidDataException invalid ? invalid.Message : prepare.Exception?.GetBaseException().GetType().Name)}");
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
                if (mod.Categories != ModCategory.Emotes || listedEmote is null && pairTestKind is PairTestKind.Waltz or PairTestKind.Duet)
                {
                    FailPairTest($"The mod was listed under {ModCatalog.Label(mod.Categories)} with emote rows [{string.Join(", ", mod.EmoteIds)}], not as an emote mod.");
                    return;
                }
                Trace("test.pair.listed", true, $"Listed under Emotes; Penumbra names {listedEmote?.Command ?? "no emote"} (emote rows [{string.Join(", ", mod.EmoteIds)}]).");
                OpenModCard(mod);
                if (pairTestKind is PairTestKind.Parts or PairTestKind.Listed)
                {
                    pairTestParts = PickPartsTestOptions(mod, pairTestKind == PairTestKind.Parts);
                    if (!pairTestParts && pairTestKind == PairTestKind.Parts)
                        return;
                }
                if (pairTestKind == PairTestKind.Duet && !PickDuetTestEmote(mod)
                    || pairTestKind == PairTestKind.Installed && !PickInstalledPairEmote(mod))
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
                    {
                        KeepPairTestMeta();
                        FailPairTest($"The preview did not play its emote ({DescribeStance(brio.ReadLocalActorStance())}).");
                    }
                    return;
                }
                pairTestActorGender = brio.Actor is { } actor ? glamourer.ValueOf((int)actor.ObjectIndex, "Gender") : null;
                if (!AddPartner(FindPairTestMod()!) || brio.PartnerCount == 0)
                {
                    KeepPairTestMeta();
                    FailPairTest($"Add partner failed: {actionStatus}");
                    return;
                }
                WatchPartnerResolves();
                Trace("test.pair.added", true, $"Partner spawned; Penumbra's cutscene parent for it was {(preview.PartnerParentBefore == -1 ? "none" : preview.PartnerParentBefore == 0 ? "the player" : "another actor")} before Sorcha cut it loose.");
                pairTestWaitStarted = Stopwatch.GetTimestamp();
                pairTestStep = PairTestStep.WaitingForPartner;
                break;

            case PairTestStep.WaitingForPartner:
                if (FirstPartner is not { Stage: PartnerStage.Dancing })
                {
                    if (partnerMod is null)
                        FailPairTest($"The partner was removed: {actionStatus}");
                    else if (Stopwatch.GetElapsedTime(pairTestWaitStarted) > TimeSpan.FromSeconds(10))
                        FailPairTest($"The partner did not start the emote ({FirstPartner?.Stage}, drawn {brio.IsPartnerDrawn(FirstPartner?.Character)}, {DescribeStance(brio.ReadPartnerStance(FirstPartner?.Character))}).");
                    return;
                }
                if (CheckPairTestPartner() is { } problem)
                {
                    FailPairTest(problem);
                    return;
                }
                Trace("test.pair.view", true, $"Both dance; holding {PairTestHold.TotalSeconds:F0} s for a recording.");
                pairTestWaitStarted = Stopwatch.GetTimestamp();
                pairTestFramesOff = 0;
                pairTestStep = PairTestStep.Dancing;
                break;

            case PairTestStep.Dancing:
                if (Stopwatch.GetElapsedTime(pairTestWaitStarted) < PairTestHold)
                {
                    var off = brio.PartnerOffset(FirstPartner?.Character) is { } gap && (gap.Meters > PairTestMaxMeters || gap.Degrees > PairTestMaxDegrees);
                    pairTestFramesOff = off ? pairTestFramesOff + 1 : 0;
                    if (pairTestFramesOff > PairTestMaxFramesOff && brio.PartnerOffset(FirstPartner?.Character) is { } drift)
                        FailPairTest($"The partner drifted off the actor's spot while dancing ({drift.Meters:F3} m, {drift.Degrees:F1} degrees).");
                    return;
                }
                var served = DrainPairResolves();
                if (pairTestKind == PairTestKind.Installed && CheckInstalledPairResolves(served) is { } elsewhere)
                {
                    FailPairTest(elsewhere);
                    return;
                }
                if (CheckPartnerHeight("The partner") is { } height)
                {
                    FailPairTest(height);
                    return;
                }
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
                    var own = served.Count(resolve => ServedFrom(pairTestPartnerFiles, resolve.FullPath));
                    var actors = served.Count(resolve => ServedFrom(pairTestActorFiles, resolve.FullPath));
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
                BeginPairCopies();
                break;

            case PairTestStep.SavingCopy:
                AdvancePairCopySave();
                break;

            case PairTestStep.WaitingForCopy:
                if (!AdvancePairCopies())
                    return;
                if (!RemovePartners() || brio.PartnerCount > 0)
                {
                    FailPairTest("Remove partner left the partner or its collection.");
                    return;
                }
                Trace("test.pair.removed", true, "The partner and its collection are gone.");
                if (pairTestKind == PairTestKind.Duet && !QueueDuetExitDownload())
                {
                    FailPairTest("The shared mod for the exit check could not be queued.");
                    return;
                }
                Close();
                pairTestStep = PairTestStep.WaitingForExit;
                break;

            case PairTestStep.WaitingForExit:
                if (isOpen || !IsSessionRestored || brio.IsGPosing)
                    return;
                if (pairTestKind == PairTestKind.Duet && !CheckDuetExitDownload())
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

    // A download that holds several versions waits for the player's pick in its details: the test picks the first, once.
    private bool PickPairTestVersion()
    {
        if (pairTestPickedVersion || pairTestEntry is not { } entry || !File.Exists(entry.PackagePath)
            || ModPackage.Inspect(entry.PackagePath) is not { Kind: PackageKind.Bundle, Variants: [var first, ..] } report)
            return false;
        pairTestPickedVersion = true;
        Trace("test.pair.version", true, $"The download holds {report.Variants.Count} versions; the test picks the first, \"{first.Label}\", as a player would in its details.");
        pairTestPrepare = online.PrepareAsync(entry with { Downloaded = true, Package = report }, first, _ => { }, CancellationToken.None);
        return true;
    }

    // The failed mod's meta.json, kept as pair-test-meta.json in the config folder to read after the test deletes the mod.
    private void KeepPairTestMeta()
    {
        try
        {
            if (FindPairTestMod() is { } mod && preview.FolderOf(mod.Directory) is { } folder)
                File.Copy(Path.Combine(folder, "meta.json"), Path.Combine(pluginInterface.GetPluginConfigDirectory(), "pair-test-meta.json"), true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            log.Warning("Sorcha could not keep the pair test mod's meta.json ({ErrorType}).", exception.GetType().Name);
        }
    }

    // Downloads the mod's package the way a card click does.
    private void PreparePairTestMod(OnlineMod listed)
    {
        // Its own id and folder, so the player's copy of the mod's file and record stay untouched.
        var testMod = listed with { Id = $"test-{listed.Id}" };
        var entry = new OnlineEntry(testMod, OnlineCatalog.DisplayText(testMod.Name), pairTestFolder,
            Path.Combine(pairTestFolder, "packages", testMod.Id, testMod.File.Name), false,
            new PackageReport(PackageKind.Unsupported, string.Empty, [], null, "Not downloaded yet."), null);
        pairTestEntry = entry;
        pairTestPickedVersion = false;
        pairTestPrepare = online.PrepareAsync(entry, null, _ => { }, CancellationToken.None);
        Trace("test.pair.page", true, $"Mod page read: {Path.GetExtension(testMod.File.Name).ToLowerInvariant()} file on {testMod.FileSite} under {ModCatalog.Label(testMod.Parts)}.");
        pairTestStep = PairTestStep.Preparing;
    }

    // What Add partner must have done, or why not.
    private string? CheckPairTestPartner()
    {
        if (brio.Actor is not { } actor || FirstPartner?.Character is not { } partner || !brio.IsOnStage(partner))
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
        if (brio.ReadPartnerStance(partner) is not { } stance || stance.BaseOverride != partnerEmote.Loop
            || brio.ReadLocalActorStance() is not { } actorStance || actorStance.BaseOverride != emote.Loop)
            return $"Not on actor {emote.Command} and partner {partnerEmote.Command}: actor {DescribeStance(brio.ReadLocalActorStance())}, partner {DescribeStance(brio.ReadPartnerStance(partner))}.";
        if (brio.PartnerOffset(partner) is not { } offset || offset.Meters > PairTestMaxMeters || offset.Degrees > PairTestMaxDegrees)
            return $"The partner is not on the actor's spot ({(brio.PartnerOffset(partner) is { } gap ? $"{gap.Meters:F3} m, {gap.Degrees:F1} degrees" : "unreadable")}).";
        if (IsPartsTest && (brio.ActorRaceSexId() is not { } race || emotes.LoopFile(emote, race) is not { } loop
            || preview.ServedToPreviewActor(loop) is not { } actorServed || !ServedFrom(pairTestActorFiles, actorServed)))
            return $"The actor is not served its own option's file for {emote.Name}.";
        pairTestFindings.Add(partnerEmote == emote
            ? $"actor model c{brio.ActorRaceSexId():D4}, partner c{brio.PartnerRaceSexId(partner):D4}, both on {emote.Command}"
            : $"actor model c{brio.ActorRaceSexId():D4} on {emote.Command}, partner c{brio.PartnerRaceSexId(partner):D4} on {partnerEmote.Command}");
        return null;
    }

    // Partner height's default: the partner's head at the actor's height once Brio's scale took effect (it runs after a
    // hold, since the render skeleton takes the scale a frame after Brio sets it).
    private string? CheckPartnerHeight(string label)
    {
        if (brio.Actor is not { } actor || FirstPartner?.Character is not { } partner || !brio.IsOnStage(partner)
            || CharacterHeight.Read(actor.Address) is not { } mine || CharacterHeight.Read(partner.Address) is not { } theirs)
            return $"{label}'s height or the actor's could not be read.";
        if (MathF.Abs(theirs.Meters - mine.Meters) > mine.Meters * PairTestHeightShare)
            return $"{label}'s head is at {theirs.Meters:F2} m with model scale {theirs.ModelScale:F3}; the actor's at {mine.Meters:F2} m.";
        pairTestFindings.Add($"{label.ToLowerInvariant()} scaled by {theirs.ModelScale:F2} to the actor's height");
        return CheckPartnerLimbs(label, actor, partner);
    }

    // The partner's animation, which may be another race's file, turns its limbs without stretching them.
    private string? CheckPartnerLimbs(string label, IGameObject actor, IGameObject partner)
    {
        if (BrioPreview.ReadLimbs(actor) is not { } mine || BrioPreview.ReadLimbs(partner) is not { } theirs)
            return $"{label}'s limbs or the actor's could not be read.";
        static string Describe(BrioPreview.LimbReading limbs) => $"{limbs.Bone} at {limbs.Ratio:F2} of its rest length, turned up to {limbs.Turned:F0} degrees, hips at {limbs.Hips:F2} and head at {limbs.Head:F2} of standing; {limbs.Models}";
        var whole = theirs.Ratio is > 1f - PairTestLimbShare and < 1f + PairTestLimbShare && theirs.Turned > 1f;
        Trace("test.pair.limbs", whole, $"{label}: {Describe(theirs)}. The actor: {Describe(mine)}.");
        if (!whole)
            return $"{label}'s animation stretches its limbs or leaves them at rest ({Describe(theirs)}).";
        // The other gender wears the actor's outfit, which may have no model for it (GlamourerPreview.WithGearItDraws).
        return FirstPartner is { LookChoice: PartnerLookChoice.OtherGender } && mine.Drawn.Zip(theirs.Drawn).Any(slot => slot.First && !slot.Second)
            ? $"{label} draws nothing in a slot where the actor draws gear ({Describe(theirs)})."
            : null;
    }

    // The parts test's options: the actor on the first option of the mod's part group that has animations, the partner
    // on the second, set as the details panel's dropdowns set them. Without such a group, or with parts that share
    // files, a required pick fails the test and an optional one leaves the options alone.
    private bool PickPartsTestOptions(ModChoice mod, bool required)
    {
        if (preview.PartsOf(mod) is not [var group, ..]
            || group.Options.Where(option => option.HasAnimations).Take(2).ToArray() is not [var actorPart, var partnerPart]
            || preview.FolderOf(mod.Directory) is not { } folder)
        {
            if (required)
                FailPairTest("The mod has no option group with two parts.");
            return false;
        }
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
        // A part's files by full path, and the game files it swaps in by game path (ServedFrom compares both).
        HashSet<string> Files(AnimationOption option)
            => new(option.Animations.Values.Select(relative => AnimationLayout.FileIn(root, relative)).OfType<string>().Concat(option.Swaps.Values),
                StringComparer.OrdinalIgnoreCase);
        var actorFiles = Files(actorPart);
        var partnerFiles = Files(partnerPart);
        if (actorFiles.Overlaps(partnerFiles))
        {
            if (required)
                FailPairTest("The mod's two parts share files, so the test cannot tell them apart.");
            return false;
        }
        pairTestActorFiles = actorFiles;
        pairTestPartnerFiles = partnerFiles;
        selectedOptions[group.Name] = new HashSet<string>([actorPart.Name], StringComparer.Ordinal);
        partnerParts[mod.Directory] = new Dictionary<string, string>(StringComparer.Ordinal) { [group.Name] = partnerPart.Name };
        Trace("test.pair.parts", true, $"The actor previews \"{actorPart.Name}\" and the partner gets \"{partnerPart.Name}\" of \"{group.Name}\".");
        return true;
    }

    // Whether Penumbra served a file of the set: a mod file by its full path, a swapped-in game file by its game path.
    private static bool ServedFrom(HashSet<string> files, string served)
        => files.Contains(FullPathOf(served)) || files.Contains(served.Replace('\\', '/'));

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

    // The duet's last package joins cleanup only once the test queues it on exit.
    private IEnumerable<PreparedPackage> PairTestPackages()
        => new[] { pairTestPackage, duetTestPartnerPackage, duetExitPackage }.OfType<PreparedPackage>();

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
        if (duetExitPackage is not null && SharedDownloadBusy)
        {
            CancelTryout();
            sharedRequests.Clear();
            sharedDownload = null;
            pendingSharedRefresh = null;
            EndStudioBrowsing();
        }
        duetExitPackage = null;
        duetLaterFiles = null;
        duetSharedPartner = null;
        pairTestPage = null;
        pairTestLinked = null;
        pairTestEntry = null;
        pairTestPrepare = null;
        RestorePairTestOutfit();
        DeletePairTestLook();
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
