using Penumbra.Api.Enums;
using Penumbra.Api.IpcSubscribers;

namespace Sorcha;

// The player's shared look (LookShare, SharedLook): one temporary mod under ShareTag on the player's own collection,
// redirecting the character's bind-point file to the carrier Sorcha wrote. Like the worn look it changes nothing Penumbra
// saves and ends with the game. Also lists the mods the collection has on for the share, and reads which disk file
// another character is served for a path, where a sync plugin puts what that character shares.
internal sealed partial class PenumbraPreview
{
    private const string ShareTag = "Sorcha shared look";
    // Above any mod of the player's on the same file.
    private const int SharePriority = int.MaxValue;
    private const string ShareFolderName = ".sorcha-share";

    private readonly RemoveTemporaryMod removeTemporaryMod;
    private readonly GetModDirectory getModDirectory;

    // Where Sorcha writes its carriers: a folder in Penumbra's mod directory, since a sync plugin only sends files under
    // that directory or its own cache. LookShare marks it hidden, and Penumbra skips hidden folders when it lists mods
    // (the folder has no meta.json either). Null when Penumbra has no mod directory.
    public string? ShareFolder()
        => Guarded(() => getModDirectory.Invoke() is { Length: > 0 } root && Path.IsPathRooted(root) ? Path.Combine(root, ShareFolderName) : null,
            null, "find Penumbra's mod directory");

    // Puts the carrier on the collection in place of any earlier one (also one left by a Sorcha that was reloaded) and
    // redraws the player, so the game loads it. False when Penumbra refused (Status says why).
    public bool PublishShare(Guid collectionId, string gamePath, string carrierPath)
        => Guarded(() =>
        {
            removeTemporaryMod.Invoke(ShareTag, collectionId, SharePriority);
            var result = addTemporaryMod.Invoke(ShareTag, collectionId, new Dictionary<string, string> { [gamePath] = carrierPath }, string.Empty, SharePriority);
            if (result != PenumbraApiEc.Success)
            {
                Status = $"Penumbra refused the shared look: {result}.";
                return false;
            }
            TryRedraw(PlayerObjectIndex);
            return true;
        }, false, "share the player's look");

    // Takes the carrier off the collection and redraws the player when one was there. False when Penumbra refused.
    public bool WithdrawShare(Guid collectionId)
        => Guarded(() =>
        {
            var result = removeTemporaryMod.Invoke(ShareTag, collectionId, SharePriority);
            if (result == PenumbraApiEc.Success)
                TryRedraw(PlayerObjectIndex);
            return result is PenumbraApiEc.Success or PenumbraApiEc.NothingChanged or PenumbraApiEc.CollectionMissing;
        }, false, "stop sharing the player's look");

    // The mods on in the collection, with the options and priority they have there, for a shared look. A worn look's mods
    // are on through temporary settings, which the saved settings leave out, so its layers are added with their worn
    // options and priorities.
    public SharedMod[] EnabledMods(Guid collectionId)
        => Guarded(() =>
        {
            var shared = new Dictionary<string, SharedMod>(StringComparer.OrdinalIgnoreCase);
            foreach (var mod in Mods)
            {
                var (result, settings) = getCurrentModSettings.Invoke(collectionId, mod.Directory, string.Empty, false);
                if (result == PenumbraApiEc.Success && settings is { Item1: true } current)
                    shared[mod.Directory] = new SharedMod(mod.Name, WebsiteOf(mod.Directory),
                        current.Item3.ToDictionary(group => group.Key, group => group.Value.ToArray(), StringComparer.Ordinal), current.Item2);
            }
            if (wornCollectionId == collectionId)
                for (var index = 0; index < wornLayers.Count; index++)
                {
                    var layer = wornLayers[index];
                    shared[layer.ModDirectory] = new SharedMod(layer.ModName, WebsiteOf(layer.ModDirectory),
                        layer.Options.ToDictionary(group => group.Key, group => group.Value.ToArray(), StringComparer.Ordinal), WornTopPriority - index);
                }
            return shared.Values.OrderBy(mod => mod.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        }, [], "list the mods to share");

    // The file on disk Penumbra serves a character for a game path (a mod's, or a sync plugin's copy), else null.
    public string? DiskFileServed(int objectIndex, string gamePath)
        => Guarded(() => resolveGameObjectPath.Invoke(gamePath, objectIndex) is { } file && Path.IsPathRooted(file) ? file : null,
            null, "ask Penumbra which file a character loads");

    private string WebsiteOf(string modDirectory) => modFiles.TryGetValue(modDirectory, out var files) ? files.Website : string.Empty;
}
