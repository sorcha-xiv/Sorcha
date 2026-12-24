using System.Numerics;
using Dalamud.Interface.Utility;
using GameCamera = FFXIVClientStructs.FFXIV.Client.Game.Camera;

namespace Sorcha;

internal enum CameraFrame
{
    Face,
    UpperBody,
    FullBody,
    Mount,
}

// One reading of the GPose camera: its orbit angles, zoom and their limits as the game stores them, where the camera
// actually stands relative to the point it looks at (compass azimuth and elevation above the horizon), and its pan
// (BrioPreview.Pan.cs; NaN when the field does not hold a pair of angles).
internal readonly record struct CameraReading(
    float Yaw,
    float Pitch,
    float Distance,
    float MinimumPitch,
    float MaximumPitch,
    float MinimumDistance,
    float MaximumDistance,
    float Azimuth,
    float Elevation,
    Vector2 Pan);

// The studio's use of FFXIV's GPose camera: category framing (CameraFit), the stage's orbit and zoom, and giving the
// camera back as it was (BrioPreview.Pan.cs aims the view at the framed character). It writes the active camera's
// fields; there are no hooks.
internal sealed partial class BrioPreview
{
    private float? originalCameraDistance;
    private float originalCameraInterpDistance;
    private float originalCameraSavedDistance;
    private float originalCameraMinimumDistance;
    private float originalCameraYaw;
    private float originalCameraPitch;

    // The closest the studio lets the camera come to the point it orbits, for face close-ups: the game's GPose limit
    // (1.5) stops short of the face, so the studio lowers the limit as Brio's unlocked camera does, and Exit puts the
    // game's back. At 0.4 the face fills the screen height; nearer, the look-at point (well below the face) needs
    // more pan than MaximumPan to keep the face in view. A character the game would hide sooner stops the camera sooner
    // (BrioPreview.CameraHold.cs).
    private const float ClosestDistance = 0.4f;

    // Category changes reframe the camera. Writing the new zoom at once would cut from a face close-up to the full body
    // in a single frame, so Frame only sets a target and AdvanceCameraGlide eases there over a quarter second. At open
    // this runs during the black hold (ActorSettleFrames is longer). The wheel zooms through the same glide.
    private const int CameraGlideFrames = 15;
    // A drag of the zoom handle moves the zoom every frame, and each move starts its glide again, so it is short: over
    // CameraGlideFrames the camera would hardly move until the drag stopped.
    private const int DragZoomFrames = 3;
    // A fit is measured from where the camera stands before its glide, and the glide's pitch and the pan's aim move the
    // span's depth a little, so the finished glide is measured again and, when its zoom misses by more than this share,
    // corrected once by a short glide.
    private const float FitCorrectionShare = 0.03f;
    private const int FitCorrectionFrames = 8;
    // The share of the elevation a wheel zoom has drifted that each of its glide's frames takes back (HoldElevation).
    private const float ElevationHoldRate = 0.5f;

    // The camera's elevation above the horizon (seen from the framed span's middle) that opening the studio and reset
    // view glide to: just above eye level for the face, a little higher for the body, as in the character creator.
    // Otherwise the studio keeps the game camera's pitch, and a camera that starts high looks down on the top of the
    // head. Choosing a part keeps the player's own angle.
    private static float LevelElevation(CameraFrame frame) => frame switch
    {
        CameraFrame.Face => 0.05f,
        CameraFrame.UpperBody => 0.10f,
        _ => 0.15f,
    };

    // The zoom of a framing without a span to fit: the mount, whose rider's head says little about the mount beneath,
    // and the few frames of a redraw, when the actor has no model to measure.
    private static float FallbackDistance(CameraFrame frame) => frame switch
    {
        CameraFrame.Face => 0.9f,
        CameraFrame.UpperBody => 2.2f,
        CameraFrame.Mount => 10.5f,
        _ => 4.5f,
    };

    private CameraGlide? cameraGlide;
    // The framing the camera was last glided to. Choosing a part with the same framing leaves the camera where it is:
    // each glide measures the character afresh and lands a little differently, so the character would shift on every
    // click. It also keeps the player's own zoom and middle-drag aim between such parts. Reset view, opening the studio
    // (level) and the camera bar's framings (refit) always reframe.
    private CameraFrame? framed;
    // Frames until a finished fitting glide is measured, for its correction or the [Camera] log line; the view matrices
    // that WorldToScreen uses are the last rendered frame's, so the measurement waits for the final zoom to be drawn.
    // Any new glide or orbit cancels it.
    private int fitCheckFrames;
    private CameraGlide? fitCheckGlide;
    // Frames until a finished leveling glide is measured against levelTarget, like the fit once the final pitch has
    // been drawn. The same glide changes the zoom, which moves the elevation too when the span's middle is not the
    // look-at point, so a miss beyond LevelTolerance is corrected once by a short glide of the pitch alone, which moves
    // the elevation by about as much. Then a [Camera] line logs the angle reached.
    private const float LevelTolerance = 0.03f;
    private int levelCheckFrames;
    private float levelTarget;
    private float levelStart;
    private bool levelFits;
    private bool levelCorrected;

