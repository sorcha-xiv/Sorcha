using System.Collections.Concurrent;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Penumbra.Api.Enums;
using Penumbra.Api.IpcSubscribers;

namespace Sorcha;

internal sealed record ModChoice(
    string Directory,
    string Name,
    ModCategory Categories,
    string[] AffectedItems,
    uint[] EquipmentItemIds,
    int? RequiredHairstyle,
    string? ThumbnailPath,
    // Emote sheet rows whose animation files the mod replaces (ModCatalog.EmoteId), lowest first.
    uint[] EmoteIds,
    // The XIV Mod Archive mod its meta.json names as its page (XmaSearch.ModIdOf), else empty. Like ThumbnailPath, set
    // by the background pass over the packages.
    string XmaId = "")
{
    public CompanionChoice[] Companions { get; init; } = [];
    public HeliosphereLink? Heliosphere { get; init; }
}

internal sealed record ModOptionGroup(string Name, string[] Options, GroupType Type);

// Owns every temporary Penumbra setting Sorcha makes: the studio's preview layers on the GPose actor's collection
// (PreviewKey) and the worn recipe's layers on the player's own collection (WornKey, PenumbraPreview.Wear.cs), and the
// shared look's temporary mod there (PenumbraPreview.Share.cs).
// PenumbraPreview.Library.cs follows mods entering and leaving Penumbra's library.
internal sealed partial class PenumbraPreview
{
    private const int PreviewKey = -0x534F5243;
    // The most layers a stack holds; ApplyLayers gives them priorities int.MaxValue down to int.MaxValue - MaxLayers + 1.
    private const int MaxLayers = 64;
    // How Penumbra's UI names the studio's temporary settings.
    private const string PreviewSource = "Sorcha (studio preview)";
    // The Penumbra API generation Sorcha is built against (Penumbra.Api's breaking version).
    private const int SupportedApiBreaking = 5;
    private const string ApiUnsupported = "Sorcha requires Penumbra API version 5. Update Penumbra and refresh.";
    private static readonly EnumerationOptions ThumbnailSearch = new()
    {
        RecurseSubdirectories = true,
        MaxRecursionDepth = 2,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System,
    };

    private readonly IDalamudPluginInterface pluginInterface;
    private readonly IPluginLog log;
    private readonly ApiVersion apiVersion;
    private readonly GetModListAdapterOld getModList;
    private readonly GetChangedItemAdapterList getChangedItems;
    private readonly GetAvailableModSettings getAvailableModSettings;
    private readonly GetCollectionForObject getCollectionForObject;
    private readonly SetTemporaryModSettingsPlayer setTemporaryModSettings;
    private readonly RemoveAllTemporaryModSettings removeTemporaryModSettings;
    private readonly RemoveTemporaryModSettingsPlayer removeModSettings;
    private readonly RedrawObject redrawObject;
    private readonly GetGameObjectResourcePaths getResourcePaths;
    private readonly GetCollection getCollection;
    private readonly SetTemporaryModSettings setCollectionModSettings;
    private readonly QueryTemporaryModSettings queryCollectionModSettings;
    private Guid? activeCollectionId;
    private int? activeObjectIndex;
    private IReadOnlyList<RecipeLayer> activeLayers = [];
    private IReadOnlyList<ModChoice> mods = [];
    // Mod directory -> folder on disk, for attributing the actor's loaded files to layers. Never logged.
    private IReadOnlyDictionary<string, string> modFolders = new Dictionary<string, string>();
    // Mod directory -> what its meta.json replaces (ReshapedModels), replaced on every refresh with the library it describes.
    private ConcurrentDictionary<string, ModFiles> modFiles = new(StringComparer.OrdinalIgnoreCase);
    // Installs can overlap. Only the latest pass can signal that the library includes its page IDs.
    private Task<bool>? readModFiles;
    // Mod directory -> files on screen, from the last measurement. Any layer change clears it (an old count may
    // describe a different stacking); a native change keeps it until the re-measurement replaces it.
    private IReadOnlyDictionary<string, int>? visibleFiles;
    private int appearanceVersion;
    private int measuredVersion;

