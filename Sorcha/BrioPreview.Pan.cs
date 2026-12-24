using System.Numerics;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Interface.Utility;
using GameCamera = FFXIVClientStructs.FFXIV.Client.Game.Camera;

namespace Sorcha;

// The camera's pan aims the view at what the framing shows (CameraFit): the head in a face close-up (the middle of the
// faces with partners), the middle of the body otherwise, placed in the middle of the stage's free space (between the left column and the panels on the right,
// above the camera bar, SorchaWindow.Stage.cs), so a small character is centered like a tall one and a card's
// details panel does not cover them. A middle drag on the stage moves that place (MoveAim), as does
// the camera bar's move handle, until the next framing.
// The pan turns the view without moving the camera's orbit, so a drag still orbits around the game's look-at point
// and the wheel still zooms toward it; the pan follows each frame.
// FFXIVClientStructs leaves the field unnamed: it is the Vector2 at 0x160 of Client.Game.Camera (horizontal, then
// vertical), which Brio 0.8.0.12 writes as BrioCamera.Pan and the game applies on its own. A game patch may move it,
// so a value that is not a plausible pair of angles is never written over, and /sorcha test stage fails when the
// character does not land in the middle of the free space.
internal sealed partial class BrioPreview
{
    private const int CameraPanOffset = 0x160;
    // The pan's signs, measured in game with /sorcha test stage: a positive horizontal pan turns the view to the right,
    // so the character moves left on screen, and a positive vertical pan turns it up, so the character moves down.
    private const float PanTurnsRight = 1f;
    private const float PanTurnsUp = 1f;
    // About 57 degrees each way. The free space's middle needs far less on any screen; the closest face close-up, where
    // the look-at point sits a large angle below the face, needs the most (about 0.7 at ClosestDistance).
    private const float MaximumPan = 1f;
    // The share of the remaining turn taken each frame: about 95% after 15 frames, the length of a category glide
    // (CameraGlideFrames).
    private const float PanFollowRate = 0.18f;
    private const float PanStillTurn = 0.0005f;
    // How far a middle drag may move the aim from the stage's middle, as a share of the screen's width and height.
    private const float MaximumAimShare = 0.4f;
    private Vector2? originalCameraPan;
    // The player's middle-drag offset from the stage's middle, in pixels; a new framing and Exit clear it.
    private Vector2 aimOffset;
    // The stage's free width as a share of the screen height, for faces framed together (CameraFit.DepthFor); 0 until
    // the studio has been drawn.
    private float stageRoomWidth;

    // Called every studio frame with the stage's free room (ImGui's coordinates), in whose middle the framed span's
    // middle should stand. It
    // turns the pan a share of the way there, measured from where the span stands in the last drawn frame, so it follows
    // category framings, orbits, zooms, poses and redraws without a glide of its own and eases like one. Without a span
    // (the mount, or a redraw's few frames without a model) the character's ground position, raised to the look-at
    // height, keeps its place across the screen and the vertical pan eases back to the player's own.
    public unsafe void FollowStage(StudioPanel room)
    {
        var camera = GetActiveCamera();
        if (camera == null || !IsActive || !IsGPosing || ReadPan(camera) is not { } pan)
            return;
        var viewport = ImGuiHelpers.MainViewport;
        if (!(viewport.Size.X > 0f) || !(viewport.Size.Y > 0f))
            return;
        stageRoomWidth = room.Size.X / viewport.Size.Y;
        // How far off the view's axis a point at that screen x or y is: its tangent is the point's share of half the
        // screen width (height) times the tangent of half the horizontal (vertical) field of view.
        var halfHeightTangent = HalfFieldTangent(camera);
        var halfWidthTangent = halfHeightTangent * viewport.Size.X / viewport.Size.Y;
        float Across(float x) => MathF.Atan((2f * (x - viewport.Pos.X) / viewport.Size.X - 1f) * halfWidthTangent);
        float Down(float y) => MathF.Atan((2f * (y - viewport.Pos.Y) / viewport.Size.Y - 1f) * halfHeightTangent);
        var wanted = room.Middle + aimOffset;
        var turned = pan;
        if (FramedSubject() is { } subject)
        {
            if (!gameGui.WorldToScreen(subject.Center, out var current, out _))
                return;
            turned.X += PanTurnsRight * PanFollowRate * (Across(current.X) - Across(wanted.X));
            turned.Y -= PanTurnsUp * PanFollowRate * (Down(current.Y) - Down(wanted.Y));
        }
        else
        {
            if (CharacterScreenX() is not { } currentX)
                return;
            turned.X += PanTurnsRight * PanFollowRate * (Across(currentX) - Across(wanted.X));
            turned.Y += PanFollowRate * ((originalCameraPan?.Y ?? 0f) - pan.Y);
        }
        turned = Vector2.Clamp(turned, new Vector2(-MaximumPan), new Vector2(MaximumPan));
        if (!float.IsFinite(turned.X) || !float.IsFinite(turned.Y)
            || (MathF.Abs(turned.X - pan.X) < PanStillTurn && MathF.Abs(turned.Y - pan.Y) < PanStillTurn))
            return;
        CaptureCamera();
        WritePan(camera, turned);
    }

    // A middle drag on the stage or a drag of the move handle: the character follows the cursor, within MaximumAimShare of the stage's middle.
    public bool MoveAim(Vector2 dragPixels, Vector2 viewportSize)
    {
        if (!IsActive || !IsGPosing || !float.IsFinite(dragPixels.X) || !float.IsFinite(dragPixels.Y))
            return false;
        var limit = viewportSize * MaximumAimShare;
        aimOffset = Vector2.Clamp(aimOffset + dragPixels, -limit, limit);
        return true;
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

    // The pan's horizontal and vertical angles, or null when the field does not hold a plausible pair of angles.
    private static unsafe Vector2? ReadPan(GameCamera* camera)
    {
        var pan = *(Vector2*)((byte*)camera + CameraPanOffset);
        return float.IsFinite(pan.X) && float.IsFinite(pan.Y) && MathF.Abs(pan.X) <= MathF.PI && MathF.Abs(pan.Y) <= MathF.PI
            ? pan
            : null;
    }

    private static unsafe void WritePan(GameCamera* camera, Vector2 pan)
        => *(Vector2*)((byte*)camera + CameraPanOffset) = pan;

    private unsafe void CapturePan(GameCamera* camera) => originalCameraPan = ReadPan(camera);

    private unsafe void RestorePan(GameCamera* camera)
    {
        if (originalCameraPan is { } pan && ReadPan(camera) is not null)
            WritePan(camera, pan);
        originalCameraPan = null;
    }
}
