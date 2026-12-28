using Glamourer.Api.Enums;

namespace Sorcha;

// The game flags a worn piece's model set has on the studio's actor, for GearCover.
internal sealed partial class PenumbraPreview
{
    // The game's EQP file, read on first use; empty when it cannot be read.
    private byte[]? gameEqp;

    // The flags of the piece worn in a covering slot (GearCover.CoveredBy): those of the top enabled layer of the look
    // that sets them (ModFiles.CoverFlags, from any of its options), else the game's own; null when neither says. Mods on
    // in the actor's collection outside the studio's layers are not read.
    public ulong? CoverFlags(ApiEquipSlot cover, int set)
    {
        foreach (var layer in ActiveLayers)
        {
            if (layer.Enabled && FilesOf(layer.ModDirectory).CoverFlags is { } changed && changed.TryGetValue((cover, set), out var flags))
                return flags;
        }
        return GearCover.GameEntry(gameEqp ??= ReadGameEqp(), set);
    }

    private byte[] ReadGameEqp()
    {
        try
        {
            return dataManager.GetFile(GearCover.GameFile)?.Data ?? [];
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not read the game's equipment flags ({ErrorType}).", exception.GetType().Name);
            return [];
        }
    }
}
