using System.Diagnostics;

namespace Sorcha;

// /sorcha test couple [<options>]: a couple pose from Emotes > Poses (SorchaWindow.Poses.cs). Reads the mod's page
// (CoupleTestModId unless the options name one, CoupleTestOptions), opens the studio on Poses and runs the card's action
// as a click does, which downloads its file into a test folder and poses the actor as a click picks (or with the pose
// the options name); requires the actor frozen with the file's head rotation. Then Add partner, with the options'
// placement saved for the test card first, and requires the partner on the pose picked for it (or the named one) with that
// file's head rotation, as far from the actor and as turned as its placement says (SorchaWindow.PosePlacement.cs), and
// staying there while held for a recording (tools\Record-Sorcha.ps1 -Test couple) with the card's details open, turned by
// the options' view angle. With self, the actor's own placement is saved too, and the actor must stand that far from its
// spot while held (a view turn swings it about its spot) and back on it after leaving Poses. The partner's pose is read again as each hold ends, so a pose lost after it landed fails; a
// redraw during the hold sends the partner back for its pose (KeepPartner), and the test waits and checks it again. With
// relook, the partner then comes back in each of CoupleTestRelooks in turn, as picks under Partner looks like do, and is
// checked the same way. With group, Add everyone then fills the stage (SorchaWindow.PoseCast.cs), and every partner must
// hold its own file (none twice while the pack has files no one holds) where its placement puts it.
// Leaving Poses must bring the actor back to its standing idle with no partner; then it exits. It downloads a real mod,
// so it runs only by name. Nothing is installed, and the test card's placements are forgotten.
internal sealed partial class SorchaWindow
{
    private enum CoupleTestStep
    {
        Idle,
        ReadingPage,
        ReadingLink,
        WaitingForStudio,
        WaitingForPose,
        WaitingForPartner,
        Holding,
        WaitingForGroup,
        WaitingForIdle,
        WaitingForExit,
    }

    private const string CoupleTestModId = "164975";
    private const string CoupleTestLabel = "[Sorcha couple]";
    private static readonly TimeSpan CoupleTestLimit = TimeSpan.FromMinutes(4);
    // The download and the partner's redraws.
    private static readonly TimeSpan CoupleTestWait = TimeSpan.FromSeconds(90);
    // Brio applies a loaded pose at the next skeleton update; a pose is read this many frames later.
    private const ulong CoupleTestSettleFrames = 15;
    // BrioPoseJson.RotationDistance: about 5 degrees.
    private const float CoupleTestMaxRotation = 0.001f;
    private const float CoupleTestMaxMeters = 0.02f;
    private const float CoupleTestMaxDegrees = 1f;

    private CoupleTestStep coupleTestStep;
    private long coupleTestStarted;
    private long coupleTestWaitStarted;
    private ulong coupleTestReadFrame;
    private Task<string>? coupleTestPage;
    private Task<OnlineMod?>? coupleTestLinked;
    private OnlineEntry? coupleTestEntry;
    private string coupleTestFolder = string.Empty;
    private CoupleTestOptions coupleTestOptions = CoupleTestOptions.Parse(CoupleTestModId)!;
    // The partner's spot its placement gives: meters from the actor and degrees turned from its facing.
    private (float Meters, float Degrees) coupleTestPlacement;
    // A copy of the actor keeps the clone's model; the other gender after it changes the model back, as the player's
    // switches do.
    private static readonly PartnerLookChoice[] CoupleTestRelooks = [PartnerLookChoice.Actor, PartnerLookChoice.OtherGender];
    private int coupleTestRelooks;
    private readonly List<string> coupleTestFindings = [];

    public void StartCoupleTest() => StartCoupleTest(CoupleTestOptions.Parse(CoupleTestModId)!);

    public void StartCoupleTest(CoupleTestOptions options)
    {
        if (!CanStartTest(CoupleTestLabel, "couple"))
            return;
        coupleTestOptions = options;
        var modId = options.ModId;
        coupleTestStarted = Stopwatch.GetTimestamp();
        coupleTestFolder = Path.Combine(pluginInterface.GetPluginConfigDirectory(), "couple-test");
        coupleTestEntry = null;
        coupleTestReadFrame = 0;
        coupleTestRelooks = 0;
        coupleTestFindings.Clear();
        coupleTestPage = xma.GetJsonAsync($"/modid/{modId}?json=true", CancellationToken.None);
        xma.Account.EnsureChecked();
        Trace("test.couple.start", true, $"Reading mod {modId}'s page from XIV Mod Archive.");
        chatGui.Print($"{CoupleTestLabel} Trying XIV Mod Archive pose {modId} with a partner; nothing is installed.");
        coupleTestStep = CoupleTestStep.ReadingPage;
    }

