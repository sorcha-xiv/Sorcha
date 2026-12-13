using System.Numerics;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using NativeObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace Sorcha;

// GPose can reserve one child on the local copy when the player enters with a minion out.
// Never keep a child pointer across frames, create a new actor or send a summon action to the game.
internal sealed partial class BrioPreview
{
    internal enum ChildKind { None, Mount, Minion, Ornament }

    internal readonly record struct ChildSlot(ChildKind Kind, short Id)
    {
        public static ChildSlot For(CompanionChoice choice)
            => new(choice.Part == ModCategory.Mounts ? ChildKind.Mount : ChildKind.Minion, choice.Id);
    }

    private ChildSlot? originalChild;
    private nint companionOwner;
    private (ChildSlot Slot, bool Hidden)? waitingForChildDraw;

    public bool CompanionDrawPending => waitingForChildDraw.HasValue;
    private bool originalChildHidden;

    public CompanionChoice? ShownCompanion { get; private set; }

    private unsafe Character* CompanionOwner()
    {
        if (!IsGPosing || KeepsPlayerPose || actor is not { } target || !target.IsValid()
            || target.ObjectIndex == LocalPlayerIndex || objectTable.LocalPlayer is not { } player || target.Address == player.Address
            || (originalChild.HasValue && target.Address != companionOwner))
            return null;
        return (Character*)target.Address;
    }

    // Only accept a child occupying this actor's own slot. A different or half-loaded child cannot
    // safely be replaced and restored.
    private static unsafe ChildSlot? ReadChild(Character* owner)
    {
        var child = (NativeObject*)owner->ChildObject;
        if (child == null)
            return null;
        if (owner->Mount.MountObject != null)
            return (NativeObject*)owner->Mount.MountObject == child && owner->Mount.MountId is > 0 and <= (ushort)short.MaxValue
                ? new(ChildKind.Mount, (short)owner->Mount.MountId) : null;
        if (owner->OrnamentData.OrnamentObject != null)
            return (NativeObject*)owner->OrnamentData.OrnamentObject == child && owner->OrnamentData.OrnamentId is > 0 and <= (ushort)short.MaxValue
                ? new(ChildKind.Ornament, (short)owner->OrnamentData.OrnamentId) : null;
        if (owner->CompanionData.CompanionObject != null)
            return (NativeObject*)owner->CompanionData.CompanionObject == child && child->BaseId is > 0 and <= (uint)short.MaxValue
                ? new(ChildKind.Minion, (short)child->BaseId) : null;
        return new ChildSlot();
    }

    internal unsafe ChildSlot? CurrentChild
    {
        get
        {
            var owner = CompanionOwner();
            return owner == null ? null : ReadChild(owner);
        }
    }

    public bool CanShowCompanion => CurrentChild.HasValue;

    public unsafe string CompanionUnavailable
    {
        get
        {
            if (KeepsPlayerPose)
                return "Unfreeze your GPose pose before opening Sorcha to try companions.";
            var owner = CompanionOwner();
            if (owner == null)
                return "The local GPose copy is unavailable.";
            return owner->ChildObject == null
                ? "Leave GPose, summon any minion, then reopen Sorcha to preview mounts and minions."
                : "The companion slot is still loading. Try again in a moment.";
        }
    }

    public unsafe bool ShowCompanion(CompanionChoice choice)
    {
        var owner = CompanionOwner();
        if (owner == null || actor is not { } target || !Exists(target) || ReadChild(owner) is not { } before
            || choice.Id <= 0 || choice.Part is not (ModCategory.Mounts or ModCategory.Minions))
        {
            Status = CompanionUnavailable;
            return false;
        }
        if (originalChild is null)
        {
            originalChild = before;
            companionOwner = target.Address;
            var child = (NativeObject*)owner->ChildObject;
            originalChildHidden = before.Kind != ChildKind.None && (child->RenderFlags & VisibilityFlags.Model) != 0
                && (!hiddenCrowd.TryGetValue(child->ObjectIndex, out var hidden) || hidden != HiddenCharacter.Of(child));
        }
        if (!ReplaceChild(owner, target, ChildSlot.For(choice)))
        {
            var restored = ShownCompanion is null ? RestoreCompanion() : ReplaceChild(owner, target, before);
            Status = restored ? "The game could not show that companion."
                : "The companion could not be restored. Use Exit and restore.";
            return false;
        }
        ShownCompanion = choice;
        return true;
    }

    public unsafe bool RestoreCompanion()
    {
        if (originalChild is not { } original)
            return true;
        // GPose destroys the copy on manual exit. Never replay its saved child on a new actor.
        if (IsGPosing && actor is { } target && target.Address == companionOwner && target.IsValid())
        {
            var owner = CompanionOwner();
            if (owner == null || !ReplaceChild(owner, target, original, previewing: false))
            {
                Status = "The original GPose companion could not be restored. Retry Exit and restore.";
                return false;
            }
            // One-frame cleanup may stop the session before the next update.
            if (originalChildHidden)
                AdvanceChildDraw();
        }
        else
        {
            waitingForChildDraw = null;
        }
        originalChild = null;
        originalChildHidden = false;
        ShownCompanion = null;
        companionOwner = 0;
        return true;
    }

