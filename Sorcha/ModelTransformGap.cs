using System.Numerics;

namespace Sorcha;

// How far the actor's drawn model is from the transform Brio holds for it (BrioPreview.KeepModelTransform). Visible is
// false below what the eye can see, so float noise does not trigger a repair on every frame.
internal readonly record struct ModelTransformGap(float Meters, float Degrees, float Scale)
{
    private const float MaxMeters = 0.001f;
    private const float MaxDegrees = 0.1f;
    private const float MaxScale = 0.001f;

    public bool Visible => Meters > MaxMeters || Degrees > MaxDegrees || Scale > MaxScale;

    public static ModelTransformGap Between(Vector3 position, Quaternion rotation, Vector3 scale, Vector3 modelPosition, Quaternion modelRotation, Vector3 modelScale)
    {
        // q and -q are the same rotation, so the angle comes from |dot|.
        var dot = Math.Clamp(Math.Abs(Quaternion.Dot(Quaternion.Normalize(rotation), Quaternion.Normalize(modelRotation))), 0f, 1f);
        var difference = Vector3.Abs(scale - modelScale);
        return new ModelTransformGap(
            Vector3.Distance(position, modelPosition),
            2f * MathF.Acos(dot) * 180f / MathF.PI,
            MathF.Max(difference.X, MathF.Max(difference.Y, difference.Z)));
    }

#if DEBUG
    internal static void SelfCheck()
    {
        var position = new Vector3(10f, 0f, -4f);
        var facing = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1.2f);
        var halfDegree = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1.2f + 0.5f * MathF.PI / 180f);
        var turned = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1.2f + MathF.PI);
        if (Between(position, facing, Vector3.One, position, facing, Vector3.One).Visible
            || Between(position, facing, Vector3.One, position + new Vector3(0.0004f, 0f, 0f), Quaternion.Negate(facing), new Vector3(1.0005f)).Visible
            || !Between(position, facing, Vector3.One, position + new Vector3(0f, 0f, 0.01f), facing, Vector3.One).Visible
            || !Between(position, facing, Vector3.One, position, halfDegree, Vector3.One).Visible
            || Math.Abs(Between(position, facing, Vector3.One, position, turned, Vector3.One).Degrees - 180f) > 0.1f
            || !Between(position, facing, Vector3.One, position, facing, new Vector3(1.1f)).Visible)
            throw new InvalidOperationException("A model transform gap must ignore float noise and catch a visible move, turn or scale.");
    }
#endif
}