    public PenumbraPreview(IDalamudPluginInterface pluginInterface, IDataManager dataManager, IPluginLog log)
    {
        this.pluginInterface = pluginInterface;
        this.log = log;
        this.dataManager = dataManager;
        Companions = new CompanionCatalog(ReadCompanions(dataManager));
        apiVersion = new ApiVersion(pluginInterface);
        getModList = new GetModListAdapterOld(pluginInterface);
        getChangedItems = new GetChangedItemAdapterList(pluginInterface);
        getAvailableModSettings = new GetAvailableModSettings(pluginInterface);
        getCollectionForObject = new GetCollectionForObject(pluginInterface);
        getCurrentModSettings = new GetCurrentModSettings(pluginInterface);
        setTemporaryModSettings = new SetTemporaryModSettingsPlayer(pluginInterface);
        removeTemporaryModSettings = new RemoveAllTemporaryModSettings(pluginInterface);
        removeModSettings = new RemoveTemporaryModSettingsPlayer(pluginInterface);
        redrawObject = new RedrawObject(pluginInterface);
        getResourcePaths = new GetGameObjectResourcePaths(pluginInterface);
        getCollection = new GetCollection(pluginInterface);
        getCollections = new GetCollections(pluginInterface);
        setCollection = new SetCollection(pluginInterface);
        openMainWindow = new OpenMainWindow(pluginInterface);
        setCollectionModSettings = new SetTemporaryModSettings(pluginInterface);
        queryCollectionModSettings = new QueryTemporaryModSettings(pluginInterface);
        installMod = new InstallMod(pluginInterface);
        deleteMod = new DeleteMod(pluginInterface);
        getModPath = new GetModPath(pluginInterface);
        setModPath = new SetModPath(pluginInterface);
        getResourceTrees = new GetGameObjectResourceTrees(pluginInterface);
        resolveGameObjectPath = new ResolveGameObjectPath(pluginInterface);
        convertTextureFile = new ConvertTextureFile(pluginInterface);
        convertTextureData = new ConvertTextureData(pluginInterface);
        createTemporaryCollection = new CreateTemporaryCollection(pluginInterface);
        addTemporaryMod = new AddTemporaryMod(pluginInterface);
        removeTemporaryMod = new RemoveTemporaryMod(pluginInterface);
        getModDirectory = new GetModDirectory(pluginInterface);
        assignTemporaryCollection = new AssignTemporaryCollection(pluginInterface);
        deleteTemporaryCollection = new DeleteTemporaryCollection(pluginInterface);
        getMetaManipulations = new GetMetaManipulations(pluginInterface);
        getCutsceneParent = new GetCutsceneParentIndex(pluginInterface);
        setCutsceneParent = new SetCutsceneParentIndex(pluginInterface);
        modAdded = ModAdded.Subscriber(pluginInterface, OnModAdded);
        modDeleted = ModDeleted.Subscriber(pluginInterface, OnModDeleted);
        modMoved = ModMoved.Subscriber(pluginInterface, OnModMoved);
    }

    // Replaced as a whole array: the render thread reads it while thumbnails resolve in the background.
    public IReadOnlyList<ModChoice> Mods => Volatile.Read(ref mods);

    public bool IsActive => activeCollectionId.HasValue;

    public bool IsReady { get; private set; }

    public string Status { get; private set; } = "Select Refresh to connect to Penumbra.";

    // The studio's stack, top first: the worn look's layers until the studio changes them (PenumbraPreview.Wear.cs), so
    // its rows, Undo, Undo every change and Keep this look all work on the look being edited. Cancel brings the worn layers back.
    public IReadOnlyList<RecipeLayer> ActiveLayers => activeCollectionId.HasValue ? activeLayers : wornLayers;

