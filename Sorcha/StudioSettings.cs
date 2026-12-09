using Dalamud.Plugin.Services;

namespace Sorcha;

// The studio choices Sorcha remembers across sessions, in studio-settings.json beside the saved looks. Read once at
// load; each change is written in the background, in order, so the draw thread never waits on disk.
internal sealed class StudioSettings
{
    private sealed record Values(bool ShowOutfitOnBareParts = false, int AcceptedNotice = 0);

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

    // The player asked to see their outfit on the parts that show the body bare (SorchaWindow.BareBody.cs).
    public bool ShowOutfitOnBareParts
    {
        get => values.ShowOutfitOnBareParts;
        set
        {
            if (value == values.ShowOutfitOnBareParts)
                return;
            values = values with { ShowOutfitOnBareParts = value };
            Save(values);
        }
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
