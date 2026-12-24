using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.Types;

namespace Sorcha;

// /sorcha test stage: drives the stage with mouse input and checks what moved in the game. The input is queued
// into ImGui the way Dalamud queues real mouse messages, so it goes through the stage window itself (hover, capture,
// buttons) and works while the game is in the background. A right drag must turn the actor and leave the camera
// alone, a left drag must orbit the camera in the documented direction and leave the actor alone, the wheel must
// zoom and a middle drag must move the character with the cursor; the actor's look-at must be off throughout, so its
// head follows its body. Before the gestures, ImGui's window order must put the stage below every panel, or every
// click on the panels would land on the stage. It does not prove that the game ignores the real mouse over the stage;
// only a real drag shows that. After the gestures, the face close-up and then the full body are framed (as Head then
// Clothes) with the camera orbited to several angles from below to its highest, and each framing must stand whole in
// the middle of the stage, at its share of the screen height where the camera is near level (CameraFit). Then the
// wheel must bring the camera to the studio's closest zoom with the face still drawn and centered. Last, the
// character must stand in the middle of the free space between the panels, with a card's details panel shut and
// open, from level and from above (BrioPreview.FollowStage). The camera bar's move and zoom handles are dragged like the
// stage, and its Face framing must bring the faces of the actor and a partner beside it into the free space together.
internal sealed partial class SorchaWindow
{
    private enum StageTestStep
    {
        Idle,
        WaitingForStudio,
        Gesturing,
        Settling,
        Framing,
        CloseUp,
        Panning,
        Faces,
        WaitingForClose,
    }

    private enum StageGesture
    {
        Turn,
        Orbit,
        Zoom,
        Aim,
        MoveHandle,
        ZoomHandle,
    }

    // What a gesture may change: the actor's facing, the camera, Brio transform repairs (a redraw's symptom) and where
    // the framed character stands on screen.
    private readonly record struct StageReading(float ActorYaw, CameraReading Camera, int Repairs, Vector2? Framed);

    private const int StageTestDragSteps = 8;
    // Longer than a zoom glide, and enough for the game to move the camera after its angles change.
    private const ulong StageTestSettleFrames = 30;
    private const int StageTestAttempts = 10;
    // How long the real cursor must rest before a gesture starts (about half a second).
    private const ulong StageTestQuietFrames = 30;
    // The studio's panel windows (SorchaWindow.Panels.cs); a renamed panel fails the test as not found.
    private static readonly string[] StagePanelNames =
        ["Sorcha Categories##Sorcha", "Sorcha Inspector##Sorcha", CameraBarWindowName];
    private const float StageTestAngleTolerance = 0.01f;
    // The camera elevations (above the horizon, seen from the look-at point) at which the face and the full body are
    // framed; a right angle is past the pitch limit, so StageInput.Orbit stops the camera there. Below about -0.25 a
    // full-body zoom would put the camera under the floor, which stops it.
    private static readonly (string Name, float Elevation)[] StageTestFrameAngles =
        [("below", -0.25f), ("level", 0f), ("above", 0.75f), ("high above", 1.1f), ("the highest angle", MathF.PI / 2f)];
    // Up to this elevation either way a span is seen nearly upright, so it must fill its share of the screen height
    // within StageTestShareTolerance; from higher it looks shorter, and only its place is checked.
    private const float StageTestUprightElevation = 0.3f;
    private const float StageTestShareTolerance = 0.08f;
    // How far from the stage's middle a framing may stand, as a share of the screen height (the width has
    // StageTestPanTolerance).
    private const float StageTestAimTolerance = 0.03f;
    // Frames for the pan to finish aiming after a glide (it takes a share of the way each frame).
    private const ulong StageTestAimFrames = 40;
    // More wheel notches than the face close-up needs to reach the closest zoom.
    private const int StageTestCloseUpNotches = 20;
    // At least the length of a wheel notch's glide (BrioPreview.CameraGlideFrames).
    private const ulong CameraGlideFramesForTest = 20;
    // Where the character is checked: the camera's elevation and whether a card's details panel shows. The first starts
    // from the closest zoom, whose orbit upward leads to where the game would hide the character.
    private static readonly (string Name, float Elevation, bool Details)[] StageTestPanSteps =
        [("above, close up", 0.75f, false), ("level, nothing open", 0f, false), ("level, details open", 0f, true), ("above, details open", 0.75f, true), ("above, details closed", 0.75f, false)];
    // How far from the free space's middle the character may stand, as a share of the screen width.
    private const float StageTestPanTolerance = 0.02f;
    // Longer than a category glide with its full-body correction, which opening a card's part may start.
    private const ulong StageTestPanSettleFrames = 60;
    private static readonly Vector2 StageTestTurnDrag = new(160f, 0f);
    private static readonly Vector2 StageTestOrbitDrag = new(-96f, 40f);
    private static readonly Vector2 StageTestAimDrag = new(120f, 80f);
    private static readonly Vector2 StageTestZoomDrag = new(0f, -80f);
    // Where the partner stands for the faces framing, in the actor's frame: beside it, close enough for one close-up.
    private static readonly Vector3 StageTestPartnerOffset = new(0.7f, 0f, 0f);
    private static readonly Vector2 NoPointer = new(-float.MaxValue, -float.MaxValue);

