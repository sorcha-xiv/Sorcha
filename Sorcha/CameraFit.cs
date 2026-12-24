using System.Numerics;

namespace Sorcha;

// What the camera shows of the character in a framing, and how far it stands for it, so a Lalafell, a tall Au Ra and
// a seated pose are framed alike. A framing is a vertical span of the character in the world (bottom to top) that
// fills a share of the screen height, aimed at its middle. BrioPreview.Subject.cs measures the ground position and
// the head bone where the current pose puts it.
// The GPose camera orbits a look-at point the game picks (around the upper body, wherever the character's head is)
// and no field moves it without a hook, so the view is aimed at the span's middle with the camera's pan instead
// (BrioPreview.Pan.cs) and the zoom only sets the span's size.
// A span of height h seen from depth d (its distance from the camera along the view) fills h / (2 d tan(half the
// vertical field of view)) of the screen height. Zooming moves the camera along its view, so the depth changes by as
// much as the zoom; the zoom value is offset from the real distance by the game, so it moves by the change in depth.
internal static class CameraFit
{
    // The top of the skull above the head bone (j_kao, level with the ears) at skeleton scale 1.
    private const float HeadTopAboveHeadBone = 0.13f;
    // The face close-up: the head bone in the middle, chin and crown inside, about half a meter of the screen height at
    // skeleton scale 1 (the game's own GPose limit of 1.5 m showed over a meter).
    private const float FaceHalfSpan = 0.16f;
    public const float FaceScreenShare = 0.6f;
    // Several faces together also fit across: they take up at most this share of the stage's free width.
    private const float FacesWidthShare = 0.8f;
    // The upper body: from the waist (this share of the way from the ground to the crown) to the crown.
    private const float UpperBodyFrom = 0.45f;
    private const float UpperBodyScreenShare = 0.8f;
    // The full body: soles to crown with 8% of the screen height left above and below.
    public const float FullBodyScreenShare = 0.84f;

    // The span a framing shows: the point to aim at (the span's middle), its height in meters and the share of the
    // screen height it fills; null for a framing that keeps the game's aim (the mount) or for unusable measurements.
    // ground is the actor's ground position, head its head bone in the world, scale its skeleton's scale.
    public static CameraSubject? SubjectFor(CameraFrame frame, Vector3 ground, Vector3 head, float scale)
    {
        if (!IsFinite(ground) || !IsFinite(head) || !(scale > 0f) || !float.IsFinite(scale) || !(head.Y > ground.Y))
            return null;
        var crown = head.Y + HeadTopAboveHeadBone * scale;
        return frame switch
        {
            CameraFrame.Face => new CameraSubject(head, 2f * FaceHalfSpan * scale, FaceScreenShare),
            CameraFrame.UpperBody => Span(ground, ground.Y + UpperBodyFrom * (crown - ground.Y), crown, UpperBodyScreenShare),
            CameraFrame.FullBody => Span(ground, ground.Y, crown, FullBodyScreenShare),
            _ => null,
        };
    }

    // The first count faces framed together, aimed at the middle of the box around them; null without a usable one. The
    // width is the box's widest across from any side, so orbiting the camera keeps every face in view.
    public static CameraSubject? SubjectFor(CameraFace[] faces, int count)
    {
        var low = new Vector3(float.PositiveInfinity);
        var high = new Vector3(float.NegativeInfinity);
        for (var index = 0; index < count; index++)
        {
            var face = faces[index];
            if (!IsFinite(face.Head) || !(face.Scale > 0f) || !float.IsFinite(face.Scale))
                continue;
            var half = new Vector3(FaceHalfSpan * face.Scale);
            low = Vector3.Min(low, face.Head - half);
            high = Vector3.Max(high, face.Head + half);
        }
        if (!IsFinite(low) || !IsFinite(high))
            return null;
        var size = high - low;
        return new CameraSubject((low + high) / 2f, size.Y, FaceScreenShare, MathF.Sqrt(size.X * size.X + size.Z * size.Z));
    }

