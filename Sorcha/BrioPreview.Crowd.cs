using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using NativeObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace Sorcha;

// Nobody else shows on the stage: GPose keeps drawing and animating every character
// around the player, so other players' looping emotes, minions and NPCs moved behind the character the whole session.
// Each studio frame sets the game's own Model render flag on every drawn character that is not the studio's actor or
// one of its partners or its preview companion. The flag keeps the model loaded without drawing it. A
// DisableDraw/EnableDraw pair would redraw every character (the kind of redraw that crashed GPose
// exits). A character the game is hiding (Model already set) or still loading (not ready to draw) is left alone until
// it is drawn. The other render flags do not say whether a character is drawn: some hide, some show, and drawn
// characters near the player carry 0x900 (the nameplate flag and an undocumented 0x100), so only Model and readiness
// are read. GPose's own copies of party members and friends (objects from GposeObjectStart) ignore Model: the flag is
// set and the copy is still drawn beside the actor. So a copy the studio hid that still draws gets its draw object
// switched off directly each frame, and switched on again at Exit. Stop restores the companion before the crowd,
// including on GPose exit and unload.
internal sealed partial class BrioPreview
{
    // The overworld player: GPose hides it behind the GPose actor itself, and showing it would draw a second player.
    private const int LocalPlayerIndex = 0;

    // By object table index: the object the studio hid there, so a slot the game reused for someone else is not touched.
    private readonly Dictionary<int, HiddenCharacter> hiddenCrowd = [];

    // Flags are the character's render flags before the studio hid it (RestoreCrowd); DrawHidden, whether the studio
    // also switched its draw object off (a GPose copy).
    private readonly record struct HiddenCharacter(nint Address, uint EntityId, uint BaseId, VisibilityFlags Flags, bool DrawHidden = false)
    {
        public static unsafe HiddenCharacter Of(NativeObject* native, VisibilityFlags flags) => new((nint)native, native->EntityId, native->BaseId, flags);

        public unsafe bool IsSame(NativeObject* native) => Address == (nint)native && EntityId == native->EntityId && BaseId == native->BaseId;
    }

    public int HiddenCrowdCount => hiddenCrowd.Count;

    // Every studio frame while the actor is connected.
    public unsafe void HideCrowd()
    {
        if (actor is not { } target || !IsGPosing)
            return;
        try
        {
            var manager = GameObjectManager.Instance();
            if (manager == null)
                return;
            var objects = manager->Objects.IndexSorted;
            var companion = PreviewChild();
            for (var index = 0; index < objects.Length; index++)
            {
                var native = objects[index].Value;
                if (native == null)
                {
                    hiddenCrowd.Remove(index);
                    continue;
                }
                if (hiddenCrowd.TryGetValue(index, out var hidden) && !hidden.IsSame(native))
                    hiddenCrowd.Remove(index);
                var flags = native->RenderFlags;
                if (index == LocalPlayerIndex || native == companion || (nint)native == target.Address || IsPartnerAddress((nint)native)
                    || !native->IsCharacter())
                    continue;
                if ((flags & VisibilityFlags.Model) == 0 && native->IsReadyToDraw())
                {
                    native->RenderFlags = flags | VisibilityFlags.Model;
                    // A character the studio hid keeps its first flags: the game adds nameplate flags in answer to Model.
                    if (!hiddenCrowd.ContainsKey(index))
                        hiddenCrowd[index] = HiddenCharacter.Of(native, flags);
                }
                if (index >= GposeObjectStart && native->DrawObject != null && native->DrawObject->IsVisible
                    && hiddenCrowd.TryGetValue(index, out var copy))
                {
                    native->DrawObject->IsVisible = false;
                    if (!copy.DrawHidden)
                        hiddenCrowd[index] = copy with { DrawHidden = true };
                }
            }
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not hide the other characters ({ErrorType}).", exception.GetType().Name);
        }
    }

    // The flags the game adds by itself to a character the studio hid: 0x802 on 131 characters and 0x8802 on 41 at one
    // Exit in Limsa Lominsa. A restore that required Model alone showed 2 of 175 again.
    private const VisibilityFlags AddedByGame = VisibilityFlags.Nameplate | (VisibilityFlags)0x8000;