    private void AdvanceCoupleTest()
    {
        if (coupleTestStep == CoupleTestStep.Idle)
            return;
        if (Stopwatch.GetElapsedTime(coupleTestStarted) > CoupleTestLimit)
        {
            FailCoupleTest($"Timed out ({coupleTestStep}). {actionStatus}");
            return;
        }

        var frame = pluginInterface.UiBuilder.FrameCount;
        switch (coupleTestStep)
        {
            case CoupleTestStep.ReadingPage:
                // The account's check for the session, as the studio's list starts it, decides whether NSFW mods show.
                if (coupleTestPage is not { IsCompleted: true } page || xma.Account.State is XmaSignIn.Checking or XmaSignIn.SigningIn)
                    return;
                coupleTestPage = null;
                if (!page.IsCompletedSuccessfully)
                {
                    FailCoupleTest($"The mod page could not be read: {page.Exception?.GetBaseException().GetType().Name}.");
                    return;
                }
                // As the studio's own browsing reads a page: NSFW mods only for an account that shows them, and a file on
                // Mega, Drive or Patreon through the page's link.
                var nsfw = xma.Account.IncludesNsfw;
                if (!nsfw && XmaSearch.IsNsfwPage(page.Result))
                {
                    FailCoupleTest("The mod is marked NSFW and the XIV Mod Archive account in Sorcha does not show NSFW mods, so the studio would not list it.");
                    return;
                }
                if (XmaSearch.ReadMod(page.Result, nsfw) is { } listed)
                {
                    OpenCoupleTestStudio(listed);
                    return;
                }
                coupleTestLinked = XmaSearch.ReadLinkedModAsync(page.Result, nsfw, xma.Mega, xma.Drive, xma.Patreon, CancellationToken.None);
                coupleTestStep = CoupleTestStep.ReadingLink;
                break;

            case CoupleTestStep.ReadingLink:
                if (coupleTestLinked is not { IsCompleted: true } linked)
                    return;
                coupleTestLinked = null;
                if (!linked.IsCompletedSuccessfully || linked.Result is not { } linkedMod)
                {
                    FailCoupleTest(linked.IsCompletedSuccessfully
                        ? "The mod page did not map onto a one-click pose (no .pose or .cmp file or archive on XIV Mod Archive, Mega, Drive or Patreon)."
                        : $"The mod's linked file could not be read: {linked.Exception?.GetBaseException().GetType().Name}.");
                    return;
                }
                OpenCoupleTestStudio(linkedMod);
                break;

            case CoupleTestStep.WaitingForStudio:
                if (!brio.IsActive || studioSettledFrame == 0 || frame < studioSettledFrame + 30)
                    return;
                var (section, category) = AppearanceNavigation.Locate(ModCategory.Poses);
                selectedSection = section;
                selectedCategory = category;
                SelectCategory();
                if (!OnPosesPart || !CurrentCategory.OnlineOnly)
                {
                    FailCoupleTest($"Poses is not a part of its own with XIV Mod Archive's cards only (section {section}, category {category}).");
                    return;
                }
                if (!RunOnlineAction(coupleTestEntry!) || poseFetch is null)
                {
                    FailCoupleTest($"The card's action started no download: {actionStatus}");
                    return;
                }
                coupleTestWaitStarted = Stopwatch.GetTimestamp();
                coupleTestStep = CoupleTestStep.WaitingForPose;
                break;

            case CoupleTestStep.WaitingForPose:
                if (actorPose is null)
                {
                    if (poseFetch is null)
                        FailCoupleTest($"The card did not pose the character: {actionStatus}");
                    else if (Stopwatch.GetElapsedTime(coupleTestWaitStarted) > CoupleTestWait)
                        FailCoupleTest("The pose did not download within 90 s.");
                    return;
                }
                if (!CoupleTestSettled(frame))
                    return;
                var pack = posePacks[actorPose.Key];
                if (pack.Poses.Count < 2)
                {
                    FailCoupleTest($"The download holds {pack.Poses.Count} pose; a couple needs two files.");
                    return;
                }
                if (coupleTestOptions is { ActorPose: { } actorNumber, PartnerPose: { } partnerNumber })
                {
                    if (Math.Max(actorNumber, partnerNumber) > pack.Poses.Count)
                    {
                        FailCoupleTest($"The pack holds {pack.Poses.Count} poses; the test asked for poses {actorNumber} and {partnerNumber}.");
                        return;
                    }
                    // The named pose, then a fresh settle before it is read.
                    if (actorNumber - 1 != actorPose.Index)
                    {
                        if (!PoseActor(actorPose.Key, actorNumber - 1))
                            FailCoupleTest($"The actor could not take pose {actorNumber}: {actionStatus}");
                        return;
                    }
                }
                if (!brio.IsActorPosed || brio.ActorSpeed() != 0f)
                {
                    FailCoupleTest($"The actor is not frozen in the pose (posed {brio.IsActorPosed}, speed {brio.ActorSpeed()}).");
                    return;
                }
                var actorExport = brio.ReadLocalActorPose()?.PoseJson;
                if ((CheckCoupleTestBody("The actor", actorExport) ?? CheckCoupleTestBone("The actor", actorExport, pack.Poses[actorPose.Index])) is { } actorHead)
                {
                    FailCoupleTest(actorHead);
                    return;
                }
                var placed = pack.Poses.Count(pose => pose.Position is not null && pose.Rotation is not null);
                coupleTestFindings.Add($"{pack.Poses.Count} poses, {placed} saying where their character stood");
                Trace("test.couple.actor", true, $"The actor holds pose {actorPose.Index + 1} of {pack.Poses.Count} ({pack.Poses[actorPose.Index].Label}), frozen.");
                var actorPlacementKey = ActorPlacementKey(actorPose.Key);
                if (!(coupleTestOptions.Placement is { } placement ? posePlacements.Set(actorPose.Key, placement) : posePlacements.Forget(actorPose.Key))
                    || !(coupleTestOptions.Self is { } self ? posePlacements.Set(actorPlacementKey, self) : posePlacements.Forget(actorPlacementKey)))
                {
                    FailCoupleTest("The test card's placements could not be saved.");
                    return;
                }
                if (AddPosePartner(actorPose.Key) is not { } added)
                {
                    FailCoupleTest($"Add partner failed: {actionStatus}");
                    return;
                }
                if (coupleTestOptions.PartnerPose is { } partnerChoice)
                    (added.PoseIndex, added.PosePicked) = (partnerChoice - 1, true);
                coupleTestWaitStarted = Stopwatch.GetTimestamp();
                coupleTestStep = CoupleTestStep.WaitingForPartner;
                break;

            case CoupleTestStep.WaitingForPartner:
                if (FirstPartner is not { Stage: PartnerStage.Dancing, PoseIndex: { } partnerIndex } partner)
                {
                    // A redraw that sends the partner back for its pose again restarts the wait for Brio to apply it.
                    coupleTestReadFrame = 0;
                    if (partnerPose is null)
                        FailCoupleTest($"The partner was removed: {actionStatus}");
                    else if (Stopwatch.GetElapsedTime(coupleTestWaitStarted) > TimeSpan.FromSeconds(10))
                        FailCoupleTest($"The partner did not take its pose ({FirstPartner?.Stage}, drawn {brio.IsPartnerDrawn(FirstPartner?.Character)}).");
                    return;
                }
                if (!CoupleTestSettled(frame))
                    return;
                var held = posePacks[actorPose!.Key];
                // The partner's file is picked once it is drawn (PoseNames.PartnerStart), so its spot is known only now.
                var expected = CurrentPosePlacement(actorPose.Key, held, actorPose, partner);
                coupleTestPlacement = (expected.Offset.Length(), MathF.Abs(expected.Turn));
                coupleTestFindings.Add(FormattableString.Invariant(
                    $"placed {expected.Side:F3} {expected.Up:F3} {expected.Forward:F3} {expected.Turn:F1} {expected.Height:F3} (side up forward turn height)"));
                var partnerExport = brio.ReadPartnerPose(partner.Character);
                if ((CheckCoupleTestBody("The partner", partnerExport) ?? CheckCoupleTestBone("The partner", partnerExport, held.Poses[partnerIndex])) is { } partnerHead)
                {
                    FailCoupleTest(partnerHead);
                    return;
                }
                if ((CheckCoupleTestSpot(partner, coupleTestPlacement) ?? CheckCoupleTestActorSpot()) is { } spot)
                {
                    FailCoupleTest(spot);
                    return;
                }
                if (coupleTestOptions.Self is { } actorSelf)
                    coupleTestFindings.Add($"the actor {actorSelf.Offset.Length():F2} m from its spot");
                coupleTestFindings.Add($"the partner on pose {partnerIndex + 1} ({held.Poses[partnerIndex].Label}), {coupleTestPlacement.Meters:F2} m from the actor and turned {coupleTestPlacement.Degrees:F0} degrees");
                if (coupleTestRelooks == 0 && coupleTestOptions.ViewDegrees != 0f && !brio.Rotate(coupleTestOptions.ViewDegrees * MathF.PI / 180f))
                {
                    FailCoupleTest($"The pair could not be turned for the view: {brio.Status}");
                    return;
                }
                // The card's details, with its partner placement open, as the player sees them after two clicks.
                detailsOpen = true;
                partnerOptionsOpen = true;
                Trace("test.couple.view", true, $"Both hold their poses; holding {coupleTestOptions.HoldSeconds} s for a recording.");
                coupleTestWaitStarted = Stopwatch.GetTimestamp();
                coupleTestStep = CoupleTestStep.Holding;
                break;

            case CoupleTestStep.Holding:
                if (FirstPartner is not { Stage: PartnerStage.Dancing, PoseIndex: { } heldIndex } heldPartner)
                {
                    coupleTestWaitStarted = Stopwatch.GetTimestamp();
                    coupleTestStep = CoupleTestStep.WaitingForPartner;
                    return;
                }
                if (Stopwatch.GetElapsedTime(coupleTestWaitStarted) < TimeSpan.FromSeconds(coupleTestOptions.HoldSeconds))
                {
                    if ((CheckCoupleTestSpot(heldPartner, coupleTestPlacement) ?? CheckCoupleTestActorSpot()) is { } drift)
                        FailCoupleTest($"While held: {drift}");
                    return;
                }
                var heldPack = posePacks[actorPose!.Key];
                if (CheckCoupleTestBone("The held partner", brio.ReadPartnerPose(heldPartner.Character), heldPack.Poses[heldIndex]) is { } lost)
                {
                    FailCoupleTest($"Looking like {heldPartner.LookChoice}: {lost}");
                    return;
                }
                if (coupleTestOptions.Relook && coupleTestRelooks < CoupleTestRelooks.Length)
                {
                    // A new look for the partner, as a pick under Partner looks like brings one (DrawPartnerLook).
                    partnerLookChoice = CoupleTestRelooks[coupleTestRelooks++];
                    partnerSavedLookId = null;
                    if (!RelookPosePartner(heldPartner))
                    {
                        FailCoupleTest($"The partner could not come back in a new look: {actionStatus}");
                        return;
                    }
                    Trace("test.couple.relook", true, $"The partner comes back looking like {partnerLookChoice}.");
                    coupleTestWaitStarted = Stopwatch.GetTimestamp();
                    coupleTestStep = CoupleTestStep.WaitingForPartner;
                    return;
                }
                if (coupleTestOptions.Group && cast.Count == 1)
                {
                    AddEveryone(actorPose.Key, heldPack);
                    if (cast.Count < 2)
                    {
                        FailCoupleTest(heldPack.Poses.Count > 2 ? $"Add everyone brought no partner: {actionStatus}" : "The pack holds two poses, so Add everyone has no one to add.");
                        return;
                    }
                    Trace("test.couple.group", true, $"Add everyone brought {cast.Count - 1} more partner(s).");
                    coupleTestWaitStarted = Stopwatch.GetTimestamp();
                    coupleTestStep = CoupleTestStep.WaitingForGroup;
                    return;
                }
                LeaveCoupleTestPoses();
                break;

            case CoupleTestStep.WaitingForGroup:
                if (cast.Any(partner => partner.Stage != PartnerStage.Dancing) || cast.Count < 2)
                {
                    coupleTestReadFrame = 0;
                    if (cast.Count < 2)
                        FailCoupleTest($"The group lost its partners: {actionStatus}");
                    else if (Stopwatch.GetElapsedTime(coupleTestWaitStarted) > TimeSpan.FromSeconds(30))
                        FailCoupleTest($"Not every partner took its pose ({string.Join(", ", cast.Select(partner => partner.Stage))}).");
                    return;
                }
                if (!CoupleTestSettled(frame))
                    return;
                if (CheckCoupleTestGroup() is { } group)
                {
                    FailCoupleTest(group);
                    return;
                }
                LeaveCoupleTestPoses();
                break;

            case CoupleTestStep.WaitingForIdle:
                if (brio.IsActorPosed || brio.PartnerCount > 0 || cast.Count > 0 || brio.ActorSpeed() is not > 0f || !brio.IsActorStanding
                    || brio.ActorDistanceFromSpot() is not < CoupleTestMaxMeters)
                {
                    if (Stopwatch.GetElapsedTime(coupleTestWaitStarted) > TimeSpan.FromSeconds(3))
                        FailCoupleTest($"Leaving Poses did not bring the standing idle back on the actor's spot (posed {brio.IsActorPosed}, partners {brio.PartnerCount}, speed {brio.ActorSpeed()}, {brio.ActorDistanceFromSpot():F3} m from its spot, {DescribeStance(brio.ReadLocalActorStance())}).");
                    return;
                }
                Trace("test.couple.idle", true, "Leaving Poses brought the actor back to its standing idle on its spot without partners.");
                Close();
                coupleTestStep = CoupleTestStep.WaitingForExit;
                break;

            case CoupleTestStep.WaitingForExit:
                if (isOpen || !IsSessionRestored || brio.IsGPosing)
                    return;
                var detail = $"A couple pose held both characters where its placement put them ({string.Join("; ", coupleTestFindings)}).";
                Trace("test.couple.finish", true, detail);
                chatGui.Print($"{CoupleTestLabel} PASS - {detail} See dalamud.log for the sanitized trace.");
                EndCoupleTest();
                break;
        }
    }