    private StageTestStep stageTestStep;
    private StageGesture stageTestGesture;
    private int stageTestPhase;
    private int stageTestAttempt;
    private bool stageTestButtonHeld;
    private ulong stageTestDeadline;
    private ulong stageTestNextFrame;
    private Vector2 stageTestPointer;
    private Vector2 stageTestSeenPointer;
    private ulong stageTestQuietSince;
    private float stageTestViewportWidth;
    private StageReading stageTestBefore;
    private int stageTestFrameAngle;
    private string stageTestFramings = string.Empty;
    private string stageTestFramingFailures = string.Empty;
    private string stageTestCloseUp = string.Empty;
    private int stageTestCloseUpNotch;
    private BrioPreview.FramedSpan? stageTestCloseUpLast;
    private int stageTestPanStep;
    private string stageTestPans = string.Empty;
    private IGameObject? stageTestPartner;

    public void StartStageTest()
    {
        if (!CanStartTest("[Sorcha stage]", "stage"))
            return;

        stageTestStep = StageTestStep.WaitingForStudio;
        stageTestDeadline = pluginInterface.UiBuilder.FrameCount + PresentationTestTimeoutFrames;
        Trace("test.stage.start", true, "Stage mouse test started.");
        Open();
    }

    private void AdvanceStageTest()
    {
        if (stageTestStep == StageTestStep.Idle)
            return;

        var frame = pluginInterface.UiBuilder.FrameCount;
        if (frame > stageTestDeadline)
        {
            FailStageTest(stageTestStep switch
            {
                StageTestStep.Gesturing => $"Timed out waiting for the real mouse to rest before the {stageTestGesture} gesture.",
                StageTestStep.CloseUp => $"Timed out at CloseUp ({stageTestCloseUp}).",
                _ => $"Timed out at {stageTestStep}.",
            });
            return;
        }

        switch (stageTestStep)
        {
            case StageTestStep.WaitingForStudio:
                // The camera must be at rest: opening frames it with a glide.
                if (!brio.IsActive || studioSettledFrame == 0 || frame < studioSettledFrame || brio.IsCameraGliding)
                    return;
                if (CheckStageBehindPanels() is { } covered)
                {
                    FailStageTest(covered);
                    return;
                }
                Trace("test.stage.panels", true, "The stage window is below every panel, so clicks on the panels reach them.");
                BeginStageGesture(StageGesture.Turn);
                break;

            case StageTestStep.Gesturing:
                AdvanceStageGesture(frame);
                break;

            case StageTestStep.Settling:
                if (frame < stageTestNextFrame || brio.IsCameraGliding)
                    return;
                if (ReadStage() is not { } after)
                {
                    FailStageTest("The actor or camera could not be read after a gesture.");
                    return;
                }
                if (CheckStageGesture(after) is { } problem)
                {
                    FailStageTest(problem);
                    return;
                }
                if (stageTestGesture == StageGesture.ZoomHandle)
                {
                    // The player's way back to the part's own framing, which also clears the middle-drag aim.
                    ResetView();
                    stageTestFrameAngle = 0;
                    stageTestFramings = stageTestFramingFailures = string.Empty;
                    // The framings get a budget of their own: the gestures wait for the real cursor to rest, which
                    // can take most of the opening budget while the player uses the mouse.
                    stageTestDeadline = frame + PresentationTestTimeoutFrames;
                    BeginStageFraming(frame);
                }
                else
                {
                    BeginStageGesture(stageTestGesture + 1);
                }
                break;

            case StageTestStep.Framing:
                AdvanceStageFraming(frame);
                break;

            case StageTestStep.CloseUp:
                AdvanceStageCloseUp(frame);
                break;

            case StageTestStep.Panning:
                AdvanceStagePan(frame);
                break;

            case StageTestStep.Faces:
                AdvanceStageFaces(frame);
                break;

            case StageTestStep.WaitingForClose:
                if (isOpen || ExitFadeOpacity > 0f)
                    return;
                FinishStageTest(true, $"Right drag turned the actor, left drag orbited the camera, the wheel zoomed, middle drag moved the aim, the framings stood centered from {stageTestFramings}, the wheel brought the camera to the face ({stageTestCloseUp}), the character stood in the free space ({stageTestPans}), the camera bar moved, zoomed and framed two faces, and the session closed.");
                break;
        }
    }

