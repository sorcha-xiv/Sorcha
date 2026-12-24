using System.Text.Json;

namespace Sorcha;

// Pictures (version 2): each tryout's site picture, by mod directory, as a path under the online folder.
internal sealed record TryoutLedgerFile(int Version, string[] Mods, Dictionary<string, string>? Pictures);

// The Penumbra mods Sorcha installed itself by trying an Online mod, by mod directory (online\tryouts.json). It is
// the proof Sorcha requires before deleting a mod (Sorcha deletes only a mod it installed itself); the
// "Sorcha tryouts" folder alone is not, because the player can move any mod there. SorchaWindow keeps it in step
// with Penumbra's library events: a directory renamed in Penumbra keeps its record, and a deleted one loses it, so a
// later mod that reuses the directory name is not taken for Sorcha's. Every error leaves a mod out of the ledger,
// which only makes it impossible to remove from Sorcha, never deletes something Sorcha did not install.
// It also keeps the picture the player saw on the mod's site card, kept by OnlineLibrary under the online folder; the
// Installed tab's card and details show it rather than the part's icon. A tryout recorded before version 2 gets its
// picture the next time its site card is drawn (SetPicture).
// Used on the framework thread only; each change is written at once and atomically.
internal sealed class TryoutLedger
{
    private const int CurrentVersion = 2;
    private const int MaxMods = 10_000;
    private const int MaxDirectoryLength = 256;
    private readonly string path;
    private readonly string onlineFolder;
    private readonly HashSet<string> mods = new(StringComparer.OrdinalIgnoreCase);
    // Mod directory to a picture path relative to onlineFolder.
    private readonly Dictionary<string, string> pictures = new(StringComparer.OrdinalIgnoreCase);

    public TryoutLedger(string configDirectory)
    {
        onlineFolder = Path.GetFullPath(Path.Combine(configDirectory, "online"));
        path = Path.Combine(onlineFolder, "tryouts.json");
        Problem = Load();
    }

    // Empty when the record loaded or did not exist yet; otherwise why it was not read. The ledger then starts empty,
    // and the next change replaces the unreadable file.
    public string Problem { get; private set; }

    public bool Contains(string directory) => mods.Contains(directory);

    // The tryout's site picture as a full path, or null. The file may since have been deleted; the texture then fails
    // to load and the card shows its part's icon, as without one.
    public string? Picture(string directory)
        => pictures.TryGetValue(directory, out var relative) ? Path.Combine(onlineFolder, relative) : null;

