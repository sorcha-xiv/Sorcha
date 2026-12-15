using System.Text;
using System.Text.Json;

namespace Sorcha;

internal sealed record RecipeLayer(
    string ModDirectory,
    string ModName,
    bool Enabled,
    Dictionary<string, string[]> Options);

// What Penumbra served the look's character when it was saved, for the studio's partner (PartnerLook.Saved): redirects
// (game path -> a file on disk, or another game file for a swap) and its collection's meta. The partner cannot wear a
// look's mods through settings (its collection is temporary, PenumbraPreview.Partner.cs), so it wears these files.
// Penumbra serves only what is loaded, so the files of a look's gear and of the body under it are recorded apart, with
// the outfit shown (WithGear) and hidden (WithBody), and joined by PartnerLook.Complete. WithBody is false for looks kept
// before that step and for copies of a character (PartnerLook.ToSaved); WithGear is false only for a look kept with its
// outfit hidden and not shown since, and missing (true) from files kept before it existed, which were all recorded clothed.
internal sealed record LookFiles(Dictionary<string, string> Files, string Meta, bool WithBody = false, bool WithGear = true);

// The share of a partner look's character when it was copied (SharedLook) and the game paths the copy itself held, so a
// later session can plan the share against the library again: the copy's files still win and mods installed since fill
// in the rest (SharedTarget.ForSaved). Untrusted like any received share, so read only through SharedLook.IsSane.
internal sealed record SavedShare(SharedLook Look, string[] CopyPaths);

// Looks saved by older builds may also hold bodyScalePercent, a removed GPose-only Body scale. Reading skips the field,
// so those looks still load. ButtPercent (ButtSize.cs) is missing from older looks, which read as 100; Partner is missing
// from older looks, which cannot dress the partner until saved again. A partner look (PartnerOnly) is a
// copied character saved for the partner (often a friend's): it has no layers and is never worn on the player. Share is
// kept only on a partner look whose character shared its look, and is missing from partner looks saved before.
internal sealed record AppearanceRecipe(
    int SchemaVersion,
    string Id,
    string Name,
    string GlamourerState,
    RecipeLayer[] Layers,
    int ButtPercent = ButtSize.Default,
    LookFiles? Partner = null,
    bool PartnerOnly = false,
    SavedShare? Share = null);

// The recipe worn on the player's real character and the Penumbra collection it was worn through. The collection id
// (not a character name) decides whether a later login is the same character, so it can be worn again.
internal sealed record WornRecipe(string RecipeId, Guid CollectionId);

internal sealed partial class RecipeStore
{
    private const int SchemaVersion = 2;
    private const int MaximumStateLength = 4 * 1024 * 1024;
    private const int MaximumPartnerFiles = 16384;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    private readonly string recipesDirectory;
    private readonly string wornPath;
    // The Saved looks order the player dragged (LookOrder): look ids, outside recipes\ so it is not read as a look.
    private readonly string orderPath;
    // The studio's unsaved look (RecipeStore.Draft.cs), outside recipes\ so it is not read as a look.
    private readonly string draftPath;

    // Older builds also wrote preview-journal.json and active-recipe.json for a recipe activated in the studio. The
    // studio no longer activates recipes (Keep this look wears them), so those files are not read.
    public RecipeStore(string configDirectory)
    {
        recipesDirectory = Path.Combine(configDirectory, "recipes");
        wornPath = Path.Combine(configDirectory, "worn-recipe.json");
        orderPath = Path.Combine(configDirectory, "look-order.json");
        draftPath = Path.Combine(configDirectory, "unsaved-look.json");
        Reload();
    }

    public IReadOnlyList<AppearanceRecipe> Recipes { get; private set; } = [];

    public string Status { get; private set; } = "No saved looks.";

    // The files the last Reload could not read or refused; the window logs the count, since nothing shows it.
    public int Rejected { get; private set; }