    // The card for the listed mod under its own id and folder, so the player's copy of its file stays untouched; then
    // the studio opens.
    private void OpenCoupleTestStudio(OnlineMod listed)
    {
        if (listed.Parts != ModCategory.Poses)
        {
            FailCoupleTest($"The mod is listed under {ModCatalog.Label(listed.Parts)}, not Poses.");
            return;
        }
        var testMod = listed with { Id = $"test-{listed.Id}" };
        coupleTestEntry = new OnlineEntry(testMod, OnlineCatalog.DisplayText(testMod.Name), coupleTestFolder,
            Path.Combine(coupleTestFolder, "packages", testMod.Id, testMod.File.Name), false,
            new PackageReport(PackageKind.Unsupported, string.Empty, [], null, "Not downloaded yet."), null);
        Trace("test.couple.page", true, $"Mod page read: {Path.GetExtension(testMod.File.Name).ToLowerInvariant()} file on {testMod.FileSite}.");
        Open();
        coupleTestStep = CoupleTestStep.WaitingForStudio;
    }

    // True once CoupleTestSettleFrames passed since the step first asked, so Brio has applied the pose.
    private bool CoupleTestSettled(ulong frame)
    {
        if (coupleTestReadFrame == 0)
            coupleTestReadFrame = frame + CoupleTestSettleFrames;
        if (frame < coupleTestReadFrame)
            return false;
        coupleTestReadFrame = 0;
        return true;
    }

