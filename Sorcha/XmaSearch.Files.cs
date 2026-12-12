using System.Text.Json;

namespace Sorcha;

// What XMA reads found, kept on disk under online\xma (files.json, not-one-click-5.json, pictures.json,
// installed-pictures.json).
internal sealed partial class XmaSearch
{
    // Older builds kept every checked mod in online\xma\listing.json, which OnlineLibrary lists as a local listing;
    // those mods are the resolved files now. Runs at load, before the library first reads its folders.
    private void MigrateListing()
    {
        var listing = Path.Combine(folder, "listing.json");
        try
        {
            if (!File.Exists(listing))
                return;
            if (File.Exists(Path.Combine(folder, FilesName)))
                File.Delete(listing);
            else
                File.Move(listing, Path.Combine(folder, FilesName));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            log.Warning("Sorcha could not move XIV Mod Archive's old listing ({ErrorType}).", exception.GetType().Name);
        }
    }

    // The ids of mods left out for having no one-click file (not-one-click-5.json), for /sorcha test hosts. Reads the disk on
    // first use, so not on the framework thread.
    internal string[] LeftOutIds()
    {
        EnsureLoaded();
        lock (sync)
            return [.. skipped!.Keys];
    }

    private void EnsureLoaded()
    {
        lock (fileSync)
        {
            lock (sync)
            {
                if (resolved is not null)
                    return;
            }
            var mods = new Dictionary<string, OnlineMod>(StringComparer.Ordinal);
            try
            {
                var path = Path.Combine(folder, FilesName);
                if (File.Exists(path))
                    foreach (var mod in OnlineCatalog.Parse(File.ReadAllText(path), out _))
                        mods[mod.Id] = mod;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                // Unreadable: clicks find the files again.
                log.Warning("Sorcha could not read {File} ({ErrorType}); it starts again.", FilesName, exception.GetType().Name);
            }
            var left = new Dictionary<string, long>(StringComparer.Ordinal);
            try
            {
                foreach (var retired in RetiredStateNames)
                    File.Delete(Path.Combine(folder, retired));
                var path = Path.Combine(folder, StateName);
                if (File.Exists(path))
                    left = ReadState(File.ReadAllText(path));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                // Unreadable: clicks find the mods without a one-click file again.
                log.Warning("Sorcha could not read {File} ({ErrorType}); it starts again.", StateName, exception.GetType().Name);
            }
            var seen = new Dictionary<string, PagePicture>(StringComparer.Ordinal);
            try
            {
                var path = Path.Combine(folder, PicturesName);
                if (File.Exists(path))
                    seen = ReadPictures(File.ReadAllText(path));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                // Unreadable: opening the cards again finds them.
                log.Warning("Sorcha could not read {File} ({ErrorType}); it starts again.", PicturesName, exception.GetType().Name);
            }
            var installed = new Dictionary<string, OnlineMod>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var path = Path.Combine(folder, InstalledPicturesName);
                if (File.Exists(path))
                    installed = ReadFoundPictures(File.ReadAllText(path));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                // Unreadable: opening the mods' details finds them again.
                log.Warning("Sorcha could not read {File} ({ErrorType}); it starts again.", InstalledPicturesName, exception.GetType().Name);
            }
            lock (sync)
            {
                resolved = mods;
                skipped = left;
                pagePictures = seen;
                foundPictures = installed;
            }
        }
    }

    // not-one-click-5.json: { id: version time } of mods without a one-click file. Older builds wrapped it as
    // { "Skipped": { ... } }.
    private static Dictionary<string, long> ReadState(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("Skipped", out var wrapped) && wrapped.ValueKind == JsonValueKind.Object)
            root = wrapped;
        var left = new Dictionary<string, long>(StringComparer.Ordinal);
        if (root.ValueKind == JsonValueKind.Object)
            foreach (var entry in root.EnumerateObject())
                if (IsXmaId(entry.Name) && entry.Value.ValueKind == JsonValueKind.Number && entry.Value.TryGetInt64(out var time))
                    left[entry.Name] = time;
        return left;
    }

    // pictures.json as written by Save: { id: { "Time": n, "Picture": url } }. Only plain ids and pictures on XMA's
    // picture server are kept, like a mod page's own (ReadDetails).
    internal static Dictionary<string, PagePicture> ReadPictures(string json)
    {
        using var document = JsonDocument.Parse(json);
        var pictures = new Dictionary<string, PagePicture>(StringComparer.Ordinal);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            return pictures;
        foreach (var entry in document.RootElement.EnumerateObject())
        {
            if (!IsXmaId(entry.Name) || entry.Value.ValueKind != JsonValueKind.Object
                || !entry.Value.TryGetProperty("Picture", out var picture) || picture.ValueKind != JsonValueKind.String
                || picture.GetString() is not { } url || !OnlineCatalog.IsSitePicture(Source, url))
                continue;
            pictures[entry.Name] = new PagePicture(Number(entry.Value, "Time") ?? 0, url);
        }
        return pictures;
    }

    private void Save(string files, string state, string pictures)
    {
        lock (fileSync)
        {
            try
            {
                RecipeStore.WriteAtomicText(Path.Combine(folder, FilesName), files);
                RecipeStore.WriteAtomicText(Path.Combine(folder, StateName), state);
                RecipeStore.WriteAtomicText(Path.Combine(folder, PicturesName), pictures);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                log.Warning("Sorcha could not save what it found on XIV Mod Archive ({ErrorType}).", exception.GetType().Name);
            }
        }
    }
}