    // The depth from which the subject fills its share of the screen height, or farther when its width needs that to fit
    // the stage's free room. roomWidth is that room's width as a share of the screen height; 0 leaves the width out.
    public static float? DepthFor(CameraSubject subject, float halfFieldTangent, float roomWidth)
        => DepthFor(subject.Height, subject.ScreenShare, halfFieldTangent) is not { } tall ? null
            : DepthFor(subject.Width, FacesWidthShare * roomWidth, halfFieldTangent) is { } wide ? MathF.Max(tall, wide)
            : tall;

    private static CameraSubject Span(Vector3 ground, float bottom, float top, float share)
        => new(ground with { Y = (bottom + top) / 2f }, top - bottom, share);

    // The depth from which a span of height fills screenShare of the screen height; null for unusable input.
    public static float? DepthFor(float height, float screenShare, float halfFieldTangent)
        => height > 0f && screenShare > 0f && halfFieldTangent > 0f && float.IsFinite(height) && float.IsFinite(halfFieldTangent)
            ? height / (2f * screenShare * halfFieldTangent)
            : null;

    // The zoom that brings a point now at depth to wantedDepth.
    public static float? ZoomFor(float zoom, float depth, float wantedDepth)
        => depth > 0f && float.IsFinite(zoom) && float.IsFinite(depth) && float.IsFinite(wantedDepth) ? zoom + wantedDepth - depth : null;

    // How far point lies in front of a camera at position that looks at lookAt, measured along the view; zero or less
    // when it is beside or behind the camera, or when the camera has no direction.
    public static float Depth(Vector3 position, Vector3 lookAt, Vector3 point)
    {
        var view = lookAt - position;
        var length = view.Length();
        return length > 0f && float.IsFinite(length) ? Vector3.Dot(point - position, view / length) : 0f;
    }

    // The camera's angle above the horizon seen from point (radians, positive above it).
    public static float Elevation(Vector3 camera, Vector3 point)
    {
        var offset = camera - point;
        return MathF.Atan2(offset.Y, MathF.Sqrt(offset.X * offset.X + offset.Z * offset.Z));
    }