    // Whether a posed character keeps its size: bones every character has, none of which a pose shrinks. A CMTool file
    // loaded through Brio's legacy flag scaled every bone it names to zero, and the character vanished.
    private static readonly string[] CoupleTestBodyBones = ["j_kosi", "j_sebo_a", "j_kubi", "j_ude_a_l", "j_asi_a_r"];

    private static string? CheckCoupleTestBody(string label, string? exported)
    {
        if (exported is null)
            return $"{label}'s pose could not be read back from Brio.";
        foreach (var bone in CoupleTestBodyBones)
        {
            if (BrioPoseJson.BoneScale(exported, bone) is not { } scale || MathF.Min(scale.X, MathF.Min(scale.Y, scale.Z)) < 0.5f)
                return $"{label}'s {bone} bone lost its size ({BrioPoseJson.BoneScale(exported, bone)?.ToString() ?? "no scale"}), so the character vanishes.";
        }
        return null;
    }

    // Whether Brio's export of a character's pose turns the file's checked bone (PosePack.CheckedBone: the head, or a
    // CMTool pose's waist) as the file does; a file without that bone passes with a finding.
    private string? CheckCoupleTestBone(string label, string? exported, PoseFile file)
    {
        if (PosePack.CheckedBone(file) is not ({ } bone, var wanted))
        {
            coupleTestFindings.Add($"{label.ToLowerInvariant()}'s file has no head or waist bone to compare");
            return null;
        }
        if (exported is null || BrioPoseJson.BoneRotation(exported, bone) is not { } shown)
            return $"{label}'s pose could not be read back from Brio.";
        var distance = BrioPoseJson.RotationDistance(wanted, shown);
        return distance <= CoupleTestMaxRotation ? null : $"{label}'s {bone} bone is not turned as its file says (distance {distance:F4}).";
    }

