using System.Numerics;

namespace Sorcha;

// /sorcha test pose: opens the studio from a GPose where the player froze their actor in a pose, and checks
// that the studio keeps that pose through native and mod previews and after Exit, and that each stacked mod
// shows files on screen. Then it unfreezes the actor, loops a dance on it, and opens the studio again: a moving
// actor is reset to a standing idle, and Exit puts it back where it stood, dancing again. The test enters that
// GPose itself, so it also leaves it; the player is never left there.
internal sealed partial class SorchaWindow
{
    private enum PoseTestStep
    {
        Idle,
        WaitingForGpose,
        WaitingForPlayerPose,
        WaitingForStudio,
        WaitingAfterPreviews,
        WaitingForVisibleFiles,
        WaitingAfterReorder,
        WaitingForExit,
        WaitingAfterExit,
        WaitingForMovingActor,
        WaitingForMovingStudio,
        WaitingForMovingExit,
        WaitingAfterMovingExit,
        WaitingForGposeExit,
    }

    // Brio applies a pose and Penumbra redraws a few frames after the call; half a second leaves ample margin.
    private const ulong PoseSettleFrames = 30;
    // Brio's bone export is in model space, so turning the actor leaves the head reading unchanged; floating-point
    // round trips have put it up to 0.0010 off (a tenth of a degree). 0.005 still rejects anything near the 0.17 turn.
    private const float SamePoseTolerance = 0.005f;
    // The test turns the head far (RotationDistance about 0.17), requires a clear turn, and then uses the head Brio
    // actually holds as the reference every later check compares against. Look-at is switched off first (see
    // BrioPreview.DisableLocalLookAt); if the studio switches it back on, the head moves and the checks fail.
    private const float TestHeadTurnRadians = 1.2f;
    private const float MinimumHeadTurn = 0.03f;
    private const float SamePositionTolerance = 0.001f;
    // The game switched look-at on 34 frames after the freeze once; the freeze and the reference each wait until it has
    // stayed off this long.
    private const ulong LookAtQuietFrames = 90;
    // ActionTimeline row 3188 is emote/dance01_loop, which every race plays.
    private const ushort TestDanceLoop = 3188;

    private PoseTestStep poseTestStep;
    private ulong poseTestDeadline;
    private ulong poseTestNextFrame;
    private Quaternion poseTestHead;
    private Quaternion poseTestOriginalHead;
    private int poseTestLookAtGroups;
    private int poseTestLookAtGroupsBeforeFreeze;
    private ulong poseTestLookAtOffSince;
    // The changes made on the posed actor in the studio, one per settle period, so a failure names the one that moved the
    // pose; poseTestChange is the last one made.
    private sealed record PoseTestChange(string Name, Func<bool> Apply);

    private readonly Queue<PoseTestChange> poseTestChanges = new();
    private string? poseTestChange;
    private ModChoice? poseTestChin;
    private ModChoice? poseTestTattoo;
    private Vector3 poseTestPosition;
    private Quaternion poseTestRotation;
    // The GPose camera before the studio opened; Exit must give it back.
    private CameraReading? poseTestCamera;
    private ActorStance? poseTestStance;
    // Whether an installed tattoo fits the posed body (FittingTestTattoo), so its layer must show files.
    private bool poseTestTattooFits;

    public void StartPoseTest()
    {
        if (!CanStartTest("[Sorcha pose]", "pose"))
            return;
        if (!brio.EnterGpose())
        {
            FinishPoseTest(false, brio.Status);
            return;
        }

        poseTestStep = PoseTestStep.WaitingForGpose;
        poseTestDeadline = pluginInterface.UiBuilder.FrameCount + PresentationTestTimeoutFrames;
        poseTestLookAtGroupsBeforeFreeze = 0;
        poseTestLookAtOffSince = pluginInterface.UiBuilder.FrameCount;
        Trace("test.pose.start", true, "Player-pose test started.");
        chatGui.Print("[Sorcha pose] Starting the frozen GPose pose, studio previews, exit, and GPose exit checks.");
    }

