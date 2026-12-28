using System.Security.Cryptography;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;

namespace Sorcha;

// Sharing the player's looks with every sync pair (SharedLook): one global choice, off until the player turns it on
// (StudioSettings.ShareLooks). On, Sorcha writes the carrier, named by its content, in its hidden folder of Penumbra's
// mod directory (PenumbraPreview.ShareFolder; a sync plugin sends no file from elsewhere), and puts it on the player's
// own collection (PenumbraPreview.PublishShare), which redraws the character so the game loads it and a sync plugin
// that remembers replaced bind-point files sends it to every pair. That is done again at each login (temporary mods end
// with the game), after Sorcha reloads or Penumbra restarts (they end with Penumbra too), and after each wear or
// take-off, so the share follows the worn look; an unchanged carrier is not put on again. Never while the studio is open, whose GPose actor a redraw would disturb. Off
// takes it off the collection; pairs that already received it keep their copy. ReadFrom reads what another character
// shares.
internal sealed class LookShare
{
    private const int PlayerObjectIndex = 0;
    private const string NotShared = "Your looks are not shared.";
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(5);

    private readonly IObjectTable objectTable;
    private readonly IDataManager dataManager;
    private readonly PenumbraPreview preview;
    private readonly StudioSettings settings;
    private readonly IPluginLog log;
    // The carrier folder, from Penumbra's mod directory at the last publish; null before the first.
    private string? folder;
    // The worn-look change count (RecipeWear.NativeChanges) the share last went out for; null until it went out this login.
    private int? publishedFor;
    // The Penumbra start (PenumbraPreview.PenumbraStarts) the share last went out on.
    private int publishedStart;
    private DateTime nextAttempt;

    public LookShare(IObjectTable objectTable, IDataManager dataManager, PenumbraPreview preview, StudioSettings settings, IPluginLog log)
    {
        this.objectTable = objectTable;
        this.dataManager = dataManager;
        this.preview = preview;
        this.settings = settings;
        this.log = log;
    }

    public bool Enabled => settings.ShareLooks;

    public string Status { get; private set; } = NotShared;

    // The carrier on the player's collection now, and how many mods it lists; null and 0 when nothing is shared.
    public string? PublishedCarrier { get; private set; }

    public int SharedModCount { get; private set; }

    public void SetEnabled(bool enabled)
    {
        settings.ShareLooks = enabled;
        if (enabled)
            Republish();
        else
            Withdraw();
    }

    // Puts the share on again at the next Update even when it did not change (the share test watches that load).
    public void Republish()
    {
        publishedFor = null;
        PublishedCarrier = null;
        nextAttempt = default;
    }

    // Called every frame with the worn-look change count and whether the studio is open.
    public void Update(int wornChanges, bool studioOpen)
    {
        if (objectTable.LocalPlayer is null)
        {
            publishedFor = null;
            PublishedCarrier = null;
            return;
        }
        if (publishedStart != preview.PenumbraStarts)
        {
            publishedStart = preview.PenumbraStarts;
            Republish();
        }
        if (!settings.ShareLooks || studioOpen || publishedFor == wornChanges || DateTime.UtcNow < nextAttempt)
            return;
        nextAttempt = DateTime.UtcNow + RetryInterval;
        if (SlowStep.Measure(log, "share.publish", Publish))
            publishedFor = wornChanges;
    }

    // What a character on screen shares, read from the file a sync plugin serves it; null when it shares nothing readable.
    public SharedLook? ReadFrom(IGameObject character)
        => BrioPreview.RaceSexId(character) is { } race && preview.DiskFileServed(character.ObjectIndex, SharedLook.EidPath(race)) is { } file
            ? ReadCarrier(file)
            : null;

    private bool Publish()
    {
        if (!preview.IsReady && !preview.Refresh())
            return Fail(preview.Status);
        // A share goes to every pair and stays until the worn look changes, so it waits for the mods' pages rather
        // than going out without them while the refresh after a login or reload still reads them. A wait, not a failure.
        if (!preview.ModFilesRead)
        {
            Status = "Sorcha is still reading your mods.";
            return false;
        }
        if (objectTable.LocalPlayer is not { } player || BrioPreview.RaceSexId(player) is not { } race)
            return Fail("Your character is not drawn yet.");
        if (preview.PlayerCollection() is not { } collection)
            return Fail(preview.Status);
        if (preview.ShareFolder() is not { } shareFolder)
            return Fail("Penumbra has no mod directory to keep your shared look in.");
        folder = shareFolder;
        var gamePath = SharedLook.EidPath(race);
        if (preview.DiskFileServed(PlayerObjectIndex, gamePath) is { } served && !IsCarrier(served))
            return Fail("Another mod replaces your character's skeleton bind points, so your looks cannot be shared.");
        var mods = SharedLook.Sendable(preview.EnabledMods(collection));
        if (dataManager.GetFile(gamePath)?.Data is not { } eid || new SharedLook(SharedLook.CurrentVersion, mods).PackInto(eid) is not { } carrier)
            return Fail("This game version's skeleton bind-point file is not the layout Sorcha knows, so your looks are not shared.");
        var path = Path.Combine(shareFolder, $"{Convert.ToHexString(SHA256.HashData(carrier))[..16].ToLowerInvariant()}.eid");
        if (path == PublishedCarrier)
            return true;
        try
        {
            Directory.CreateDirectory(shareFolder).Attributes |= FileAttributes.Hidden;
            if (!File.Exists(path))
                RecipeStore.WriteAtomicBytes(path, carrier);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            log.Warning("Sorcha could not write its shared look ({ErrorType}).", exception.GetType().Name);
            return Fail("Sorcha could not write your shared look.");
        }
        if (!preview.PublishShare(collection, gamePath, path))
            return Fail(preview.Status);
        PublishedCarrier = path;
        SharedModCount = mods.Length;
        DeleteCarriers(except: path);
        Status = $"Your look is shared with your sync pairs ({mods.Length} mods).";
        return true;
    }

    private void Withdraw()
    {
        publishedFor = null;
        PublishedCarrier = null;
        SharedModCount = 0;
        folder ??= preview.ShareFolder();
        if (objectTable.LocalPlayer is null || preview.PlayerCollection() is not { } collection)
        {
            Status = NotShared;
            return;
        }
        if (!preview.WithdrawShare(collection))
        {
            Status = "Penumbra could not stop sharing your look. Turn sharing off again.";
            return;
        }
        DeleteCarriers(except: null);
        Status = NotShared;
    }

    // Known by its content rather than its folder, so a carrier put on by an earlier Sorcha (before a reload or an update
    // that moved the folder) is replaced rather than taken for another mod.
    private static bool IsCarrier(string file)
        => ReadCarrier(file) is not null;

    private static SharedLook? ReadCarrier(string file)
    {
        try
        {
            var info = new FileInfo(file);
            return info.Exists && info.Length <= SharedLook.MaxCarrierBytes ? SharedLook.ReadFrom(File.ReadAllBytes(file)) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void DeleteCarriers(string? except)
    {
        try
        {
            if (folder is null || !Directory.Exists(folder))
                return;
            foreach (var file in Directory.EnumerateFiles(folder, "*.eid"))
                if (!string.Equals(file, except, StringComparison.OrdinalIgnoreCase))
                    File.Delete(file);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            log.Warning("Sorcha could not delete an old shared look ({ErrorType}).", exception.GetType().Name);
        }
    }

    // A failure is logged once until the status changes, since Update retries every RetryInterval.
    private bool Fail(string status)
    {
        if (status != Status)
            log.Warning("Sorcha could not share the player's look: {Status}", status);
        Status = status;
        return false;
    }
}