    // Leaving Poses for the part beside it, as the player's click does.
    private void LeaveCoupleTestPoses()
    {
        selectedCategory = 0;
        SelectCategory();
        coupleTestWaitStarted = Stopwatch.GetTimestamp();
        coupleTestStep = CoupleTestStep.WaitingForIdle;
    }

    // placement: meters from the actor and degrees turned from its facing.
    private string? CheckCoupleTestSpot(CastPartner partner, (float Meters, float Degrees) placement)
        => brio.PartnerOffset(partner.Character) is not { } gap ? $"Partner {PartnerNumber(partner)}'s or the actor's model could not be read."
            : MathF.Abs(gap.Meters - placement.Meters) > CoupleTestMaxMeters || MathF.Abs(gap.Degrees - placement.Degrees) > CoupleTestMaxDegrees
                ? $"Partner {PartnerNumber(partner)} stands {gap.Meters:F2} m away turned {gap.Degrees:F1} degrees; its placement says {placement.Meters:F2} m and {placement.Degrees:F1} degrees."
            : null;

    // The actor as far from its spot as its own placement says (none: on its spot).
    private string? CheckCoupleTestActorSpot()
    {
        var expected = coupleTestOptions.Self?.Offset.Length() ?? 0f;
        return brio.ActorDistanceFromSpot() is not { } distance ? "The actor's model could not be read."
            : MathF.Abs(distance - expected) > CoupleTestMaxMeters ? $"The actor stands {distance:F2} m from its spot; its placement says {expected:F2} m."
            : null;
    }

