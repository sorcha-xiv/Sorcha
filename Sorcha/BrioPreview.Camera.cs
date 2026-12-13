using System.Numerics;

namespace Sorcha;

internal enum CameraFrame
{
    Face,
    UpperBody,
    FullBody,
    Mount,
}

// One reading of the GPose camera: its orbit angles, zoom and their limits as the game stores them, where the camera
// actually stands relative to the point it looks at (compass azimuth and elevation above the horizon), and its sideways
// pan (BrioPreview.Pan.cs; NaN when the field does not hold an angle).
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
    float Pan);

// The studio's use of FFXIV's GPose camera: category framing, the stage's orbit and zoom, and giving the camera
// back as it was (BrioPreview.Pan.cs keeps the character in the stage's free space). It writes the active camera's
// fields; there are no hooks.
internal sealed partial class BrioPreview
{
    private float? originalCameraDistance;
    private float originalCameraInterpDistance;
    private float originalCameraSavedDistance;
    private float originalCameraTilt;
    private float originalCameraYaw;
    private float originalCameraPitch;

    // The camera tilt range Frame stays within (FFXIV refreshes TiltOffset each frame; its setter clamps further).
    private const float MinimumVerticalFraming = -0.08f;
    private const float MaximumVerticalFraming = 0.21f;

    // Category changes reframe the camera. Writing the new zoom at once would cut from a face close-up to the full body
    // in a single frame, so Frame only sets a target and AdvanceCameraGlide eases there over a quarter second. At open
    // this runs during the black hold (ActorSettleFrames is longer). The wheel zooms through the same glide.
    private const int CameraGlideFrames = 15;
    // The full-body fit is measured with the tilt the camera has before the glide, and the face close-up tilts it more
    // and orbits closer to a point above the look-at point, so from Head the fit lands short (feet at 77 to 82% instead
    // of 92%). The finished glide is therefore measured again with its final tilt and, when the feet miss by more than
    // this share of the screen height, corrected once by a short glide.
    private const float FullBodyCorrectionThreshold = 0.015f;
    private const int FullBodyCorrectionFrames = 8;

    // The camera's elevation above the horizon (seen from the look-at point) that opening the studio and reset view glide
    // to: just above eye level for the face, a little higher for the body, as in the character creator. Otherwise the
    // studio keeps the game camera's pitch, and a camera that starts high looks down on the top of the head. Choosing a
    // part keeps the player's own angle.
    private static float LevelElevation(CameraFrame frame) => frame switch
    {
        CameraFrame.Face => 0.05f,
        CameraFrame.UpperBody => 0.10f,
        _ => 0.15f,
    };
    private CameraGlide? cameraGlide;
    // The framing the camera was last glided to. Choosing a part with the same framing leaves the camera where it is:
    // each full-body glide measures the feet afresh and lands a little differently (zoom 4.58, 4.63, then 4.38 for three
    // parts), so the character would shift on every click. It also keeps the player's own zoom between such parts.
    // Reset view and opening the studio (level) always reframe.
    private CameraFrame? framed;
    // Frames until a finished full-body glide is measured, for its correction or the [Camera] log line; the view
    // matrices that WorldToScreen uses are the last rendered frame's, so the measurement waits for the final zoom to be
    // drawn. Any new glide or orbit cancels it.
    private int fullBodyCheckFrames;
    private CameraGlide? fullBodyCheckGlide;
    // Frames until a finished leveling glide is measured against levelTarget, like the full-body fit once the final
    // pitch has been drawn. The same glide changes zoom and tilt, which move the elevation too (the face close-up can
    // land at 0.22 for a 0.05 target), so a miss beyond LevelTolerance is corrected once by a short glide of the pitch
    // alone, which moves the elevation by about as much. Then a [Camera] line logs the angle reached.
    private const float LevelTolerance = 0.03f;
    private int levelCheckFrames;
    private float levelTarget;
    private float levelStart;
    private bool levelFits;
    private bool levelCorrected;

