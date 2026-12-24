using System.Numerics;

namespace Sorcha;

// Turns mouse input on the stage (the game view behind the panels) into camera and actor changes: left drag orbits
// the camera, right drag turns the character, the wheel zooms (a middle drag moves the aim, BrioPreview.MoveAim). In
// both drags the side of the character nearest the camera follows the cursor, as with FFXIV's own camera drag on
// default settings. SorchaWindow.Stage.cs reads the mouse there and SorchaWindow.CameraBar.cs on the bar's handles, and
// BrioPreview.Camera.cs applies the results; /sorcha test stage checks the directions in the game.
internal static class StageInput
{
    // A drag across the whole viewport is one and a half turns; the stage between the panels is about half of it.
    private const float TurnsPerViewportWidth = 1.5f;
    // One wheel notch moves the camera by this share of its distance, and never less than MinimumZoomStep, which is
    // small enough for the last steps of a face close-up.
    private const float ZoomStepShare = 0.12f;
    private const float MinimumZoomStep = 0.05f;
    // A drag of the zoom handle over the whole screen height is this many wheel notches.
    private const float ZoomNotchesPerViewportHeight = 20f;

    public static float RadiansPerPixel(float viewportWidth)
        => viewportWidth > 0f && float.IsFinite(viewportWidth) ? TurnsPerViewportWidth * MathF.Tau / viewportWidth : 0f;

    // Radians to add to the actor's yaw (System.Numerics rotation about +Y) for a horizontal right drag.
    public static float ActorTurn(float dragX, float viewportWidth)
        => float.IsFinite(dragX) ? dragX * RadiansPerPixel(viewportWidth) : 0f;

    // New camera yaw and pitch for a left drag. Yaw is FFXIV's Camera.DirH, the compass direction from the point the
    // camera looks at to the camera; pitch is Camera.DirV, which grows as the camera sinks below that point and looks
    // up (both measured in game). Dragging right moves the camera to its left; dragging up lowers it.
    public static (float Yaw, float Pitch) Orbit(float yaw, float pitch, Vector2 drag, float viewportWidth, float minimumPitch, float maximumPitch)
    {
        if (!float.IsFinite(drag.X) || !float.IsFinite(drag.Y))
            return (yaw, pitch);
        var rate = RadiansPerPixel(viewportWidth);
        var newPitch = pitch - drag.Y * rate;
        if (maximumPitch > minimumPitch)
            newPitch = Math.Clamp(newPitch, minimumPitch, maximumPitch);
        return (WrapAngle(yaw - drag.X * rate), newPitch);
    }

    // The direction from the point the camera orbits to the camera, from its yaw and pitch (their senses: Orbit).
    public static Vector3 OrbitDirection(float yaw, float pitch)
        => new(MathF.Sin(yaw) * MathF.Cos(pitch), -MathF.Sin(pitch), MathF.Cos(yaw) * MathF.Cos(pitch));

    // The pitch that brings the camera to targetElevation (radians above the horizon, seen from the point it looks at)
    // from its elevation now, within the game's limits. A lower pitch raises the camera by about as much (the stage test
    // orbits to its angles by the same rule), so this lands near the target rather than exactly on it.
    public static float LevelPitch(float pitch, float elevation, float targetElevation, float minimumPitch, float maximumPitch)
    {
        if (!float.IsFinite(elevation) || !float.IsFinite(targetElevation))
            return pitch;
        var level = pitch + elevation - targetElevation;
        return maximumPitch > minimumPitch ? Math.Clamp(level, minimumPitch, maximumPitch) : level;
    }

    // Wheel notches for a vertical drag of the zoom handle; dragging up zooms in.
    public static float ZoomNotches(float dragY, float viewportHeight)
        => viewportHeight > 0f && float.IsFinite(dragY) ? -dragY * ZoomNotchesPerViewportHeight / viewportHeight : 0f;

    // New camera distance after wheel notches; a positive notch (wheel forward) zooms in.
    public static float Zoom(float distance, float wheelSteps, float minimumDistance, float maximumDistance)
    {
        if (!float.IsFinite(wheelSteps))
            return distance;
        var zoomed = distance - wheelSteps * MathF.Max(MinimumZoomStep, distance * ZoomStepShare);
        return maximumDistance > minimumDistance ? Math.Clamp(zoomed, minimumDistance, maximumDistance) : zoomed;
    }

