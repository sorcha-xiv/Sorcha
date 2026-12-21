using Dalamud.Game.ClientState.Objects.Types;
using Penumbra.Api;
using Penumbra.Api.Enums;
using Penumbra.Api.IpcSubscribers;

namespace Sorcha;

// What a tattoo built from a loose texture needs from Penumbra (TattooBuilder): the body skin textures on the actor,
// and Penumbra's own texture conversion; and what a skin fit reads (SorchaWindow.SkinFit.cs): the body skin materials on
// the actor and their files.
internal sealed partial class PenumbraPreview
{
    // The shader package of every skin material, and its base colour sampler (Penumbra names a texture after its
    // sampler, or "Texture 0x<id>" when the shader package does not name it).
    private const string SkinShader = "skin.shpk";
    private const string DiffuseSamplerId = "115306BE";
    private const int MaxTreeDepth = 12;

    private readonly GetGameObjectResourceTrees getResourceTrees;
    private readonly ConvertTextureFile convertTextureFile;
    private readonly ConvertTextureData convertTextureData;

    // The base colour textures of the actor's body skin, one per game path: usually one, more when gear pieces use
    // different skin materials. Empty when Penumbra cannot say. Runs on the framework thread (Penumbra walks the
    // actor's resource tree), once per tattoo click.
    // The tree is read without Penumbra's names first, about as cheap as MeasureVisibleFiles, and the base colour
    // texture is told by its file name (_d.tex, _base.tex). With names Penumbra reads every shader package again on
    // this thread: 0.2 to 0.4 s a click, up to 3.2 s. That read stays only for a skin material whose textures follow
    // neither naming, where the sampler's name is the one way left to tell.
    public IReadOnlyList<SkinTexture> BodySkinTextures(IGameObject? actor)
    {
        if (actor is null)
            return [];
        try
        {
            return Read(actor, named: false) ?? Read(actor, named: true) ?? [];
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not read the actor's skin textures from Penumbra ({ErrorType}).", exception.GetType().Name);
            return [];
        }
    }

    // The body skin materials on the actor: each one's game path and the file Penumbra serves it from (a mod's file on
    // disk, or a game path). Empty when Penumbra cannot say. Runs on the framework thread (Penumbra walks the actor's
    // resource tree without names, as cheap as MeasureVisibleFiles), once per settled change.
    public IReadOnlyList<(string GamePath, string File)> BodySkinMaterials(IGameObject actor)
    {
        try
        {
            if (getResourceTrees.Invoke(false, [actor.ObjectIndex]) is not [{ } tree])
                return [];
            var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var node in tree.Nodes)
                CollectMaterials(node, found, 0);
            return [.. found.Select(pair => (pair.Key, pair.Value))];
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not read the actor's skin materials from Penumbra ({ErrorType}).", exception.GetType().Name);
            return [];
        }
    }

    private static void CollectMaterials(ResourceNodeDto node, Dictionary<string, string> found, int depth)
    {
        if (depth > MaxTreeDepth || node.Children is not { } children)
            return;
        if (node.Type == ResourceType.Mtrl && IsBodySkin(node, children) && node.GamePath is { Length: > 0 } gamePath && node.ActualPath is { Length: > 0 } actualPath)
            found.TryAdd(gamePath.ToLowerInvariant(), actualPath);
        foreach (var child in children)
            CollectMaterials(child, found, depth + 1);
    }

    // A material's bytes, from a file on disk or the game's data; null when it cannot be read or is larger than a
    // material can be (its header holds its size in 16 bits).
    public byte[]? ReadMaterial(string file)
    {
        try
        {
            if (!Path.IsPathFullyQualified(file))
                return dataManager.GetFile(file)?.Data is { Length: <= ushort.MaxValue } data ? data : null;
            var info = new FileInfo(file);
            return info.Exists && info.Length <= ushort.MaxValue ? File.ReadAllBytes(file) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    // Null when a body skin material showed no base colour texture and the names could still tell (named is false).
    private IReadOnlyList<SkinTexture>? Read(IGameObject actor, bool named)
    {
        if (getResourceTrees.Invoke(named, [actor.ObjectIndex]) is not [{ } tree])
            return [];
        var found = new Dictionary<string, SkinTexture>(StringComparer.Ordinal);
        var complete = true;
        foreach (var node in tree.Nodes)
            Collect(node, found, 0, ref complete);
        return complete || named ? [.. found.Values] : null;
    }

    private static void Collect(ResourceNodeDto node, Dictionary<string, SkinTexture> found, int depth, ref bool complete)
    {
        if (depth > MaxTreeDepth || node.Children is not { } children)
            return;
        if (node.Type == ResourceType.Mtrl && IsBodySkin(node, children))
        {
            var any = false;
            foreach (var child in children)
            {
                if (child.Type != ResourceType.Tex || !IsBaseColour(child))
                    continue;
                any = true;
                if (child.GamePath is { } gamePath && TattooBuilder.IsTexturePath(gamePath) && child.ActualPath is { Length: > 0 } actualPath)
                    found.TryAdd(gamePath, new SkinTexture(gamePath, actualPath));
            }
            complete &= any;
        }
        foreach (var child in children)
            Collect(child, found, depth + 1, ref complete);
    }

    // A material drawn with the skin shader, on the body: faces and tails use that shader too, under other folders.
    private static bool IsBodySkin(ResourceNodeDto material, List<ResourceNodeDto> children)
        => children.Any(child => child.Type == ResourceType.Shpk && (child.GamePath ?? child.ActualPath ?? string.Empty).EndsWith(SkinShader, StringComparison.OrdinalIgnoreCase))
            && ((material.GamePath ?? string.Empty).Contains("/obj/body/", StringComparison.OrdinalIgnoreCase)
                || children.Any(child => child.Type == ResourceType.Tex && (child.GamePath ?? string.Empty).Contains("/obj/body/", StringComparison.OrdinalIgnoreCase)));

    private static bool IsBaseColour(ResourceNodeDto texture)
    {
        var name = texture.Name ?? string.Empty;
        var path = texture.GamePath ?? string.Empty;
        return name.Contains("Diffuse", StringComparison.OrdinalIgnoreCase) || name.Contains(DiffuseSamplerId, StringComparison.OrdinalIgnoreCase)
            || path.EndsWith("_d.tex", StringComparison.Ordinal) || path.EndsWith("_base.tex", StringComparison.Ordinal);
    }

    // Any texture Penumbra reads (.png, .dds, .tex on disk, or a game path) as an uncompressed .tex. Penumbra converts
    // on its own worker; the task ends when the file is written. mipMaps must match what Penumbra can do with the input
    // (TattooBuilder.DecodeAsync); only the first, full-size picture is read back either way.
    public Task ConvertToRgba(string input, string output, bool mipMaps)
        => convertTextureFile.Invoke(input, output, TextureType.RgbaTex, mipMaps);

    // Red, green, blue, alpha bytes as a BC7 .tex with mipmaps, the format Penumbra's own texture tab suggests.
    public Task WriteTexture(byte[] rgba, int width, string output)
        => convertTextureData.Invoke(rgba, width, output, TextureType.Bc7Tex, true);
}