    // Orbits the camera to the next angle with the drag a player would make (a lower pitch raises the camera by about
    // as much); the game moves the camera over the next frames.
    private void BeginStageFraming(ulong frame)
    {
        var width = ImGui.GetMainViewport().WorkSize.X;
        var rate = StageInput.RadiansPerPixel(width);
        if (brio.ReadCamera() is not { } camera || !(rate > 0f))
        {
            FailStageTest("The camera could not be read before a full-body framing.");
            return;
        }
        var drag = (StageTestFrameAngles[stageTestFrameAngle].Elevation - camera.Elevation) / rate;
        brio.OrbitCamera(new Vector2(0f, drag), width);
        stageTestPhase = 0;
        stageTestNextFrame = frame + StageTestSettleFrames;
        stageTestStep = StageTestStep.Framing;
    }

    // Phase 0: the camera has settled at the angle, so frame the face, as Head does; phase 2 measures it. Phase 2 then
    // frames the full body from that close-up, as a click on Clothes does, and phase 4 measures it. Phases 1 and 3 wait
    // for the pan to finish aiming once the glide is over (the view matrices are the last rendered frame's).
    private void AdvanceStageFraming(ulong frame)
    {
        if (frame < stageTestNextFrame || brio.IsCameraGliding)
            return;
        if (stageTestPhase is 1 or 3)
        {
            stageTestPhase++;
            stageTestNextFrame = frame + StageTestAimFrames;
            return;
        }
        var (name, _) = StageTestFrameAngles[stageTestFrameAngle];
        if (stageTestPhase is 2 or 4)
            NoteStageFraming(stageTestPhase == 2 ? CameraFrame.Face : CameraFrame.FullBody, name);
        if (stageTestPhase is 0 or 2)
        {
            var target = stageTestPhase == 0 ? CameraFrame.Face : CameraFrame.FullBody;
            if (!brio.Frame(target))
            {
                FailStageTest($"The {target} framing did not start: {brio.Status}");
                return;
            }
            stageTestPhase++;
            stageTestNextFrame = frame + 2;
            return;
        }
        // Every angle is framed before the verdict, so one run shows the whole range.
        if (++stageTestFrameAngle < StageTestFrameAngles.Length)
        {
            BeginStageFraming(frame);
            return;
        }
        if (stageTestFramingFailures.Length > 0)
        {
            FailStageTest($"A framing missed the stage's middle or its size from {stageTestFramingFailures}; it held from {(stageTestFramings.Length > 0 ? stageTestFramings : "no angle")}.");
            return;
        }
        Trace("test.stage.framing", true, $"The face and the full body stood centered from {stageTestFramings}.");
        // Leveled, as reset view does on a face part: the last angle looks straight down on the head.
        if (!brio.Frame(CameraFrame.Face, level: true))
        {
            FailStageTest($"The close-up did not start: {brio.Status}");
            return;
        }
        stageTestCloseUp = string.Empty;
        stageTestCloseUpNotch = 0;
        stageTestCloseUpLast = null;
        // Each notch takes a glide and the pan's aim, about a second.
        stageTestDeadline = frame + (ulong)StageTestCloseUpNotches * (CameraGlideFramesForTest + StageTestAimFrames + 10);
        stageTestPhase = 0;
        stageTestNextFrame = frame + 2;
        stageTestStep = StageTestStep.CloseUp;
    }

    // Measures the finished framing: whole on screen, in the stage's middle, and at its share of the screen height when
    // the camera is near level; adds it to the passes or the failures.
    private void NoteStageFraming(CameraFrame target, string angle)
    {
        var camera = brio.ReadCamera();
        var (placed, place) = DescribeStageFraming(whole: true);
        var share = target == CameraFrame.Face ? CameraFit.FaceScreenShare : CameraFit.FullBodyScreenShare;
        var upright = camera is { } reading && MathF.Abs(reading.Elevation) <= StageTestUprightElevation;
        var sized = brio.FramedOnScreen() is { } span && (!upright || MathF.Abs(span.Bottom - span.Top - share) <= StageTestShareTolerance);
        var result = $"{target} {angle} (elevation {camera?.Elevation ?? float.NaN:0.00}, zoom {camera?.Distance ?? float.NaN:0.00}, {place})";
        if (placed && sized)
            stageTestFramings += $"{(stageTestFramings.Length > 0 ? ", " : string.Empty)}{result}";
        else
            stageTestFramingFailures += $"{(stageTestFramingFailures.Length > 0 ? ", " : string.Empty)}{result}";
    }