    // Showing a hidden character again takes off Model and the game's answer to it (keeping the nameplate flags it had
    // before), but only on the same object, ready to draw, with no flag it did not have when the studio hid it. A new
    // flag means the game started to hide or reload it since; its own EnableDraw clears them all when it shows it. Never
    // switch a model's own visibility on here: one object the game keeps hidden (index 200, an event NPC) has its model
    // off on purpose. The log also describes every other character still drawn (its flags, readiness, whether the studio
    // hid it, its kind, whether it is in GPose's own range of objects and near the actor), so a character still seen on
    // the stage can be explained without naming it.
    private unsafe void RestoreCrowd()
    {
        if (hiddenCrowd.Count == 0)
            return;
        var shown = 0;
        var kept = new Dictionary<string, int>();
        var drawn = new Dictionary<string, int>();
        try
        {
            var manager = GameObjectManager.Instance();
            if (manager != null)
            {
                var objects = manager->Objects.IndexSorted;
                var companion = PreviewChild();
                var actorDraw = actor is { } target && target.IsValid() ? ((NativeObject*)target.Address)->DrawObject : null;
                Vector3? stage = actorDraw != null ? actorDraw->Object.Position : null;
                for (var index = 0; index < objects.Length; index++)
                {
                    var native = objects[index].Value;
                    if (native == null || index == LocalPlayerIndex || native == companion || actor is { } own && (nint)native == own.Address
                        || IsPartnerAddress((nint)native) || !native->IsCharacter() || native->DrawObject == null || !native->DrawObject->IsVisible)
                        continue;
                    Vector3 position = native->DrawObject->Object.Position;
                    var near = stage is { } spot && Vector3.Distance(spot, position) < NearStage;
                    var key = $"0x{(ulong)native->RenderFlags:X} {(native->IsReadyToDraw() ? "ready" : "loading")}"
                        + $" {(hiddenCrowd.ContainsKey(index) ? "hidden" : "skipped")} {native->ObjectKind}"
                        + (index >= GposeObjectStart ? " gpose" : string.Empty) + (near ? " near" : string.Empty);
                    drawn[key] = drawn.GetValueOrDefault(key) + 1;
                }
                foreach (var (index, hidden) in hiddenCrowd)
                {
                    var native = index < objects.Length ? objects[index].Value : null;
                    var flags = native == null ? VisibilityFlags.None : native->RenderFlags;
                    // A GPose copy draws whatever its flags say, so its draw object comes back even when its flags stay.
                    if (hidden.DrawHidden && native != null && hidden.IsSame(native) && native->DrawObject != null)
                        native->DrawObject->IsVisible = true;
                    var skipped = native == null ? "gone"
                        : !hidden.IsSame(native) ? "replaced"
                        : !flags.HasFlag(VisibilityFlags.Model)
                            || (flags & ~(VisibilityFlags.Model | AddedByGame) & ~hidden.Flags) != 0
                            || !native->IsReadyToDraw() ? $"0x{(ulong)flags:X}"
                        : null;
                    if (skipped is not null)
                    {
                        kept[skipped] = kept.GetValueOrDefault(skipped) + 1;
                        continue;
                    }
                    native->RenderFlags = (flags & ~(VisibilityFlags.Model | AddedByGame)) | (hidden.Flags & AddedByGame);
                    shown++;
                }
            }
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not show the other characters again ({ErrorType}).", exception.GetType().Name);
        }
        log.Information("[Crowd] Showed {Shown} of the {Hidden} characters the studio hid; kept {Kept}; still drawn {Drawn}.", shown,
            hiddenCrowd.Count, Counts(kept), Counts(drawn));
        hiddenCrowd.Clear();
    }

    // GPose's own objects start at this index. For the exit log, a character this close to the actor stands on the stage.
    private const int GposeObjectStart = 200;
    private const float NearStage = 3f;

    private static string Counts(Dictionary<string, int> counts)
        => counts.Count == 0 ? "none" : string.Join(", ", counts.Select(pair => $"{pair.Key} x{pair.Value}"));
}
