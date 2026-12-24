using System.Collections.Concurrent;

namespace Sorcha;

// Mods that change only an emote's effect: Penumbra lists them as a count of effects, so the emotes come from the mod's
// files and the game's animations (EmoteEffects), and the mod is an Emotes mod like one that replaces the animation.
internal sealed partial class PenumbraPreview
{
    // Read once per plugin load, in the background.
    private readonly Task<EmoteEffects> emoteEffects;

    // wait: only the background pass may wait for the game's effects. A refresh before they are read leaves such a mod in
    // Other until that pass publishes its list.
    private ModChoice WithEffectEmotes(ModChoice mod, string folder, ConcurrentDictionary<string, ModFiles> files, bool wait)
    {
        if (mod.Categories != ModCategory.Other || !mod.AffectedItems.Contains(ModCatalog.EffectItem) || !wait && !emoteEffects.IsCompleted)
            return mod;
        var paths = files.GetOrAdd(mod.Directory, _ => ReshapedModels.Read(folder)).Layout.Paths.ToArray();
        return emoteEffects.Result.EmotesOf(paths) is { Length: > 0 } emotes
            ? mod with { Categories = ModCategory.Emotes, EmoteIds = emotes }
            : mod;
    }
}