    // Fits: the glide ends on a fitted span, which is measured and, unless Corrects (it is the correction already),
    // corrected. Pitch, when set, glides Camera.DirV too (the game has no interpolated pitch to write). HoldElevation,
    // when set, keeps the camera at that elevation seen from the framed span's middle instead: the wheel zooms toward
    // the game's look-at point, which sits below the face, so a close-up would otherwise sink under the chin and look
    // up at it. An orbit releases both, so the glide never fights the player's drag.
    private sealed class CameraGlide(
        float fromDistance, float toDistance, bool fits = false, bool corrects = false, int frames = CameraGlideFrames,
        (float From, float To)? pitch = null, float? holdElevation = null)
    {
        public (float From, float To)? Pitch { get; private set; } = pitch;

        public float? HoldElevation { get; private set; } = holdElevation;

        public void ReleasePitch()
        {
            Pitch = null;
            HoldElevation = null;
        }

        public bool Fits => fits;

        public bool Corrects => corrects;

        public int Frames => frames;

        public int Frame;

        public float ToDistance => toDistance;

        public (float Distance, float? Pitch) At(float progress)
        {
            var eased = progress * progress * (3f - 2f * progress);
            return (fromDistance + (toDistance - fromDistance) * eased,
                Pitch is { } angles ? angles.From + (angles.To - angles.From) * eased : null);
        }
    }

    public CameraFrame? Framing => framed;

    // True until a fitting glide has also been measured, since that measurement may start its correction.
    public bool IsCameraGliding => cameraGlide is not null || fitCheckGlide is not null || levelCheckFrames > 0;

    private void StartGlide(CameraGlide? glide)
    {
        cameraGlide = glide;
        if (glide is not null)
            IsZoomHeld = false;
        fitCheckFrames = 0;
        fitCheckGlide = null;
        levelCheckFrames = 0;
    }

    // Called every frame while the studio is open.
    public unsafe void AdvanceCameraGlide()
    {
        if ((levelCheckFrames > 0 || fitCheckFrames > 0) && CanMeasureFraming())
        {
            // Before the fit check: a pitch correction ends on its own fit check (levelFits).
            if (levelCheckFrames > 0 && --levelCheckFrames == 0)
                CheckLevel();
            if (fitCheckFrames > 0 && --fitCheckFrames == 0 && fitCheckGlide is { } finished)
            {
                fitCheckGlide = null;
                if (finished.Corrects || !CorrectFit())
                    LogFit();
            }
        }
        if (cameraGlide is not { } glide)
        {
            HoldCameraDrawn();
            return;
        }
        var camera = GetActiveCamera();
        if (camera == null || !IsActive || !IsGPosing)
        {
            StartGlide(null);
            return;
        }
        glide.Frame++;
        var (distance, pitch) = glide.At(Math.Min(1f, glide.Frame / (float)glide.Frames));
        WriteDistance(camera, DrawnDistance(camera, distance));
        if (pitch is { } angle)
            camera->DirV = angle;
        else if (glide.HoldElevation is { } hold && SubjectElevation(camera->SceneCamera.Position) is { } elevation)
            camera->DirV = StageInput.LevelPitch(camera->DirV, hold + ElevationHoldRate * (elevation - hold), hold, camera->DirVMin, camera->DirVMax);
        if (glide.Frame < glide.Frames)
            return;
        StartGlide(null);
        if (glide.Pitch is not null)
            levelCheckFrames = 2;
        if (glide.Fits)
        {
            fitCheckFrames = 2;
            fitCheckGlide = glide;
        }
    }

    // False while a redraw leaves the actor without a model. The checks wait for the new one: the look-at point that
    // LevelingElevation falls back to sits below the face, so leveling on it would leave the camera looking up at the
    // chin. The mount has no span and is always measured from that point.
    private bool CanMeasureFraming() => framed == CameraFrame.Mount || FramedSubject() is not null;

