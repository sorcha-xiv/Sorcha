using System.Numerics;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Interface.Utility;
using GameCamera = FFXIVClientStructs.FFXIV.Client.Game.Camera;

namespace Sorcha;

// The camera's sideways pan keeps the character in the middle of the stage's free space (between the left column and
// the panels on the right, SorchaWindow.StageCenter) instead of the screen's middle, so a card's details panel does not
// cover them. The pan turns the view sideways without moving the camera's orbit, so a drag still orbits around the
// character and the wheel still zooms toward them.
// FFXIVClientStructs leaves the field unnamed: it is the Vector2 at 0x160 of Client.Game.Camera (horizontal, then
// vertical), which Brio 0.8.0.12 writes as BrioCamera.Pan and the game applies on its own. A game patch may move it,
// so a value that is not a plausible angle is never written over, and /sorcha test stage fails when the character does
// not land in the free space.
internal sealed partial class BrioPreview
{
    private const int CameraPanOffset = 0x160;
    // The pan's sign, measured in game with /sorcha test stage: a positive pan turns the view to the right, so the
    // character moves left on screen.
    private const float PanTurnsRight = 1f;
    // About 34 degrees each way; the free space's middle needs far less on any screen.
    private const float MaximumPan = 0.6f;
    // The share of the remaining turn taken each frame: about 95% after 15 frames, the length of a category glide
    // (CameraGlideFrames).
    private const float PanFollowRate = 0.18f;
    private const float PanStillTurn = 0.0005f;
    private float? originalCameraPan;

    // Called every studio frame with the screen x (ImGui's coordinates, like WorldToScreen's) where the character should
    // stand. It turns the pan a share of the way there, measured from where the character stands in the last drawn frame,
    // so it follows category framings, orbits, zooms and redraws without a glide of its own and eases like one.
    public unsafe void FollowStageCenter(float wantedX)
    {
        var camera = GetActiveCamera();
        if (camera == null || !IsActive || !IsGPosing || ReadPan(camera) is not { } pan || CharacterScreenX() is not { } currentX)
            return;
        var viewport = ImGuiHelpers.MainViewport;
        if (!(viewport.Size.X > 0f) || !(viewport.Size.Y > 0f))
            return;
        // How far off the view's axis a point at that screen x is: its tangent is the point's share of half the screen
        // width times the tangent of half the horizontal field of view.
        var halfWidthTangent = HalfFieldTangent(camera) * viewport.Size.X / viewport.Size.Y;
        float Angle(float x) => MathF.Atan((2f * (x - viewport.Pos.X) / viewport.Size.X - 1f) * halfWidthTangent);
        var turn = Angle(currentX) - Angle(wantedX);
        if (!float.IsFinite(turn) || MathF.Abs(turn) < PanStillTurn)
            return;
        CaptureCamera();
        WritePan(camera, Math.Clamp(pan + PanTurnsRight * PanFollowRate * turn, -MaximumPan, MaximumPan));
    }

    // Where the character stands on screen, as an x in ImGui's coordinates: the actor's ground position raised to the
    // height the camera looks at, so it is on screen in a face close-up too. Null when it cannot be measured.
    public float? CharacterScreenX()
        => actor is { } target && Exists(target) ? ScreenXOf(target, onScreen: false) : null;

    // The same for the partner, and null while it stands outside the frame (a picture centered there would miss it).
    public float? PartnerScreenX(IGameObject partner)
        => Find(partner) is { } current ? ScreenXOf(current.Character, onScreen: true) : null;

    private unsafe float? ScreenXOf(IGameObject target, bool onScreen)
    {
        var camera = GetActiveCamera();
        if (camera == null || !IsActive)
            return null;
        var native = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)target.Address;
        if (native == null)
            return null;
        Vector3 ground = native->Position;
        Vector3 lookAt = camera->SceneCamera.LookAtVector;
        return gameGui.WorldToScreen(ground with { Y = lookAt.Y }, out var point, out var inView) && (inView || !onScreen) ? point.X : null;
    }

    // The tangent of half the vertical field of view the game renders with; FFXIV's default when it cannot be read.
    private static unsafe float HalfFieldTangent(GameCamera* camera)
    {
        var render = camera->SceneCamera.RenderCamera;
        var field = render != null ? render->FoV : 0f;
        return MathF.Tan((field is > 0.1f and < 3f ? field : 0.78f) / 2f);
    }

    // The pan's horizontal angle, or null when the field does not hold a plausible pair of angles.
    private static unsafe float? ReadPan(GameCamera* camera)
    {
        var pan = *(Vector2*)((byte*)camera + CameraPanOffset);
        return float.IsFinite(pan.X) && float.IsFinite(pan.Y) && MathF.Abs(pan.X) <= MathF.PI && MathF.Abs(pan.Y) <= MathF.PI
            ? pan.X
            : null;
    }

    private static unsafe void WritePan(GameCamera* camera, float horizontal)
        => *(float*)((byte*)camera + CameraPanOffset) = horizontal;

    private unsafe void CapturePan(GameCamera* camera) => originalCameraPan = ReadPan(camera);

    private unsafe void RestorePan(GameCamera* camera)
    {
        if (originalCameraPan is { } pan && ReadPan(camera) is not null)
            WritePan(camera, pan);
        originalCameraPan = null;
    }
}
