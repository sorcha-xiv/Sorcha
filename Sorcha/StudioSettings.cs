using Dalamud.Plugin.Services;

namespace Sorcha;

// The studio choices Sorcha remembers across sessions, in studio-settings.json beside the saved looks. Read once at
// load; each change is written in the background, in order, so the draw thread never waits on disk.
internal sealed class StudioSettings
{
    private sealed record Values(string[]? FlippedOutfitParts = null, int AcceptedNotice = 0, bool ShareLooks = false,
        Dictionary<string, string>? MadeFor = null);

    private readonly string path;
    private readonly IPluginLog log;
    private Values values;
    private Task saving = Task.CompletedTask;

    public StudioSettings(string configDirectory, IPluginLog log)
    {
        path = Path.Combine(configDirectory, "studio-settings.json");
        this.log = log;
        values = Load();
    }

    // The parts where the player flipped whether the outfit shows from that part's default (SorchaWindow.BareBody.cs).
    public bool IsOutfitFlipped(string part) => values.FlippedOutfitParts?.Contains(part) == true;

    public void FlipOutfit(string part)
    {
        var parts = values.FlippedOutfitParts ?? [];
        values = values with { FlippedOutfitParts = parts.Contains(part) ? [.. parts.Where(flipped => flipped != part)] : [.. parts, part] };
        Save(values);
    }

    // The version of the use notice the player accepted, 0 for none (SorchaWindow.UseNotice.cs).
    public int AcceptedNotice
    {
        get => values.AcceptedNotice;
        set
        {
            if (value == values.AcceptedNotice)
                return;
            values = values with { AcceptedNotice = value };
            Save(values);
        }
    }

    // Whether the player shares its looks with every sync pair (LookShare); off until the player turns it on.
    public bool ShareLooks
    {
        get => values.ShareLooks;
        set
        {
            if (value == values.ShareLooks)
                return;
            values = values with { ShareLooks = value };
            Save(values);
        }
    }

    // The body mod (a BodyMods label) the player said a mod was made for, by mod directory, else empty
    // (SorchaWindow.BodyFitMadeFor.cs).
    public string MadeFor(string directory)
        => values.MadeFor?.GetValueOrDefault(directory) is { } body && BodyMods.Labels.Contains(body) ? body : string.Empty;

    // body: empty forgets the pick.
    public void SetMadeFor(string directory, string body)
    {
        if ((values.MadeFor?.GetValueOrDefault(directory) ?? string.Empty) == body)
            return;
        // A new dictionary each time: the background write reads the one it was given.
        var picks = new Dictionary<string, string>(values.MadeFor ?? [], StringComparer.Ordinal);
        if (body.Length == 0)
            picks.Remove(directory);
        else
            picks[directory] = body;
        values = values with { MadeFor = picks };
        Save(values);
    }

    // Follows a mod renamed in Penumbra; to: null when it was deleted.
    public void MoveMod(string from, string? to)
    {
        var body = MadeFor(from);
        SetMadeFor(from, string.Empty);
        if (to is not null && body.Length > 0)
            SetMadeFor(to, body);
    }

    private Values Load()
    {
        try
        {
            return File.Exists(path) ? RecipeStore.Read<Values>(path) : new Values();
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not read its studio settings and uses the defaults ({ErrorType}).", exception.GetType().Name);
            return new Values();
        }
    }

    private void Save(Values snapshot)
        => saving = saving.ContinueWith(_ =>
        {
            try
            {
                RecipeStore.WriteAtomic(path, snapshot);
            }
            catch (Exception exception)
            {
                log.Warning("Sorcha could not save its studio settings ({ErrorType}).", exception.GetType().Name);
            }
        }, TaskScheduler.Default);
}