    private void AdvancePoseTest()
    {
        if (poseTestStep == PoseTestStep.Idle)
            return;

        var frame = pluginInterface.UiBuilder.FrameCount;
        if (frame > poseTestDeadline)
        {
            FailPoseTest("Timed out while waiting for a pose or GPose transition.");
            return;
        }

        switch (poseTestStep)
        {
            case PoseTestStep.WaitingForGpose:
                // Brio exposes the actor, its model and its skeleton a few frames after GPose starts; poll until all exist.
                // Brio stores an imported pose relative to each bone as drawn at that moment, so a look-at turn present
                // at the freeze stays in the held pose, and the next redraw, which drops look-at, moves the head: the
                // freeze waits until look-at has stayed off since the model appeared.
                if (!brio.IsGPosing || brio.ReadLocalActorPose() is null || brio.DisableLocalLookAt() is not { } earlyGroups)
                {
                    poseTestLookAtOffSince = frame;
                    return;
                }
                if (earlyGroups > 0)
                {
                    poseTestLookAtGroupsBeforeFreeze += earlyGroups;
                    poseTestLookAtOffSince = frame;
                    return;
                }
                if (frame < poseTestLookAtOffSince + LookAtQuietFrames
                    || brio.ReadLocalActorPose() is not { PoseJson: { } json }
                    || BrioPoseJson.BoneRotation(json, BrioPoseJson.HeadBone) is not { } head)
                    return;

                // A recognizable player pose: the head turned well away from anything the idle animation does.
                poseTestOriginalHead = head;
                var turned = Quaternion.Normalize(head * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, TestHeadTurnRadians));
                if (!brio.FreezeLocalActorInPose(BrioPoseJson.WithBoneRotation(json, BrioPoseJson.HeadBone, turned)))
                {
                    FailPoseTest("Brio rejected the test's player pose.");
                    return;
                }

                poseTestLookAtGroups = 0;
                poseTestLookAtOffSince = frame;
                poseTestStep = PoseTestStep.WaitingForPlayerPose;
                poseTestNextFrame = frame + PoseSettleFrames;
                break;

            case PoseTestStep.WaitingForPlayerPose:
                if (frame < poseTestNextFrame)
                    return;
                // Switch look-at off whenever the game has switched it on, until it stays off for LookAtQuietFrames.
                if (brio.DisableLocalLookAt() is not { } lookAtGroups)
                {
                    FailPoseTest("The GPose actor's model was unavailable for switching off look-at.");
                    return;
                }
                if (lookAtGroups > 0)
                {
                    poseTestLookAtGroups += lookAtGroups;
                    poseTestLookAtOffSince = frame;
                    return;
                }
                if (frame < poseTestLookAtOffSince + LookAtQuietFrames)
                    return;
                if (ReadTestHead() is not { Speed: 0f, Head: { } held }
                    || BrioPoseJson.RotationDistance(held, poseTestOriginalHead) < MinimumHeadTurn)
                {
                    FailPoseTest($"Brio did not hold a frozen, clearly turned head ({DescribeTestPose()}).");
                    return;
                }
                poseTestHead = held;
                poseTestCamera = brio.ReadCamera();
                Trace("test.pose.player", true, $"The GPose actor is frozen in a turned-head player pose ({DescribeTestPose()}; look-at switched off on {poseTestLookAtGroupsBeforeFreeze} group(s) before the freeze, {poseTestLookAtGroups} after).");
                Open();
                poseTestStep = PoseTestStep.WaitingForStudio;
                break;

            case PoseTestStep.WaitingForStudio:
                if (!brio.IsActive || frame < studioSettledFrame)
                    return;
                // The studio turns the actor toward the camera; the head, read in model space, must not move.
                if (!brio.KeepsGpose || !brio.KeepsPlayerPose || !HoldsTestPose())
                {
                    FailPoseTest($"The studio did not keep the player's GPose and frozen pose ({DescribeTestPose()}).");
                    return;
                }

                // Both preview paths redraw or re-apply the actor; the pose must survive them.
                var height = glamourer.ControlsFor(ModCategory.Body).FirstOrDefault(control => control.Field == "Height");
                // Without a tattoo that fits this body, the fixture still checks the stack, but its file count is not required.
                var fitting = FittingTestTattoo();
                poseTestTattooFits = fitting is not null;
                var tattoo = fitting ?? FindTestMod(PresentationTestMod);
                var chin = FindTestMod("JawSurgeryMod");
                if (height is null || tattoo is null || chin is null)
                {
                    FailPoseTest("The height control or a mod fixture is unavailable.");
                    return;
                }
                var heightValue = glamourer.GetValue(height);
                var defaults = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
                poseTestChin = chin;
                poseTestTattoo = tattoo;
                poseTestChange = null;
                poseTestChanges.Clear();
                poseTestChanges.Enqueue(new("The height preview", () => glamourer.Preview(height, heightValue < height.Maximum ? heightValue + 1 : heightValue - 1)));
                poseTestChanges.Enqueue(new("The chin mod preview", () => preview.Preview(chin, defaults, brio.Actor)));
                poseTestChanges.Enqueue(new("The tattoo mod preview", () => preview.Preview(tattoo, defaults, brio.Actor)));
                // The player's GPose camera must come back after Exit, so move it as a stage drag does.
                poseTestChanges.Enqueue(new("The camera orbit", () => poseTestCamera is not null && brio.OrbitCamera(new Vector2(-200f, 80f), 1920f)));
                Trace("test.pose.studio", true, "The studio kept the player pose.");
                poseTestStep = PoseTestStep.WaitingAfterPreviews;
                poseTestNextFrame = frame;
                break;

            case PoseTestStep.WaitingAfterPreviews:
                if (frame < poseTestNextFrame)
                    return;
                if (poseTestChange is { } made && !HoldsTestPose())
                {
                    FailPoseTest($"{made} unfroze or moved the player's pose ({DescribeTestPose()}).");
                    return;
                }
                if (poseTestChanges.TryDequeue(out var next))
                {
                    if (!next.Apply())
                    {
                        FailPoseTest($"{next.Name} could not start on the posed actor.");
                        return;
                    }
                    poseTestChange = next.Name;
                    poseTestNextFrame = frame + PoseSettleFrames;
                    return;
                }

                // The newest mod lands on top.
                if (TestPreviewedLayers() is not [var top, var below]
                    || !IsSelectedMod(top.ModDirectory, poseTestTattoo!.Directory)
                    || !IsSelectedMod(below.ModDirectory, poseTestChin!.Directory))
                {
                    FailPoseTest("The mod stack did not put the newest layer on top.");
                    return;
                }
                // Each mod preview redraws the actor; the new model must show the studio facing.
                if (!brio.ShowsHeldTransform)
                {
                    FailPoseTest("After the mod previews' redraws the actor is not drawn with its studio facing.");
                    return;
                }

                Trace("test.pose.previews", true, $"The player pose survived native previews and stacked mods; the redrawn actor shows the studio facing ({brio.ModelTransformRepairs} repair(s)).");
                poseTestStep = PoseTestStep.WaitingForVisibleFiles;
                break;

            case PoseTestStep.WaitingForVisibleFiles:
                // The tattoo is on top and, when one fits, was chosen for textures this actor loads (FittingTestTattoo). The chin
                // fixture replaces only Midlander male faces, so on other characters it rightly measures zero.
                if (preview.NeedsVisibleFiles)
                    return;
                var counts = TestPreviewedLayers()
                    .Select(layer => preview.VisibleFiles is { } files && files.TryGetValue(layer.ModDirectory, out var count) ? count : -1)
                    .ToArray();
                if (counts is not [var tattooFiles, >= 0] || tattooFiles < (poseTestTattooFits ? 1 : 0))
                {
                    FailPoseTest($"The tattoo layer should show files and both layers be measured; measured {string.Join(" and ", counts)} (-1 = unmeasured).");
                    return;
                }

                Trace("test.pose.files", true, poseTestTattooFits
                    ? $"The tattoo layer shows {counts[0]} files on the actor, the chin layer {counts[1]}; measured in {preview.VisibleFilesMilliseconds:0.0} ms."
                    : $"No installed tattoo fits this body, so the tattoo layer's files were not required; measured {counts[0]} and {counts[1]} in {preview.VisibleFilesMilliseconds:0.0} ms.");
                // What dropping the lower mod on the upper one's row in Current look does (DropLayer), then Undo.
                var stacked = preview.ActiveLayers;
                var reordered = LayerOrder.Move(stacked, BodyFit.FitSources([.. stacked.Select(layer => layer.ModName)]),
                    IndexOfLayer(stacked, poseTestChin!.Directory), IndexOfLayer(stacked, poseTestTattoo!.Directory));
                if (!ApplyLayerOrder(reordered)
                    || TestPreviewedLayers() is not [var raised, var lowered]
                    || !IsSelectedMod(raised.ModDirectory, poseTestChin.Directory) || !IsSelectedMod(lowered.ModDirectory, poseTestTattoo.Directory))
                {
                    FailPoseTest($"Dragging the lower mod up did not put it on top: {actionStatus}");
                    return;
                }
                if (!UndoLastStep() || !SameLayers(preview.ActiveLayers, stacked))
                {
                    FailPoseTest($"Undo did not bring the mods' order back: {actionStatus}");
                    return;
                }
                poseTestStep = PoseTestStep.WaitingAfterReorder;
                poseTestNextFrame = frame + PoseSettleFrames;
                break;

            case PoseTestStep.WaitingAfterReorder:
                if (frame < poseTestNextFrame)
                    return;
                if (!HoldsTestPose())
                {
                    FailPoseTest($"Changing the mods' order unfroze or moved the player's pose ({DescribeTestPose()}).");
                    return;
                }
                Trace("test.pose.reorder", true, "Dragging the lower mod up put it on top, and one Undo brought the order back.");
                Close();
                poseTestStep = PoseTestStep.WaitingForExit;
                break;

            case PoseTestStep.WaitingForExit:
                if (isOpen || !IsSessionRestored)
                    return;
                if (!brio.IsGPosing)
                {
                    FailPoseTest("Exit left a GPose the player had opened.");
                    return;
                }

                poseTestStep = PoseTestStep.WaitingAfterExit;
                poseTestNextFrame = frame + PoseSettleFrames;
                break;

            case PoseTestStep.WaitingAfterExit:
                if (frame < poseTestNextFrame)
                    return;
                if (!HoldsTestPose())
                {
                    FailPoseTest($"Exit did not leave the player's frozen pose in place ({DescribeTestPose()}).");
                    return;
                }

                // The pan too: the studio turns it toward the free space between its panels.
                if (poseTestCamera is not { } cameraBefore || brio.ReadCamera() is not { } cameraAfter
                    || MathF.Abs(StageInput.WrapAngle(cameraAfter.Yaw - cameraBefore.Yaw)) > 0.001f
                    || MathF.Abs(cameraAfter.Pitch - cameraBefore.Pitch) > 0.001f
                    || MathF.Abs(cameraAfter.Distance - cameraBefore.Distance) > 0.01f
                    || !(MathF.Abs(cameraAfter.Pan.X - cameraBefore.Pan.X) <= 0.001f)
                    || !(MathF.Abs(cameraAfter.Pan.Y - cameraBefore.Pan.Y) <= 0.001f))
                {
                    FailPoseTest($"Exit did not give the GPose camera back as the player had it (pan {poseTestCamera?.Pan.ToString("0.000", null) ?? "unread"} before, {brio.ReadCamera()?.Pan.ToString("0.000", null) ?? "unread"} after).");
                    return;
                }

                Trace("test.pose.exit", true, "Exit returned to GPose with the player's frozen pose and camera.");
                if (!brio.ResumeLocalActor() || !brio.AnimateLocalActor(TestDanceLoop))
                {
                    FailPoseTest("Brio could not unfreeze the actor and loop a dance for the moving-actor check.");
                    return;
                }
                poseTestStep = PoseTestStep.WaitingForMovingActor;
                poseTestNextFrame = frame + PoseSettleFrames;
                break;

            case PoseTestStep.WaitingForMovingActor:
                if (frame < poseTestNextFrame)
                    return;
                if (brio.ReadLocalActorPose() is not { Speed: > 0f, Position: { } position, Rotation: { } rotation }
                    || brio.ReadLocalActorStance() is not { BaseOverride: TestDanceLoop } stance)
                {
                    FailPoseTest("The actor did not resume moving in the test dance after Brio unfroze it.");
                    return;
                }

                poseTestPosition = position;
                poseTestRotation = rotation;
                poseTestStance = stance;
                Open();
                poseTestStep = PoseTestStep.WaitingForMovingStudio;
                break;

            case PoseTestStep.WaitingForMovingStudio:
                if (!brio.IsActive || frame < studioSettledFrame)
                    return;
                if (!brio.KeepsGpose || brio.KeepsPlayerPose || !brio.IsActorStanding
                    || brio.ReadLocalActorStance() is not { StandingPose: 0 })
                {
                    FailPoseTest($"The studio did not reset a moving actor in the player's GPose to a standing idle with the plain standing pose (keeps GPose {brio.KeepsGpose}, keeps the player's pose {brio.KeepsPlayerPose}, standing {brio.IsActorStanding}, {DescribeStance(brio.ReadLocalActorStance())}; before the studio: {DescribeStance(poseTestStance)}).");
                    return;
                }

                Trace("test.pose.moving", true, $"A dancing actor in the player's GPose was reset to a standing idle with the plain standing pose (the player's is {poseTestStance?.StandingPose}).");
                Close();
                poseTestStep = PoseTestStep.WaitingForMovingExit;
                break;

            case PoseTestStep.WaitingForMovingExit:
                if (isOpen || !IsSessionRestored)
                    return;
                if (!brio.IsGPosing)
                {
                    FailPoseTest("Exit left a GPose the player had opened.");
                    return;
                }

                poseTestStep = PoseTestStep.WaitingAfterMovingExit;
                poseTestNextFrame = frame + PoseSettleFrames;
                break;

            case PoseTestStep.WaitingAfterMovingExit:
                if (frame < poseTestNextFrame)
                    return;
                // The studio turned the actor toward the camera and reset it to idle; Exit must put it back where it
                // stood, dancing again.
                if (brio.ReadLocalActorPose() is not { Speed: > 0f, Position: { } restored, Rotation: { } facing }
                    || Vector3.Distance(restored, poseTestPosition) > SamePositionTolerance
                    || BrioPoseJson.RotationDistance(facing, poseTestRotation) > SamePoseTolerance)
                {
                    FailPoseTest("Exit did not return the moving actor to its place and facing.");
                    return;
                }
                if (brio.ReadLocalActorStance() is not { } after || after != poseTestStance)
                {
                    FailPoseTest($"Exit did not resume the actor's dance (before {DescribeStance(poseTestStance)}, after {DescribeStance(brio.ReadLocalActorStance())}).");
                    return;
                }

                Trace("test.pose.moving.exit", true, "Exit returned to GPose with the actor at its place and facing, dancing again in its own standing pose.");
                if (!brio.LeaveGpose())
                {
                    FailPoseTest("The test could not leave the GPose it entered.");
                    return;
                }
                poseTestStep = PoseTestStep.WaitingForGposeExit;
                break;

            case PoseTestStep.WaitingForGposeExit:
                if (brio.IsGPosing || !IsSessionRestored)
                    return;
                FinishPoseTest(true, "The player's GPose and frozen pose survived the studio and its previews, a dancing actor was reset and put back dancing, and the HUD was restored.");
                break;
        }
    }

    private (float Speed, Quaternion? Head)? ReadTestHead()
        => brio.ReadLocalActorPose() is { } pose
            ? (pose.Speed, pose.PoseJson is { } json ? BrioPoseJson.BoneRotation(json, BrioPoseJson.HeadBone) : null)
            : null;

    // Frozen, with the head where the test put it.
    private bool HoldsTestPose()
        => ReadTestHead() is { Speed: 0f, Head: { } head }
            && BrioPoseJson.RotationDistance(head, poseTestHead) < SamePoseTolerance;

    private string DescribeTestPose()
        => ReadTestHead() switch
        {
            null => "actor unreadable",
            { Head: { } head } reading => $"speed {reading.Speed:0.##}, head offset {BrioPoseJson.RotationDistance(head, poseTestHead):0.0000}, turn {BrioPoseJson.RotationDistance(head, poseTestOriginalHead):0.0000}, look-at groups on {brio.CountLocalLookAt()?.ToString() ?? "unknown"}",
            { } reading => $"speed {reading.Speed:0.##}, no head bone",
        };

    private static string DescribeStance(ActorStance? stance)
        => stance is null ? "unreadable" : $"mode {stance.Mode}, override {stance.BaseOverride}, timeline {stance.Timeline}, standing pose {stance.StandingPose}, emote {stance.Emote}";

    private void FailPoseTest(string detail)
    {
        var cleaned = RestoreAndStop();
        if (cleaned)
            isOpen = false;
        // The test entered this GPose, so it leaves it even though the studio would keep it.
        var left = brio.LeaveGpose();
        FinishPoseTest(false, cleaned && left ? detail : $"{detail} Automatic cleanup also failed.");
    }

    private void FinishPoseTest(bool passed, string detail)
    {
        Trace("test.pose.finish", passed, detail);
        chatGui.Print($"[Sorcha pose] {(passed ? "PASS" : "FAIL")} - {detail} See dalamud.log for the sanitized trace.");
        poseTestStep = PoseTestStep.Idle;
    }
}