    // Maps any angle into (-pi, pi].
    public static float WrapAngle(float radians)
    {
        var wrapped = MathF.IEEERemainder(radians, MathF.Tau);
        return wrapped <= -MathF.PI ? wrapped + MathF.Tau : wrapped;
    }

#if DEBUG
    public static void SelfCheck()
    {
        const float width = 1920f;
        var rate = RadiansPerPixel(width);
        if (MathF.Abs(rate * width - TurnsPerViewportWidth * MathF.Tau) > 0.0001f || RadiansPerPixel(0f) != 0f || RadiansPerPixel(float.NaN) != 0f)
            throw new InvalidOperationException("Stage drag rate is wrong.");
        if (ActorTurn(100f, width) <= 0f || ActorTurn(-100f, width) != -ActorTurn(100f, width) || ActorTurn(float.NaN, width) != 0f)
            throw new InvalidOperationException("A right drag must turn the actor with the cursor.");

        var (yaw, pitch) = Orbit(0.5f, 0.1f, new Vector2(100f, -50f), width, -1.4f, 0.7f);
        if (MathF.Abs(yaw - (0.5f - 100f * rate)) > 0.0001f || MathF.Abs(pitch - (0.1f + 50f * rate)) > 0.0001f)
            throw new InvalidOperationException("A left drag must orbit the camera against the cursor and lower it when dragged up.");
        if (Orbit(0f, 0.6f, new Vector2(0f, -4000f), width, -1.4f, 0.7f).Pitch != 0.7f
            || Orbit(0f, 0f, new Vector2(0f, 4000f), width, -1.4f, 0.7f).Pitch != -1.4f)
            throw new InvalidOperationException("Camera pitch must stay within the game's limits.");
        if (MathF.Abs(Orbit(-3.1f, 0f, new Vector2(100f, 0f), width, -1.4f, 0.7f).Yaw) > MathF.PI
            || Orbit(1f, 0.2f, new Vector2(float.NaN, 0f), width, -1.4f, 0.7f) != (1f, 0.2f))
            throw new InvalidOperationException("Camera yaw must wrap and ignore invalid input.");
        if (MathF.Abs(WrapAngle(MathF.Tau + 0.25f) - 0.25f) > 0.0001f || MathF.Abs(WrapAngle(-MathF.PI) - MathF.PI) > 0.0001f)
            throw new InvalidOperationException("Angle wrapping is wrong.");

        if (Vector3.Distance(OrbitDirection(0f, 0f), Vector3.UnitZ) > 0.0001f || Vector3.Distance(OrbitDirection(MathF.PI / 2f, 0f), Vector3.UnitX) > 0.0001f
            || OrbitDirection(1f, -0.5f).Y <= 0f || MathF.Abs(OrbitDirection(1f, -0.5f).Length() - 1f) > 0.0001f)
            throw new InvalidOperationException("The camera must stand along its yaw, and above its orbit point at a negative pitch.");

        if (Zoom(5f, 1f, 1.5f, 20f) >= 5f || Zoom(5f, -1f, 1.5f, 20f) <= 5f
            || Zoom(1.5f, 3f, 1.5f, 20f) != 1.5f || Zoom(19.9f, -3f, 1.5f, 20f) != 20f
            || MathF.Abs(Zoom(0.2f, -1f, 0f, 20f) - (0.2f + MinimumZoomStep)) > 0.0001f || Zoom(5f, float.NaN, 1.5f, 20f) != 5f)
            throw new InvalidOperationException("Wheel zoom is wrong.");
        if (MathF.Abs(ZoomNotches(-108f, 1080f) - 2f) > 0.0001f || !(ZoomNotches(50f, 1080f) < 0f) || ZoomNotches(50f, 0f) != 0f || ZoomNotches(float.NaN, 1080f) != 0f)
            throw new InvalidOperationException("Dragging the zoom handle up must zoom in.");

        // From high above (elevation 0.9 at pitch -0.8) to slightly above (0.1): the pitch grows, so the camera sinks.
        if (MathF.Abs(LevelPitch(-0.8f, 0.9f, 0.1f, -1.4f, 0.7f)) > 0.0001f || LevelPitch(0.5f, 0.6f, 0.1f, -1.4f, 0.7f) != 0.7f
            || LevelPitch(-0.8f, float.NaN, 0.1f, -1.4f, 0.7f) != -0.8f)
            throw new InvalidOperationException("Leveling the camera must move its pitch by the elevation it misses, within the game's limits.");
    }
#endif
}