    public void Reload()
    {
        if (!Directory.Exists(recipesDirectory))
        {
            Recipes = [];
            Rejected = 0;
            Status = "No saved looks.";
            return;
        }

        var loaded = new List<AppearanceRecipe>();
        var rejected = 0;
        foreach (var path in Directory.EnumerateFiles(recipesDirectory, "*.json", SearchOption.TopDirectoryOnly))
        {
            try
            {
                var recipe = Read<AppearanceRecipe>(path);
                Validate(recipe);
                if (!Path.GetFileNameWithoutExtension(path).Equals(recipe.Id, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Recipe identifier does not match its file name.");
                loaded.Add(recipe);
            }
            catch (Exception)
            {
                rejected++;
            }
        }

        Recipes = LookOrder.Sort(loaded, ReadOrder());
        Rejected = rejected;
        if (rejected > 0)
            Status = $"{Recipes.Count} saved look(s); {rejected} unreadable file(s) ignored.";
        else if (Recipes.Count > 0)
            Status = $"{Recipes.Count} saved look(s).";
        else
            Status = "No saved looks.";
    }

    public AppearanceRecipe Save(string name, string glamourerState, IReadOnlyList<RecipeLayer> layers, int buttPercent, LookFiles? partner)
        => WriteRecipe(new AppearanceRecipe(SchemaVersion, Guid.NewGuid().ToString("N"), CleanName(name), glamourerState, layers.ToArray(), buttPercent, partner));

    private AppearanceRecipe WriteRecipe(AppearanceRecipe recipe)
    {
        Validate(recipe);
        WriteAtomic(RecipePath(recipe.Id), recipe);
        Reload();
        Status = $"Saved {recipe.Name}.";
        return recipe;
    }

    public void Delete(string id)
    {
        DeleteIfExists(RecipePath(id));
        DeleteIfExists(PicturePath(id));
        Reload();
    }

    // The look's picture (LookPicture), beside its file; Reload reads only *.json, so it is never taken for a look.
    public string PicturePath(string id) => Path.Combine(recipesDirectory, id + ".jpg");

    // Keeps the id, so a worn look stays worn under its new name.
    public AppearanceRecipe Rename(string id, string name)
    {
        var path = RecipePath(id);
        var recipe = Read<AppearanceRecipe>(path);
        Validate(recipe);
        if (!recipe.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Recipe identifier does not match its file name.");
        // Looks nobody ordered yet sort by name, so a renamed one would jump: keep the order on screen first.
        var order = ReadOrder();
        if (Recipes.Any(look => !order.Contains(look.Id, StringComparer.OrdinalIgnoreCase)))
            WriteAtomic(orderPath, Recipes.Select(look => look.Id).ToArray());
        var renamed = recipe with { Name = CleanName(name) };
        Validate(renamed);
        WriteAtomic(path, renamed);
        Reload();
        Status = $"Renamed to {renamed.Name}.";
        return renamed;
    }

    // Save to <look> (SorchaWindow.Recipes.cs): the studio's look over a saved one, keeping its id, name and place, so a
    // worn look stays worn. Its picture showed the old look, so it goes; the studio writes a new one when it has a frame.
    public AppearanceRecipe Update(string id, string glamourerState, IReadOnlyList<RecipeLayer> layers, int buttPercent, LookFiles? partner)
    {
        var path = RecipePath(id);
        var recipe = Read<AppearanceRecipe>(path);
        Validate(recipe);
        if (!recipe.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Recipe identifier does not match its file name.");
        var updated = recipe with { SchemaVersion = SchemaVersion, GlamourerState = glamourerState, Layers = layers.ToArray(), ButtPercent = buttPercent, Partner = partner };
        Validate(updated);
        WriteAtomic(path, updated);
        DeleteIfExists(PicturePath(id));
        Reload();
        Status = $"Saved {updated.Name}.";
        return updated;
    }

    // A worn look's partner files with the half recorded later added (PartnerLook.Complete): only the files change, so the
    // look keeps its id, name, place and picture. Reading by id keeps a deleted look deleted.
    public AppearanceRecipe CompleteLookFiles(string id, LookFiles partner)
    {
        var recipe = Read<AppearanceRecipe>(RecipePath(id));
        Validate(recipe);
        if (recipe.Id != id || recipe.PartnerOnly)
            throw new InvalidDataException("The saved look no longer matches the worn look.");
        return WriteRecipe(recipe with { Partner = partner });
    }

    // Remove from Penumbra (SorchaWindow.TryoutRemoval.cs): the deleted mod leaves every look that used it, so none is
    // left degraded by it. Each look keeps its id, name, place and picture. Returns how many looks changed.
    public int RemoveMod(string modDirectory)
    {
        var changed = 0;
        try
        {
            foreach (var recipe in Recipes)
            {
                var layers = recipe.Layers.Where(layer => !layer.ModDirectory.Equals(modDirectory, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (layers.Length == recipe.Layers.Length)
                    continue;
                var updated = recipe with { Layers = layers };
                Validate(updated);
                WriteAtomic(RecipePath(recipe.Id), updated);
                changed++;
            }
        }
        finally
        {
            Reload();
        }
        return changed;
    }

    public void Arrange(IReadOnlyList<string> ids)
    {
        foreach (var id in ids)
            RecipePath(id);
        WriteAtomic(orderPath, ids.ToArray());
        Reload();
        Status = "Saved looks reordered.";
    }

    // An unreadable order file only loses the order: the looks then sort by name.
    private string[] ReadOrder()
    {
        if (!File.Exists(orderPath))
            return [];
        try
        {
            return Read<string[]>(orderPath);
        }
        catch (Exception)
        {
            return [];
        }
    }

    public void SetWorn(WornRecipe worn)
    {
        ValidateWorn(worn);
        WriteAtomic(wornPath, worn);
    }

    public WornRecipe? ReadWorn()
    {
        if (!File.Exists(wornPath))
            return null;
        var worn = Read<WornRecipe>(wornPath);
        ValidateWorn(worn);
        return worn;
    }

    public void ClearWorn() => DeleteIfExists(wornPath);

    private static void ValidateWorn(WornRecipe worn)
    {
        if (!Guid.TryParseExact(worn.RecipeId, "N", out _) || worn.CollectionId == Guid.Empty)
            throw new InvalidDataException("The worn recipe record is incomplete or invalid.");
    }

    // The config directory may not exist yet, where File.Delete would throw.
    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path))
            File.Delete(path);
    }

    private string RecipePath(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _))
            throw new InvalidDataException("Recipe identifiers must be compact GUIDs.");
        return Path.Combine(recipesDirectory, $"{id}.json");
    }

    // The name a look is saved under; the Saved looks page shows a rename with it before the write lands.
    internal const int MaxNameLength = 80;

    internal static string CleanName(string name)
    {
        var cleaned = string.Join(" ", name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (string.IsNullOrWhiteSpace(cleaned))
            cleaned = $"Look {DateTime.Now:yyyy-MM-dd HHmm}";
        return cleaned.Length <= MaxNameLength ? cleaned : cleaned[..MaxNameLength];
    }

    private static void Validate(AppearanceRecipe recipe)
    {
        if (recipe.SchemaVersion is not (1 or SchemaVersion))
            throw new InvalidDataException($"Unsupported recipe schema {recipe.SchemaVersion}.");
        if (!Guid.TryParseExact(recipe.Id, "N", out _))
            throw new InvalidDataException("Recipe identifiers must be compact GUIDs.");
        if (string.IsNullOrWhiteSpace(recipe.Name) || recipe.Name.Length > 80)
            throw new InvalidDataException("Recipe names must contain 1 to 80 characters.");
        if (string.IsNullOrWhiteSpace(recipe.GlamourerState) || recipe.GlamourerState.Length > MaximumStateLength)
            throw new InvalidDataException("The Glamourer state is empty or too large.");
        if (recipe.Layers.Length > 64)
            throw new InvalidDataException("Recipes may contain at most 64 mod layers.");
        if (!ButtSize.IsValid(recipe.ButtPercent))
            throw new InvalidDataException("The butt size is out of range.");
        if (recipe.Partner is { } partner && (partner.Files.Count > MaximumPartnerFiles || partner.Meta.Length > MaximumStateLength
            || partner.Files.Any(file => file.Key.Length is 0 or > 1024 || file.Value.Length is 0 or > 1024)))
            throw new InvalidDataException("The look's partner files are invalid.");
        if (recipe.PartnerOnly && (recipe.Partner is null || recipe.Layers.Length > 0))
            throw new InvalidDataException("A partner look must hold its files and no mod layers.");
        if (recipe.Share is { } share && (!recipe.PartnerOnly || share.Look is not { } look || !SharedLook.IsSane(look)
            || share.CopyPaths is not { Length: <= MaximumPartnerFiles } || share.CopyPaths.Any(path => path is not { Length: > 0 and <= 1024 })))
            throw new InvalidDataException("The partner look's share is invalid.");

        foreach (var layer in recipe.Layers)
        {
            if (string.IsNullOrWhiteSpace(layer.ModDirectory) || layer.ModDirectory.Length > 256 || layer.ModName.Length > 256)
                throw new InvalidDataException("A recipe layer has invalid mod metadata.");
            if (layer.Options.Count > 128 || layer.Options.Any(group => group.Key.Length > 256 || group.Value.Length > 128 || group.Value.Any(option => option.Length > 256)))
                throw new InvalidDataException("A recipe layer has too many or invalid options.");
        }
    }

    // Shared with TryoutLedger and XmaSearch: Sorcha's bounded JSON read and atomic writes for its own data files.
    internal static T Read<T>(string path)
    {
        // JSON may escape every state character as \uXXXX (6 bytes); leave room for that plus the other fields.
        var info = new FileInfo(path);
        if (info.Length > MaximumStateLength * 7L)
            throw new InvalidDataException("Sorcha data file is too large.");
        return JsonSerializer.Deserialize<T>(File.ReadAllText(path), JsonOptions)
            ?? throw new InvalidDataException("Sorcha data file is empty.");
    }

    internal static void WriteAtomic<T>(string path, T value)
        => WriteAtomic(path, stream => JsonSerializer.Serialize(stream, value, JsonOptions));

    // Text already serialized by its owner (XmaSearch's state files), UTF-8 without a byte order mark.
    internal static void WriteAtomicText(string path, string text)
        => WriteAtomic(path, stream => stream.Write(Encoding.UTF8.GetBytes(text)));

    // Bytes already built by their owner (LookShare's carrier).
    internal static void WriteAtomicBytes(string path, byte[] bytes)
        => WriteAtomic(path, stream => stream.Write(bytes));

    // The one atomic write: a temporary file next to the target, flushed to disk, then renamed over it.
    private static void WriteAtomic(string path, Action<Stream> write)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporaryPath = path + ".tmp";
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                write(stream);
                // Reach the disk before the rename so a crash cannot leave an empty or partial record.
                stream.Flush(true);
            }
            File.Move(temporaryPath, path, true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

#if DEBUG
    public static void SelfCheck()
    {
        var temporaryRoot = Path.Combine(Path.GetTempPath(), $"SorchaRecipeStore-{Guid.NewGuid():N}");
        try
        {
            var store = new RecipeStore(temporaryRoot);
            var layer = new RecipeLayer("fixture", "Fixture", true, new Dictionary<string, string[]> { ["Color"] = ["Red"] });
            var files = new LookFiles(new Dictionary<string, string> { ["chara/fixture.mdl"] = Path.Combine(temporaryRoot, "fixture.mdl") }, "meta", WithBody: true);
            var recipe = store.Save(" Test   Recipe ", "{\"Customize\":{}}", [layer], 140, files);
            if (!store.Save("  ", "{}", [], ButtSize.Default, null).Name.StartsWith("Look ", StringComparison.Ordinal))
                throw new InvalidOperationException("An unnamed look was not given a dated name.");

            var reloaded = new RecipeStore(temporaryRoot);
            if (reloaded.Recipes.SingleOrDefault(candidate => candidate.Id == recipe.Id) is not { Name: "Test Recipe", SchemaVersion: SchemaVersion, ButtPercent: 140, PartnerOnly: false, Partner: { Meta: "meta", WithBody: true } } roundTrip
                || roundTrip.Layers.Single().Options["Color"].Single() != "Red"
                || roundTrip.Partner.Files["chara/fixture.mdl"] != files.Files["chara/fixture.mdl"]
                || Directory.EnumerateFiles(temporaryRoot, "*.tmp", SearchOption.AllDirectories).Any())
                throw new InvalidOperationException("Recipe persistence self-check failed.");

            // Schema 1 looks, and looks saved with the removed Body scale, still load; looks without a butt size read 100.
            var legacy = JsonSerializer.Deserialize<AppearanceRecipe>(
                "{\"schemaVersion\":1,\"id\":\"" + recipe.Id + "\",\"name\":\"Legacy\",\"glamourerState\":\"{}\",\"layers\":[]}", JsonOptions)!;
            Validate(legacy);
            if (legacy.ButtPercent != ButtSize.Default || legacy.Partner is not null || legacy.PartnerOnly)
                throw new InvalidOperationException("A look saved before butt size must read as 100, without partner files.");
            if (JsonSerializer.Deserialize<LookFiles>("{\"files\":{},\"meta\":\"\"}", JsonOptions) is not { WithBody: false, WithGear: true }
                || JsonSerializer.Deserialize<LookFiles>(JsonSerializer.Serialize(files with { WithGear = false }, JsonOptions), JsonOptions) is not { WithGear: false })
                throw new InvalidOperationException("Partner files kept before the body step must read as clothed without the body, and a bare record must stay bare.");

            reloaded.CheckPartnerLooks(temporaryRoot, recipe.Id, files);
            CheckDraft(temporaryRoot);
            Validate(JsonSerializer.Deserialize<AppearanceRecipe>(
                "{\"schemaVersion\":2,\"id\":\"" + recipe.Id + "\",\"name\":\"Scaled\",\"glamourerState\":\"{}\",\"layers\":[],\"bodyScalePercent\":139}", JsonOptions)!);

            // A recipe file whose name does not match its identifier is ignored, not loaded.
            var count = reloaded.Recipes.Count;
            File.Copy(reloaded.RecipePath(recipe.Id), reloaded.RecipePath(Guid.NewGuid().ToString("N")));
            reloaded.Reload();
            if (reloaded.Recipes.Count != count)
                throw new InvalidOperationException("A recipe with a mismatched file name was loaded.");

            var collection = Guid.NewGuid();
            reloaded.SetWorn(new WornRecipe(recipe.Id, collection));
            if (new RecipeStore(temporaryRoot).ReadWorn() != new WornRecipe(recipe.Id, collection))
                throw new InvalidOperationException("The worn recipe record did not round-trip.");
            File.WriteAllText(Path.Combine(temporaryRoot, "worn-recipe.json"), "{\"recipeId\":\"" + recipe.Id + "\"}");
            try
            {
                reloaded.ReadWorn();
                throw new InvalidOperationException("A worn record without a collection was accepted.");
            }
            catch (InvalidDataException)
            {
            }
            reloaded.ClearWorn();
            reloaded.ClearWorn();

            // A rename keeps the look's id, content and place (by name it would move first), a dragged order survives a
            // reload, and a look saved after it comes first.
            var before = reloaded.Recipes.Select(look => look.Id).ToArray();
            var renamed = reloaded.Rename(recipe.Id, "  Aa   Renamed ");
            if (renamed is not { Name: "Aa Renamed" } || renamed.Id != recipe.Id
                || renamed.Layers.Single().ModDirectory != "fixture"
                || !reloaded.Recipes.Select(look => look.Id).SequenceEqual(before))
                throw new InvalidOperationException("Renaming a look changed more than its name.");
            var reversed = Enumerable.Reverse(before).ToArray();
            reloaded.Arrange(reversed);
            var newest = reloaded.Save("Zz Newest", "{}", [], ButtSize.Default, null);
            if (!new RecipeStore(temporaryRoot).Recipes.Select(look => look.Id).SequenceEqual(reversed.Prepend(newest.Id)))
                throw new InvalidOperationException("The Saved looks order was not kept.");

            // Saving over a look keeps its id, name and place, replaces its content and drops its old picture.
            var order = reloaded.Recipes.Select(look => look.Id).ToArray();
            File.WriteAllBytes(reloaded.PicturePath(recipe.Id), [1]);
            var edited = reloaded.Update(recipe.Id, "{\"Customize\":{\"Edited\":1}}", [layer with { Options = [] }, new("second", "Second", true, [])], 60, null);
            if (edited is not { Name: "Aa Renamed", ButtPercent: 60, Partner: null } || edited.Id != recipe.Id || edited.Layers.Length != 2 || edited.Layers[0].Options.Count != 0
                || !edited.GlamourerState.Contains("Edited", StringComparison.Ordinal) || File.Exists(reloaded.PicturePath(recipe.Id))
                || !new RecipeStore(temporaryRoot).Recipes.Select(look => look.Id).SequenceEqual(order))
                throw new InvalidOperationException("Saving over a look changed its identity or kept its old content.");

            // Completing a look's partner files changes only them: its name, picture and place stay.
            File.WriteAllBytes(reloaded.PicturePath(recipe.Id), [1]);
            if (reloaded.CompleteLookFiles(recipe.Id, files) is not { Name: "Aa Renamed", ButtPercent: 60, Partner.WithBody: true } completed
                || !completed.GlamourerState.Contains("Edited", StringComparison.Ordinal) || !File.Exists(reloaded.PicturePath(recipe.Id))
                || !new RecipeStore(temporaryRoot).Recipes.Select(look => look.Id).SequenceEqual(order))
                throw new InvalidOperationException("Completing a look's partner files changed more than its files.");

            // Removing a mod takes it out of every look that used it and leaves the rest of each look and its picture.
            File.WriteAllBytes(reloaded.PicturePath(recipe.Id), [1]);
            var untouched = reloaded.Save("Untouched", "{}", [new("second", "Second", true, [])], ButtSize.Default, null);
            if (reloaded.RemoveMod("FIXTURE") != 1
                || new RecipeStore(temporaryRoot).Recipes.SingleOrDefault(look => look.Id == recipe.Id) is not { Name: "Aa Renamed", ButtPercent: 60 } stripped
                || stripped.Layers.Single().ModDirectory != "second" || !File.Exists(reloaded.PicturePath(recipe.Id))
                || reloaded.Recipes.Single(look => look.Id == untouched.Id).Layers.Length != 1
                || !reloaded.Recipes.Where(look => look.Id != untouched.Id).Select(look => look.Id).SequenceEqual(order))
                throw new InvalidOperationException("Removing a mod from the saved looks changed more than its layers.");
            reloaded.Delete(untouched.Id);

            reloaded.Delete(recipe.Id);
            reloaded.Delete(recipe.Id);
            if (reloaded.Recipes.Any(candidate => candidate.Id == recipe.Id) || reloaded.ReadWorn() is not null)
                throw new InvalidOperationException("Recipe cleanup self-check failed.");
        }
        finally
        {
            if (Directory.Exists(temporaryRoot))
                Directory.Delete(temporaryRoot, true);
        }
    }
#endif
}
