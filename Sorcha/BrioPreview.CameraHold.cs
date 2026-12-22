using System.Numerics;
using GameCamera = FFXIVClientStructs.FFXIV.Client.Game.Camera;
using GameCameraBase = FFXIVClientStructs.FFXIV.Client.Game.CameraBase;
using GameVector3 = FFXIVClientStructs.FFXIV.Common.Math.Vector3;

namespace Sorcha;

// Keeps the camera where the game still draws the character. The game hides a character whose body the camera comes too
// close to: about its hitbox radius (0.5 m) from the axis it stands on, farther out from above. A face that stands
// forward of that axis can be seen from ClosestDistance, one near it would vanish in the last wheel notches. So the
// studio asks the game's own rule about the place each zoom leads to, and backs the camera out while the rule hides the
// character, as when an orbit brings a close camera over the head.
internal sealed partial class BrioPreview
{
    // The camera's next place is worked out from the last drawn frame, so it keeps this far from the rule's edge.
    private const float DrawnMargin = 0.02f;
    private const float DrawnStep = 0.01f;
    // Farther out than the rule reaches at any angle; a character still hidden there is hidden for another reason.
    private const float DrawnReach = 1f;

    // Whether the last zoom ended farther out than it asked for, because the game would hide the character nearer.
    public bool IsZoomHeld { get; private set; }

    // The wanted zoom, or the nearest one farther out at which the game draws the character.
    private unsafe float DrawnDistance(GameCamera* camera, float wanted)
    {
        if (actor is not { } target || !Exists(target) || GameCameraBase.MemberFunctionPointers.ShouldDrawGameObject == null)
            return wanted;
        var native = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)target.Address;
        if (native == null || native->DrawObject == null || !native->IsReadyToDraw())
            return wanted;
        Vector3 position = camera->SceneCamera.Position;
        var lookAt = camera->SceneCamera.LookAtVector;
        var outward = StageInput.OrbitDirection(camera->DirH, camera->DirV);
        for (var distance = wanted; distance <= wanted + DrawnReach; distance += DrawnStep)
        {
            GameVector3 place = position + outward * (distance - DrawnMargin - camera->Distance);
            if (!camera->ShouldDrawGameObject(native, &place, &lookAt))
                continue;
            IsZoomHeld |= distance > wanted;
            return distance;
        }
        return wanted;
    }

    // Called every studio frame without a glide, for the places an orbit or a turn of the character leads to.
    private unsafe void HoldCameraDrawn()
    {
        var camera = GetActiveCamera();
        if (camera == null || !IsActive || !IsGPosing || originalCameraDistance is null)
            return;
        var distance = DrawnDistance(camera, camera->Distance);
        if (distance > camera->Distance)
            WriteDistance(camera, distance);
    }

    private static unsafe void WriteDistance(GameCamera* camera, float distance)
    {
        camera->Distance = distance;
        camera->InterpDistance = distance;
        camera->SavedDistance = distance;
    }
}