    // Whether the framed span stands in the stage's middle (and whole on screen, when whole), and a description of
    // where it stands.
    private (bool Placed, string Description) DescribeStageFraming(bool whole)
    {
        var viewport = ImGui.GetMainViewport();
        if (brio.FramedOnScreen() is not { } span || StageMiddle is not { } wanted || !(viewport.Size.X > 0f) || !(viewport.Size.Y > 0f))
            return (false, "no measurable place");
        var across = (span.Middle.X - wanted.X) / viewport.Size.X;
        var down = (span.Middle.Y - wanted.Y) / viewport.Size.Y;
        var placed = MathF.Abs(across) <= StageTestPanTolerance && MathF.Abs(down) <= StageTestAimTolerance
            && (!whole || (span.Top >= 0f && span.Bottom <= 1f));
        return (placed, $"{span.Bottom - span.Top:P0} of the height from {span.Top:P0} to {span.Bottom:P0}, off the middle by {across:P0} across and {down:P0} down");
    }

    // From the face close-up, one wheel notch in at a time until the studio's closest zoom, or the zoom where the game
    // would hide the character (IsZoomHeld). Phase 0: the notch's glide is over; wait for the pan to aim. Phase 1: each
    // notch must bring the camera nearer the face and show it larger, drawn and centered, and the closest zoom must be
    // below the game's GPose limit.
    private void AdvanceStageCloseUp(ulong frame)
    {
        if (frame < stageTestNextFrame || brio.IsCameraGliding)
            return;
        if (stageTestPhase == 0)
        {
            stageTestPhase = 1;
            stageTestNextFrame = frame + StageTestAimFrames;
            return;
        }
        var camera = brio.ReadCamera();
        var face = brio.FramedOnScreen();
        // Near the closest zoom the face fills more than the screen, so only its middle is checked.
        var (placed, place) = DescribeStageFraming(whole: false);
        var shown = brio.IsLocalActorModelShown() == true;
        stageTestCloseUp += $"{(stageTestCloseUp.Length > 0 ? "; " : string.Empty)}zoom {camera?.Distance ?? float.NaN:0.00}, pan {camera?.Pan.Y ?? float.NaN:0.00} pitch {camera?.Pitch ?? float.NaN:0.00}, face {face?.Distance ?? float.NaN:0.00} m away, {place}";
        // A notch that starts where the camera is already held leaves it there.
        var nearer = brio.IsZoomHeld || stageTestCloseUpLast is not { } last
            || (face is { } now && now.Distance < last.Distance - 0.005f && now.Bottom - now.Top > last.Bottom - last.Top);
        if (camera is not { } reading || face is not { } measured || !shown || !placed || !nearer || ++stageTestCloseUpNotch > StageTestCloseUpNotches)
        {
            FailStageTest($"Each wheel notch must bring the camera nearer the face, drawn and centered ({stageTestCloseUp}{(shown ? string.Empty : ", model hidden")}).");
            return;
        }
        stageTestCloseUpLast = measured;
        if (reading.Distance > reading.MinimumDistance + 0.01f && !brio.IsZoomHeld)
        {
            brio.ZoomCamera(1f);
            stageTestPhase = 0;
            stageTestNextFrame = frame + 2;
            return;
        }
        if (reading.Distance >= 1f)
        {
            FailStageTest($"The closest zoom stayed at the game's GPose limit ({stageTestCloseUp}).");
            return;
        }
        Trace("test.stage.closeup", true, $"The wheel brought the camera to the face{(brio.IsZoomHeld ? ", as near as the game draws the character" : string.Empty)}: {stageTestCloseUp}.");
        stageTestPanStep = 0;
        stageTestPans = string.Empty;
        BeginStagePanStep(frame);
    }

