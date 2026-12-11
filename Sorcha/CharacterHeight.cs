using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;

namespace Sorcha;

// A character's height, for the studio partner's height (SorchaWindow.PartnerHeight.cs): how high its head bone
// (j_kao) stands in its body skeleton's reference pose, times the render skeleton's scale. The reference pose is the
// skeleton's rest pose, so the emote playing does not change the answer; Customize+ bone scaling, applied to the live
// pose, is not in it. Couple animations are authored for two characters of one height, which is why the partner is
// scaled to the actor's: the hands, faces and waists then meet where the animation put them.
internal static class CharacterHeight
{
    // One bone of a skeleton's reference pose: its parent's index (-1 for the root) and its transform in its parent's space.
    internal readonly record struct Bone(int Parent, Vector3 Translation, Quaternion Rotation, Vector3 Scale);

    // A measurement: the head's height in model space, the render skeleton's scale (the race's height and the model
    // scale Brio sets), and the model scale alone.
    internal readonly record struct Reading(float ModelHead, float SkeletonScale, float ModelScale)
    {
        public float Meters => ModelHead * SkeletonScale;
    }

    // The bone's height in model space, its parents composed from the root down the way Havok composes a pose
    // (hkQsTransform: the child's translation scaled and rotated by its parent). Null for a broken chain.
    public static float? ModelHeight(ReadOnlySpan<Bone> bones, int index)
    {
        if (index < 0 || index >= bones.Length)
            return null;
        Span<int> chain = stackalloc int[Math.Min(bones.Length, 256)];
        var length = 0;
        for (var bone = index; bone >= 0; bone = bones[bone].Parent)
        {
            if (bone >= bones.Length || length == chain.Length)
                return null;
            chain[length++] = bone;
        }
        var translation = Vector3.Zero;
        var rotation = Quaternion.Identity;
        var scale = Vector3.One;
        for (var at = length - 1; at >= 0; at--)
        {
            var local = bones[chain[at]];
            translation += Vector3.Transform(scale * local.Translation, rotation);
            rotation *= local.Rotation;
            scale *= local.Scale;
        }
        return translation.Y;
    }

    // The character's measurement, or null without a drawn body skeleton that has a head bone.
    public static unsafe Reading? Read(nint address)
    {
        var native = (GameObject*)address;
        var model = native == null ? null : (CharacterBase*)native->DrawObject;
        if (model == null || model->Skeleton == null || model->Skeleton->PartialSkeletonCount == 0)
            return null;
        var skeleton = model->Skeleton;
        var pose = skeleton->PartialSkeletons[0].GetHavokPose(0);
        if (pose == null || pose->Skeleton == null)
            return null;
        var havok = pose->Skeleton;
        var count = havok->Bones.Length;
        if (count == 0 || havok->ParentIndices.Length != count || havok->ReferencePose.Length != count)
            return null;
        var head = -1;
        var bones = new Bone[count];
        for (var index = 0; index < count; index++)
        {
            if (havok->Bones[index].Name.String == BrioPoseJson.HeadBone)
                head = index;
            var rest = havok->ReferencePose[index];
            bones[index] = new Bone(havok->ParentIndices[index],
                new Vector3(rest.Translation.X, rest.Translation.Y, rest.Translation.Z),
                new Quaternion(rest.Rotation.X, rest.Rotation.Y, rest.Rotation.Z, rest.Rotation.W),
                new Vector3(rest.Scale.X, rest.Scale.Y, rest.Scale.Z));
        }
        return head >= 0 && ModelHeight(bones, head) is { } modelHead
            ? new Reading(modelHead, skeleton->Transform.Scale.Y, model->DrawObject.Object.Scale.Y)
            : null;
    }

#if DEBUG
    public static void SelfCheck()
    {
        // Root, a hip one meter up and turned a quarter around X at half scale, a head one meter along the hip's Z: the
        // turn points it up and the scale halves it, so the head is 1.5 m up.
        var quarter = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2);
        Bone[] bones =
        [
            new(-1, Vector3.Zero, Quaternion.Identity, Vector3.One),
            new(0, new Vector3(0, 1, 0), quarter, new Vector3(0.5f)),
            new(1, new Vector3(0, 0, 1), Quaternion.Identity, Vector3.One),
        ];
        if (ModelHeight(bones, 2) is not { } head || MathF.Abs(head - 1.5f) > 1e-4f
            || ModelHeight(bones, 3) is not null || ModelHeight([new(1, Vector3.One, Quaternion.Identity, Vector3.One), new(0, Vector3.One, Quaternion.Identity, Vector3.One)], 0) is not null
            || new Reading(1.5f, 1.1f, 1f).Meters is < 1.649f or > 1.651f)
            throw new InvalidOperationException("A head's height must compose its chain of parents from the root.");
    }
#endif
}