    // The site (a ModSource key) and mod id of the page a tryout came from, or null without a site picture: the picture is
    // kept under the site's folder and named after the mod.
    public (string Site, string Id)? Page(string directory)
        => pictures.TryGetValue(directory, out var relative) && relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) is [var site, _, .., var name]
            ? (site, OnlineLibrary.PictureOwner(name)) : null;

    // Each returns false only when a change could not be written. picture, a full path, is kept only under the online
    // folder.
    public bool Add(string directory, string? picture)
    {
        if (!IsValid(directory))
            return true;
        var added = mods.Add(directory);
        var pictured = SetRelative(directory, picture);
        return !added && !pictured || Save();
    }

    // A picture for a tryout recorded without one; true when nothing changed or the change was written.
    public bool SetPicture(string directory, string picture)
        => !mods.Contains(directory) || pictures.ContainsKey(directory) || !SetRelative(directory, picture) || Save();

    public bool Forget(string directory)
    {
        pictures.Remove(directory);
        return !mods.Remove(directory) || Save();
    }

    public bool Rename(string from, string to)
    {
        if (!mods.Remove(from))
            return true;
        pictures.Remove(from, out var picture);
        if (IsValid(to))
        {
            mods.Add(to);
            if (picture is not null)
                pictures[to] = picture;
        }
        return Save();
    }

    // True when the directory's picture changed.
    private bool SetRelative(string directory, string? picture)
    {
        if (picture is null || Relative(picture) is not { } relative || pictures.GetValueOrDefault(directory) == relative)
            return false;
        pictures[directory] = relative;
        return true;
    }

    private string? Relative(string picture)
    {
        try
        {
            var relative = Path.GetRelativePath(onlineFolder, Path.GetFullPath(picture));
            return IsSafeRelative(relative) ? relative : null;
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    // A path inside the online folder: not rooted, no step up, no control characters.
    private static bool IsSafeRelative(string? relative)
        => IsValid(relative) && !Path.IsPathRooted(relative)
            && !relative!.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => part is ".." or "");

    private string Load()
    {
        if (!File.Exists(path))
            return string.Empty;
        try
        {
            var file = RecipeStore.Read<TryoutLedgerFile>(path);
            if (file.Version is not (1 or CurrentVersion) || file.Mods is null || file.Mods.Length > MaxMods || !file.Mods.All(IsValid))
                return "The record of installed tryouts is invalid.";
            mods.UnionWith(file.Mods);
            // A picture is only a nicety: an unsafe one is left out without refusing the record.
            if (file.Pictures is not null)
                foreach (var (directory, picture) in file.Pictures)
                    if (mods.Contains(directory) && IsSafeRelative(picture))
                        pictures[directory] = picture;
            return string.Empty;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or NotSupportedException)
        {
            return $"The record of installed tryouts could not be read ({exception.GetType().Name}).";
        }
    }

    private bool Save()
    {
        if (mods.Count > MaxMods)
            return false;
        try
        {
            RecipeStore.WriteAtomic(path, new TryoutLedgerFile(CurrentVersion, mods.Order(StringComparer.OrdinalIgnoreCase).ToArray(),
                new Dictionary<string, string>(pictures, StringComparer.OrdinalIgnoreCase)));
            Problem = string.Empty;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Problem = $"The record of installed tryouts could not be written ({exception.GetType().Name}).";
            return false;
        }
    }

    private static bool IsValid([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? directory)
        => !string.IsNullOrWhiteSpace(directory) && directory.Length <= MaxDirectoryLength && !directory.Any(char.IsControl);

#if DEBUG
    public static void SelfCheck()
    {
        var root = Path.Combine(Path.GetTempPath(), $"SorchaTryoutLedger-{Guid.NewGuid():N}");
        try
        {
            var ledger = new TryoutLedger(root);
            if (ledger.Problem.Length != 0 || ledger.Contains("Shark Hat"))
                throw new InvalidOperationException("A missing tryout record must load empty without a problem.");
            var picture = Path.GetFullPath(Path.Combine(root, "online", "xma", "images", "7.jpg"));
            if (!ledger.Add("Shark Hat", picture) || !ledger.Add(string.Empty, null) || !ledger.Add("bad\nname", null)
                || !ledger.Add("Outside", Path.Combine(root, "elsewhere.jpg")))
                throw new InvalidOperationException("Adding to the tryout record must write it.");
            var reloaded = new TryoutLedger(root);
            if (!reloaded.Contains("shark hat") || reloaded.Contains(string.Empty) || reloaded.Contains("bad\nname")
                || reloaded.Picture("shark hat") != picture || reloaded.Page("Shark Hat") != ("xma", "7") || reloaded.Page("Outside") is not null || !reloaded.Contains("Outside") || reloaded.Picture("Outside") is not null)
                throw new InvalidOperationException("The tryout record must keep valid directories and their pictures under the online folder across loads, ignoring case.");
            if (!reloaded.SetPicture("Outside", picture) || new TryoutLedger(root).Picture("Outside") != picture
                || !reloaded.SetPicture("Other", picture) || reloaded.Picture("Other") is not null)
                throw new InvalidOperationException("An earlier tryout must take a picture later, and a mod Sorcha did not install none.");
            if (!reloaded.Rename("Other", "Shark Hat 2") || reloaded.Contains("Shark Hat 2"))
                throw new InvalidOperationException("Renaming a mod Sorcha did not install must not add it.");
            if (!reloaded.Rename("Shark Hat", "Shark Hat (1)") || !new TryoutLedger(root).Contains("Shark Hat (1)") || new TryoutLedger(root).Contains("Shark Hat")
                || new TryoutLedger(root).Picture("Shark Hat (1)") != picture)
                throw new InvalidOperationException("A renamed tryout must keep its record and picture under the new directory.");
            if (!reloaded.Forget("Shark Hat (1)") || new TryoutLedger(root).Contains("Shark Hat (1)"))
                throw new InvalidOperationException("A deleted tryout must leave the record.");

            var file = Path.Combine(root, "online", "tryouts.json");
            File.WriteAllText(file, "{\"version\":1,\"mods\":[\"A\"]}");
            if (new TryoutLedger(root) is not { Problem.Length: 0 } older || !older.Contains("A") || older.Picture("A") is not null)
                throw new InvalidOperationException("A version 1 tryout record must load, without pictures.");
            File.WriteAllText(file, "{\"version\":2,\"mods\":[\"A\"],\"pictures\":{\"A\":\"../x.jpg\",\"B\":\"xma/b.jpg\"}}");
            if (new TryoutLedger(root) is not { Problem.Length: 0 } unsafePictures || !unsafePictures.Contains("A") || unsafePictures.Picture("A") is not null || unsafePictures.Picture("B") is not null)
                throw new InvalidOperationException("A tryout picture outside the online folder, or of no recorded mod, must be left out.");
            File.WriteAllText(file, "{\"version\":1,\"mods\":[\"\"]}");
            var invalid = new TryoutLedger(root);
            if (invalid.Problem.Length == 0 || invalid.Contains(string.Empty))
                throw new InvalidOperationException("An invalid tryout record must load empty and report it.");
            File.WriteAllText(Path.Combine(root, "online", "tryouts.json"), "not json");
            if (new TryoutLedger(root).Problem.Length == 0)
                throw new InvalidOperationException("A damaged tryout record must report it.");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
#endif
}