    // Orbits the camera to the step's elevation and opens or shuts a card's details panel the way a click on an
    // installed card does (OpenModCard, which also frames that card's part).
    private void BeginStagePanStep(ulong frame)
    {
        var (_, elevation, details) = StageTestPanSteps[stageTestPanStep];
        var width = ImGui.GetMainViewport().WorkSize.X;
        var rate = StageInput.RadiansPerPixel(width);
        if (brio.ReadCamera() is not { } camera || !(rate > 0f))
        {
            FailStageTest("The camera could not be read before checking the character's place on screen.");
            return;
        }
        if (MathF.Abs(camera.Elevation - elevation) > StageTestAngleTolerance)
            brio.OrbitCamera(new Vector2(0f, (elevation - camera.Elevation) / rate), width);
        if (details && ShownDetails() is null)
        {
            if (preview.Mods.FirstOrDefault() is not { } mod)
            {
                FailStageTest("No installed mod to open a details panel for.");
                return;
            }
            OpenModCard(mod);
        }
        else if (!details && ShownDetails() is not null)
        {
            CloseSelection();
        }
        stageTestNextFrame = frame + StageTestPanSettleFrames;
        stageTestStep = StageTestStep.Panning;
    }

    private void AdvanceStagePan(ulong frame)
    {
        if (frame < stageTestNextFrame || brio.IsCameraGliding)
            return;
        var (name, _, details) = StageTestPanSteps[stageTestPanStep];
        var viewport = ImGui.GetMainViewport();
        if (StageMiddle?.X is not { } wanted || (brio.FramedOnScreen()?.Middle.X ?? brio.CharacterScreenX()) is not { } landed || !(viewport.Size.X > 0f))
        {
            FailStageTest($"The character's place on screen could not be measured ({name}).");
            return;
        }
        if (details != (ShownDetails() is not null))
        {
            FailStageTest($"The details panel did not {(details ? "open" : "close")} ({name}).");
            return;
        }
        if (brio.IsLocalActorModelShown() != true)
        {
            FailStageTest($"The game hid the character ({name}).");
            return;
        }
        var result = $"{name}: character at {(landed - viewport.Pos.X) / viewport.Size.X:P0}, free space middle at {(wanted - viewport.Pos.X) / viewport.Size.X:P0}";
        if (MathF.Abs(landed - wanted) > StageTestPanTolerance * viewport.Size.X)
        {
            FailStageTest($"The character did not stand in the middle of the free space ({result}){(stageTestPans.Length > 0 ? $"; it did with {stageTestPans}" : string.Empty)}.");
            return;
        }
        stageTestPans += $"{(stageTestPans.Length > 0 ? ", " : string.Empty)}{result}";
        if (++stageTestPanStep < StageTestPanSteps.Length)
        {
            BeginStagePanStep(frame);
            return;
        }
        Trace("test.stage.pan", true, $"The character stood in the middle of the free space: {stageTestPans}.");
        if (brio.SpawnPartner() is not { } partner)
        {
            FailStageTest("No partner came for the faces framing.");
            return;
        }
        brio.PlacePartner(partner, StageTestPartnerOffset, Quaternion.Identity);
        stageTestPartner = partner;
        stageTestPhase = 0;
        stageTestDeadline = frame + PresentationTestTimeoutFrames;
        stageTestNextFrame = frame + StageTestPanSettleFrames;
        stageTestStep = StageTestStep.Faces;
    }

    // Phase 0: once the partner is drawn, frame the faces as the camera bar does. Phase 1: the glide is over; wait for the
    // pan to aim. Phase 2: both faces must stand inside the free space, around its middle.
    private void AdvanceStageFaces(ulong frame)
    {
        brio.KeepPartnersWithActor();
        if (frame < stageTestNextFrame || brio.IsCameraGliding || !brio.IsPartnerDrawn(stageTestPartner))
            return;
        if (stageTestPhase == 0 && !brio.Frame(CameraFrame.Face, refit: true))
        {
            FailStageTest($"The faces framing did not start: {brio.Status}");
            return;
        }
        if (stageTestPhase < 2)
        {
            stageTestNextFrame = frame + (stageTestPhase == 0 ? 2 : StageTestAimFrames);
            stageTestPhase++;
            return;
        }
        var (placed, place) = DescribeStageFraming(whole: true);
        if (brio.FacesOnScreen() is not { } faces || stageRoom is not { } room)
        {
            FailStageTest("The faces could not be measured on screen.");
            return;
        }
        var result = $"{faces.Count} faces from {faces.Low.X:0},{faces.Low.Y:0} to {faces.High.X:0},{faces.High.Y:0} in a free space from {room.Position.X:0} to {room.End.X:0}, {place}";
        if (faces.Count != 2 || !placed || faces.Low.X < room.Position.X || faces.High.X > room.End.X)
        {
            FailStageTest($"The faces framing must bring both faces into the free space ({result}).");
            return;
        }
        Trace("test.stage.faces", true, $"Both faces stood in the free space ({result}).");
        Close();
        stageTestStep = StageTestStep.WaitingForClose;
    }

