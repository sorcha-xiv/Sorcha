using System.Numerics;
using Brio.API;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace Sorcha;

// One reading of a GPose actor: its animation speed (0 when frozen), Brio's pose export, and its model position
// and rotation.
internal sealed record ActorPose(float Speed, string? PoseJson, Vector3? Position, Quaternion? Rotation);

// What an actor is animating: its character mode (an emote loop, or AnimLock for an animation Brio applies), the
// mode's parameter, the base override Brio sets for its animations, the timeline playing in the base slot, its
// chosen standing pose (/cpose; the game restarts it whenever the model is rebuilt) and the emote it last played
// (Emote sheet row, 0 for none; see SorchaWindow.EmoteTest.cs for how GPose loops it).
// A class, not a struct: SorchaWindow holds one, and a struct field of a FFXIVClientStructs enum would make the
// offline self-check host (no game assemblies) fail to load SorchaWindow.
internal sealed record ActorStance(CharacterModes Mode, byte ModeParam, ushort BaseOverride, ushort Timeline, byte StandingPose, ushort Emote);

// Camera work lives in BrioPreview.Camera.cs.
internal sealed partial class BrioPreview
{
    private const int NativeUiRestoreFrames = 30;
    // ActionTimeline row 3 is normal/idle in the supported game data.
    private const ushort IdleTimeline = 3;

    private readonly IClientState clientState;
    private readonly IObjectTable objectTable;
    private readonly IGameGui gameGui;
    private readonly IPluginLog log;
    private readonly IsAvailable isAvailable;
    private readonly ActorExists actorExists;
    private readonly GetAllActors getAllActors;
    private readonly ResetPose resetPose;
    private readonly UnFreezeActor unFreezeActor;
    private readonly SetModelTransform setModelTransform;
    private readonly GetModelTransform getModelTransform;
    private readonly GetPoseAsJson getPoseAsJson;
    private readonly LoadPoseFromJson loadPoseFromJson;
    private readonly LoadPoseFromFile loadPoseFromFile;
    private readonly GetActorSpeed getActorSpeed;
    private readonly SetActorSpeed setActorSpeed;
    private readonly SpawnActor spawnActor;
    private readonly DespawnActor despawnActor;
    private IGameObject? actor;
    private (Vector3? Position, Quaternion? Rotation, Vector3? Scale) originalTransform;
    // The game object's own facing at connect (FaceCamera turns it too); Stop puts it back.
    private float originalFacing;
    private bool restoreNativeUi;
    private bool restoreNativeUiAfterExit;
    private int nativeUiVisibleFrames;
    // A GPose the player opened before Sorcha stays open when the session ends.
    private bool keepGposeOnExit;
    // The emote or animation of an actor the studio reset to idle in that GPose; Stop plays it again.
    private ActorStance? originalStance;

    public BrioPreview(
        IDalamudPluginInterface pluginInterface,
        IClientState clientState,
        IObjectTable objectTable,
        IGameGui gameGui,
        IPluginLog log)
    {
        this.clientState = clientState;
        this.objectTable = objectTable;
        this.gameGui = gameGui;
        this.log = log;
        uiBuilder = pluginInterface.UiBuilder;
        isAvailable = new IsAvailable(pluginInterface);
        actorExists = new ActorExists(pluginInterface);
        getAllActors = new GetAllActors(pluginInterface);
        resetPose = new ResetPose(pluginInterface);
        unFreezeActor = new UnFreezeActor(pluginInterface);
        setModelTransform = new SetModelTransform(pluginInterface);
        getModelTransform = new GetModelTransform(pluginInterface);
        getPoseAsJson = new GetPoseAsJson(pluginInterface);
        loadPoseFromJson = new LoadPoseFromJson(pluginInterface);
        loadPoseFromFile = new LoadPoseFromFile(pluginInterface);
        getActorSpeed = new GetActorSpeed(pluginInterface);
        setActorSpeed = new SetActorSpeed(pluginInterface);
        spawnActor = new SpawnActor(pluginInterface);
        despawnActor = new DespawnActor(pluginInterface);
    }

    public IGameObject? Actor => actor;