    public IReadOnlyDictionary<string, int>? VisibleFiles => visibleFiles;
    public IReadOnlyDictionary<string, int>? CompanionFiles { get; private set; }

    // The game paths the actor had loaded at that measurement (PreviewCheck reads which gear models it asks for).
    public IReadOnlySet<string> MeasuredGamePaths { get; private set; } = new HashSet<string>();

    // Changes with every layer change and every invalidation; the window measures once the actor has had time
    // to load the new files (SorchaWindow.AdvanceVisibleFiles).
    public int AppearanceVersion => appearanceVersion;

    public bool NeedsVisibleFiles => ActiveLayers.Count > 0 && measuredVersion != appearanceVersion;

    // Framework-thread cost of the last measurement; the pose test traces it to keep the stack's cost visible.
    public double VisibleFilesMilliseconds { get; private set; }

    // A native (Glamourer) change can load different files under the same layers, so the counts are re-measured.
    public void InvalidateVisibleFiles() => appearanceVersion++;

    // Loaded files on the actor from each of the given layers, in the studio or not, or null if Penumbra cannot say (the
    // recipe test's check that a worn mod taken off in the studio leaves the actor).
    public int[]? FilesOn(IGameObject? target, IReadOnlyList<RecipeLayer> layers)
        => target is null ? null : CountLayerFiles((int)target.ObjectIndex, layers);

