using Dalamud.Game.ClientState.Objects.Types;

namespace Sorcha;

// What Fit to my body (SorchaWindow.BodyFit.cs) reads from Penumbra: the garment models the actor draws from a mod, and
// the options a mod has on in the actor's collection. Both run on the framework thread, once per click or per change of
// the stack, never per frame.
internal sealed partial class PenumbraPreview
{
    // piercings: the mod is a piercing mod (BodyFit.Garments). Empty when Penumbra cannot say or the mod's folder is unknown.
    public BodyFit.Garment[] GarmentsFrom(IGameObject target, string modDirectory, bool piercings)
        => FolderOf(modDirectory) is { } folder && ReadLoaded((int)target.ObjectIndex) is { } loaded ? BodyFit.Garments(loaded, folder, piercings) : [];

    // The options the mod has on in the target's collection; empty when Penumbra cannot say.
    public Dictionary<string, List<string>> ChosenOptions(IGameObject? target, string modDirectory)
        => CollectionSetting(target, modDirectory)?.Options ?? new(StringComparer.Ordinal);
}