    public bool IsActive => actor is not null;

    // Whether the actor's model is built and shown, as after a redraw (KeepModelTransform's "drawn again"). A redraw
    // can take about 5 s, and its files load only then.
    public unsafe bool IsModelDrawn
    {
        get
        {
            if (actor is not { } target)
                return false;
            var native = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)target.Address;
            return native != null && native->DrawObject != null && native->IsReadyToDraw() && native->DrawObject->IsVisible;
        }
    }

    public bool IsGPosing => clientState.IsGPosing;

    public bool NativeUiHidden => gameGui.GameUiHidden;

    public bool NativeUiRestorePending => restoreNativeUi || restoreNativeUiAfterExit;

    public bool KeepsGpose => keepGposeOnExit;

    // True once GPose is back to how the player had it: closed, or still open because they opened it.
    public bool GposeRestored => keepGposeOnExit || !IsGPosing;

    public bool IsActorStanding => actor is { } target && IsGPosing && Exists(target) && IsStanding(target);

    public string ActorViewStatus { get; private set; } = "The preview actor has not been checked.";

    public bool IsActorInView
    {
        get
        {
            if (MeasureActor(out var origin, out var height) is { } failure)
            {
                ActorViewStatus = failure;
                return false;
            }
            ActorViewStatus = "The GPose actor was outside the camera viewport.";
            // Sample the whole height, so a tall character's face counts too.
            for (var sample = 0; sample <= 8; sample++)
                if (IsInView(origin + Vector3.UnitY * (height * sample / 8f)))
                {
                    ActorViewStatus = "The GPose actor is inside the camera viewport.";
                    return true;
                }
            return false;
        }
    }

    // The GPose actor's rendered bounds: the floor point under their center and their height, or why they are unknown.
    // GPose actors can report zero gameplay height, and a redraw leaves the actor without a model for a few frames.
    private unsafe string? MeasureActor(out Vector3 origin, out float height)
    {
        origin = default;
        height = 0f;
        if (actor is not { } target || !Exists(target))
            return "The GPose actor is unavailable.";
        var native = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)target.Address;
        if (native == null)
            return "The GPose actor is unavailable.";
        var model = native->DrawObject;
        if (model == null)
            return "The GPose actor has no rendered model.";
        FFXIVClientStructs.FFXIV.Common.Math.AxisAlignedBounds bounds = default;
        if (model->ComputeAxisAlignedBounds(&bounds) == null)
            return "The GPose actor's rendered bounds are unavailable.";
        Vector3 center = bounds.Center;
        origin = new Vector3(center.X, bounds.Min.Y, center.Z);
        height = bounds.Max.Y - bounds.Min.Y;
        return float.IsFinite(height) && height > 0f ? null : "The GPose actor's rendered bounds are unavailable.";
    }

    public string Status { get; private set; } = "Enter GPose to connect the existing preview actor.";

    private bool IsInView(Vector3 position)
        => gameGui.WorldToScreen(position, out _, out var inView) && inView;

    public bool ShowNativeUi() => SetNativeUiVisible();

    // ChatTwoHudCheck hides the HUD for a few frames before an actor connects. Stop shows it again if the session ends
    // first (restoreNativeUi); the after-exit keeper is left off, because in the player's own GPose CompleteGposeExit
    // runs it every frame and would show the HUD again during the check.
    public void HideHudForChatCheck() => HideNativeUi(restoreAfterExit: false);

    public void ShowHudAfterChatCheck() => RestoreNativeUi();

    public unsafe bool EnterGpose()
    {
        try
        {
            if (IsGPosing)
                return true;

            var uiModule = UIModule.Instance();
            if (uiModule == null || !uiModule->EnterGPose())
            {
                Status = "FFXIV is not ready to enter GPose. Retry when your character is available.";
                return false;
            }

            Status = "Starting GPose...";
            return true;
        }
        catch (Exception exception)
        {
            Status = "FFXIV could not enter GPose automatically. Retry when your character is available.";
            log.Warning("Sorcha could not enter GPose through FFXIV's UI module ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

    public void BeginSession()
    {
        keepGposeOnExit = IsGPosing;
        KeepsPlayerPose = false;
        originalStance = null;
        ModelTransformRepairs = 0;
        repairStreak = 0;
        repairStreakLogged = false;
        LookAtDisables = 0;
        speedBeforeCatchUp = null;
        catchUpHeld = false;
        actorPosed = false;
    }

    // True when the connected actor was frozen in a pose in a GPose the player opened. The studio then
    // previews on that pose instead of resetting it to a standing idle, so there is no pose to put back:
    // only the model transform changes, and Stop restores it. (Re-importing a pose through Brio after a
    // reset is inexact: Brio applies it as offsets from whatever frame the actor shows.)
    public bool KeepsPlayerPose { get; private set; }

    // Called every frame: once the session's GPose is restored, keep the HUD visible for a few
    // frames because FFXIV can re-hide it while leaving GPose.
    public void CompleteGposeExit()
    {
        if (!IsGPosing || (keepGposeOnExit && actor is null))
            RestoreNativeUiAfterExit();
    }

    public bool Start()
    {
        if (actor is not null && Exists(actor))
            return true;

        actor = null;
        if (!IsGPosing)
        {
            Status = "Enter GPose before connecting the preview actor.";
            return false;
        }

        if (!IsReady())
        {
            Status = "Brio's public API is unavailable. Confirm that Brio is enabled, then retry.";
            return false;
        }

        try
        {
            var matches = FindLocalActors();

            if (matches.Length == 0)
            {
                Status = "Brio has not exposed the local GPose actor yet. Retry in a moment.";
                return false;
            }

            if (matches.Length > 1)
            {
                Status = "Brio reported duplicate local GPose actors. Cancel to leave GPose and clear them before retrying.";
                return false;
            }

            actor = matches[0];
            originalTransform = getModelTransform.Invoke(actor);
            originalFacing = actor.Rotation;
            if (originalTransform.Position is null || originalTransform.Rotation is null || originalTransform.Scale is null)
            {
                actor = null;
                Status = "Brio could not capture the actor's transform for restoration.";
                return false;
            }
            KeepsPlayerPose = keepGposeOnExit && getActorSpeed.Invoke(actor) == 0f;
            // In a GPose Sorcha opened, the actor goes away on Exit, so only the player's own GPose needs it back.
            originalStance = keepGposeOnExit && !KeepsPlayerPose ? ReadStance(actor) : null;
            if (!KeepsPlayerPose && (
                !NormalizeActorStance(actor) ||
                !resetPose.Invoke(actor, clearHistory: false) ||
                !unFreezeActor.Invoke(actor) ||
                !StartIdleAnimation(actor)))
            {
                actor = null;
                Status = "Sorcha could not place the GPose actor in a standing studio pose.";
                return false;
            }

            HideNativeUi();
            CaptureCamera();

            Status = KeepsPlayerPose
                ? "GPose actor connected; your pose is kept."
                : "GPose actor connected; standing idle animation requested.";
            return true;
        }
        catch (Exception exception)
        {
            actor = null;
            RestoreNativeUi();
            Status = "Brio could not connect the GPose actor. No Penumbra settings were changed.";
            log.Warning("Sorcha could not connect the existing GPose actor ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

    // Whether the actor's model is loaded and visible; true when there is no actor left to draw. A Penumbra or Glamourer
    // redraw replaces the model, and the exit waits for this before GPose ends (SorchaWindow.CompleteClose).
    public unsafe bool IsActorDrawn()
    {
        if (actor is not { } target || !Exists(target))
            return true;
        var native = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)target.Address;
        return native != null && native->DrawObject != null && native->IsReadyToDraw() && native->DrawObject->IsVisible;
    }

    // The compass direction the actor's model faces (0 is +Z, growing toward +X); null when unavailable.
    public float? ActorYaw
    {
        get
        {
            try
            {
                if (actor is not { } target || !IsGPosing || !getModelTransform.Valid
                    || getModelTransform.Invoke(target).Item2 is not { } rotation)
                    return null;
                var forward = Vector3.Transform(Vector3.UnitZ, rotation);
                return MathF.Atan2(forward.X, forward.Z);
            }
            catch (Exception)
            {
                return null;
            }
        }
    }

    // Turns the actor about the vertical axis; a right drag on the stage calls this every frame.
    public bool Rotate(float radians)
    {
        if (!TryGetActor(out var target))
            return false;

        try
        {
            var (_, currentRotation, _) = getModelTransform.Invoke(target);
            if (currentRotation is not { } current)
            {
                Status = "Brio could not read the GPose actor's angle.";
                return false;
            }

            var lengthSquared = current.LengthSquared();
            if (!float.IsFinite(lengthSquared) || lengthSquared < float.Epsilon)
            {
                Status = "Brio returned an invalid GPose actor angle.";
                return false;
            }

            var yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, radians);
            var rotation = Quaternion.Normalize(yaw * current);
            if (setModelTransform.Invoke(target, null, rotation, null, relativeMode: false))
                return true;

            Status = "Brio could not rotate the GPose actor.";
        }
        catch (Exception exception)
        {
            Status = "Brio could not rotate the GPose actor.";
            log.Warning("Sorcha could not rotate the GPose actor through Brio ({ErrorType}).", exception.GetType().Name);
        }

        return false;
    }

    public unsafe bool FaceCamera()
    {
        if (!TryGetActor(out var target))
            return false;

        var camera = GetActiveCamera();
        if (camera == null)
        {
            Status = "FFXIV's active camera is unavailable.";
            return false;
        }

        try
        {
            var cameraPosition = camera->SceneCamera.Position;
            var directionX = cameraPosition.X - target.Position.X;
            var directionZ = cameraPosition.Z - target.Position.Z;
            if (directionX * directionX + directionZ * directionZ < float.Epsilon)
            {
                Status = "FFXIV's camera is too close to orient the GPose actor.";
                return false;
            }

            var yaw = MathF.Atan2(directionX, directionZ);
            var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);
            if (setModelTransform.Invoke(target, null, rotation, null, relativeMode: false))
            {
                // Brio turns only the drawn model. Right after GPose connects, the game keeps writing the game
                // object's own facing onto the model for about a second, which showed the actor's back through
                // the fade-in; with both facing the camera, that write changes nothing.
                ((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)target.Address)->Rotation = yaw;
                return true;
            }

            Status = "Brio could not face the GPose actor toward the camera.";
        }
        catch (Exception exception)
        {
            Status = "Brio could not face the GPose actor toward the camera.";
            log.Warning("Sorcha could not orient the GPose actor through Brio ({ErrorType}).", exception.GetType().Name);
        }

        return false;
    }

    public bool ResetView()
    {
        if (!TryGetActor(out var target))
            return false;

        try
        {
            if (setModelTransform.Invoke(target, originalTransform.Position, originalTransform.Rotation, null, relativeMode: false))
                return true;

            Status = "Brio could not reset the GPose actor's angle.";
        }
        catch (Exception exception)
        {
            Status = "Brio could not reset the GPose actor's angle.";
            log.Warning("Sorcha could not reset the GPose actor through Brio ({ErrorType}).", exception.GetType().Name);
        }

        return false;
    }

    public unsafe bool Stop()
    {
        var restored = RestoreCompanion();
        RestoreCrowd();
        if (!restored)
            return false;
        waitingForChildDraw = null;
        // Check GPose first: outside GPose the saved camera values belong to the GPose camera
        // and must be discarded, never written into the gameplay camera.
        if (!IsGPosing)
        {
            DespawnPartners();
            leavingPartners.Clear();
            actor = null;
            originalStance = null;
            actorPosed = false;
            speedBeforeCatchUp = null;
            catchUpHeld = false;
            StartGlide(null);
            originalCameraDistance = null;
            RestoreNativeUi();
            RestoreNativeUiAfterExit();
            Status = "GPose ended. The preview actor was released.";
            return true;
        }

        if (actor is not { } target)
        {
            RestoreCamera();
            RestoreNativeUi();
            return true;
        }

        try
        {
            if (!DespawnPartners())
            {
                Status = "Brio could not remove a partner. Retry Exit and restore.";
                RestoreNativeUi();
                return false;
            }
            // Leaving GPose deletes a partner Brio is still posing (BrioPreview.Partner.cs).
            if (leavingPartners.Count > 0)
            {
                Status = "Brio is still posing a partner. Retry Exit and restore.";
                RestoreNativeUi();
                return false;
            }
            catchUpHeld = false;
            if (speedBeforeCatchUp is { } speed && Exists(target) && setActorSpeed.Invoke(target, speed))
                speedBeforeCatchUp = null;
            // A pose file the studio put on stays on the actor in the player's own GPose unless it is taken off here.
            if (actorPosed && Exists(target) && !UnposeOn(target))
            {
                Status = "Brio could not take the pose off your character. Retry Exit and restore.";
                RestoreNativeUi();
                return false;
            }
            actorPosed = false;
            if (Exists(target) && (!setModelTransform.Valid || !setModelTransform.Invoke(target,
                    originalTransform.Position, originalTransform.Rotation, originalTransform.Scale, relativeMode: false)))
            {
                Status = "Brio could not restore the actor's original transform. Retry Exit and restore.";
                RestoreNativeUi();
                return false;
            }
            if (Exists(target))
                ((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)target.Address)->Rotation = originalFacing;
            if (originalStance is { } stance && Exists(target))
                RestoreStance(target, stance);

            actor = null;
            originalStance = null;
            RestoreCamera();
            RestoreNativeUi();
            Status = "GPose actor released.";
            return true;
        }
        catch (Exception exception)
        {
            RestoreNativeUi();
            Status = "Brio could not confirm GPose actor cleanup. Retry Cancel before closing.";
            log.Warning("Sorcha could not release its GPose actor ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

    // Leaves GPose only if Sorcha entered it; a GPose the player opened stays open.
    public bool ExitGpose() => keepGposeOnExit || LeaveGpose();

    // Unconditionally leaves GPose. Only tests that entered GPose themselves call this directly.
    public unsafe bool LeaveGpose()
    {
        if (!IsGPosing)
            return true;

        try
        {
            var uiModule = UIModule.Instance();
            if (uiModule == null)
            {
                Status = "FFXIV could not exit GPose. Retry Cancel.";
                return false;
            }

            uiModule->ExitGPose();
            Status = "Leaving GPose...";
            return true;
        }
        catch (Exception exception)
        {
            Status = "FFXIV could not exit GPose. Retry Cancel.";
            log.Warning("Sorcha could not exit GPose through FFXIV's UI module ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

    // Pose-test support: reads or sets the local GPose actor's pose the way a player would in Brio's own
    // editor, without connecting it to the studio. Both return null/false unless exactly one actor matches.
    public ActorPose? ReadLocalActorPose()
    {
        if (!IsGPosing || !IsReady() || !getPoseAsJson.Valid || FindLocalActors() is not [var target])
            return null;
        try
        {
            var (position, rotation, _) = getModelTransform.Invoke(target);
            return new ActorPose(getActorSpeed.Invoke(target), getPoseAsJson.Invoke(target), position, rotation);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public bool FreezeLocalActorInPose(string poseJson)
    {
        if (!IsGPosing || !IsReady() || !setActorSpeed.Valid || !loadPoseFromJson.Valid || FindLocalActors() is not [var target])
            return false;
        try
        {
            return setActorSpeed.Invoke(target, 0f) && loadPoseFromJson.Invoke(target, poseJson);
        }
        catch (Exception)
        {
            return false;
        }
    }

    // The game's look-at IK turns the head and eyes toward something on top of the pose. The game can switch it on
    // about half a second into a GPose (all three groups, a head turn of up to 0.125 here); a redraw replaces the
    // model and drops it, and re-enabling it on the new model does not stick. So the first mod preview in a frozen
    // pose can move the head, as any Penumbra or Glamourer redraw does. The pose test switches it off up front so it
    // measures the pose Brio holds. Returns how many look-at groups were on, or null without a single actor model.
    public int? DisableLocalLookAt() => LocalLookAtGroups(disable: true);

    // How many look-at groups are on for the local actor's model; null without a single actor model.
    public int? CountLocalLookAt() => LocalLookAtGroups(disable: false);

    // The studio shows the actor from every side, so its head must follow its body. With look-at on, the head stays
    // aimed at one point in the world (where the camera stood when the game switched it on) while a right drag turns
    // the body or a left drag moves the camera around it. Called every studio frame, since the game switches look-at
    // on by itself; it normally does so before the studio fades in.
    // A frozen player pose is left exactly as the player sees it.
    public void KeepLookingAhead()
    {
        if (KeepsPlayerPose || actor is not { } target || !IsGPosing)
            return;
        if (LookAtGroups(target, disable: true) is > 0 and var groups)
        {
            LookAtDisables += groups;
            log.Information("[Gaze] Look-at switched off on {Groups} group(s) so the head follows the body.", groups);
        }
    }

    // Look-at groups KeepLookingAhead switched off this session.
    public int LookAtDisables { get; private set; }

    private int? LocalLookAtGroups(bool disable)
        => IsGPosing && FindLocalActors() is [var target] ? LookAtGroups(target, disable) : null;

    private static unsafe int? LookAtGroups(IGameObject target, bool disable)
    {
        var native = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)target.Address;
        var model = native == null ? null : (FFXIVClientStructs.FFXIV.Client.Graphics.Scene.CharacterBase*)native->DrawObject;
        if (model == null)
            return null;
        var enabled = 0;
        for (var group = 0; group < (int)model->GetLookAtGroupCount(); group++)
        {
            if (!model->IsLookAtEnabled(group))
                continue;
            enabled++;
            if (disable)
                model->DisableLookAt(group);
        }
        return enabled;
    }

    // Lets a frozen actor animate again at normal speed, as Brio's own play button does. Its bone edits stay.
    public bool ResumeLocalActor()
    {
        if (!IsGPosing || !IsReady() || !setActorSpeed.Valid || FindLocalActors() is not [var target])
            return false;
        try
        {
            return setActorSpeed.Invoke(target, 1f);
        }
        catch (Exception)
        {
            return false;
        }
    }

    // Pose-test support: makes the local GPose actor loop an animation the way Brio's animation control does
    // (AnimLock mode with a base override), and reads what it is animating.
    public unsafe bool AnimateLocalActor(ushort timeline)
    {
        if (!IsGPosing || !IsReady() || FindLocalActors() is not [var target])
            return false;
        var character = (Character*)target.Address;
        if (character == null)
            return false;
        character->SetMode(CharacterModes.AnimLock, 0);
        character->Timeline.BaseOverride = timeline;
        character->Timeline.TimelineSequencer.PlayTimeline(timeline, null);
        return true;
    }

    public ActorStance? ReadLocalActorStance()
        => IsGPosing && IsReady() && FindLocalActors() is [var target] ? ReadStance(target) : null;

    // Emote-test support: the emote the player's own character last played (Emote sheet row, 0 for none), which the
    // GPose actor copies; null when no player is loaded.
    public unsafe ushort? LocalPlayerEmote()
        => objectTable.LocalPlayer is { Address: not 0 and var address } ? ((Character*)address)->EmoteController.EmoteId : null;

    public (bool ApiAvailable, int LocalActorMatches) Diagnose()
    {
        var apiAvailable = IsReady();
        return (apiAvailable, apiAvailable && IsGPosing ? FindLocalActors().Length : 0);
    }

    private bool IsReady()
    {
        if (!isAvailable.Valid ||
            !actorExists.Valid ||
            !getAllActors.Valid ||
            !resetPose.Valid ||
            !unFreezeActor.Valid ||
            !setModelTransform.Valid ||
            !getModelTransform.Valid ||
            !getActorSpeed.Valid)
            return false;

        try
        {
            return isAvailable.Invoke();
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not query Brio availability ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

    private bool TryGetActor(out IGameObject target)
    {
        if (actor is not null && Exists(actor))
        {
            target = actor;
            return true;
        }

        actor = null;
        target = null!;
        Status = "The GPose actor is no longer available. Start it again in GPose.";
        return false;
    }

    // Whether the player's GPose actor has a loaded, shown model; false while a redraw rebuilds it (about 5 frames
    // after Exit's cleanup). The game's fade-in that follows is not exposed (Character.Alpha stays 1).
    // Null outside GPose or without exactly one local actor.
    public unsafe bool? IsLocalActorModelShown()
    {
        if (!IsGPosing || FindLocalActors() is not [var target])
            return null;
        var native = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)target.Address;
        return native != null && native->IsReadyToDraw() && native->DrawObject != null && native->DrawObject->IsVisible;
    }

    private IGameObject[] FindLocalActors()
    {
        var localPlayer = objectTable.LocalPlayer;
        if (localPlayer is null)
            return [];

        try
        {
            var localName = localPlayer.Name.TextValue;
            return getAllActors.Invoke()?
                .Where(candidate =>
                    candidate is IPlayerCharacter &&
                    candidate.Name.TextValue.Equals(localName, StringComparison.Ordinal) &&
                    Exists(candidate))
                .ToArray() ?? [];
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not enumerate Brio's actors ({ErrorType}).", exception.GetType().Name);
            return [];
        }
    }

    private bool Exists(IGameObject target)
    {
        try
        {
            return actorExists.Valid && actorExists.Invoke(target);
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not query the GPose actor through Brio ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

    private static unsafe bool NormalizeActorStance(IGameObject target)
    {
        var character = (Character*)target.Address;
        if (character == null)
            return false;

        // The studio holds idle the way Brio's animation control holds an animation: AnimLock mode with idle as the base
        // override. In Normal mode the game hands the GPose actor the emote the character last used (row 16 and its
        // timeline after /wave) about 0.57 s after connecting and replays it every loop, whatever Sorcha clears
        // (SorchaWindow.EmoteTest.cs). RestoreStance puts the mode and override back.
        character->SetMode(CharacterModes.AnimLock, 0);
        character->Timeline.BaseOverride = IdleTimeline;
        // Every redraw (each mod preview, a race change) makes the game restart the character's own standing pose,
        // such as hands on hips, which would blend visibly away from the studio's plain idle. With the plain pose chosen
        // for the session, each redraw lands on the idle the studio starts. RestoreStance puts the choice back.
        character->EmoteController.CPoseState = 0;
        return character->Mode == CharacterModes.AnimLock;
    }

    private static unsafe ActorStance? ReadStance(IGameObject target)
    {
        var character = (Character*)target.Address;
        return character == null
            ? null
            : new ActorStance(character->Mode, character->ModeParam, character->Timeline.BaseOverride,
                (ushort)character->Timeline.TimelineSequencer.GetSlotTimeline(0), character->EmoteController.CPoseState,
                character->EmoteController.EmoteId);
    }

    // Brio's own ResetBaseOverride order: the override and the raw mode first (SetMode would replay the mode's
    // start animation, such as sitting down again), then the base timeline the actor was playing.
    private static unsafe void RestoreStance(IGameObject target, ActorStance stance)
    {
        var character = (Character*)target.Address;
        if (character == null)
            return;
        character->Timeline.BaseOverride = stance.BaseOverride;
        character->Mode = stance.Mode;
        character->ModeParam = stance.ModeParam;
        character->EmoteController.CPoseState = stance.StandingPose;
        character->Timeline.TimelineSequencer.PlayTimeline(stance.Timeline, null);
    }

    // The studio's idle (NormalizeActorStance): idle locked as the base override and playing. The EmoteId the game
    // hands the actor does not count, since the lock keeps that emote from playing.
    private static unsafe bool IsStanding(IGameObject target)
    {
        var character = (Character*)target.Address;
        return character != null && character->Mode == CharacterModes.AnimLock && character->Timeline.BaseOverride == IdleTimeline &&
            character->Timeline.TimelineSequencer.GetSlotTimeline(0) == IdleTimeline;
    }

    private static unsafe bool StartIdleAnimation(IGameObject target)
    {
        var character = (Character*)target.Address;
        if (character == null)
            return false;
        // ResetPose only clears bone edits; the locked override only takes over from the next loop. Start idle now, as
        // Brio's animation control does, without changing game settings.
        character->Timeline.TimelineSequencer.PlayTimeline(IdleTimeline, null);
        return true;
    }
}