    private unsafe void CheckLevel()
    {
        var camera = GetActiveCamera();
        if (camera == null || !IsActive || !IsGPosing || LevelingElevation(camera) is not { } elevation)
            return;
        if (!levelCorrected && MathF.Abs(elevation - levelTarget) > LevelTolerance)
        {
            levelCorrected = true;
            var pitch = StageInput.LevelPitch(camera->DirV, elevation, levelTarget, camera->DirVMin, camera->DirVMax);
            StartGlide(new CameraGlide(camera->Distance, camera->Distance, levelFits, frames: FitCorrectionFrames, pitch: (camera->DirV, pitch)));
            return;
        }
        log.Information("[Camera] Leveled from elevation {Start:0.00} to {Elevation:0.00} (target {Target:0.00}{Corrected}).",
            levelStart, elevation, levelTarget, levelCorrected ? ", corrected once" : string.Empty);
    }

    // The elevation leveling aims for: seen from the framed span's middle, or from the look-at point for the mount.
    private unsafe float? LevelingElevation(GameCamera* camera)
        => SubjectElevation(camera->SceneCamera.Position) ?? ReadCamera()?.Elevation;

    // Starts the one correcting glide when the finished glide left the span off its size and a reachable zoom fixes it;
    // false when no correction is needed or possible (span not measurable, zoom at its limit).
    private unsafe bool CorrectFit()
    {
        var camera = GetActiveCamera();
        if (camera == null || !IsActive || !IsGPosing || FramedSubject() is not { } subject || FitDistance(camera, subject) is not { } fit)
            return false;
        var distance = ClampDistance(camera, fit);
        if (MathF.Abs(distance - camera->Distance) <= FitCorrectionShare * camera->Distance)
            return false;
        StartGlide(new CameraGlide(camera->Distance, distance, fits: true, corrects: true, frames: FitCorrectionFrames));
        return true;
    }

    // level: also glide the pitch to the frame's LevelElevation (opening the studio and reset view). refit: frame again
    // from the player's own angle even when the camera already has this framing.
    public unsafe bool Frame(CameraFrame frame, bool level = false, bool refit = false)
    {
        var camera = GetActiveCamera();
        if (camera == null)
        {
            Status = "FFXIV's active camera is unavailable.";
            return false;
        }
        if (!IsActive || !IsGPosing)
            return false;
        if (!level && !refit && framed == frame)
            return true;

        CaptureCamera();
        framed = frame;
        aimOffset = Vector2.Zero;
        var subject = FramedSubject();
        var distance = ClampDistance(camera, (subject is { } span ? FitDistance(camera, span) : null) ?? FallbackDistance(frame));
        (float, float)? pitch = null;
        if (level && LevelingElevation(camera) is { } elevation)
        {
            levelTarget = LevelElevation(frame);
            levelStart = elevation;
            levelFits = subject is not null;
            levelCorrected = false;
            pitch = (camera->DirV, StageInput.LevelPitch(camera->DirV, elevation, levelTarget, camera->DirVMin, camera->DirVMax));
        }
        StartGlide(new CameraGlide(camera->Distance, distance, subject is not null, pitch: pitch));
        return true;
    }

    // The zoom at which the span fills its share of the screen height, measured from where the camera stands now; null
    // when the span's middle is not in front of the camera.
    private unsafe float? FitDistance(GameCamera* camera, CameraSubject subject)
        => CameraFit.DepthFor(subject, HalfFieldTangent(camera), stageRoomWidth) is { } wanted
            ? CameraFit.ZoomFor(camera->Distance, CameraFit.Depth(camera->SceneCamera.Position, camera->SceneCamera.LookAtVector, subject.Center), wanted)
            : null;

    private static unsafe float ClampDistance(GameCamera* camera, float distance)
        => camera->MaxDistance > camera->MinDistance ? Math.Clamp(distance, camera->MinDistance, camera->MaxDistance) : distance;

    // After each fitting glide: how much of the screen the span fills and where, from which angle and distance, so a
    // recording or a log shows whether the fit holds.
    private unsafe void LogFit()
    {
        var camera = GetActiveCamera();
        if (camera == null || framed is not { } frame || FramedSubject() is not { } subject || ReadCamera() is not { } reading)
            return;
        var real = Vector3.Distance(camera->SceneCamera.Position, camera->SceneCamera.LookAtVector);
        var elevation = SubjectElevation(camera->SceneCamera.Position) ?? float.NaN;
        var viewport = ImGuiHelpers.MainViewport;
        if (FramedOnScreen() is { } span && viewport.Size.Y > 0f)
            log.Information("[Camera] {Frame} framed at {Share:P0} of the screen height (target {Target:P0}), its middle {Middle:P0} down the screen, elevation {Elevation:0.00}, zoom {Zoom:0.00}, {Real:0.00} m from the look-at point.",
                frame, span.Bottom - span.Top, subject.ScreenShare, (span.Middle.Y - viewport.Pos.Y) / viewport.Size.Y, elevation, reading.Distance, real);
        else
            log.Information("[Camera] {Frame} framed with the span behind the camera, elevation {Elevation:0.00}, zoom {Zoom:0.00}, {Real:0.00} m from the look-at point.",
                frame, elevation, reading.Distance, real);
    }

