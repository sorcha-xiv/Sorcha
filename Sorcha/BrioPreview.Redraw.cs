using Dalamud.Game.ClientState.Objects.Types;

namespace Sorcha;

// After a redraw: Brio's held transform put back on the new model, and the animation hurried while the model is hidden
// so the blend from the reference pose into idle happens out of sight.
internal sealed partial class BrioPreview
{
    // Times KeepModelTransform re-applied Brio's transform this session; the stage test reads it to catch a redraw.
    public int ModelTransformRepairs { get; private set; }

    // A rebuilt skeleton starts in the reference pose (arms out) and the game blends it into idle over about 1.5 s.
    // The model stays hidden for 10 to 18 frames while it loads, so the animation runs this much faster until it is
    // drawn again and the blend finishes out of sight.
    private const float RedrawCatchUpSpeed = 8f;
    // The actor's speed before a redraw catch-up started; null when no catch-up is running.
    private float? speedBeforeCatchUp;
    private long catchUpStarted;
    // Frames in a row on which KeepModelTransform re-applied Brio's transform. A redraw takes one; a model that leaves
    // the transform again every frame keeps it growing.
    private int repairStreak;
    private bool repairStreakLogged;
    private const int RepairStreakToLog = 10;

    // Set while HurryIntoIdle's catch-up runs; only EndHurryIntoIdle (or Stop) ends it.
    private bool catchUpHeld;

    public bool IsCatchingUpAfterRedraw => speedBeforeCatchUp.HasValue;

    // Opening resets the actor from its reference pose (arms out) into idle, a blend of about 50 frames that
    // would otherwise show through the whole fade-in. While the screen holds black, the animation runs
    // RedrawCatchUpSpeed times faster, so the studio fades in on a settled idle. A frozen player pose has no blend.
    public void HurryIntoIdle()
    {
        if (KeepsPlayerPose || speedBeforeCatchUp is not null || actor is not { } target || !setActorSpeed.Valid)
            return;
        try
        {
            if (StartCatchUp(target))
                catchUpHeld = true;
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not hurry the actor into idle ({ErrorType}).", exception.GetType().Name);
        }
    }

    // Runs the actor's animation RedrawCatchUpSpeed times faster and remembers its speed; false when it has none (a
    // frozen pose) or Brio refused.
    private bool StartCatchUp(IGameObject target)
    {
        if (getActorSpeed.Invoke(target) is not (> 0f and var current) || !setActorSpeed.Invoke(target, current * RedrawCatchUpSpeed))
            return false;
        speedBeforeCatchUp = current;
        catchUpStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        return true;
    }

    public void EndHurryIntoIdle()
    {
        if (!catchUpHeld)
            return;
        catchUpHeld = false;
        if (speedBeforeCatchUp is not { } speed || actor is not { } target)
            return;
        try
        {
            if (setActorSpeed.Invoke(target, speed))
                speedBeforeCatchUp = null;
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not restore the actor's animation speed ({ErrorType}).", exception.GetType().Name);
        }
    }

    // Whether the drawn model shows the transform Brio holds for it; tests read it after a redraw.
    public bool ShowsHeldTransform
    {
        get
        {
            try
            {
                return actor is { } target && IsGPosing && getModelTransform.Valid && IsModelDrawn
                    && HeldTransformGap(target) is { Visible: false };
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    // How far the drawn model is from the transform Brio holds for it; null without a model or a transform from Brio.
    private unsafe ModelTransformGap? HeldTransformGap(IGameObject target)
    {
        var native = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)target.Address;
        if (native == null || native->DrawObject == null
            || getModelTransform.Invoke(target) is not ({ } position, { } rotation, { } scale))
            return null;
        var model = &native->DrawObject->Object;
        return ModelTransformGap.Between(position, rotation, scale, model->Position, model->Rotation, model->Scale);
    }

    // A Penumbra or Glamourer redraw replaces the actor's model, and the new model starts from the actor's own
    // position and facing. FaceCamera turns that facing too, but a stage drag turns only the model, and Brio re-applies
    // its held transform only after its own redraws or when the game next moves the actor, so without this a mod
    // preview after a drag fades in with the old facing and snaps around about 0.4 s later. Called every frame while
    // the studio is open: the first frame the model no longer carries Brio's transform, a value-less
    // SetModelTransform writes Brio's held transform onto it again.
    public unsafe void KeepModelTransform()
    {
        if (actor is not { } target || !IsGPosing || !getModelTransform.Valid || !setModelTransform.Valid)
            return;
        var native = (FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)target.Address;
        if (native == null || native->DrawObject == null)
            return;
        try
        {
            if (speedBeforeCatchUp is { } speed && !catchUpHeld && native->IsReadyToDraw() && native->DrawObject->IsVisible)
            {
                speedBeforeCatchUp = null;
                setActorSpeed.Invoke(target, speed);
                log.Information("[Redraw] Model drawn again after {Milliseconds:0} ms; animation speed restored.",
                    System.Diagnostics.Stopwatch.GetElapsedTime(catchUpStarted).TotalMilliseconds);
            }
            if (KeepMountTransform(target) || HeldTransformGap(target) is not { } gap)
                return;
            if (!gap.Visible)
            {
                repairStreak = 0;
                return;
            }
            if (!setModelTransform.Invoke(target, null, null, null, relativeMode: false))
                return;
            ModelTransformRepairs++;
            repairStreak++;
            // A frozen player pose has no blend to hurry, and its speed of 0 must stay. Only a redraw's first frame
            // hurries: a model that drifts again every frame is not being rebuilt, and hurrying it each time would
            // speed the animation up on every other frame.
            if (repairStreak == 1 && speedBeforeCatchUp is null && !KeepsPlayerPose && setActorSpeed.Valid)
                StartCatchUp(target);
            if (repairStreak == RepairStreakToLog && !repairStreakLogged)
            {
                repairStreakLogged = true;
                log.Warning("[Redraw] The model left Brio's transform on {Frames} frames in a row: position off by {Meters:0.0000} m, facing by {Degrees:0.000} degrees, scale by {Scale:0.0000}.",
                    RepairStreakToLog, gap.Meters, gap.Degrees, gap.Scale);
            }
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not keep the actor's transform after a redraw ({ErrorType}).", exception.GetType().Name);
        }
    }
}
