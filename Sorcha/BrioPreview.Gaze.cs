using System.Numerics;
using Dalamud.Game.ClientState.Objects.Types;
using CharacterBase = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.CharacterBase;
using NativeObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace Sorcha;

// The game's look-at IK turns the head and eyes toward something on top of the pose. The game switches it on by itself:
// about half a second into a GPose (all three groups, a head turn of up to 0.125 here), and again when characters
// appear around the actor, as when Exit shows the crowd again (RestoreCrowd). A redraw replaces the model and drops it,
// and re-enabling it on the new model does not stick, so the first mod preview in a frozen pose can move the head, as
// any Penumbra or Glamourer redraw does.
internal sealed partial class BrioPreview
{
    private const uint AllLookAtGroups = uint.MaxValue;
    // How long Exit keeps a kept pose's look-at as it was. The game switched it on the frame after the crowd came back;
    // the pose test waits as long for look-at to stay off.
    private const int KeptGazeFrames = 90;

    // A kept pose's look-at groups that were off when the studio connected, by bit (CaptureKeptGaze).
    private uint keptGazeOff;
    // The released actor whose look-at Exit still holds, for keptGazeFramesLeft more frames (HoldKeptGaze).
    private IGameObject? keptGazeActor;
    private int keptGazeFramesLeft;

    // The pose test switches look-at off up front so it measures the pose Brio holds. Returns how many look-at groups
    // were on, or null without a single actor model.
    public int? DisableLocalLookAt() => LocalLookAtGroups(AllLookAtGroups);

    // How many look-at groups are on for the local actor's model; null without a single actor model.
    public int? CountLocalLookAt() => LocalLookAtGroups(0);

    // The studio shows the actor from every side, so its head must follow its body. With look-at on, the head stays
    // aimed at one point in the world (where the camera stood when the game switched it on) while a right drag turns
    // the body or a left drag moves the camera around it. Called every studio frame, since the game switches look-at
    // on by itself; it normally does so before the studio fades in.
    // A frozen player pose is left exactly as the player sees it.
    public void KeepLookingAhead()
    {
        if (KeepsPlayerPose || actor is not { } target || !IsGPosing)
            return;
        if (LookAtGroups(target, AllLookAtGroups) is { } on && on != 0)
        {
            var groups = BitOperations.PopCount(on);
            LookAtDisables += groups;
            log.Information("[Gaze] Look-at switched off on {Groups} group(s) so the head follows the body.", groups);
        }
    }

    // Look-at groups KeepLookingAhead switched off this session.
    public int LookAtDisables { get; private set; }

    // At connect, after KeepsPlayerPose is known.
    private void CaptureKeptGaze(IGameObject target)
        => keptGazeOff = KeepsPlayerPose && LookAtGroups(target, 0) is { } on ? ~on : 0;

    // At Stop, while the actor is still the studio's. Showing the crowd again makes the game turn a frozen actor's head
    // toward whoever stands near it, so a kept pose's groups that were off at connect stay off for KeptGazeFrames.
    // Groups that were on are left to the game.
    private void HoldKeptGaze(IGameObject target)
    {
        EndKeptGaze();
        if (keptGazeOff == 0 || !Exists(target))
            return;
        keptGazeActor = target;
        keptGazeFramesLeft = KeptGazeFrames;
    }

    private void EndKeptGaze()
    {
        keptGazeActor = null;
        keptGazeFramesLeft = 0;
    }

    // Every frame, studio open or not.
    public void KeepPlayerGaze()
    {
        if (keptGazeActor is not { } target)
            return;
        if (--keptGazeFramesLeft <= 0 || !IsGPosing || !Exists(target))
        {
            EndKeptGaze();
            return;
        }
        if (LookAtGroups(target, keptGazeOff) is { } on && (on & keptGazeOff) is var switchedOff and not 0)
            log.Information("[Gaze] Look-at switched off on {Groups} group(s) to keep the player's pose.", BitOperations.PopCount(switchedOff));
    }

    private int? LocalLookAtGroups(uint disable)
        => IsGPosing && FindLocalActors() is [var target] && LookAtGroups(target, disable) is { } on ? BitOperations.PopCount(on) : null;

    // The look-at groups on for the target's model, by bit, switching off those also in disable; null without a model.
    private static unsafe uint? LookAtGroups(IGameObject target, uint disable)
    {
        var native = (NativeObject*)target.Address;
        var model = native == null ? null : (CharacterBase*)native->DrawObject;
        if (model == null)
            return null;
        var on = 0u;
        var count = Math.Min((int)model->GetLookAtGroupCount(), 32);
        for (var group = 0; group < count; group++)
        {
            if (!model->IsLookAtEnabled(group))
                continue;
            var bit = 1u << group;
            on |= bit;
            if ((disable & bit) != 0)
                model->DisableLookAt(group);
        }
        return on;
    }
}