    // A left drag on the stage: orbits the camera around the point it looks at (StageInput.Orbit).
    public unsafe bool OrbitCamera(Vector2 dragPixels, float viewportWidth)
    {
        var camera = GetActiveCamera();
        if (camera == null || !IsActive || !IsGPosing)
            return false;
        CaptureCamera();
        // An orbit started right after a glide keeps the zoom and angle the player sees; no correction follows it.
        levelCheckFrames = 0;
        fitCheckFrames = 0;
        fitCheckGlide = null;
        cameraGlide?.ReleasePitch();
        var (yaw, pitch) = StageInput.Orbit(camera->DirH, camera->DirV, dragPixels, viewportWidth, camera->DirVMin, camera->DirVMax);
        camera->DirH = yaw;
        camera->DirV = pitch;
        return true;
    }

    // Wheel notches on the stage, or shares of one from a drag of the zoom handle (dragged). Notches add up: each starts
    // from where a running glide was heading.
    public unsafe bool ZoomCamera(float wheelSteps, bool dragged = false)
    {
        var camera = GetActiveCamera();
        if (camera == null || !IsActive || !IsGPosing)
            return false;
        CaptureCamera();
        var distance = StageInput.Zoom(cameraGlide?.ToDistance ?? camera->Distance, wheelSteps, camera->MinDistance, camera->MaxDistance);
        // A zoom during a leveling glide keeps leveling, from the pitch reached so far; otherwise it holds the elevation
        // the first of a run of notches started from.
        (float, float)? pitch = cameraGlide?.Pitch is { } leveling ? (camera->DirV, leveling.To) : null;
        var hold = pitch is null ? cameraGlide?.HoldElevation ?? SubjectElevation(camera->SceneCamera.Position) : null;
        StartGlide(new CameraGlide(camera->Distance, distance, frames: dragged ? DragZoomFrames : CameraGlideFrames, pitch: pitch, holdElevation: hold));
        return true;
    }

    public unsafe CameraReading? ReadCamera()
    {
        var camera = GetActiveCamera();
        if (camera == null || !IsGPosing)
            return null;
        Vector3 position = camera->SceneCamera.Position;
        Vector3 lookAt = camera->SceneCamera.LookAtVector;
        var offset = position - lookAt;
        return new CameraReading(
            camera->DirH,
            camera->DirV,
            camera->Distance,
            camera->DirVMin,
            camera->DirVMax,
            camera->MinDistance,
            camera->MaxDistance,
            MathF.Atan2(offset.X, offset.Z),
            MathF.Atan2(offset.Y, MathF.Sqrt(offset.X * offset.X + offset.Z * offset.Z)),
            ReadPan(camera) ?? new Vector2(float.NaN));
    }

    // The studio's first camera write: remembers the camera as the player had it for RestoreCamera and lowers the zoom
    // limit to ClosestDistance.
    private unsafe void CaptureCamera()
    {
        if (originalCameraDistance.HasValue)
            return;

        var camera = GetActiveCamera();
        if (camera == null)
            return;

        originalCameraDistance = camera->Distance;
        originalCameraInterpDistance = camera->InterpDistance;
        originalCameraSavedDistance = camera->SavedDistance;
        originalCameraMinimumDistance = camera->MinDistance;
        originalCameraYaw = camera->DirH;
        originalCameraPitch = camera->DirV;
        CapturePan(camera);
        camera->MinDistance = MathF.Min(camera->MinDistance, ClosestDistance);
    }

    private unsafe void RestoreCamera()
    {
        StartGlide(null);
        framed = null;
        aimOffset = Vector2.Zero;
        if (originalCameraDistance is not { } distance)
            return;

        var camera = GetActiveCamera();
        if (camera != null)
        {
            camera->MinDistance = originalCameraMinimumDistance;
            camera->Distance = distance;
            camera->InterpDistance = originalCameraInterpDistance;
            camera->SavedDistance = originalCameraSavedDistance;
            camera->DirH = originalCameraYaw;
            camera->DirV = originalCameraPitch;
            RestorePan(camera);
        }

        originalCameraDistance = null;
    }

    private static unsafe GameCamera* GetActiveCamera()
    {
        var manager = FFXIVClientStructs.FFXIV.Client.Game.Control.CameraManager.Instance();
        return manager == null ? null : manager->GetActiveCamera();
    }
}