    // The game paths of every file loaded on the actor now, empty if Penumbra cannot say (the pose test's choice of a tattoo
    // whose textures this actor shows).
    public IReadOnlySet<string> LoadedGamePaths(IGameObject target)
    {
        try
        {
            if (getResourcePaths.Invoke((ushort)target.ObjectIndex) is [{ } loaded])
                return loaded.Values.SelectMany(paths => paths).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not read loaded files from Penumbra ({ErrorType}).", exception.GetType().Name);
        }
        return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    // Reads which loaded files on the actor come from each active layer's folder. Runs on the framework thread
    // (Penumbra walks the actor's resource tree), only after a change has settled, never per frame.
    public bool MeasureVisibleFiles(IGameObject? target, ushort? companionIndex = null)
    {
        measuredVersion = appearanceVersion;
        CompanionFiles = null;
        var layers = ActiveLayers;
        if (target is null || layers.Count == 0)
            return false;
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        if (ReadLoaded((int)target.ObjectIndex) is not { } loaded)
            return false;
        // A GPose companion owns a separate resource tree. A path shared with the rider counts once.
        if (companionIndex is { } child && ReadLoaded(child) is { } companion)
        {
            var childCounts = CountLayerFiles(companion, layers);
            CompanionFiles = layers.Select((layer, index) => (layer.ModDirectory, Count: childCounts[index]))
                .ToDictionary(entry => entry.ModDirectory, entry => entry.Count, StringComparer.OrdinalIgnoreCase);
            loaded = new Dictionary<string, HashSet<string>>(loaded, loaded.Comparer);
            foreach (var (path, paths) in companion)
                loaded.TryAdd(path, paths);
        }
        var counts = CountLayerFiles(loaded, layers);
        MeasuredGamePaths = loaded.Values.SelectMany(paths => paths).ToHashSet(StringComparer.OrdinalIgnoreCase);
        visibleFiles = layers
            .Select((layer, index) => (layer.ModDirectory, Count: counts[index]))
            .ToDictionary(entry => entry.ModDirectory, entry => entry.Count, StringComparer.OrdinalIgnoreCase);
        VisibleFilesMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        return true;
    }

    // How many of the object's loaded files come from each layer's mod folder, or null if Penumbra cannot say.
    private int[]? CountLayerFiles(int objectIndex, IReadOnlyList<RecipeLayer> layers)
        => ReadLoaded(objectIndex) is { } loaded ? CountLayerFiles(loaded, layers) : null;

    private int[] CountLayerFiles(Dictionary<string, HashSet<string>> loaded, IReadOnlyList<RecipeLayer> layers)
    {
        var folders = Volatile.Read(ref modFolders);
        return AppearancePlan.VisibleFiles(layers.Select(layer => folders.GetValueOrDefault(layer.ModDirectory)).ToArray(), loaded.Keys);
    }

    // The object's loaded files, each with the game paths it serves, or null if Penumbra cannot say.
    private Dictionary<string, HashSet<string>>? ReadLoaded(int objectIndex)
    {
        try
        {
            return getResourcePaths.Invoke((ushort)objectIndex) is [{ } loaded] ? loaded : null;
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not read loaded files from Penumbra ({ErrorType}).", exception.GetType().Name);
            return null;
        }
    }

    public bool Refresh()
    {
        try
        {
            if (!HasSupportedApi())
            {
                Volatile.Write(ref mods, []);
                IsReady = false;
                Status = ApiUnsupported;
                return false;
            }
            using var installed = getModList.Invoke();
            var changedItems = getChangedItems.Invoke().ToDictionary(
                entry => entry.ModDirectory,
                entry => entry.ChangedItems,
                StringComparer.OrdinalIgnoreCase);

            var packages = new Dictionary<string, (string Path, string Image)>(StringComparer.OrdinalIgnoreCase);
            var folders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var refreshed = installed
                .Select(mod =>
                {
                    packages[mod.Identifier] = (mod.ModPath.FullName, mod.Image);
                    folders[mod.Identifier] = mod.ModPath.FullName;
                    return CreateMod(mod.Identifier, mod.Name, changedItems.GetValueOrDefault(mod.Identifier));
                })
                .OrderBy(mod => mod.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            Volatile.Write(ref mods, refreshed);
            Volatile.Write(ref modFolders, folders);
            var files = new ConcurrentDictionary<string, ModFiles>(StringComparer.OrdinalIgnoreCase);
            Volatile.Write(ref modFiles, files);
            ReadPackagesInBackground(refreshed, packages, files);
            var categorized = refreshed.Count(mod => mod.Categories != ModCategory.Other);
            IsReady = true;
            Status = $"Connected to Penumbra. {categorized} of {refreshed.Length} installed mods categorized by affected items.";
            return true;
        }
        catch (Exception exception)
        {
            Volatile.Write(ref mods, []);
            IsReady = false;
            Status = "Penumbra is unavailable. Confirm that it is installed and enabled.";
            log.Warning("Sorcha could not read the Penumbra mod list ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

    // A recipient can still match by package and name if the scan failed. Publishing to every pair requires success.
    public bool ReadingModFiles => readModFiles is { IsCompleted: false };
    public bool ModFilesRead => readModFiles is { IsCompletedSuccessfully: true } read && read.Result;

    private bool HasSupportedApi() => apiVersion.Valid && apiVersion.Invoke().Breaking == SupportedApiBreaking;

    public IReadOnlyList<ModOptionGroup> GetOptions(ModChoice mod)
    {
        try
        {
            var groups = getAvailableModSettings.Invoke(mod.Directory, mod.Name);
            return groups is null
                ? []
                : groups
                .Select(group => new ModOptionGroup(group.Key, group.Value.Item1, group.Value.Item2))
                .OrderBy(group => group.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception exception)
        {
            Status = $"Penumbra could not read options for {mod.Name}. Its defaults remain available.";
            log.Warning("Sorcha could not read a Penumbra mod's options ({ErrorType}).", exception.GetType().Name);
            return [];
        }
    }

    public bool Preview(
        ModChoice mod,
        IReadOnlyDictionary<string, IReadOnlyList<string>> options,
        IGameObject? target)
    {
        var layer = new RecipeLayer(
            mod.Directory,
            mod.Name,
            true,
            options.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray(), StringComparer.Ordinal));
        return ApplyLayers(AppearancePlan.WithLayer(ActiveLayers, layer, Mods, Requirements), target, $"Previewing {mod.Name}.");
    }

    public IReadOnlyList<string> MissingParts(AppearanceRecipe recipe)
    {
        var missing = new List<string>();
        foreach (var layer in recipe.Layers.Where(layer => layer.Enabled))
        {
            var mod = Mods.FirstOrDefault(candidate => candidate.Directory.Equals(layer.ModDirectory, StringComparison.OrdinalIgnoreCase));
            if (mod is null)
            {
                missing.Add($"Missing mod: {layer.ModName}");
                continue;
            }

            var groups = layer.Options.Count == 0 ? [] : GetOptions(mod);
            foreach (var selection in layer.Options)
            {
                var group = groups.FirstOrDefault(candidate => candidate.Name.Equals(selection.Key, StringComparison.Ordinal));
                if (group is null)
                {
                    missing.Add($"{mod.Name}: missing option group {selection.Key}");
                    continue;
                }

                foreach (var option in selection.Value.Where(option => !group.Options.Contains(option, StringComparer.Ordinal)))
                    missing.Add($"{mod.Name}: missing option {selection.Key} / {option}");
            }
        }

        return missing;
    }

    // redraw: false leaves the model as drawn, for a change Penumbra needs no redraw for: a size mod's RSP edits, which
    // the game reads again when Glamourer next changes the actor in place (SorchaWindow.ApplySize). Penumbra updates its
    // collection cache at once on the game thread, so that Glamourer change already sees the new edits.
    public bool ApplyLayers(IReadOnlyList<RecipeLayer> layers, IGameObject? target, string? successStatus = null, bool redraw = true)
    {
        if (layers.Count > MaxLayers)
        {
            Status = $"An appearance supports up to {MaxLayers} mod layers.";
            return false;
        }
        if (target is null)
        {
            Status = "Connect the Brio GPose actor before changing a mod.";
            return false;
        }

        // The one place the stack's order is applied, so every preview, undo and look keeps recolors over their bases.
        var enabled = StudioOrder(layers.Where(layer => layer.Enabled).ToArray());
        // Worn mods the stack took off; with some, even an empty stack is applied, or Cancel would give them back.
        var takenOff = AppearancePlan.TakenOff(enabled, wornLayers);
        if (enabled.Length == 0 && takenOff.Length == 0)
        {
            if (!Cancel(redraw))
                return false;
            Status = successStatus ?? "Saved appearance has no active mod layers.";
            return true;
        }

        var objectIndex = (int)target.ObjectIndex;
        try
        {
            if (!HasSupportedApi())
            {
                Status = ApiUnsupported;
                return false;
            }
            var (valid, _, collection) = getCollectionForObject.Invoke(objectIndex);
            if (!valid || collection.Id == Guid.Empty)
            {
                Status = "Penumbra could not identify the Brio actor's effective collection.";
                return false;
            }

            if (!Cancel(redraw))
                return false;
            activeCollectionId = collection.Id;
            activeObjectIndex = objectIndex;
            for (var index = 0; index < enabled.Length; index++)
            {
                var layer = enabled[index];
                // The empty mod name identifies the mod by directory only; Penumbra's display-name
                // fallback could otherwise pick a different mod.
                var result = setTemporaryModSettings.Invoke(
                    objectIndex,
                    layer.ModDirectory,
                    inherit: false,
                    enabled: true,
                    priority: int.MaxValue - index,
                    layer.Options.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<string>)pair.Value, StringComparer.Ordinal),
                    PreviewSource,
                    PreviewKey,
                    string.Empty);
                if (result is not (PenumbraApiEc.Success or PenumbraApiEc.NothingChanged))
                {
                    var restored = Cancel();
                    Status = restored
                        ? $"Penumbra rejected {layer.ModName}: {result}."
                        : $"Penumbra rejected {layer.ModName}: {result}. Restoration is not confirmed; retry Cancel.";
                    return false;
                }
            }
            // Worn layers sit on the player's collection, which the actor uses (PenumbraPreview.Wear.cs).
            if (wornCollectionId == collection.Id)
                foreach (var layer in takenOff)
                {
                    if (TurnOffWornLayer(objectIndex, layer))
                        continue;
                    var status = Status;
                    Status = Cancel() ? status : $"{status} Restoration is not confirmed; retry Cancel.";
                    return false;
                }

            activeLayers = enabled;
            appearanceVersion++;
            if (redraw)
                TryRedraw(objectIndex);
            Status = successStatus ?? $"{enabled.Length} saved mod layer(s) active.";
            return true;
        }
        catch (Exception exception)
        {
            var restored = Cancel();
            Status = restored
                ? "Penumbra could not activate the saved layers; temporary settings were restored."
                : "Penumbra could not activate the saved layers; restoration is not confirmed. Retry Cancel.";
            log.Warning("Sorcha could not apply Penumbra recipe layers ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

    // Scanning every package folder for its thumbnail, reshaped gear and recolor bases takes hundreds of milliseconds,
    // so it never runs on the game thread. The result replaces the list only if no newer refresh has published one in
    // the meantime.
    private void ReadPackagesInBackground(
        ModChoice[] published,
        IReadOnlyDictionary<string, (string Path, string Image)> packages,
        ConcurrentDictionary<string, ModFiles> files)
    {
        readModFiles = Task.Run(() =>
        {
            try
            {
                foreach (var (directory, package) in packages)
                    files.TryAdd(directory, ReshapedModels.Read(package.Path));
                PublishRequirements(files, packages);
                IReadOnlyList<ModChoice> withThumbnails = published
                    .Select(mod => packages.TryGetValue(mod.Directory, out var package)
                        ? mod with
                        {
                            ThumbnailPath = FindThumbnail(package.Path, package.Image),
                            XmaId = files.TryGetValue(mod.Directory, out var read) ? XmaSearch.ModIdOf(read.Website) : string.Empty,
                            Heliosphere = read is null ? null : HeliosphereLink.Parse(read.Website.Trim()),
                        }
                        : mod)
                    .ToArray();
                return ReferenceEquals(Interlocked.CompareExchange(ref mods, withThumbnails, published), published);
            }
            catch (Exception exception)
            {
                log.Warning("Sorcha could not read mod pages and thumbnails ({ErrorType}).", exception.GetType().Name);
                return false;
            }
        });
    }

    private ModChoice CreateMod(
        string directory,
        string name,
        IReadOnlyDictionary<string, object?>? changedItems)
    {
        var categories = ModCategory.None;
        var affectedItems = changedItems?.Keys.Order(StringComparer.OrdinalIgnoreCase).ToArray() ?? [];

        if (changedItems is not null)
        {
            foreach (var item in changedItems)
                categories |= ModCatalog.Classify(item.Key, item.Value);
        }

        var companions = CompanionTargets(changedItems);
        foreach (var companion in companions)
            categories |= companion.Part;
        categories = ModCatalog.ClassifyMod(name, directory, categories, changedItems?.ContainsKey(ModCatalog.AnimationItem) == true);
        var hairstyles = changedItems?
            .Select(item => ModCatalog.HairstyleValue(item.Key, item.Value))
            .OfType<int>()
            .Distinct()
            .Take(2)
            .ToArray() ?? [];

        return new ModChoice(
            directory,
            string.IsNullOrWhiteSpace(name) ? directory : name,
            categories,
            affectedItems,
            changedItems?.Values.Select(ModCatalog.EquipmentItemId).OfType<uint>().Distinct().Order().ToArray() ?? [],
            companions.Length == 0 && hairstyles.Length == 1 ? hairstyles[0] : null,
            null,
            changedItems?.Values.Select(ModCatalog.EmoteId).OfType<uint>().Distinct().Order().ToArray() ?? [])
        {
            Companions = companions,
        };
    }

    // The mod's folder on disk, from the last refresh.
    public string? FolderOf(string directory) => Volatile.Read(ref modFolders).GetValueOrDefault(directory);

    // The models a mod reshapes. Usually read ahead by the refresh's background pass; a mod selected before that pass
    // reaches it (a tryout previews the moment Penumbra installs it) reads its one meta.json here, a bounded read.
    public IReadOnlyCollection<string> ReshapedBy(ModChoice mod) => FilesOf(mod).Reshaped;

    // The gear material sets a mod replaces materials of (ModFiles.Materials), read like ReshapedBy.
    public IReadOnlyCollection<string> MaterialsOf(ModChoice mod) => FilesOf(mod).Materials;

    // The options Penumbra turns on for each group Sorcha sends no choice for (ModFiles.Defaults), read like ReshapedBy.
    public IReadOnlyDictionary<string, string[]> OptionDefaults(ModChoice mod) => FilesOf(mod).Defaults;

    // The idle pose loops a mod replaces in any option (ModFiles.PoseLoops), read like ReshapedBy.
    public IReadOnlyCollection<string> PoseLoopsOf(ModChoice mod) => FilesOf(mod).PoseLoops;

    // The single-choice groups whose options carry different animations (AnimationLayout.Parts), read like ReshapedBy.
    public IReadOnlyList<AnimationGroup> PartsOf(ModChoice mod) => FilesOf(mod).Layout.Parts;

    // The choices that turn on a mod's first animations when its defaults turn on none (AnimationLayout.FirstAnimations).
    public Dictionary<string, string[]> FirstAnimationsOf(ModChoice mod)
    {
        var files = FilesOf(mod);
        return files.Layout.FirstAnimations(files.Defaults);
    }

    // The choices that turn on a mod's first gear models when its defaults turn on none (ModFiles.FirstModels).
    public IReadOnlyDictionary<string, string[]> FirstModelsOf(ModChoice mod) => FilesOf(mod).FirstModels ?? ModFiles.None.Defaults;

    // The texture game paths a mod replaces when textures are all it replaces (ModFiles.OnlyTextures), read like ReshapedBy.
    public IReadOnlyCollection<string> TexturesOf(ModChoice mod) => FilesOf(mod).OnlyTextures;

    // The gear model game paths a mod replaces in any option (ModFiles.GearModels), read like ReshapedBy.
    public IReadOnlyCollection<string> GearModelsOf(ModChoice mod) => FilesOf(mod).GearModels;

    public bool ChangesGearMaterials(ModChoice mod) => FilesOf(mod).GearMaterials.Length > 0;

    public bool ChangesOnlyTextures(ModChoice mod) => FilesOf(mod).OnlyTextures.Length > 0;

    private ModFiles FilesOf(ModChoice mod) => FilesOf(mod.Directory);

    private ModFiles FilesOf(string directory)
    {
        var files = Volatile.Read(ref modFiles);
        return Volatile.Read(ref modFolders).TryGetValue(directory, out var folder)
            ? files.GetOrAdd(directory, _ => ReshapedModels.Read(folder))
            : ModFiles.None;
    }

    private static string? FindThumbnail(string path, string image)
    {
        try
        {
            var fullPath = Path.GetFullPath(path);
            if (!Directory.Exists(fullPath) || (File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0)
                return null;
            var pathPrefix = Path.TrimEndingDirectorySeparator(fullPath) + Path.DirectorySeparatorChar;

            if (!string.IsNullOrWhiteSpace(image))
            {
                var declaredImage = Path.GetFullPath(Path.Combine(fullPath, image));
                if (IsUsableImage(declaredImage))
                    return declaredImage;
            }

            return Directory.EnumerateFiles(fullPath, "*", ThumbnailSearch)
                .Take(2048)
                .Where(file => ThumbnailRank(file) < 2 && IsUsableImage(file))
                .OrderBy(ThumbnailRank)
                .ThenBy(file => file.Length)
                .FirstOrDefault();

            bool IsUsableImage(string file)
            {
                if (!file.StartsWith(pathPrefix, StringComparison.OrdinalIgnoreCase) || !IsImage(file) || !File.Exists(file))
                    return false;
                if (new FileInfo(file).Length is <= 0 or > 20 * 1024 * 1024)
                    return false;
                for (var current = file; current.StartsWith(pathPrefix, StringComparison.OrdinalIgnoreCase); current = Path.GetDirectoryName(current)!)
                    if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                        return false;
                return true;
            }
        }
        catch (Exception)
        {
            return null;
        }

        static bool IsImage(string file)
            => Path.GetExtension(file).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp";

        static int ThumbnailRank(string file)
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (name.Contains("preview", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("cover", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("thumbnail", StringComparison.OrdinalIgnoreCase))
                return 0;
            return name.Contains("icon", StringComparison.OrdinalIgnoreCase) ? 1 : 2;
        }
    }

#if DEBUG
    public static void SelfCheck()
    {
        CollectionSelfCheck();
        var root = Path.Combine(Path.GetTempPath(), "Sorcha-thumbnail-check-" + Guid.NewGuid().ToString("N"));
        try
        {
            var package = Path.Combine(root, "package");
            var nested = Path.Combine(package, "images");
            Directory.CreateDirectory(nested);
            File.WriteAllText(Path.Combine(root, "outside.png"), "fixture");
            File.WriteAllText(Path.Combine(package, "diffuse.png"), "fixture");
            if (FindThumbnail(package, "../outside.png") is not null)
                throw new InvalidOperationException("Thumbnail discovery accepted an external image or a texture asset.");
            var cover = Path.Combine(nested, "cover.jpg");
            File.WriteAllText(cover, "fixture");
            if (FindThumbnail(package, "") != cover || FindThumbnail(package, "../outside.png") != cover)
                throw new InvalidOperationException("Nested thumbnail discovery failed.");
            var declared = Path.Combine(package, "art.png");
            File.WriteAllText(declared, "fixture");
            if (FindThumbnail(package, "art.png") != declared)
                throw new InvalidOperationException("Declared thumbnail precedence failed.");
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
#endif

    public bool Cancel() => Cancel(redraw: true);

    private bool Cancel(bool redraw)
    {
        if (activeCollectionId is not { } collectionId)
            return true;

        try
        {
            var result = removeTemporaryModSettings.Invoke(collectionId, PreviewKey);
            if (result is not (PenumbraApiEc.Success or PenumbraApiEc.NothingChanged or PenumbraApiEc.CollectionMissing))
            {
                Status = $"Penumbra could not restore the preview: {result}. Retry Cancel before closing.";
                return false;
            }

            var objectIndex = activeObjectIndex;
            activeCollectionId = null;
            activeObjectIndex = null;
            activeLayers = [];
            visibleFiles = null;
            CompanionFiles = null;
            appearanceVersion++;
            RestoreWornLayers(collectionId);
            if (redraw && objectIndex.HasValue)
                TryRedraw(objectIndex.Value);
            Status = "Preview restored. No permanent Penumbra settings were changed.";
            return true;
        }
        catch (Exception exception)
        {
            Status = "Penumbra could not confirm restoration. Retry Cancel before closing.";
            log.Warning("Sorcha could not restore a Penumbra preview ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

    // Emote-test support: rebuilds the actor's model the way every mod preview does.
    public void Redraw(IGameObject target) => TryRedraw((int)target.ObjectIndex);

    private void TryRedraw(int objectIndex)
    {
        try
        {
            redrawObject.Invoke(objectIndex, RedrawType.Redraw);
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha changed preview state but Penumbra redraw failed ({ErrorType}).", exception.GetType().Name);
        }
    }
}
