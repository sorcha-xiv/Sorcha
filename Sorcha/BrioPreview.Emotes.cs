using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;

namespace Sorcha;

// The studio actor playing an emote (SorchaWindow.Emotes.cs), the way Brio's animation control holds an animation and
// the way the studio holds its idle (NormalizeActorStance): AnimLock mode with the emote's loop as the base override. Its
// intro, when it has one, plays first; the game moves on to the base override when the intro ends. Never while the studio
// keeps the player's frozen GPose pose (KeepsPlayerPose): playing would set the frozen actor moving and lose that pose.
internal sealed partial class BrioPreview
{
    public bool CanPlayEmotes => !KeepsPlayerPose && actor is not null && IsGPosing;

    public bool PlayEmote(EmoteMotion emote)
        => CanPlayEmotes && TryGetActor(out var target) && PlayOn(target, emote);

    // Back to the studio's idle.
    public void StopEmote()
    {
        if (CanPlayEmotes && TryGetActor(out var target))
            PlayIdleOn(target);
    }

    // Animation-test support: the studio actor's model race and body code (1301 for a male Au Ra), which names its
    // animation files (chara/human/c1301/animation/...); null without a human model.
    public ushort? ActorRaceSexId() => actor is { } target ? RaceSexId(target) : null;

    private static unsafe bool PlayOn(IGameObject target, EmoteMotion emote)
    {
        var character = (Character*)target.Address;
        if (character == null)
            return false;
        character->SetMode(CharacterModes.AnimLock, 0);
        character->Timeline.BaseOverride = emote.Loop;
        character->Timeline.TimelineSequencer.PlayTimeline(emote.Intro != 0 ? emote.Intro : emote.Loop, null);
        return true;
    }

    private static unsafe void PlayIdleOn(IGameObject target)
    {
        var character = (Character*)target.Address;
        if (character == null)
            return;
        character->Timeline.BaseOverride = IdleTimeline;
        character->Timeline.TimelineSequencer.PlayTimeline(IdleTimeline, null);
    }

    internal static unsafe ushort? RaceSexId(IGameObject target)
    {
        if (target.Address == 0)
            return null;
        var draw = ((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)target.Address)->DrawObject;
        if (draw == null || ((CharacterBase*)draw)->GetModelType() != CharacterBase.ModelType.Human)
            return null;
        return ((Human*)draw)->RaceSexId;
    }
}