    // Fits: the glide ends on a full-body framing, which is measured and, unless Corrects (it is the correction
    // already), corrected. Pitch, when set, glides Camera.DirV too (the game has no interpolated pitch to write); an
    // orbit releases it, so the glide never fights the player's drag.
    private sealed class CameraGlide(
        float fromDistance, float toDistance, float fromTilt, float toTilt, bool fits = false, bool corrects = false, int frames = CameraGlideFrames,
        (float From, float To)? pitch = null)
    {
        public (float From, float To)? Pitch { get; private set; } = pitch;

        public void ReleasePitch() => Pitch = null;

        public bool Fits => fits;

        public bool Corrects => corrects;

        public int Frames => frames;

        public int Frame;

        public float ToDistance => toDistance;

        public float ToTilt => toTilt;

        public (float Distance, float Tilt, float? Pitch) At(float progress)
        {
            var eased = progress * progress * (3f - 2f * progress);
            return (fromDistance + (toDistance - fromDistance) * eased, fromTilt + (toTilt - fromTilt) * eased,
                Pitch is { } angles ? angles.From + (angles.To - angles.From) * eased : null);
        }
    }

    // True until a full-body glide has also been measured, since that measurement may start its correction.
    public bool IsCameraGliding => cameraGlide is not null || fullBodyCheckGlide is not null || levelCheckFrames > 0;

    private void StartGlide(CameraGlide? glide)
    {
        cameraGlide = glide;
        fullBodyCheckFrames = 0;
        fullBodyCheckGlide = null;
        levelCheckFrames = 0;
    }

    // Called every frame while the studio is open.
    public unsafe void AdvanceCameraGlide()
    {
        // Before the full-body check: a pitch correction ends on its own full-body check (levelFits).
        if (levelCheckFrames > 0 && --levelCheckFrames == 0)
            CheckLevel();
        if (fullBodyCheckFrames > 0 && --fullBodyCheckFrames == 0 && fullBodyCheckGlide is { } finished)
        {
            fullBodyCheckGlide = null;
            if (finished.Corrects || !CorrectFullBody(finished.ToTilt))
                LogFullBodyFit();
        }
        if (cameraGlide is not { } glide)
            return;
        var camera = GetActiveCamera();
        if (camera == null || !IsActive || !IsGPosing)
        {
            StartGlide(null);
            return;
        }
        glide.Frame++;
        var (distance, tilt, pitch) = glide.At(Math.Min(1f, glide.Frame / (float)glide.Frames));
        camera->Distance = distance;
        camera->InterpDistance = distance;
        camera->SavedDistance = distance;
        // FFXIV refreshes this field each frame. Use its setter.
        camera->SetTiltOffset(tilt);
        if (pitch is { } angle)
            camera->DirV = angle;
        if (glide.Frame < glide.Frames)
            return;
        StartGlide(null);
        if (glide.Pitch is not null)
            levelCheckFrames = 2;
        if (glide.Fits)
        {
            fullBodyCheckFrames = 2;
            fullBodyCheckGlide = glide;
        }
    }

    private unsafe void CheckLevel()
    {
        var camera = GetActiveCamera();
        if (camera == null || !IsActive || !IsGPosing || ReadCamera() is not { } reading)
            return;
        if (!levelCorrected && MathF.Abs(reading.Elevation - levelTarget) > LevelTolerance)
        {
            levelCorrected = true;
            var pitch = StageInput.LevelPitch(camera->DirV, reading.Elevation, levelTarget, camera->DirVMin, camera->DirVMax);
            StartGlide(new CameraGlide(camera->Distance, camera->Distance, camera->TiltOffset, camera->TiltOffset, levelFits,
                frames: FullBodyCorrectionFrames, pitch: (camera->DirV, pitch)));
            return;
        }
        log.Information("[Camera] Leveled from elevation {Start:0.00} to {Elevation:0.00} (target {Target:0.00}{Corrected}).",
            levelStart, reading.Elevation, levelTarget, levelCorrected ? ", corrected once" : string.Empty);
    }

    // Starts the one correcting glide when the finished full-body glide left the feet off their place and a reachable
    // zoom moves them; false when no correction is needed or possible (feet not measurable, zoom at its limit).
    private unsafe bool CorrectFullBody(float tilt)
    {
        var camera = GetActiveCamera();
        if (camera == null || !IsActive || !IsGPosing || FeetOnScreen() is not { } feet
            || MathF.Abs(feet - CameraFit.FeetScreenFraction) <= FullBodyCorrectionThreshold
            || FullBodyDistance(camera->Distance, camera->SceneCamera.Position, camera->SceneCamera.LookAtVector) is not { } distance)
            return false;
        if (camera->MaxDistance > camera->MinDistance)
            distance = Math.Clamp(distance, camera->MinDistance, camera->MaxDistance);
        if (MathF.Abs(distance - camera->Distance) < 0.05f)
            return false;
        StartGlide(new CameraGlide(camera->Distance, distance, tilt, tilt, fits: true, corrects: true, frames: FullBodyCorrectionFrames));
        return true;
    }

