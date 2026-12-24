using System.Numerics;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace Sorcha;

// For the pair tests: how the animation playing on a character holds its body skeleton together, and which body models it
// draws. An animation made for another race (AnimationLayout.ForEveryRace) must turn the bones, not pull them apart, and
// a missing body model looks like floating hands and feet however good the animation is.
internal sealed partial class BrioPreview
{
    private static readonly string[] LimbBones =
    [
        "j_sebo_a", "j_sebo_b", "j_sebo_c", "j_kubi", "j_kao", "j_ude_a_l", "j_ude_a_r", "j_ude_b_l", "j_ude_b_r", "j_te_l", "j_te_r",
        "j_asi_a_l", "j_asi_a_r", "j_asi_b_l", "j_asi_b_r", "j_asi_c_l", "j_asi_c_r", "j_asi_d_l", "j_asi_d_r",
    ];

    // Bone: the limb bone whose distance to its parent differs most from the skeleton's rest pose. Ratio: that distance over
    // the rest one. Turned: the largest angle a limb bone is turned from rest, in degrees (0 when nothing animates it).
    // Hips and Head: how high the hip and head bones are over their rest height (1 standing, near 0 on the ground).
    // Models: the drawn model of each body slot ("-" for none); Drawn: which of those slots draw one.
    public readonly record struct LimbReading(string Bone, float Ratio, float Turned, float Hips, float Head, string Models, bool[] Drawn);

    // Null without a drawn human body skeleton.
    public static unsafe LimbReading? ReadLimbs(IGameObject character)
    {
        var native = (GameObject*)character.Address;
        var model = native == null ? null : (CharacterBase*)native->DrawObject;
        if (model == null || model->GetModelType() != CharacterBase.ModelType.Human || model->Skeleton == null || model->Skeleton->PartialSkeletonCount == 0)
            return null;
        var pose = model->Skeleton->PartialSkeletons[0].GetHavokPose(0);
        if (pose == null || pose->Skeleton == null)
            return null;
        var skeleton = pose->Skeleton;
        var worst = (Bone: string.Empty, Ratio: 1f);
        var turned = 0f;
        var hips = 0f;
        var head = 0f;
        // Each bone's rest place in model space; a parent always comes before its children.
        var restPlaces = new (Vector3 Position, Quaternion Rotation)[skeleton->Bones.Length];
        for (var index = 0; index < skeleton->Bones.Length; index++)
        {
            var rest = skeleton->ReferencePose[index];
            var restOffset = new Vector3(rest.Translation.X, rest.Translation.Y, rest.Translation.Z);
            var restTurn = new Quaternion(rest.Rotation.X, rest.Rotation.Y, rest.Rotation.Z, rest.Rotation.W);
            var parent = skeleton->ParentIndices[index];
            restPlaces[index] = parent < 0 ? (restOffset, restTurn)
                : (restPlaces[parent].Position + Vector3.Transform(restOffset, restPlaces[parent].Rotation), restPlaces[parent].Rotation * restTurn);
            var name = skeleton->Bones[index].Name.String;
            if (name is "j_kosi")
                hips = pose->CalculateBoneModelSpace(index)->Translation.Y / restPlaces[index].Position.Y;
            else if (name is "j_kao")
                head = pose->CalculateBoneModelSpace(index)->Translation.Y / restPlaces[index].Position.Y;
            if (name is null || !LimbBones.Contains(name) || parent < 0)
                continue;
            var restLength = restOffset.Length();
            // Read one at a time: each call may move the pose's model-space cache.
            var from = pose->CalculateBoneModelSpace(parent)->Translation;
            var to = pose->CalculateBoneModelSpace(index)->Translation;
            var ratio = Vector3.Distance(new Vector3(from.X, from.Y, from.Z), new Vector3(to.X, to.Y, to.Z)) / restLength;
            if (restLength > 0.01f && MathF.Abs(MathF.Log(ratio)) > MathF.Abs(MathF.Log(worst.Ratio)))
                worst = (name, ratio);
            var live = pose->LocalPose[index].Rotation;
            var dot = MathF.Abs(Quaternion.Dot(new Quaternion(live.X, live.Y, live.Z, live.W), restTurn));
            turned = MathF.Max(turned, 2f * MathF.Acos(MathF.Min(dot, 1f)) * 180f / MathF.PI);
        }
        var human = (Human*)model;
        bool Draws(int slot) => slot < model->SlotCount && model->Models[slot] != null;
        string Slot(int slot, string label, ushort id) => $"{label} {(Draws(slot) ? $"e{id:D4}" : "-")}";
        return new LimbReading(worst.Bone, worst.Ratio, turned, hips, head, string.Join(", ",
            Slot(1, "chest", human->Top.Id), Slot(2, "hands", human->Arms.Id), Slot(3, "legs", human->Legs.Id), Slot(4, "feet", human->Feet.Id)),
            [Draws(1), Draws(2), Draws(3), Draws(4)]);
    }
}