    private static bool IsFinite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

#if DEBUG
    public static void SelfCheck()
    {
        const float tangent = 0.4f;
        if (DepthFor(0.8f, 0.5f, tangent) is not { } depth || MathF.Abs(depth - 2f) > 0.0001f)
            throw new InvalidOperationException("A span must fill its share of the screen height from the depth that sizes it.");
        if (DepthFor(0f, 0.5f, tangent) is not null || DepthFor(0.8f, 0f, tangent) is not null || DepthFor(float.NaN, 0.5f, tangent) is not null
            || DepthFor(0.8f, 0.5f, 0f) is not null)
            throw new InvalidOperationException("Unusable spans must give no depth.");
        if (ZoomFor(4f, 6f, 3f) is not { } closer || MathF.Abs(closer - 1f) > 0.0001f || ZoomFor(4f, 0f, 3f) is not null
            || ZoomFor(float.PositiveInfinity, 6f, 3f) is not null)
            throw new InvalidOperationException("The zoom must move by the change in depth.");

        // A Hyur's head bone at 1.61 m and a Lalafell's at 0.77 m, both at skeleton scale 1.
        var ground = new Vector3(2f, 10f, -3f);
        var tall = ground + new Vector3(0.02f, 1.61f, 0f);
        var small = ground + new Vector3(0f, 0.77f, 0f);
        if (SubjectFor(CameraFrame.FullBody, ground, tall, 1f) is not { } body
            || MathF.Abs(body.Center.Y - (ground.Y + (1.61f + HeadTopAboveHeadBone) / 2f)) > 0.0001f
            || body.Center.X != ground.X || MathF.Abs(body.Height - (1.61f + HeadTopAboveHeadBone)) > 0.0001f)
            throw new InvalidOperationException("The full body must span the soles to the crown, aimed at its middle above the ground position.");
        if (SubjectFor(CameraFrame.FullBody, ground, small, 1f) is not { } smallBody
            || !(DepthFor(smallBody.Height, smallBody.ScreenShare, tangent) < DepthFor(body.Height, body.ScreenShare, tangent))
            || !(smallBody.Center.Y < body.Center.Y))
            throw new InvalidOperationException("A small character must be framed nearer and aimed lower than a tall one.");
        if (SubjectFor(CameraFrame.Face, ground, tall, 1f) is not { } face || face.Center != tall
            || SubjectFor(CameraFrame.Face, ground, tall, 0.5f) is not { } halfFace || MathF.Abs(halfFace.Height - face.Height / 2f) > 0.0001f)
            throw new InvalidOperationException("The face close-up must aim at the head bone and scale with the skeleton.");
        if (SubjectFor(CameraFrame.UpperBody, ground, tall, 1f) is not { } upper || !(upper.Center.Y > body.Center.Y) || !(upper.Height < body.Height))
            throw new InvalidOperationException("The upper body must be the top part of the full body.");
        if (SubjectFor(CameraFrame.Mount, ground, tall, 1f) is not null || SubjectFor(CameraFrame.Face, ground, ground, 1f) is not null
            || SubjectFor(CameraFrame.Face, ground, tall, 0f) is not null || SubjectFor(CameraFrame.Face, ground, new Vector3(float.NaN), 1f) is not null)
            throw new InvalidOperationException("The mount and unusable measurements must have no span.");

        // A tall face and a small one half a meter apart, across and then in depth.
        CameraFace[] faces = [new(tall, 1f), new(small + new Vector3(0.5f, 0f, 0f), 1f)];
        if (SubjectFor(faces, 2) is not { } pair || SubjectFor(faces, 1) is not { } alone || alone.Center != tall
            || MathF.Abs(pair.Center.Y - (tall.Y + small.Y) / 2f) > 0.0001f
            || MathF.Abs(pair.Height - (tall.Y - small.Y + 2f * FaceHalfSpan)) > 0.0001f || !(pair.Width > 0.48f)
            || SubjectFor(faces, 0) is not null || SubjectFor([new(new Vector3(float.NaN), 1f)], 1) is not null)
            throw new InvalidOperationException("Faces together must be framed around their middle, from the lowest chin to the highest crown.");
        faces[1] = new(small + new Vector3(0f, 0f, 0.5f), 1f);
        if (SubjectFor(faces, 2) is not { } deep || !(deep.Width > 0.48f))
            throw new InvalidOperationException("The width of faces together must not depend on the side they stand apart on.");
        if (DepthFor(pair, tangent, 0f) != DepthFor(pair.Height, pair.ScreenShare, tangent) || !(DepthFor(pair, tangent, 0.3f) > DepthFor(pair, tangent, 0f))
            || DepthFor(face, tangent, 0.1f) != DepthFor(face.Height, face.ScreenShare, tangent))
            throw new InvalidOperationException("Faces apart must be framed from farther when the free room is narrow, and one face by its height alone.");

        // A camera 4 m in front of a look-at point 1.5 m up, and feet on the ground below it.
        var feet = Vector3.Zero;
        var lookAt = new Vector3(0f, 1.5f, 0f);
        if (MathF.Abs(Depth(new Vector3(0f, 1.5f, 4f), lookAt, feet) - 4f) > 0.0001f)
            throw new InvalidOperationException("Level with the look-at point, the feet are as deep as it.");
        var below = new Vector3(0f, 0.5f, 4f);
        if (Depth(below, lookAt, feet) >= Vector3.Distance(below, lookAt))
            throw new InvalidOperationException("From below, the feet must be nearer than the look-at point.");
        if (Depth(new Vector3(0f, 1.5f, -2f), new Vector3(0f, 1.5f, -6f), feet) > 0f || Depth(lookAt, lookAt, feet) != 0f)
            throw new InvalidOperationException("Feet behind the camera, or a camera without direction, must have no depth.");
        if (MathF.Abs(Elevation(new Vector3(0f, 2f, 1f), new Vector3(0f, 1f, 0f)) - MathF.PI / 4f) > 0.0001f
            || Elevation(new Vector3(3f, 1f, 0f), new Vector3(0f, 1f, 0f)) != 0f)
            throw new InvalidOperationException("The elevation is the camera's angle above the horizon seen from the point.");
    }
#endif
}

// A framing's span (CameraFit.SubjectFor): the point the view aims at, its height in meters, the share of the screen
// height it fills, and its width in meters when that must fit too (faces framed together; 0 otherwise).
internal readonly record struct CameraSubject(Vector3 Center, float Height, float ScreenShare, float Width = 0f);

// A face to frame: its head bone in the world and its skeleton's scale.
internal readonly record struct CameraFace(Vector3 Head, float Scale);
