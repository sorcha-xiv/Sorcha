using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace Sorcha;

// Customize+ for the butt size slider (ButtSize.cs): at most one temporary profile, which Sorcha tracks by id. As of
// Customize+ 2.2.1.3 (API 6.4):
// - A temporary profile belongs to the character's identity, and a GPose actor has its parent's, so the studio's size
//   also replaces a worn one on the real character: Cancel puts the worn size back.
// - Temporary profiles have priority int.MaxValue and only the top profile applies, so ButtSize.Profile copies the
//   character's regular profile into it. GetActiveProfileIdOnCharacter skips temporary profiles, so that read never
//   returns Sorcha's own. A regular profile the player edits while a size is on shows again at the next size change or
//   wear.
// - The same skip, GetByUniqueId's and the OnUpdate event's mean Lightless sends pairs the regular profile only: pairs
//   never see the butt size.
internal sealed class CustomizePlusButt
{
    private const int ApiBreaking = 6;
    private const ushort PlayerObjectIndex = 0;
    // Customize+ answers: 0 success, 3 profile not found (already gone counts as removed).
    private const int Success = 0;
    private const int ProfileNotFound = 3;
    // How often the slider's availability is read again: IPC tuples and bone names allocate, so not every frame.
    private const ulong CheckFrames = 30;

    private readonly ICallGateSubscriber<(int, int)> apiVersion;
    private readonly ICallGateSubscriber<bool> isValid;
    private readonly ICallGateSubscriber<ushort, (int, Guid?)> activeProfile;
    private readonly ICallGateSubscriber<Guid, (int, string?)> profileById;
    private readonly ICallGateSubscriber<ushort, string, (int, Guid?)> setTemporary;
    private readonly ICallGateSubscriber<Guid, int> deleteTemporary;
    private readonly IPluginLog log;
    private Guid? profile;
    private ulong checkedFrame;
    private nint checkedActor;
    private bool actorHasBones;

    public CustomizePlusButt(IDalamudPluginInterface pluginInterface, IPluginLog log)
    {
        this.log = log;
        apiVersion = pluginInterface.GetIpcSubscriber<(int, int)>("CustomizePlus.General.GetApiVersion");
        isValid = pluginInterface.GetIpcSubscriber<bool>("CustomizePlus.General.IsValid");
        activeProfile = pluginInterface.GetIpcSubscriber<ushort, (int, Guid?)>("CustomizePlus.Profile.GetActiveProfileIdOnCharacter");
        profileById = pluginInterface.GetIpcSubscriber<Guid, (int, string?)>("CustomizePlus.Profile.GetByUniqueId");
        setTemporary = pluginInterface.GetIpcSubscriber<ushort, string, (int, Guid?)>("CustomizePlus.Profile.SetTemporaryProfileOnCharacter");
        deleteTemporary = pluginInterface.GetIpcSubscriber<Guid, int>("CustomizePlus.Profile.DeleteTemporaryProfileByUniqueId");
    }

    // The size on the character now, and the size of the worn look (the one Cancel goes back to). Worn is what was
    // applied: a look worn while Customize+ is missing wears 100.
    public int Shown { get; private set; } = ButtSize.Default;

    public int Worn { get; private set; } = ButtSize.Default;

    public string Status { get; private set; } = string.Empty;

    // Whether the studio shows the slider: Customize+ is ready and the actor's skeleton has the butt bones, or a size is
    // on that the player must be able to take back.
    public bool ShowsSlider(IGameObject? actor, ulong frame)
    {
        var address = actor?.Address ?? 0;
        if (address != checkedActor || frame >= checkedFrame + CheckFrames)
        {
            checkedActor = address;
            checkedFrame = frame;
            actorHasBones = actor is not null && IsAvailable() && HasButtBones(actor);
        }
        return actorHasBones || Shown != ButtSize.Default;
    }

    public bool Preview(IGameObject actor, int percent) => Apply(actor.ObjectIndex, percent);

    // The worn size again, after a studio preview.
    public bool Cancel() => Apply(PlayerObjectIndex, Worn);

    public bool Wear(int percent)
    {
        var applied = Apply(PlayerObjectIndex, percent);
        Worn = Shown;
        return applied;
    }

    public bool TakeOff() => Wear(ButtSize.Default);

    private bool Apply(ushort objectIndex, int percent)
    {
        if (!ButtSize.IsValid(percent))
        {
            Status = $"Butt size {percent} is out of range.";
            return false;
        }
        if (percent == Shown)
            return true;
        try
        {
            // Removed first: a profile on another identity than the new one's would otherwise stay.
            if (!Remove())
                return false;
            if (percent == ButtSize.Default)
                return true;
            if (!IsAvailable())
            {
                Status = "Butt size needs Customize+. Install or enable it and try again.";
                return false;
            }
            var (result, id) = setTemporary.InvokeFunc(objectIndex, ButtSize.Profile(RegularProfile(objectIndex), percent));
            if (result != Success || id is null)
            {
                Status = $"Customize+ refused the butt size (error {result}).";
                return false;
            }
            profile = id;
            Shown = percent;
            return true;
        }
        catch (Exception exception)
        {
            Status = "Customize+ could not change the butt size.";
            log.Warning("Sorcha could not set the butt size through Customize+ ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

    // Takes Sorcha's profile off. Customize+ unloaded took its temporary profiles with it.
    private bool Remove()
    {
        if (profile is { } id && deleteTemporary.HasFunction && deleteTemporary.InvokeFunc(id) is not (Success or ProfileNotFound))
        {
            Status = "Customize+ did not take the butt size off.";
            return false;
        }
        profile = null;
        Shown = ButtSize.Default;
        return true;
    }

    // The character's regular profile as Customize+'s IPC JSON, or null when it has none.
    private string? RegularProfile(ushort objectIndex)
    {
        var (result, id) = activeProfile.InvokeFunc(objectIndex);
        if (result != Success || id is not { } profileId)
            return null;
        var (read, json) = profileById.InvokeFunc(profileId);
        return read == Success ? json : null;
    }

    private bool IsAvailable()
    {
        try
        {
            return apiVersion.HasFunction && apiVersion.InvokeFunc().Item1 == ApiBreaking && isValid.InvokeFunc();
        }
        catch (Exception)
        {
            return false;
        }
    }

    // Reads the actor's skeleton the way Customize+ does (every partial skeleton's Havok pose, bone by name).
    private static unsafe bool HasButtBones(IGameObject actor)
    {
        var native = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)actor.Address;
        var model = native == null ? null : (FFXIVClientStructs.FFXIV.Client.Graphics.Scene.CharacterBase*)native->DrawObject;
        if (model == null || model->Skeleton == null)
            return false;
        var skeleton = model->Skeleton;
        for (var partial = 0; partial < skeleton->PartialSkeletonCount; partial++)
        {
            var pose = skeleton->PartialSkeletons[partial].GetHavokPose(0);
            if (pose == null || pose->Skeleton == null)
                continue;
            var bones = pose->Skeleton->Bones;
            for (var index = 0; index < bones.Length; index++)
                if (bones[index].Name.String is { } name && Array.IndexOf(ButtSize.Bones, name) >= 0)
                    return true;
        }
        return false;
    }
}
