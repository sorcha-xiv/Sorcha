using Penumbra.Api;

namespace Sorcha;

// /sorcha test files only (SorchaWindow.FilesTest.cs): every resource Penumbra serves the local player, as its On-Screen
// tab lists them, each with the mod whose folder holds the file, for tracing a file no mod's file list explains. Read
// with Penumbra's names (slot and item names), which costs up to a few tenths of a second on the framework thread:
// acceptable for a diagnostic, never for the studio.
internal sealed partial class PenumbraPreview
{
    internal sealed record PlayerFile(int Depth, string Type, string Name, string GamePath, string Source);

    // Null when Penumbra has no tree for the player. The local player is always object index 0.
    public IReadOnlyList<PlayerFile>? PlayerFiles()
    {
        if (getResourceTrees.Invoke(true, [0]) is not [{ } tree])
            return null;
        var folders = Volatile.Read(ref modFolders)
            .Select(folder => (Mod: folder.Key, Prefix: Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder.Value)) + Path.DirectorySeparatorChar))
            .ToArray();
        var files = new List<PlayerFile>();
        foreach (var node in tree.Nodes)
            Add(node, 0);
        return files;

        void Add(ResourceNodeDto node, int depth)
        {
            if (depth > MaxTreeDepth)
                return;
            files.Add(new(depth, node.Type.ToString(), node.Name ?? string.Empty, node.GamePath ?? string.Empty, SourceOf(node.GamePath, node.ActualPath)));
            foreach (var child in node.Children ?? [])
                Add(child, depth + 1);
        }

        // A mod's file names the mod and the file inside it; a game file says "game", or the game file it was swapped
        // for. Any other file on disk (a temporary collection's, a sync plugin's cache) names its file only.
        string SourceOf(string? gamePath, string? actualPath)
        {
            if (string.IsNullOrEmpty(actualPath))
                return "?";
            if (!Path.IsPathRooted(actualPath))
            {
                // Penumbra hands game files back with backslashes.
                var swapped = actualPath.Replace('\\', '/');
                return string.Equals(swapped, gamePath, StringComparison.OrdinalIgnoreCase) ? "game" : $"game: {swapped}";
            }
            var full = Path.GetFullPath(actualPath);
            foreach (var (mod, prefix) in folders)
                if (full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return $"mod {mod}: {full[prefix.Length..]}";
            return $"other file: {Path.GetFileName(full)}";
        }
    }
}
