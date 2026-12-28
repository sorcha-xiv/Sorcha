using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using Penumbra.Api.Enums;
using Penumbra.Api.IpcSubscribers;

namespace Sorcha;

// Mods that only recolor or reshape another mod and the installed mods they show over (ModRequirements), found by the refresh's
// background pass; a preview that puts such a mod over its base; and whether a base is on in the actor's own collection,
// where it ranks below every temporary setting and therefore under a previewed recolor.
internal sealed partial class PenumbraPreview
{
    private readonly IDataManager dataManager;
    private readonly GetCurrentModSettings getCurrentModSettings;
    // Recolor mod directory -> its installed bases' directories. Replaced whole by each background pass.
    private IReadOnlyDictionary<string, string[]> requirements = new Dictionary<string, string[]>();

    public IReadOnlyDictionary<string, string[]> Requirements => Volatile.Read(ref requirements);

    // Runs on the background pass after every mod's meta.json is read. Published only while this pass's library is
    // still the current one.
    private void PublishRequirements(
        IReadOnlyCollection<KeyValuePair<string, ModFiles>> files,
        IReadOnlyDictionary<string, (string Path, string Image)> packages,
        IReadOnlyList<ModChoice> published)
    {
        var bodies = published.Where(mod => (mod.Categories & ModCategory.Body) != 0).Select(mod => mod.Directory).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found = ModRequirements.Find(files, GameHas,
            directory => packages.TryGetValue(directory, out var package) ? ModRequirements.ReadMaterialTextures(package.Path) : [],
            directory => packages.TryGetValue(directory, out var package) ? ModRequirements.ReadModelMaterials(package.Path) : [],
            bodies.Contains);
        if (!ReferenceEquals(files, Volatile.Read(ref modFiles)))
            return;
        Volatile.Write(ref requirements, found);
        log.Information("[Requirements] {Count} installed mods only recolor or reshape another mod; {WithBase} of them have it installed.",
            found.Count, found.Values.Count(bases => bases.Length > 0));
    }

    // The Heliosphere mods the mod's description links to (ModFiles.Originals), read like ReshapedBy.
    public IReadOnlyList<HeliosphereLink> OriginalsOf(ModChoice mod) => FilesOf(mod).Originals;

    // The XIV Mod Archive id of the one mod its description calls required (ModFiles.RequiredPage), else empty.
    public string RequiredPageOf(ModChoice mod) => FilesOf(mod).RequiredPage;

    // Lumina reads the game's file index; a path it cannot parse counts as the game's, so it never raises a warning.
    public bool GameHas(string path)
    {
        try
        {
            return dataManager.FileExists(path);
        }
        catch (Exception)
        {
            return true;
        }
    }

    // The recolor on top with its base right under it, both above every other studio layer. The base keeps the options
    // it already has in the studio, else Penumbra's defaults.
    public bool PreviewOver(
        ModChoice recolor,
        IReadOnlyDictionary<string, IReadOnlyList<string>> options,
        ModChoice baseMod,
        IGameObject? target,
        IReadOnlySet<string>? replacing = null)
    {
        // replacing: layers that leave the stack in the same change, such as an earlier fit of the base (ShowFit).
        IReadOnlyList<RecipeLayer> stack = replacing is null ? ActiveLayers : [.. ActiveLayers.Where(layer => !replacing.Contains(layer.ModDirectory))];
        var baseLayer = stack.FirstOrDefault(layer => layer.ModDirectory.Equals(baseMod.Directory, StringComparison.OrdinalIgnoreCase))
            ?? new RecipeLayer(baseMod.Directory, baseMod.Name, true, []);
        var top = new RecipeLayer(recolor.Directory, recolor.Name, true,
            options.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray(), StringComparer.Ordinal));
        var found = Requirements;
        var layers = AppearancePlan.WithLayer(AppearancePlan.WithLayer(stack, baseLayer, Mods, found), top, Mods, found);
        return ApplyLayers(layers, target, $"Previewing {recolor.Name} over {baseMod.Name}.");
    }

    // The order ApplyLayers gives the studio's layers: no base ranks above a recolor of it (AppearancePlan).
    public RecipeLayer[] StudioOrder(IReadOnlyList<RecipeLayer> layers) => AppearancePlan.RecolorsOverBases(layers, Requirements);

    // The textures a recolor replaces, as its meta.json names them; empty for any other mod.
    public IReadOnlyList<string> RecolorTextures(string modDirectory)
        => Requirements.ContainsKey(modDirectory) && Volatile.Read(ref modFiles).TryGetValue(modDirectory, out var files) ? files.OnlyTextures : [];

    // For /sorcha test recolor: each of these game paths the target has loaded, with the directory of the mod whose folder
    // serves it (empty for the game's own file or a folder Penumbra does not list) and the served file's name. Null when
    // Penumbra cannot say.
    public IReadOnlyDictionary<string, (string Directory, string File)>? ServedFiles(IGameObject? target, IReadOnlyCollection<string> gamePaths)
    {
        if (target is null)
            return null;
        try
        {
            if (getResourcePaths.Invoke((ushort)target.ObjectIndex) is not [{ } loaded])
                return null;
            var folders = Volatile.Read(ref modFolders);
            var served = new Dictionary<string, (string Directory, string File)>(StringComparer.OrdinalIgnoreCase);
            foreach (var (file, paths) in loaded)
                foreach (var path in paths.Where(path => gamePaths.Contains(path, StringComparer.OrdinalIgnoreCase)))
                    served[path] = (ServingDirectory(folders, file), Path.GetFileName(file));
            return served;
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not read loaded files from Penumbra ({ErrorType}).", exception.GetType().Name);
            return null;
        }
    }

    private static string ServingDirectory(IReadOnlyDictionary<string, string> folders, string file)
    {
        var path = file.Replace('/', '\\');
        foreach (var (directory, folder) in folders)
            if (path.StartsWith(Path.TrimEndingDirectorySeparator(folder.Replace('/', '\\')) + '\\', StringComparison.OrdinalIgnoreCase))
                return directory;
        return string.Empty;
    }

    // Whether the mod is on in the target's collection, temporary settings aside (the studio's and the worn layers are
    // known without asking). False when Penumbra cannot say, so the studio keeps offering the base.
    public bool IsEnabledFor(IGameObject? target, string modDirectory) => CollectionSetting(target, modDirectory) is { Enabled: true };

    // The mod's setting in the target's collection, or null when Penumbra cannot say.
    private (bool Enabled, Dictionary<string, List<string>> Options)? CollectionSetting(IGameObject? target, string modDirectory)
    {
        if (target is null)
            return null;
        try
        {
            if (!HasSupportedApi())
                return null;
            var (valid, _, collection) = getCollectionForObject.Invoke((int)target.ObjectIndex);
            if (!valid || collection.Id == Guid.Empty)
                return null;
            // The empty mod name identifies the mod by directory only, as in ApplyLayers.
            var (result, settings) = getCurrentModSettings.Invoke(collection.Id, modDirectory, string.Empty, false);
            return result == PenumbraApiEc.Success && settings is { } found ? (found.Item1, found.Item3) : null;
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not read a mod's collection setting from Penumbra ({ErrorType}).", exception.GetType().Name);
            return null;
        }
    }
}