    // Every partner of the group on its own file while the pack has files no one holds, its body whole, its checked bone
    // turned as its file says, and standing where its placement puts it.
    private string? CheckCoupleTestGroup()
    {
        var pack = posePacks[actorPose!.Key];
        var held = new List<int> { actorPose.Index };
        foreach (var partner in cast)
        {
            var number = PartnerNumber(partner);
            if (partner.PoseIndex is not { } index)
                return $"Partner {number} holds no pose.";
            if (held.Contains(index) && held.Count < pack.Poses.Count)
                return $"Partner {number} holds pose {index + 1}, which another character holds, while the pack has free ones.";
            held.Add(index);
            var export = brio.ReadPartnerPose(partner.Character);
            if ((CheckCoupleTestBody($"Partner {number}", export) ?? CheckCoupleTestBone($"Partner {number}", export, pack.Poses[index])) is { } pose)
                return pose;
            var placement = CurrentPosePlacement(actorPose.Key, pack, actorPose, partner);
            if (CheckCoupleTestSpot(partner, (placement.Offset.Length(), MathF.Abs(placement.Turn))) is { } spot)
                return spot;
        }
        coupleTestFindings.Add($"a group of {cast.Count} partners on poses {string.Join(", ", cast.Select(partner => partner.PoseIndex!.Value + 1))}");
        Trace("test.couple.group", true, $"All {cast.Count} partners hold their own poses where their placements put them.");
        return null;
    }

    private void FailCoupleTest(string detail)
    {
        var cleaned = !isOpen || RestoreAndStop();
        if (cleaned)
            isOpen = false;
        Trace("test.couple.finish", false, cleaned ? detail : $"{detail} Cleanup also failed; use Exit.");
        chatGui.Print($"{CoupleTestLabel} FAIL - {detail} See dalamud.log for the sanitized trace.");
        EndCoupleTest();
    }

    private void EndCoupleTest()
    {
        if (coupleTestEntry is { } entry && !(posePlacements.Forget(entry.Mod.Key) & posePlacements.Forget(ActorPlacementKey(entry.Mod.Key))))
            log.Warning("Sorcha could not forget its couple test's placements.");
        coupleTestStep = CoupleTestStep.Idle;
        coupleTestPage = null;
        coupleTestLinked = null;
        coupleTestEntry = null;
        try
        {
            if (Directory.Exists(coupleTestFolder))
                Directory.Delete(coupleTestFolder, true);
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not delete its couple test files ({ErrorType}).", exception.GetType().Name);
        }
    }
}
