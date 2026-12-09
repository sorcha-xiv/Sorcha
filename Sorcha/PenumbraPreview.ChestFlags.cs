using Glamourer.Api.Enums;

namespace Sorcha;

// The game flags a worn piece's model set has on the studio's actor, for GearCover.
internal sealed partial class PenumbraPreview
{
    // The flags of the piece worn in a covering slot (GearCover.CoveredBy): the chest's as ChestFlags gives them, the
    // hat's, gloves' and pants' as the game has them (mods' Head, Hands and Legs flags are not read).
    public ulong? CoverFlags(ApiEquipSlot cover, int set)
        => cover switch
        {
            ApiEquipSlot.Body => ChestFlags(set),
            ApiEquipSlot.Head or ApiEquipSlot.Hands or ApiEquipSlot.Legs => GearCover.GameEntry(gameEqp ??= ReadGameEqp(), set),
            _ => null,
        };

    // The game's EQP file, read on first use; empty when it cannot be read.
    private byte[]? gameEqp;

    // The top enabled layer of the look that sets the set's flags (ModFiles.ChestFlags, from any of its options), else the
    // game's own; null when neither says. Mods on in the actor's collection outside the studio's layers are not read.
    public ulong? ChestFlags(int set)
    {
        foreach (var layer in ActiveLayers)
        {
            if (layer.Enabled && FilesOf(layer.ModDirectory).ChestFlags is { } changed && changed.TryGetValue(set, out var flags))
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
