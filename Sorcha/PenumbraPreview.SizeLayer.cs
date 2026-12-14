using Dalamud.Game.ClientState.Objects.Types;
using Penumbra.Api.Enums;

namespace Sorcha;

// One layer of the studio's stack changed alone, with a single Penumbra call and no redraw: a size mod's option set or
// taken off as a slider crosses a hundred (SorchaWindow.ApplySize). ApplyLayers removes every preview setting and sets
// each layer again, so Penumbra rebuilds its cache for every mod of the look, about 100 ms with a full look, which a drag
// felt as a hitch. Only for a mod with no files (a size mod's RSP edits), which the game reads again on Glamourer's next
// in-place change. The changed layer goes to the bottom of the stack, below every priority ApplyLayers gives
// (MaxLayers), so no other layer's priority changes.
internal sealed partial class PenumbraPreview
{
    // layer: the mod's new setting, or Enabled false to take it off. Before the studio's first change the stack is the worn
    // look's and the actor has no preview settings yet, so that change goes through ApplyLayers once.
    public bool ChangeLayerInPlace(RecipeLayer layer, IGameObject? target)
    {
        var changed = ActiveLayers.Where(other => !SameMod(other, layer)).Append(layer).Where(other => other.Enabled).ToArray();
        if (target is null || activeCollectionId is not { } collectionId || activeObjectIndex != (int)target.ObjectIndex)
            return ApplyLayers(changed, target, redraw: false);
        var objectIndex = (int)target.ObjectIndex;
        try
        {
            if (!HasSupportedApi())
            {
                Status = ApiUnsupported;
                return false;
            }
            if (layer.Enabled)
            {
                var result = setTemporaryModSettings.Invoke(objectIndex, layer.ModDirectory, inherit: false, enabled: true, priority: int.MaxValue - MaxLayers,
                    layer.Options.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<string>)pair.Value, StringComparer.Ordinal),
                    PreviewSource, PreviewKey, string.Empty);
                if (result is not (PenumbraApiEc.Success or PenumbraApiEc.NothingChanged))
                {
                    Status = $"Penumbra rejected {layer.ModName}: {result}.";
                    return false;
                }
            }
            // A worn mod stays on through the player's collection unless the preview turns it off.
            else if (wornCollectionId == collectionId && wornLayers.Any(worn => SameMod(worn, layer)))
            {
                if (!TurnOffWornLayer(objectIndex, layer))
                    return false;
            }
            else if (removeModSettings.Invoke(objectIndex, layer.ModDirectory, PreviewKey, string.Empty) is not (PenumbraApiEc.Success or PenumbraApiEc.NothingChanged) and var removed)
            {
                Status = $"Penumbra could not take off {layer.ModName}: {removed}.";
                return false;
            }
        }
        catch (Exception exception)
        {
            Status = $"Penumbra could not change {layer.ModName}.";
            log.Warning("Sorcha could not change one Penumbra preview layer ({ErrorType}).", exception.GetType().Name);
            return false;
        }
        activeLayers = changed;
        appearanceVersion++;
        return true;
    }
}
