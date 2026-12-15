using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace Sorcha;

// Proteus's body refit IPC (Proteus.Refit.*, described in docs/refit-ipc.md of the sorcha-xiv/proteus fork): a body
// mod's sizes, a refit of one garment onto one size started as a job, the job's refitted model collected once, and a
// job cancelled. Sorcha only calls a running Proteus and contains none of its code; what Proteus makes is covered by the
// Proteus Licence's content rules. Sorcha needs API 1.2: a preview starts its fit on its own, so moving to another card
// must cancel it (Cancel), and 1.2 also takes a top's legs (BodyFit.Request, from 1.1). A request also carries the size
// the mod names (sourceHint), which 1.3 uses to settle a size it cannot read and 1.2 ignores. An older Proteus, or one
// without these labels, offers no refit, and Check says which so the card can send the player to the installer: the
// fork ships as Proteus (Sorcha build) in Sorcha's own plugin repository. ListSizes reads files and Start checks them,
// so both are called off the framework thread (SorchaWindow.BodyFit.cs); Result and Cancel are lookups.
internal sealed class ProteusRefit
{
    private const int ApiMajor = 1;
    private const int ApiMinor = 2;
    // How often the status is read again: the card asks every frame, and an IPC tuple allocates.
    private const ulong CheckFrames = 60;
    private const string InternalName = "Proteus";

    // Whether Sorcha can refit, else what stands in the way: Proteus is not installed, installed but not running, a build
    // without the refit labels (the official Proteus, or one whose API Sorcha does not call), or a refit older than ApiMinor.
    internal enum Status
    {
        Ready,
        Missing,
        Stopped,
        NoRefit,
        Old,
    }

    internal const string Done = "done";
    private const string Failed = "failed";

    private readonly ICallGateSubscriber<(int, int)> apiVersion;
    private readonly ICallGateSubscriber<string, string, string, List<(string Rel, string Group, string Section, string Name)>> listSizes;
    private readonly ICallGateSubscriber<string, (int Job, string Message)> start;
    private readonly ICallGateSubscriber<int, (string State, string Message, byte[]? Model)> result;
    private readonly ICallGateSubscriber<int, bool> cancel;
    private readonly IDalamudPluginInterface pluginInterface;
    private readonly IPluginLog log;
    private ulong checkedFrame;
    private Status status;
    private bool everChecked;

    public ProteusRefit(IDalamudPluginInterface pluginInterface, IPluginLog log)
    {
        this.pluginInterface = pluginInterface;
        this.log = log;
        apiVersion = pluginInterface.GetIpcSubscriber<(int, int)>("Proteus.Refit.ApiVersion");
        listSizes = pluginInterface.GetIpcSubscriber<string, string, string, List<(string Rel, string Group, string Section, string Name)>>("Proteus.Refit.ListSizes");
        start = pluginInterface.GetIpcSubscriber<string, (int Job, string Message)>("Proteus.Refit.Start");
        result = pluginInterface.GetIpcSubscriber<int, (string State, string Message, byte[]? Model)>("Proteus.Refit.Result");
        cancel = pluginInterface.GetIpcSubscriber<int, bool>("Proteus.Refit.Cancel");
    }

    // Whether a version Proteus offers is one Sorcha calls.
    public static bool Offers((int Major, int Minor)? version) => version is { Major: ApiMajor, Minor: >= ApiMinor };

    // Whether a running Proteus offers the refit, else why not, read again every CheckFrames frames.
    public Status Check(ulong frame)
    {
        if (!everChecked || frame >= checkedFrame + CheckFrames)
        {
            everChecked = true;
            checkedFrame = frame;
            status = Read();
        }
        return status;
    }

    // The installed plugins are read only without a refit to call: Dalamud builds a wrapper for each one.
    private Status Read()
    {
        var version = Version();
        if (Offers(version))
            return Status.Ready;
        if (version is { Major: ApiMajor })
            return Status.Old;
        if (version is not null)
            return Status.NoRefit;
        var plugin = pluginInterface.InstalledPlugins.FirstOrDefault(plugin => plugin.InternalName == InternalName);
        return plugin is null ? Status.Missing : plugin.IsLoaded ? Status.NoRefit : Status.Stopped;
    }

    // The version Proteus offers, or null when it offers none (not installed, not loaded, or without the refit labels).
    public (int Major, int Minor)? Version()
    {
        try
        {
            return apiVersion.InvokeFunc();
        }
        catch
        {
            // Not loaded, or no such label: Dalamud throws until a provider registers it.
            return null;
        }
    }

    // The body mod's sizes for the slot and race; empty when Proteus cannot read them.
    public BodyFit.Size[] Sizes(string bodyFolder, string slot, string race)
        => Guarded(() => listSizes.InvokeFunc(bodyFolder, slot, race).Select(size => new BodyFit.Size(size.Rel, size.Group, size.Name)).ToArray(), [], "list a body mod's sizes");

    // The job number, or 0 and why Proteus refused the request.
    public (int Job, string Message) Start(string requestJson)
        => Guarded(() => start.InvokeFunc(requestJson), (0, "Proteus did not answer."), "start a refit");

    // A job's state (Done, "failed", IsWaiting, or "unknown" once Proteus forgot it), with the message and, once done,
    // the model.
    public (string State, string Message, byte[]? Model) Result(int job)
        => Guarded(() => result.InvokeFunc(job), (Failed, "Proteus did not answer.", null), "read a refit");

    // Forgets a job Sorcha no longer wants: a queued one never runs, a running one stops at its next stage. Its result is
    // never read after this.
    public void Cancel(int job)
        => Guarded(() => cancel.InvokeFunc(job), false, "cancel a refit");

    public static bool IsWaiting(string state) => state is "queued" or "running";

    private T Guarded<T>(Func<T> call, T fallback, string what)
    {
        try
        {
            return call();
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not {What} through Proteus ({ErrorType}).", what, exception.GetType().Name);
            return fallback;
        }
    }
}