    // level: also glide the pitch to the frame's LevelElevation (opening the studio and reset view).
    public unsafe bool Frame(CameraFrame frame, bool level = false)
    {
        var camera = GetActiveCamera();
        if (camera == null)
        {
            Status = "FFXIV's active camera is unavailable.";
            return false;
        }
        if (!IsActive || !IsGPosing)
            return false;
        if (!level && framed == frame)
            return true;

        CaptureCamera();
        framed = frame;
        var distance = frame switch
        {
            CameraFrame.Face => camera->MinDistance,
            CameraFrame.UpperBody => camera->MinDistance + 1.2f,
            // The rider's feet are above the ground and give a poor fit for the mount beneath them.
            CameraFrame.Mount => camera->MinDistance + 9f,
            // The old fixed zoom stays for the few frames of a redraw, when the actor has no model to measure.
            _ => FullBodyDistance(camera->Distance, camera->SceneCamera.Position, camera->SceneCamera.LookAtVector) ?? camera->MinDistance + 4.8f,
        };
        var fits = frame == CameraFrame.FullBody;
        var tilt = frame switch
        {
            CameraFrame.Face => 0.10f,
            _ => MinimumVerticalFraming,
        };

        if (camera->MaxDistance > camera->MinDistance)
            distance = Math.Clamp(distance, camera->MinDistance, camera->MaxDistance);
        (float, float)? pitch = null;
        if (level && ReadCamera() is { } reading)
        {
            levelTarget = LevelElevation(frame);
            levelStart = reading.Elevation;
            levelFits = fits;
            levelCorrected = false;
            pitch = (camera->DirV, StageInput.LevelPitch(camera->DirV, reading.Elevation, levelTarget, camera->DirVMin, camera->DirVMax));
        }
        StartGlide(new CameraGlide(camera->Distance, distance, camera->TiltOffset, Math.Clamp(tilt, MinimumVerticalFraming, MaximumVerticalFraming), fits,
            pitch: pitch));
        return true;
    }

    // The zoom that puts the character's feet at CameraFit.FeetScreenFraction of the screen height, measured from where
    // they and the look-at point project now, or null when they cannot be measured or are not below it. The feet's
    // depth is measured along the view, since zooming moves the camera along it: seen from below or above, the feet are
    // nearer or farther than the look-at point, most of all from a face close-up.
    private float? FullBodyDistance(float zoom, Vector3 cameraPosition, Vector3 lookAt)
        => MeasureFeet(lookAt, out var feet, out var lookAtOnScreen, out var feetPosition)
            ? CameraFit.ZoomFor(zoom, CameraFit.Depth(cameraPosition, lookAt, feetPosition), feet - lookAtOnScreen, CameraFit.FeetScreenFraction - lookAtOnScreen)
            : null;