    private void BeginStageGesture(StageGesture gesture)
    {
        stageTestGesture = gesture;
        stageTestPhase = 0;
        stageTestAttempt = 1;
        stageTestQuietSince = pluginInterface.UiBuilder.FrameCount;
        stageTestSeenPointer = ImGui.GetIO().MousePos;
        stageTestStep = StageTestStep.Gesturing;
    }

    // One input event per frame, as ImGui handles a pointer move and a button change on separate frames anyway:
    // move to the stage centre (or the camera bar's handle), press, drag in steps, release, move away. The wheel gesture scrolls instead.
    private void AdvanceStageGesture(ulong frame)
    {
        var io = ImGui.GetIO();
        var button = stageTestGesture switch
        {
            StageGesture.Turn => ImGuiMouseButton.Right,
            StageGesture.Aim => ImGuiMouseButton.Middle,
            _ => ImGuiMouseButton.Left,
        };
        // The real mouse may move during the test. HoldInjectedPointer keeps it out while the game is in the
        // background; with the game focused, a real move over it reaches ImGui, the gesture no longer measures
        // anything, and it is released and started again once the cursor has rested.
        var interruption = stageTestPhase == 0 ? null
            : Vector2.DistanceSquared(io.MousePos, stageTestPointer) > 0.25f
                ? $"ImGui saw the pointer at {io.MousePos.X:0},{io.MousePos.Y:0} instead of {stageTestPointer.X:0},{stageTestPointer.Y:0}"
                : stageTestButtonHeld && !ImGui.IsMouseDown(button) ? $"the held {button} button was released" : null;
        if (interruption is not null)
        {
            ReleaseStageInput();
            if (++stageTestAttempt > StageTestAttempts)
            {
                FailStageTest($"The real mouse reached the game during the test ({interruption}). That happens while the game window has focus: click another window, then run it again.");
                return;
            }
            stageTestPhase = 0;
            stageTestQuietSince = frame;
            stageTestSeenPointer = io.MousePos;
            return;
        }
        if (stageTestPhase > 0)
            HoldInjectedPointer();

        if (stageTestPhase == 0)
        {
            if (io.MousePos != stageTestSeenPointer)
            {
                stageTestSeenPointer = io.MousePos;
                stageTestQuietSince = frame;
            }
            if (frame < stageTestQuietSince + StageTestQuietFrames)
                return;
            if (ReadStage() is not { } before)
            {
                FailStageTest("The actor or camera could not be read before a gesture.");
                return;
            }
            stageTestBefore = before;
            var viewport = ImGui.GetMainViewport();
            stageTestViewportWidth = viewport.WorkSize.X;
            MoveStagePointer(stageTestGesture switch
            {
                StageGesture.MoveHandle => moveHandleMiddle,
                StageGesture.ZoomHandle => zoomHandleMiddle,
                _ => viewport.WorkPos + viewport.WorkSize / 2f,
            });
            stageTestPhase = 1;
            return;
        }

        if (stageTestGesture == StageGesture.Zoom)
        {
            // Wheel back, which the opening face close-up can always take.
            io.AddMouseWheelEvent(0f, -1f);
            FinishStageInput(frame);
            return;
        }

        var drag = stageTestGesture switch
        {
            StageGesture.Turn => StageTestTurnDrag,
            StageGesture.Aim or StageGesture.MoveHandle => StageTestAimDrag,
            StageGesture.ZoomHandle => StageTestZoomDrag,
            _ => StageTestOrbitDrag,
        };
        if (stageTestPhase == 1)
        {
            io.AddMouseButtonEvent((int)button, true);
            stageTestButtonHeld = true;
        }
        else if (stageTestPhase <= StageTestDragSteps + 1)
        {
            MoveStagePointer(stageTestPointer + drag / StageTestDragSteps);
        }
        else
        {
            FinishStageInput(frame);
            return;
        }
        stageTestPhase++;
    }

    // ImGui hovers the top-most window under the pointer, so a stage drawn above a panel takes that panel's clicks.
    // Reading the display order needs no pointer, so it holds even when the player's cursor reaches the game. Null when the stage is below every panel.
    private static string? CheckStageBehindPanels()
    {
        var stage = ImGuiP.FindWindowDisplayIndex(ImGuiP.FindWindowByName(StageWindowName));
        if (stage < 0)
            return "The stage window was not found.";
        foreach (var panel in StagePanelNames)
        {
            var index = ImGuiP.FindWindowDisplayIndex(ImGuiP.FindWindowByName(panel));
            if (index < 0)
                return $"The panel window {panel} was not found.";
            if (index < stage)
                return $"The stage window was drawn above {panel}, so clicks there landed on the stage instead.";
        }
        return null;
    }

