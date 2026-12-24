using System.Numerics;
using Dalamud.Interface.Utility;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.Havok.Animation.Rig;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace Sorcha;

// What the camera frames (CameraFit): the actor's ground position and its head bone where the current pose puts it,
// read from the drawn body skeleton whenever the camera needs it, so the face close-up follows a bent or seated head
// and a redraw's new model is measured afresh. With partners on the stage the face close-up frames every face together.
internal sealed partial class BrioPreview
{
    // The head bone's index in each Havok skeleton on the stage (races share skeletons), with the skeleton's bone count
    // to check it against, since an address can be used again. Emptied when full.
    private const int MaxHeadBones = 16;
    private readonly Dictionary<nint, HeadBone> headBones = [];
    private readonly CameraFace[] stageFaces = new CameraFace[MaxPartners + 1];

    private sealed record HeadBone(int BoneCount, int Index);

    private readonly record struct ActorMeasure(Vector3 Ground, Vector3 Head, float Scale);

    // Where the current framing's span lands on screen: its middle in ImGui's coordinates, its top and bottom as
    // shares of the screen height from the top, and the camera's distance from its middle in meters.
    public readonly record struct FramedSpan(Vector2 Middle, float Top, float Bottom, float Distance);

    // The current framing's span; null when nothing is framed, the framing keeps the game's aim (the mount) or the
    // actor has no drawn body skeleton (during a redraw).
    private CameraSubject? FramedSubject()
    {
        if (framed is not { } frame || MeasureActor() is not { } measure)
            return null;
        var own = CameraFit.SubjectFor(frame, measure.Ground, measure.Head, measure.Scale);
        if (frame != CameraFrame.Face || own is null || partners.Count == 0)
            return own;
        var count = GatherFaces(measure);
        return count > 1 ? CameraFit.SubjectFor(stageFaces, count) : own;
    }

    // The actor's face and each partner's into stageFaces; returns how many. A partner without a model keeps the face it
    // had, so its redraw does not swing the view to the others and back.
    private int GatherFaces(ActorMeasure own)
    {
        stageFaces[0] = new CameraFace(own.Head, own.Scale);
        var count = 1;
        foreach (var partner in partners)
        {
            if (!IsLive(partner.Character))
                continue;
            if (MeasureModel(partner.Character.Address) is { } measure)
                partner.Face = new CameraFace(measure.Head, measure.Scale);
            if (partner.Face is { } face && count < stageFaces.Length)
                stageFaces[count++] = face;
        }
        return count;
    }

    // The stage test's measurement: how many faces the close-up frames, and the box around their head bones on screen in
    // ImGui's coordinates; null with one behind the camera.
    public (int Count, Vector2 Low, Vector2 High)? FacesOnScreen()
    {
        if (MeasureActor() is not { } own)
            return null;
        var count = GatherFaces(own);
        var low = new Vector2(float.PositiveInfinity);
        var high = new Vector2(float.NegativeInfinity);
        for (var index = 0; index < count; index++)
        {
            if (!gameGui.WorldToScreen(stageFaces[index].Head, out var point, out _))
                return null;
            low = Vector2.Min(low, point);
            high = Vector2.Max(high, point);
        }
        return (count, low, high);
    }

    // The stage test's and the [Camera] log line's measurement; null without a span or with a part behind the camera.
    public unsafe FramedSpan? FramedOnScreen()
    {
        var viewport = ImGuiHelpers.MainViewport;
        var camera = GetActiveCamera();
        if (camera == null || FramedSubject() is not { } subject || !(viewport.Size.Y > 0f))
            return null;
        var half = new Vector3(0f, subject.Height / 2f, 0f);
        if (!gameGui.WorldToScreen(subject.Center, out var middle, out _)
            || !gameGui.WorldToScreen(subject.Center + half, out var top, out _)
            || !gameGui.WorldToScreen(subject.Center - half, out var bottom, out _))
            return null;
        return new FramedSpan(middle, (top.Y - viewport.Pos.Y) / viewport.Size.Y, (bottom.Y - viewport.Pos.Y) / viewport.Size.Y,
            Vector3.Distance(camera->SceneCamera.Position, subject.Center));
    }

    // The camera's angle above the horizon seen from the framed span's middle, which opening the studio and reset view
    // level (LevelElevation); null without a span.
    private float? SubjectElevation(Vector3 cameraPosition)
        => FramedSubject() is { } subject ? CameraFit.Elevation(cameraPosition, subject.Center) : null;

    private ActorMeasure? MeasureActor()
        => actor is { } target && Exists(target) ? MeasureModel(target.Address) : null;

    // Null while the character has no drawn body skeleton.
    private unsafe ActorMeasure? MeasureModel(nint address)
    {
        var native = (GameObject*)address;
        var model = native == null ? null : (CharacterBase*)native->DrawObject;
        if (model == null || model->Skeleton == null || model->Skeleton->PartialSkeletonCount == 0)
            return null;
        var skeleton = model->Skeleton;
        var pose = skeleton->PartialSkeletons[0].GetHavokPose(0);
        var index = pose == null || pose->Skeleton == null ? -1 : HeadBoneIndex(pose->Skeleton);
        if (index < 0)
            return null;
        // The model-space transform of the pose the game animates; reading it computes only the head's chain.
        var bone = pose->CalculateBoneModelSpace(index);
        if (bone == null)
            return null;
        Vector3 position = skeleton->Transform.Position;
        Quaternion rotation = skeleton->Transform.Rotation;
        Vector3 scale = skeleton->Transform.Scale;
        var local = new Vector3(bone->Translation.X, bone->Translation.Y, bone->Translation.Z);
        return new ActorMeasure(native->Position, position + Vector3.Transform(local * scale, rotation), scale.Y);
    }

    private unsafe int HeadBoneIndex(hkaSkeleton* skeleton)
    {
        var count = skeleton->Bones.Length;
        if (headBones.TryGetValue((nint)skeleton, out var known) && known.BoneCount == count)
            return known.Index;
        var found = -1;
        for (var index = 0; index < count; index++)
        {
            if (skeleton->Bones[index].Name.String == BrioPoseJson.HeadBone)
            {
                found = index;
                break;
            }
        }
        if (headBones.Count >= MaxHeadBones)
            headBones.Clear();
        headBones[(nint)skeleton] = new HeadBone(count, found);
        return found;
    }
}
