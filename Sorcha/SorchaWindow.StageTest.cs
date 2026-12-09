using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;

namespace Sorcha;

// /sorcha test stage: drives the stage with mouse input and checks what moved in the game. The input is queued
// into ImGui the way Dalamud queues real mouse messages, so it goes through the stage window itself (hover, capture,
// buttons) and works while the game is in the background. A right drag must turn the actor and leave the camera
// alone, a left drag must orbit the camera in the documented direction and leave the actor alone, and the wheel must
// zoom; the actor's look-at must be off throughout, so its head follows its body. Before the gestures, ImGui's window
// order must put the stage below every panel, or every click on the panels would land on the stage. It does not
// prove that the game ignores the real mouse over the stage; only a real drag shows that. After the gestures, the
// full-body framing runs from a face close-up (as Head then Clothes) with the camera orbited to several angles from
// below to its highest, and the feet must land near CameraFit.FeetScreenFraction at each, or as near as the closest
// zoom allows. Last, the character must stand in the middle of the free space between the panels, with a card's
// details panel shut and open, from level and from above (BrioPreview.FollowStageCenter).
internal sealed partial class SorchaWindow
{
    private enum StageTestStep
    {
        Idle,
        WaitingForStudio,
        Gesturing,
        Settling,
        Framing,
        Panning,
        WaitingForClose,
    }

    private enum StageGesture
    {
        Turn,
        Orbit,
        Zoom,
    }

    // What a gesture may change: the actor's facing, the camera, and Brio transform repairs (a redraw's symptom).
    private readonly record struct StageReading(float ActorYaw, CameraReading Camera, int Repairs);