    private void MoveStagePointer(Vector2 position)
    {
        // ImGui keeps whole pixels, and a pointer it reports elsewhere counts as the real mouse.
        stageTestPointer = new Vector2(MathF.Floor(position.X), MathF.Floor(position.Y));
        ImGui.GetIO().AddMousePosEvent(stageTestPointer.X, stageTestPointer.Y);
        HoldInjectedPointer();
    }

    // Dalamud's Win32 backend (Win32InputHandler.UpdateMouseData) queues the real cursor position every frame while
    // the game window is not tracking the mouse, that is whenever the cursor rests over another window or monitor,
    // which overwrites every injected position. It skips that while io.WantSetMousePos is set; ImGui clears the flag at
    // each NewFrame, and Framework.Update runs before the next one. With the game focused the same flag would also move
    // the player's real cursor (SetCursorPos), so the test then leaves it alone and only retries.
    private static void HoldInjectedPointer()
    {
        if (!IsGameForeground())
            ImGui.GetIO().WantSetMousePos = true;
    }

    private static bool IsGameForeground()
    {
        var window = GetForegroundWindow();
        return window != 0 && GetWindowThreadProcessId(window, out var process) != 0 && process == (uint)Environment.ProcessId;
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    private void FinishStageInput(ulong frame)
    {
        ReleaseStageInput();
        stageTestStep = StageTestStep.Settling;
        stageTestNextFrame = frame + StageTestSettleFrames;
    }

    // Leaves ImGui with no button held and no pointer, as before the test.
    private void ReleaseStageInput()
    {
        var io = ImGui.GetIO();
        if (stageTestButtonHeld)
        {
            io.AddMouseButtonEvent((int)ImGuiMouseButton.Left, false);
            io.AddMouseButtonEvent((int)ImGuiMouseButton.Right, false);
            io.AddMouseButtonEvent((int)ImGuiMouseButton.Middle, false);
            stageTestButtonHeld = false;
        }
        io.AddMousePosEvent(NoPointer.X, NoPointer.Y);
    }

    private StageReading? ReadStage()
        => brio.ActorYaw is { } yaw && brio.ReadCamera() is { } camera
            ? new StageReading(yaw, camera, brio.ModelTransformRepairs, brio.FramedOnScreen()?.Middle)
            : null;

    // Null when the finished gesture did what it must; otherwise what went wrong. Passing traces the measurement.
    private string? CheckStageGesture(StageReading after)
    {
        var before = stageTestBefore;
        var actorTurn = StageInput.WrapAngle(after.ActorYaw - before.ActorYaw);
        var cameraYaw = StageInput.WrapAngle(after.Camera.Yaw - before.Camera.Yaw);
        var cameraPitch = after.Camera.Pitch - before.Camera.Pitch;
        var azimuth = StageInput.WrapAngle(after.Camera.Azimuth - before.Camera.Azimuth);
        var elevation = after.Camera.Elevation - before.Camera.Elevation;
        var zoom = after.Camera.Distance - before.Camera.Distance;
        var measured = $"actor {actorTurn:0.000}, camera yaw {cameraYaw:0.000} pitch {cameraPitch:0.000}, azimuth {azimuth:0.000} elevation {elevation:0.000}, zoom {zoom:0.00}";
        // The camera's own orbit; the look-at point's azimuth and elevation move with the pan, which follows the head
        // when the body turns.
        var cameraStill = MathF.Abs(cameraYaw) < StageTestAngleTolerance && MathF.Abs(cameraPitch) < StageTestAngleTolerance;
        var actorStill = MathF.Abs(actorTurn) < StageTestAngleTolerance;
        if (after.Repairs != before.Repairs)
            return $"The {stageTestGesture} gesture made Sorcha repair the actor's transform as after a redraw ({measured}).";
        // With look-at on, the head stays aimed at one spot while the body turns or the camera moves around it.
        if (brio.CountLocalLookAt() is not 0)
            return $"The actor's look-at was on after the {stageTestGesture} gesture, so its head does not follow its body.";

        switch (stageTestGesture)
        {
            case StageGesture.Turn:
                var expectedTurn = StageInput.ActorTurn(StageTestTurnDrag.X, stageTestViewportWidth);
                if (MathF.Abs(actorTurn - expectedTurn) > StageTestAngleTolerance || !cameraStill || MathF.Abs(zoom) > 0.01f)
                    return $"A right drag must turn the actor by {expectedTurn:0.000} and leave the camera alone ({measured}).";
                Trace("test.stage.turn", true, $"Right drag turned the actor with the cursor; the camera stayed ({measured}; look-at switched off on {brio.LookAtDisables} group(s)).");
                return null;

            case StageGesture.Orbit:
                var (expectedYaw, expectedPitch) = StageInput.Orbit(
                    before.Camera.Yaw, before.Camera.Pitch, StageTestOrbitDrag, stageTestViewportWidth, before.Camera.MinimumPitch, before.Camera.MaximumPitch);
                var rate = StageInput.RadiansPerPixel(stageTestViewportWidth);
                // Where the camera really went: dragging left moves it to its right (compass azimuth grows), dragging
                // down raises it. The look-at point shifts a little with tilt, hence the looser bound.
                var expectedAzimuth = -StageTestOrbitDrag.X * rate;
                var expectedElevation = StageTestOrbitDrag.Y * rate;
                if (MathF.Abs(StageInput.WrapAngle(after.Camera.Yaw - expectedYaw)) > StageTestAngleTolerance
                    || MathF.Abs(after.Camera.Pitch - expectedPitch) > StageTestAngleTolerance
                    || MathF.Abs(azimuth - expectedAzimuth) > MathF.Abs(expectedAzimuth) * 0.3f
                    || MathF.Abs(elevation - expectedElevation) > MathF.Abs(expectedElevation) * 0.3f
                    || !actorStill)
                    return $"A left drag must move the camera by azimuth {expectedAzimuth:0.000} and elevation {expectedElevation:0.000} and leave the actor alone ({measured}).";
                Trace("test.stage.orbit", true, $"Left drag orbited the camera against the cursor; the actor stayed ({measured}).");
                return null;

            case StageGesture.Aim or StageGesture.MoveHandle:
                // The character follows the cursor; the pan turns the view, so the orbit and the zoom stay.
                var moved = after.Framed is { } to && before.Framed is { } from ? to - from : (Vector2?)null;
                var aimed = $"{measured}, framing moved {moved?.X ?? float.NaN:0} by {moved?.Y ?? float.NaN:0} px for a {StageTestAimDrag.X:0} by {StageTestAimDrag.Y:0} px drag";
                if (moved is not { } shift || Vector2.Distance(shift, StageTestAimDrag) > 0.25f * StageTestAimDrag.Length() || !actorStill
                    || MathF.Abs(cameraYaw) > StageTestAngleTolerance || MathF.Abs(cameraPitch) > StageTestAngleTolerance || MathF.Abs(zoom) > 0.01f)
                    return $"The {stageTestGesture} drag must move the character with the cursor and change nothing else ({aimed}).";
                Trace(stageTestGesture == StageGesture.Aim ? "test.stage.aim" : "test.stage.move-handle", true, $"The drag moved the character with the cursor ({aimed}).");
                return null;

            case StageGesture.ZoomHandle:
                if (zoom >= 0f || !actorStill || MathF.Abs(cameraYaw) > StageTestAngleTolerance)
                    return $"Dragging the zoom handle up must zoom in and leave the actor and the camera's direction alone ({measured}).";
                Trace("test.stage.zoom-handle", true, $"Dragging the zoom handle up zoomed in ({measured}).");
                return null;

            default:
                var expectedDistance = StageInput.Zoom(before.Camera.Distance, -1f, before.Camera.MinimumDistance, before.Camera.MaximumDistance);
                // The pitch may move a little: the zoom holds the camera's elevation seen from the face.
                if (MathF.Abs(after.Camera.Distance - expectedDistance) > 0.01f || zoom <= 0f || !actorStill
                    || MathF.Abs(cameraYaw) > StageTestAngleTolerance)
                    return $"One wheel notch back must zoom out to {expectedDistance:0.00} and leave the actor and the camera's direction alone ({measured}).";
                Trace("test.stage.zoom", true, $"The wheel zoomed out one step ({measured}).");
                return null;
        }
    }

    private void FailStageTest(string detail)
    {
        ReleaseStageInput();
        var cleaned = RestoreAndStop();
        if (cleaned)
            isOpen = false;
        FinishStageTest(false, cleaned ? detail : $"{detail} Automatic cleanup also failed.");
    }

    private void FinishStageTest(bool passed, string detail)
    {
        Trace("test.stage.finish", passed, detail);
        chatGui.Print($"[Sorcha stage] {(passed ? "PASS" : "FAIL")} - {detail} See dalamud.log for the sanitized trace.");
        stageTestStep = StageTestStep.Idle;
        stageTestPartner = null;
    }
}
