using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using Penumbra.Api.Enums;

namespace Sorcha;

// For /sorcha test recolor's failed steps: what Penumbra holds for the recolor and its base where the actor draws from,
// so a failure says whether the mods were set, on which collection, what the actor loads instead, and which chest model
// and variant it draws (the variant picks the material set through the model's .imc, which a mod can rewrite).
internal sealed partial class PenumbraPreview
{
    public string RecolorDiagnosis(IGameObject? target, string recolorDirectory, string baseDirectory, IReadOnlyCollection<string> textures)
    {
        if (target is null)
            return "no actor";
        try
        {
            var parts = new List<string>();
            var (valid, individual, collection) = getCollectionForObject.Invoke((int)target.ObjectIndex);
            var (_, _, player) = getCollectionForObject.Invoke(PlayerObjectIndex);
            parts.Add($"actor {target.ObjectIndex} collection {(valid ? collection.Name : "invalid")}{(individual ? " (individual)" : string.Empty)}"
                + $", player's {player.Name}, same {collection.Id == player.Id}, worn on {(wornCollectionId == collection.Id ? "it" : wornCollectionId is null ? "none" : "another")}"
                + $", studio on {(activeCollectionId == collection.Id ? "it" : activeCollectionId is null ? "none" : "another")}");
            parts.Add(DrawnChest(target));
            foreach (var (name, directory) in new[] { ("recolor", recolorDirectory), ("base", baseDirectory) })
            {
                var worn = Query(collection.Id, directory, WornKey);
                var studio = Query(collection.Id, directory, PreviewKey);
                var (result, current) = getCurrentModSettings.Invoke(collection.Id, directory, string.Empty, false);
                var saved = result == PenumbraApiEc.Success && current is { } settings
                    ? $"{(settings.Item1 ? "on" : "off")} {settings.Item2} [{string.Join("; ", settings.Item3.Select(group => $"{group.Key}={string.Join("+", group.Value)}"))}]"
                    : result.ToString();
                parts.Add($"{name}: worn key {worn}, studio key {studio}, saved {saved}");
            }
            if (getResourcePaths.Invoke((ushort)target.ObjectIndex) is [{ } loaded])
            {
                var folders = Volatile.Read(ref modFolders);
                var fromBase = loaded
                    .Where(pair => ServingDirectory(folders, pair.Key).Equals(baseDirectory, StringComparison.OrdinalIgnoreCase))
                    .SelectMany(pair => pair.Value)
                    .ToArray();
                parts.Add($"base files loaded: {(fromBase.Length == 0 ? "none" : string.Join(", ", fromBase))}");
                var gear = loaded.SelectMany(pair => pair.Value.Select(path => (Path: path, File: pair.Key)))
                    .Where(entry => entry.Path.Contains("/e0891/", StringComparison.OrdinalIgnoreCase))
                    .Select(entry => $"{entry.Path} <- {(entry.Path.Equals(entry.File, StringComparison.OrdinalIgnoreCase) ? "game" : ServingDirectory(folders, entry.File) is { Length: > 0 } mod ? mod : Path.GetFileName(entry.File))}")
                    .ToArray();
                parts.Add($"e0891 loaded: {(gear.Length == 0 ? "none" : string.Join(", ", gear))}");
            }
            foreach (var texture in textures)
                parts.Add($"{texture[(texture.LastIndexOf('/') + 1)..]} resolves to {resolveGameObjectPath.Invoke(texture, (int)target.ObjectIndex)}");
            return string.Join(" | ", parts);
        }
        catch (Exception exception)
        {
            return $"diagnosis failed ({exception.GetType().Name})";
        }

        static unsafe string DrawnChest(IGameObject target)
        {
            var draw = ((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)target.Address)->DrawObject;
            if (draw == null || ((CharacterBase*)draw)->GetModelType() != CharacterBase.ModelType.Human)
                return "drawn: no human model";
            var human = (Human*)draw;
            return $"drawn: c{human->RaceSexId:D4}, chest e{human->Top.Id:D4} variant {human->Top.Variant} dye {human->Top.Stain0}";
        }

        string Query(Guid collectionId, string directory, int key)
        {
            var result = queryCollectionModSettings.Invoke(collectionId, directory, out var settings, out var source, key);
            return result != PenumbraApiEc.Success || settings is not { } found
                ? result.ToString()
                : $"{(found.Enabled ? "on" : "off")} {found.Priority} from {source}";
        }
    }
}
