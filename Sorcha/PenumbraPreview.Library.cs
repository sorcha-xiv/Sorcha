using System.Collections.Concurrent;
using Penumbra.Api.Enums;
using Penumbra.Api.IpcSubscribers;

namespace Sorcha;

// Penumbra's mod library changing while Sorcha runs: a mod installed, deleted or renamed through Penumbra's importer,
// its folder watcher or another plugin. Penumbra raises these events from whichever code finished the work, so they
// are only recorded here; SorchaWindow.AdvanceArrivals reads them on the framework thread. A mod turned on or off, or given
// other options or another priority, only counts up SettingsVersion.
internal sealed partial class PenumbraPreview : IDisposable
{
    private readonly ConcurrentQueue<string> arrivedDirectories = new();
    // Directories deleted (To null) or renamed, for SorchaWindow's TryoutLedger; read whether or not the studio is open.
    private readonly ConcurrentQueue<(string From, string? To)> movedDirectories = new();
    private readonly InstallMod installMod;
    private readonly DeleteMod deleteMod;
    private readonly GetModPath getModPath;
    private readonly SetModPath setModPath;
    // Penumbra's event subscriptions; disposing one unsubscribes it.
    private readonly IDisposable modAdded;
    private readonly IDisposable modDeleted;
    private readonly IDisposable modMoved;
    private readonly IDisposable modSettingChanged;
    private readonly IDisposable penumbraStarted;
    private int libraryChanged;
    private int settingsVersion;
    private int penumbraStarts;

    // Counts Penumbra's starts since Sorcha loaded. A Penumbra that restarts while the game runs (an update) has dropped
    // every temporary mod and setting: the worn mods come back through KeepWornSettings, the shared look through LookShare.
    public int PenumbraStarts => Volatile.Read(ref penumbraStarts);

    // Changes with every mod setting changed in any collection, by the player in Penumbra or by a plugin.
    public int SettingsVersion => Volatile.Read(ref settingsVersion);

    // True when the library changed since the last call; arrived holds the directories of the mods added since
    // then, oldest first. Costs one flag read when nothing changed.
    public bool TakeLibraryChanges(out IReadOnlyList<string> arrived)
    {
        if (Interlocked.Exchange(ref libraryChanged, 0) == 0)
        {
            arrived = [];
            return false;
        }

        var directories = new List<string>();
        while (arrivedDirectories.TryDequeue(out var directory))
            directories.Add(directory);
        arrived = directories;
        return true;
    }

    // One mod directory deleted (to is null) or renamed in Penumbra since the last call, oldest first.
    public bool TakeMovedDirectory(out string from, out string? to)
    {
        if (movedDirectories.TryDequeue(out var moved))
        {
            (from, to) = moved;
            return true;
        }
        (from, to) = (string.Empty, null);
        return false;
    }

    // Hands a package file (.pmp, .ttmp2, .zip, .7z, .rar) to Penumbra's own importer, which unpacks it into the library.
    // True only means Penumbra queued it: the mod then arrives through TakeLibraryChanges, a rejected package
    // arrives nowhere, and Penumbra reports neither over IPC, so callers need a time limit. Penumbra works through
    // its queue from its own UI drawing (ImportPopup.PreOpenCheck in 1.7.2.1).
    public bool InstallPackage(string path)
        => Guarded(() => installMod.Invoke(path) == PenumbraApiEc.Success, false, "hand a package to Penumbra");

    // Deletes a mod and its files from Penumbra's library. Only for a mod Sorcha installed itself: the caller
    // must hold the catalog entry of that exact mod. True only means Penumbra accepted the request.
    public bool RemoveFromLibrary(ModChoice mod)
        => Guarded(() => deleteMod.Invoke(mod.Directory, mod.Name) == PenumbraApiEc.Success, false, "delete a mod from Penumbra");

    // The mod's place in Penumbra's mod list, such as "Sorcha tryouts/Shark Hat", or null if Penumbra cannot say.
    public string? LibraryPath(ModChoice mod)
        => Guarded(() =>
        {
            var (result, path, _, _) = getModPath.Invoke(mod.Directory, mod.Name);
            return result == PenumbraApiEc.Success ? path : null;
        }, null, "read a mod's place in Penumbra");

    // Moves the mod in Penumbra's mod list (its folder tree, not its files on disk). The last path segment is the
    // name Penumbra shows, so a '/' in the mod name would create a folder and is replaced.
    public bool MoveInLibrary(ModChoice mod, string folder)
    {
        var name = mod.Name.Replace('/', '-').Trim();
        return Guarded(() => setModPath.Invoke(mod.Directory, folder.Length == 0 ? name : $"{folder}/{name}", mod.Name) == PenumbraApiEc.Success,
            false, "move a mod in Penumbra's list");
    }

    // One library call: Penumbra's answer, or failed when its IPC throws (logged by type only; the message may hold a
    // mod's path).
    private T Guarded<T>(Func<T> call, T failed, string action)
    {
        try
        {
            return call();
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not {Action} ({ErrorType}).", action, exception.GetType().Name);
            return failed;
        }
    }

    public void Dispose()
    {
        modAdded.Dispose();
        modDeleted.Dispose();
        modMoved.Dispose();
        modSettingChanged.Dispose();
        penumbraStarted.Dispose();
    }

    private void OnModSettingChanged(ModSettingChange change, Guid collection, string directory, bool inherited)
        => Interlocked.Increment(ref settingsVersion);

    private void OnModAdded(string directory)
    {
        arrivedDirectories.Enqueue(directory);
        Volatile.Write(ref libraryChanged, 1);
    }

    private void OnModDeleted(string directory)
    {
        movedDirectories.Enqueue((directory, null));
        Volatile.Write(ref libraryChanged, 1);
    }

    private void OnModMoved(string from, string to)
    {
        movedDirectories.Enqueue((from, to));
        Volatile.Write(ref libraryChanged, 1);
    }
}
