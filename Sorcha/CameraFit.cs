using System.Numerics;

namespace Sorcha;

// Full-body framing that fits the character instead of a fixed zoom, so a tall Au Ra and a Lalafell are framed the same
// way (a fixed MinDistance + 4.8 leaves a tall Au Ra at under half the screen height).
// The GPose camera looks at the upper body and its tilt cannot aim lower (BrioPreview.MinimumVerticalFraming), so the
// feet reach the bottom edge first: the zoom puts them at FeetScreenFraction, which makes the character as large as it
// can be with the feet in view. The character's rendered bounds are not used: their top can project at the neck of a
// tall Au Ra and their bottom 0.18 m under the floor, so fitting them cuts the feet off.
// The actor's ground position projects where the feet are drawn.
// Zooming moves the camera along its view, so the feet's distance below the look-at point on screen is inversely
// proportional to the feet's depth (their distance from the camera along the view), and one measurement at any
// distance gives the distance for the wanted place. That depth equals the look-at point's only when the camera is
// level with the body: from below the feet are nearer, from above farther, and using the look-at point's distance
// zooms far out from a low face close-up (feet at 71% instead of 92%). The zoom value itself is offset from the real
// distance by the game, so the zoom only moves by the change in depth.
internal static class CameraFit
{
    // Where the feet land, as a fraction of the screen height from the top; the rest is a margin under the shoes.
    public const float FeetScreenFraction = 0.92f;

    // The camera zoom at which a span on screen measured as current (its far end seen at depth along the view, at
    // zoom) becomes wanted; null for unusable input.
    public static float? ZoomFor(float zoom, float depth, float current, float wanted)
    {
        if (!(depth > 0f) || !(current > 0f) || !(wanted > 0f)
            || !float.IsFinite(zoom) || !float.IsFinite(depth) || !float.IsFinite(current))
            return null;
        return zoom + depth * (current / wanted - 1f);
    }

    // How far point lies in front of a camera at position that looks at lookAt, measured along the view; zero or less
    // when it is beside or behind the camera, or when the camera has no direction.
    public static float Depth(Vector3 position, Vector3 lookAt, Vector3 point)
    {
        var view = lookAt - position;
        var length = view.Length();
        return length > 0f && float.IsFinite(length) ? Vector3.Dot(point - position, view / length) : 0f;
    }

#if DEBUG
    public static void SelfCheck()
    {
        if (ZoomFor(4f, 6f, 0.5f, 0.5f) is not { } same || MathF.Abs(same - 4f) > 0.0001f)
            throw new InvalidOperationException("A span already at its size must keep its zoom.");
        // Seen from 2 at zoom 1 the span is twice too long, so the real distance must double to 4: zoom 3, not 2.
        if (ZoomFor(1f, 2f, 1f, 0.5f) is not { } farther || MathF.Abs(farther - 3f) > 0.0001f)
            throw new InvalidOperationException("Zooming out must move the camera by the change in real distance.");
        if (ZoomFor(4f, 6f, 0.25f, 0.5f) is not { } closer || MathF.Abs(closer - 1f) > 0.0001f)
            throw new InvalidOperationException("A span at half its size must be seen from half the real distance.");
        if (ZoomFor(4f, 0f, 0.5f, 0.5f) is not null || ZoomFor(4f, 6f, float.NaN, 0.5f) is not null
            || ZoomFor(4f, 6f, 0.5f, 0f) is not null || ZoomFor(4f, 6f, -0.1f, 0.5f) is not null
            || ZoomFor(float.PositiveInfinity, 6f, 0.5f, 0.5f) is not null)
            throw new InvalidOperationException("Unusable measurements must give no zoom.");

        // A camera 4 m in front of a look-at point 1.5 m up, and feet on the ground below it.
        var feet = Vector3.Zero;
        var lookAt = new Vector3(0f, 1.5f, 0f);
        if (MathF.Abs(Depth(new Vector3(0f, 1.5f, 4f), lookAt, feet) - 4f) > 0.0001f)
            throw new InvalidOperationException("Level with the look-at point, the feet are as deep as it.");
        var below = new Vector3(0f, 0.5f, 4f);
        if (Depth(below, lookAt, feet) >= Vector3.Distance(below, lookAt))
            throw new InvalidOperationException("From below, the feet must be nearer than the look-at point.");
        var above = new Vector3(0f, 4f, 4f);
        if (Depth(above, lookAt, feet) <= Vector3.Distance(above, lookAt))
            throw new InvalidOperationException("From above, the feet must be farther than the look-at point.");
        if (Depth(new Vector3(0f, 1.5f, -2f), new Vector3(0f, 1.5f, -6f), feet) > 0f || Depth(lookAt, lookAt, feet) != 0f)
            throw new InvalidOperationException("Feet behind the camera, or a camera without direction, must have no depth.");
    }
#endif
}