    private const int StageTestDragSteps = 8;
    // Longer than a zoom glide, and enough for the game to move the camera after its angles change.
    private const ulong StageTestSettleFrames = 30;
    private const int StageTestAttempts = 10;
    // How long the real cursor must rest before a gesture starts (about half a second).
    private const ulong StageTestQuietFrames = 30;
    // The studio's panel windows (SorchaWindow.Panels.cs); a renamed panel fails the test as not found.
    private static readonly string[] StagePanelNames =
        ["Sorcha Categories##Sorcha", "Sorcha Inspector##Sorcha", "Sorcha Actions##Sorcha"];
    private const float StageTestAngleTolerance = 0.01f;
    // The camera elevations (above the horizon, seen from the look-at point) at which the full body is framed; a right
    // angle is past the pitch limit, so StageInput.Orbit stops the camera there. Below about -0.25 a full-body zoom
    // would put the camera under the floor, which stops it: at the lowest pitch, zoom 6.3 leaves it 1.83 m from the
    // look-at point with the feet behind it, so no zoom frames them from there.
    private static readonly (string Name, float Elevation)[] StageTestFrameAngles =
        [("below", -0.25f), ("level", 0f), ("above", 0.75f), ("high above", 1.1f), ("the highest angle", MathF.PI / 2f)];
    // Where the feet may land after a full-body framing; the default angle lands them at 86 to 94 %.
    private const float StageTestFeetLowest = 0.80f;
    private const float StageTestFeetHighest = 0.98f;
    // Where the character is checked: the camera's elevation and whether a card's details panel shows.
    private static readonly (string Name, float Elevation, bool Details)[] StageTestPanSteps =
        [("level, nothing open", 0f, false), ("level, details open", 0f, true), ("above, details open", 0.75f, true), ("above, details closed", 0.75f, false)];
    // How far from the free space's middle the character may stand, as a share of the screen width.
    private const float StageTestPanTolerance = 0.02f;
    // Longer than a category glide with its full-body correction, which opening a card's part may start.
    private const ulong StageTestPanSettleFrames = 60;
    private static readonly Vector2 StageTestTurnDrag = new(160f, 0f);
    private static readonly Vector2 StageTestOrbitDrag = new(-96f, 40f);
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
    private int stageTestPanStep;
    private string stageTestPans = string.Empty;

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
            FailStageTest(stageTestStep == StageTestStep.Gesturing
                ? $"Timed out waiting for the real mouse to rest before the {stageTestGesture} gesture."
                : $"Timed out at {stageTestStep}.");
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
                if (stageTestGesture == StageGesture.Zoom)
                {
                    stageTestFrameAngle = 0;
                    stageTestFramings = stageTestFramingFailures = string.Empty;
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

            case StageTestStep.Panning:
                AdvanceStagePan(frame);
                break;

            case StageTestStep.WaitingForClose:
                if (isOpen || ExitFadeOpacity > 0f)
                    return;
                FinishStageTest(true, $"Right drag turned the actor, left drag orbited the camera, the wheel zoomed, full-body framing fit from {stageTestFramings}, the character stood in the free space ({stageTestPans}), and the session closed.");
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

    // Phase 0: the camera has settled at the angle, so frame the face, as Head does. Phase 1: from that close-up, frame
    // the full body, as a click on Clothes does; the close-up is where the feet's distance from the camera differs most
    // from the look-at point's. Phase 2: the glide is over; measure two frames later, once the final zoom has been
    // drawn (the view matrices are the last rendered frame's).
    private void AdvanceStageFraming(ulong frame)
    {
        if (frame < stageTestNextFrame || brio.IsCameraGliding)
            return;
        if (stageTestPhase is 0 or 1)
        {
            var target = stageTestPhase == 0 ? CameraFrame.Face : CameraFrame.FullBody;
            if (!brio.Frame(target))
            {
                FailStageTest($"The {target} framing did not start: {brio.Status}");
                return;
            }
            stageTestPhase++;
            stageTestNextFrame = frame + (stageTestPhase == 1 ? 2ul : 1ul);
            return;
        }
        if (stageTestPhase == 2)
        {
            stageTestPhase = 3;
            stageTestNextFrame = frame + 2;
            return;
        }
        // Every angle is framed before the verdict, so one run shows the whole range.
        var (name, _) = StageTestFrameAngles[stageTestFrameAngle];
        var feet = brio.FeetOnScreen();
        var camera = brio.ReadCamera();
        // Seen from high above, the feet stay near the middle of the screen even at the closest zoom; that is the best
        // framing there is, so it passes.
        var closest = camera is { } reading && reading.Distance <= reading.MinimumDistance + 0.01f;
        var result = $"{name} (elevation {camera?.Elevation ?? float.NaN:0.00}, zoom {camera?.Distance ?? float.NaN:0.00}{(closest ? " (closest)" : string.Empty)}, feet at {feet?.ToString("P0") ?? "no measurable place"})";
        if (feet is { } landed && landed <= StageTestFeetHighest && (landed >= StageTestFeetLowest || closest))
            stageTestFramings += $"{(stageTestFramings.Length > 0 ? ", " : string.Empty)}{result}";
        else
            stageTestFramingFailures += $"{(stageTestFramingFailures.Length > 0 ? ", " : string.Empty)}{result}";
        if (++stageTestFrameAngle < StageTestFrameAngles.Length)
        {
            BeginStageFraming(frame);
            return;
        }
        if (stageTestFramingFailures.Length > 0)
        {
            FailStageTest($"Full-body framing missed {StageTestFeetLowest:P0} to {StageTestFeetHighest:P0} of the screen height for the feet from {stageTestFramingFailures}; it fit from {(stageTestFramings.Length > 0 ? stageTestFramings : "no angle")}.");
            return;
        }
        Trace("test.stage.framing", true, $"Full-body framing fit from {stageTestFramings}.");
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
        if (stageCenterX is not { } wanted || brio.CharacterScreenX() is not { } landed || !(viewport.Size.X > 0f))
        {
            FailStageTest($"The character's place on screen could not be measured ({name}).");
            return;
        }
        if (details != (ShownDetails() is not null))
        {
            FailStageTest($"The details panel did not {(details ? "open" : "close")} ({name}).");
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
    // move to the stage centre, press, drag in steps, release, move away. The wheel gesture scrolls instead.
    private void AdvanceStageGesture(ulong frame)
    {
        var io = ImGui.GetIO();
        var button = stageTestGesture == StageGesture.Turn ? ImGuiMouseButton.Right : ImGuiMouseButton.Left;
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
            MoveStagePointer(viewport.WorkPos + viewport.WorkSize / 2f);
            stageTestPhase = 1;
            return;
        }

        if (stageTestGesture == StageGesture.Zoom)
        {
            // Wheel back: the opening category frames the face at the closest zoom, so only zooming out can show.
            io.AddMouseWheelEvent(0f, -1f);
            FinishStageInput(frame);
            return;
        }

        var drag = stageTestGesture == StageGesture.Turn ? StageTestTurnDrag : StageTestOrbitDrag;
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
        stageTestPointer = position;
        ImGui.GetIO().AddMousePosEvent(position.X, position.Y);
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
            stageTestButtonHeld = false;
        }
        io.AddMousePosEvent(NoPointer.X, NoPointer.Y);
    }

    private StageReading? ReadStage()
        => brio.ActorYaw is { } yaw && brio.ReadCamera() is { } camera ? new StageReading(yaw, camera, brio.ModelTransformRepairs) : null;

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
        var cameraStill = MathF.Abs(cameraYaw) < StageTestAngleTolerance && MathF.Abs(cameraPitch) < StageTestAngleTolerance
            && MathF.Abs(azimuth) < StageTestAngleTolerance && MathF.Abs(elevation) < StageTestAngleTolerance;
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

            default:
                var expectedDistance = StageInput.Zoom(before.Camera.Distance, -1f, before.Camera.MinimumDistance, before.Camera.MaximumDistance);
                if (MathF.Abs(after.Camera.Distance - expectedDistance) > 0.01f || zoom <= 0f || !actorStill
                    || MathF.Abs(cameraYaw) > StageTestAngleTolerance || MathF.Abs(cameraPitch) > StageTestAngleTolerance)
                    return $"One wheel notch back must zoom out to {expectedDistance:0.00} and change nothing else ({measured}).";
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
    }
}