    private unsafe bool ReplaceChild(Character* owner, IGameObject target, ChildSlot next, bool previewing = true)
    {
        try
        {
            if (ReadChild(owner) is not { } previous)
                return false;
            // HideCrowd can have hidden the original child. Its slot may be reused at the same address.
            var child = (NativeObject*)owner->ChildObject;
            if (hiddenCrowd.Remove(child->ObjectIndex, out var hidden) && hidden == HiddenCharacter.Of(child))
                child->RenderFlags &= ~VisibilityFlags.Model;
            Setup(owner, previous.Kind, 0);
            if (owner->ChildObject == null)
                return false;
            Setup(owner, next.Kind, next.Id);
            if (previewing && next.Kind == ChildKind.Mount)
            {
                // The standing AnimLock override would leave the rider standing through the saddle.
                owner->Timeline.BaseOverride = 0;
                owner->SetMode(CharacterModes.Mounted, 0);
            }
            else if (previous.Kind == ChildKind.Mount || owner->Mode == CharacterModes.Mounted || next.Kind == ChildKind.Mount)
            {
                NormalizeActorStance(target);
                StartIdleAnimation(target);
            }
            // A dismount clears MountId immediately, but the mount holds the slot for about
            // a second. The game queues the requested minion until it releases the mount.
            var queuedMinion = previous.Kind == ChildKind.Mount && next.Kind == ChildKind.Minion
                && Dismounting(owner) && owner->CompanionData.CompanionId == next.Id;
            if (!queuedMinion && ReadChild(owner) != next)
                return false;
            waitingForChildDraw = next.Kind == ChildKind.None ? null : (next, !previewing && originalChildHidden);
            return true;
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not switch the GPose companion ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

    private static unsafe bool Dismounting(Character* owner)
        => owner->ChildObject != null && owner->Mount.MountId == 0
            && (NativeObject*)owner->Mount.MountObject == (NativeObject*)owner->ChildObject;

    private static unsafe void Setup(Character* owner, ChildKind kind, short id)
    {
        switch (kind)
        {
            case ChildKind.Mount:
                owner->Mount.CreateAndSetupMount(id, 0, 0, 0, 0, 0, 0);
                break;
            case ChildKind.Minion:
                owner->CompanionData.SetupCompanion(id, 0);
                break;
            case ChildKind.Ornament:
                owner->OrnamentData.SetupOrnament(id, 0);
                break;
        }
    }

    private unsafe NativeObject* PreviewChild()
    {
        if (ShownCompanion is not { } choice)
            return null;
        var owner = CompanionOwner();
        return owner != null && ReadChild(owner) == ChildSlot.For(choice) ? (NativeObject*)owner->ChildObject : null;
    }

    public unsafe ushort? CompanionIndex
    {
        get
        {
            var child = PreviewChild();
            return child != null && child->DrawObject != null && child->IsReadyToDraw() && child->DrawObject->IsVisible
                && (child->RenderFlags & VisibilityFlags.Model) == 0
                ? child->ObjectIndex : null;
        }
    }

    // Also runs during the exit fade: the original child may need several frames to load again.
    public unsafe void AdvanceChildDraw()
    {
        if (waitingForChildDraw is not { } pending)
            return;
        var owner = CompanionOwner();
        if (owner != null && Dismounting(owner))
            return;
        if (owner == null || ReadChild(owner) != pending.Slot)
        {
            waitingForChildDraw = null;
            return;
        }
        var child = (NativeObject*)owner->ChildObject;
        if (pending.Hidden)
        {
            child->RenderFlags |= VisibilityFlags.Model;
            waitingForChildDraw = null;
            return;
        }
        if (!child->IsReadyToDraw())
            return;
        waitingForChildDraw = null;
        if (child->DrawObject == null || !child->DrawObject->IsVisible || (child->RenderFlags & VisibilityFlags.Model) != 0)
            child->EnableDraw();
    }

    // The saddle controls the rider's height until dismount finishes. Apply stage turns to
    // the mount and leave the rider alone, or redraw repair pushes the rider to the ground.
    private unsafe bool KeepMountTransform(IGameObject target)
    {
        if (ShownCompanion?.Part != ModCategory.Mounts)
            return CompanionDrawPending && Dismounting((Character*)target.Address);
        var mount = PreviewChild();
        if (mount != null && mount->DrawObject != null && mount->IsReadyToDraw()
            && getModelTransform.Invoke(target) is ({ } position, { } rotation, _))
        {
            mount->DrawObject->Object.Position = position;
            mount->DrawObject->Object.Rotation = rotation;
        }
        return true;
    }

    public unsafe void KeepMinionBesideActor()
    {
        if (ShownCompanion?.Part != ModCategory.Minions || actor is not { } target)
            return;
        var child = PreviewChild();
        if (child == null || child->DrawObject == null || !child->IsReadyToDraw())
            return;
        // A minion follows the world character's feet. GPose moves the model independently of that position.
        var rider = (NativeObject*)target.Address;
        if (rider->DrawObject == null)
            return;
        Vector3 origin = rider->DrawObject->Object.Position;
        Quaternion rotation = rider->DrawObject->Object.Rotation;
        child->DrawObject->Object.Position = origin + Vector3.Transform(new Vector3(0.85f, 0, 0), rotation);
        child->DrawObject->Object.Rotation = rotation;
    }
}