    // Where the actor's ground position (the soles of its feet) and the look-at point land on screen, as fractions of
    // the screen height from the top (feet below the bottom edge measure above 1); false when either is behind the
    // camera.
    private unsafe bool MeasureFeet(Vector3 lookAt, out float feet, out float lookAtOnScreen, out Vector3 feetPosition)
    {
        feet = lookAtOnScreen = 0f;
        feetPosition = default;
        var device = FFXIVClientStructs.FFXIV.Client.Graphics.Kernel.Device.Instance();
        if (device == null || device->Height == 0 || actor is not { } target || !Exists(target))
            return false;
        var native = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)target.Address;
        if (native == null || !gameGui.WorldToScreen(native->Position, out var feetPoint, out _)
            || !gameGui.WorldToScreen(lookAt, out var lookAtPoint, out _))
            return false;
        feetPosition = native->Position;
        // WorldToScreen adds the main viewport's position; the fractions are relative to the game's own screen.
        var top = Dalamud.Interface.Utility.ImGuiHelpers.MainViewport.Pos.Y;
        feet = (feetPoint.Y - top) / device->Height;
        lookAtOnScreen = (lookAtPoint.Y - top) / device->Height;
        return true;
    }

    // Where the actor's feet are on screen now, as a fraction of the screen height from the top (the stage test's
    // framing check); null when they cannot be measured.
    public unsafe float? FeetOnScreen()
    {
        var camera = GetActiveCamera();
        return camera != null && IsActive && MeasureFeet(camera->SceneCamera.LookAtVector, out var feet, out _, out _) ? feet : null;
    }

    // After each full-body glide: where the feet landed and from which angle and distance, so a recording or a log
    // shows whether the fit holds.
    private unsafe void LogFullBodyFit()
    {
        var camera = GetActiveCamera();
        if (camera == null || ReadCamera() is not { } reading)
            return;
        var real = Vector3.Distance(camera->SceneCamera.Position, camera->SceneCamera.LookAtVector);
        if (FeetOnScreen() is { } feet)
            log.Information("[Camera] Full body framed with the feet at {Feet:P0} of the screen height (target {Target:P0}), elevation {Elevation:0.00}, zoom {Zoom:0.00}, {Real:0.00} m from the look-at point.",
                feet, CameraFit.FeetScreenFraction, reading.Elevation, reading.Distance, real);
        else
            log.Information("[Camera] Full body framed with the feet behind the camera, elevation {Elevation:0.00}, zoom {Zoom:0.00}, {Real:0.00} m from the look-at point.",
                reading.Elevation, reading.Distance, real);
    }

    // A left drag on the stage: orbits the camera around the point it looks at (StageInput.Orbit).
    public unsafe bool OrbitCamera(Vector2 dragPixels, float viewportWidth)
    {
        var camera = GetActiveCamera();
        if (camera == null || !IsActive || !IsGPosing)
            return false;
        CaptureCamera();
        // An orbit started right after a full-body glide keeps the zoom the player sees; no correction follows it.
        fullBodyCheckFrames = 0;
        fullBodyCheckGlide = null;
        cameraGlide?.ReleasePitch();
        var (yaw, pitch) = StageInput.Orbit(camera->DirH, camera->DirV, dragPixels, viewportWidth, camera->DirVMin, camera->DirVMax);
        camera->DirH = yaw;
        camera->DirV = pitch;
        return true;
    }

    // Wheel notches on the stage. Notches add up: each starts from where a running glide was heading, and keeps
    // that glide's tilt target, so zooming during a category reframe does not cancel it.
    public unsafe bool ZoomCamera(float wheelSteps)
    {
        var camera = GetActiveCamera();
        if (camera == null || !IsActive || !IsGPosing)
            return false;
        CaptureCamera();
        var distance = StageInput.Zoom(cameraGlide?.ToDistance ?? camera->Distance, wheelSteps, camera->MinDistance, camera->MaxDistance);
        // A zoom during a leveling glide keeps leveling, from the pitch reached so far.
        (float, float)? pitch = cameraGlide?.Pitch is { } leveling ? (camera->DirV, leveling.To) : null;
        StartGlide(new CameraGlide(camera->Distance, distance, camera->TiltOffset, cameraGlide?.ToTilt ?? camera->TiltOffset, pitch: pitch));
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
            ReadPan(camera) ?? float.NaN);
    }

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
        originalCameraTilt = camera->TiltOffset;
        originalCameraYaw = camera->DirH;
        originalCameraPitch = camera->DirV;
        CapturePan(camera);
    }

    private unsafe void RestoreCamera()
    {
        StartGlide(null);
        framed = null;
        if (originalCameraDistance is not { } distance)
            return;

        var camera = GetActiveCamera();
        if (camera != null)
        {
            camera->Distance = distance;
            camera->InterpDistance = originalCameraInterpDistance;
            camera->SavedDistance = originalCameraSavedDistance;
            camera->SetTiltOffset(originalCameraTilt);
            camera->DirH = originalCameraYaw;
            camera->DirV = originalCameraPitch;
            RestorePan(camera);
        }

        originalCameraDistance = null;
    }

    private static unsafe FFXIVClientStructs.FFXIV.Client.Game.Camera* GetActiveCamera()
    {
        var manager = FFXIVClientStructs.FFXIV.Client.Game.Control.CameraManager.Instance();
        return manager == null ? null : manager->GetActiveCamera();
    }
}
