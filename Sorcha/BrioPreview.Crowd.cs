using FFXIVClientStructs.FFXIV.Client.Game.Object;
using NativeObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace Sorcha;

// Nobody else shows on the stage (owner's request, 2026-12-10): GPose keeps drawing and animating every character
// around the player, so other players' looping emotes, minions and NPCs moved behind the character the whole session.
// Each studio frame sets the game's own Model render flag on every drawn character that is not the studio's actor or
// its partner. The flag keeps the object out of the scene without unloading its model, so neither hiding nor showing
// rebuilds anything (a DisableDraw/EnableDraw pair would redraw every character, the kind of redraw that crashed GPose
// exits, see AGENTS.md). A character with any flag already set (the game hiding or loading it) is left alone until it is
// drawn. RestoreCrowd runs first in Stop, so every exit path, GPose ending and an unload show the crowd again.
internal sealed partial class BrioPreview
{
    // The overworld player: GPose hides it behind the GPose actor itself, and showing it would draw a second player.
    private const int LocalPlayerIndex = 0;

    // By object table index: the object the studio hid there, so a slot the game reused for someone else is not touched.
    private readonly Dictionary<int, HiddenCharacter> hiddenCrowd = [];

    private readonly record struct HiddenCharacter(nint Address, uint EntityId, uint BaseId)
    {
        public static unsafe HiddenCharacter Of(NativeObject* native) => new((nint)native, native->EntityId, native->BaseId);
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
            var partnerAddress = partner?.Address ?? 0;
            var objects = manager->Objects.IndexSorted;
            for (var index = 0; index < objects.Length; index++)
            {
                var native = objects[index].Value;
                if (native == null)
                {
                    hiddenCrowd.Remove(index);
                    continue;
                }
                if (hiddenCrowd.TryGetValue(index, out var hidden) && hidden != HiddenCharacter.Of(native))
                    hiddenCrowd.Remove(index);
                if (index == LocalPlayerIndex || (nint)native == target.Address || (nint)native == partnerAddress
                    || !native->IsCharacter() || native->RenderFlags != VisibilityFlags.None)
                    continue;
                native->RenderFlags = VisibilityFlags.Model;
                hiddenCrowd[index] = HiddenCharacter.Of(native);
            }
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not hide the other characters ({ErrorType}).", exception.GetType().Name);
        }
    }

    // The flags the game adds by itself to a character the studio hid: 0x802 on 131 characters and 0x8802 on 41 at one
    // Exit in Limsa Lominsa (2026-12-10). A restore that required Model alone showed 2 of 175 again.
    private const VisibilityFlags AddedByGame = VisibilityFlags.Nameplate | (VisibilityFlags)0x8000;

    // Every hidden character had no flag at all when the studio hid it, so showing it again puts that back, but only on
    // the same object, ready to draw, with nothing beyond Model and the game's answer to it. Any other flag means the
    // game started to hide or reload it since; its own EnableDraw clears them all when it shows it. Never switch a model's
    // own visibility on here: one object the game keeps hidden (index 200, an event NPC) has its model off on purpose.
    private unsafe void RestoreCrowd()
    {
        if (hiddenCrowd.Count == 0)
            return;
        var shown = 0;
        var kept = new Dictionary<string, int>();
        try
        {
            var manager = GameObjectManager.Instance();
            if (manager != null)
            {
                var objects = manager->Objects.IndexSorted;
                foreach (var (index, hidden) in hiddenCrowd)
                {
                    var native = index < objects.Length ? objects[index].Value : null;
                    var flags = native == null ? VisibilityFlags.None : native->RenderFlags;
                    var skipped = native == null ? "gone"
                        : hidden != HiddenCharacter.Of(native) ? "replaced"
                        : !flags.HasFlag(VisibilityFlags.Model) || (flags & ~(VisibilityFlags.Model | AddedByGame)) != 0
                            || !native->IsReadyToDraw() ? $"0x{(ulong)flags:X}"
                        : null;
                    if (skipped is not null)
                    {
                        kept[skipped] = kept.GetValueOrDefault(skipped) + 1;
                        continue;
                    }
                    native->RenderFlags = VisibilityFlags.None;
                    shown++;
                }
            }
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not show the other characters again ({ErrorType}).", exception.GetType().Name);
        }
        log.Information("[Crowd] Showed {Shown} of the {Hidden} characters the studio hid; kept {Kept}.", shown, hiddenCrowd.Count,
            kept.Count == 0 ? "none" : string.Join(", ", kept.Select(pair => $"{pair.Key} x{pair.Value}")));
        hiddenCrowd.Clear();
    }
}
