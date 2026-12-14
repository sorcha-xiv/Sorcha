using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace Sorcha;

// Proteus's body refit IPC (Proteus.Refit.*, described in docs/refit-ipc.md of the sorcha-xiv/proteus fork): a body
// mod's sizes, a refit of one garment onto one size started as a job, and the job's refitted model collected once.
// Sorcha only calls a running Proteus and contains none of its code; what Proteus makes is covered by the Proteus
// Licence's content rules. A Proteus without these labels, or with another major version, offers no refit. ListSizes
// reads files and Start checks them, so both are called off the framework thread (SorchaWindow.BodyFit.cs); Result is a
// lookup.
internal sealed class ProteusRefit
{
    private const int ApiMajor = 1;
    // How often availability is read again: the button asks every frame, and an IPC tuple allocates.
    private const ulong CheckFrames = 60;

    internal const string Done = "done";
    private const string Failed = "failed";

    private readonly ICallGateSubscriber<(int, int)> apiVersion;
    private readonly ICallGateSubscriber<string, string, string, List<(string Rel, string Group, string Section, string Name)>> listSizes;
    private readonly ICallGateSubscriber<string, (int Job, string Message)> start;
    private readonly ICallGateSubscriber<int, (string State, string Message, byte[]? Model)> result;
    private readonly IPluginLog log;
    private ulong checkedFrame;
    private bool available;
    private bool everChecked;

    public ProteusRefit(IDalamudPluginInterface pluginInterface, IPluginLog log)
    {
        this.log = log;
        apiVersion = pluginInterface.GetIpcSubscriber<(int, int)>("Proteus.Refit.ApiVersion");
        listSizes = pluginInterface.GetIpcSubscriber<string, string, string, List<(string Rel, string Group, string Section, string Name)>>("Proteus.Refit.ListSizes");
        start = pluginInterface.GetIpcSubscriber<string, (int Job, string Message)>("Proteus.Refit.Start");
        result = pluginInterface.GetIpcSubscriber<int, (string State, string Message, byte[]? Model)>("Proteus.Refit.Result");
    }

    // Whether a running Proteus offers the refit, read again every CheckFrames frames.
    public bool IsAvailable(ulong frame)
    {
        if (!everChecked || frame >= checkedFrame + CheckFrames)
        {
            everChecked = true;
            checkedFrame = frame;
            available = Version() is { Major: ApiMajor };
        }
        return available;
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
