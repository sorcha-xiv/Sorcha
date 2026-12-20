using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace Sorcha;

// Proteus's body refit IPC as Sorcha Refit serves it (SorchaRefit.*, described in docs/refit-ipc.md of the
// sorcha-xiv/proteus fork): a body mod's sizes, a refit of one garment onto one size started as a job, the job's
// refitted model collected once, and a job cancelled. Sorcha Refit is that refit alone, built from the fork and listed in
// Sorcha's own plugin repository under its own internal name, so it installs beside any Proteus and no other plugin
// can stand in for it. Sorcha only calls it and contains none of its code; what it makes is covered by the Proteus
// Licence's content rules. Sorcha needs API 1.2: a preview starts its fit on its own, so moving to another card
// must cancel it (Cancel), and 1.2 also takes a top's legs (BodyFit.Request, from 1.1). A request also carries the size
// the mod names (sourceHint), which 1.3 uses to settle a size it cannot read and 1.2 ignores. Without Sorcha Refit
// running at that version, Check says why, so the card can send the player to the installer. ListSizes reads files and
// Start checks them, so both are called off the framework thread (SorchaWindow.BodyFit.cs); Result and Cancel are
// lookups.
internal sealed class ProteusRefit
{
    private const int ApiMajor = 1;
    private const int ApiMinor = 2;
    private const int AccessoryMinor = 16;
    // How often the status is read again: the card asks every frame, and an IPC tuple allocates.
    private const ulong CheckFrames = 60;
    internal const string InternalName = "SorchaRefit";
    internal const string Name = "Sorcha Refit";

    // Whether Sorcha can refit, else what stands in the way: Sorcha Refit is not installed, installed but not running, or
    // a build whose refit Sorcha does not call (older than ApiMinor, or loaded without its labels).
    internal enum Status
    {
        Ready,
        Missing,
        Stopped,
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
        apiVersion = pluginInterface.GetIpcSubscriber<(int, int)>("SorchaRefit.ApiVersion");
        listSizes = pluginInterface.GetIpcSubscriber<string, string, string, List<(string Rel, string Group, string Section, string Name)>>("SorchaRefit.ListSizes");
        start = pluginInterface.GetIpcSubscriber<string, (int Job, string Message)>("SorchaRefit.Start");
        result = pluginInterface.GetIpcSubscriber<int, (string State, string Message, byte[]? Model)>("SorchaRefit.Result");
        cancel = pluginInterface.GetIpcSubscriber<int, bool>("SorchaRefit.Cancel");
    }

    // Whether a version Proteus offers is one Sorcha calls.
    public static bool Offers((int Major, int Minor)? version) => version is { Major: ApiMajor, Minor: >= ApiMinor };

    // Whether that version refits an accessory lying on the outfit's skin (BodyFit.Request's outfitTop, API 1.16); an
    // older one leaves accessories as made, so Sorcha does not send them.
    public static bool RefitsAccessories((int Major, int Minor)? version) => version is { Major: ApiMajor, Minor: >= AccessoryMinor };

    // Whether a running Sorcha Refit offers the refit, else why not, read again every CheckFrames frames.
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
        if (version is not null)
            return Status.Old;
        var plugin = pluginInterface.InstalledPlugins.FirstOrDefault(plugin => plugin.InternalName == InternalName);
        return plugin is null ? Status.Missing : plugin.IsLoaded ? Status.Old : Status.Stopped;
    }

    // The version Sorcha Refit offers, or null when it offers none (not installed, not loaded, or without the labels).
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

    // The job number, or 0 and why Sorcha Refit refused the request.
    public (int Job, string Message) Start(string requestJson)
        => Guarded(() => start.InvokeFunc(requestJson), (0, $"{Name} did not answer."), "start a refit");

    // A job's state (Done, "failed", IsWaiting, or "unknown" once Sorcha Refit forgot it), with the message and, once
    // done, the model.
    public (string State, string Message, byte[]? Model) Result(int job)
        => Guarded(() => result.InvokeFunc(job), (Failed, $"{Name} did not answer.", null), "read a refit");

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
            log.Warning("Sorcha could not {What} through Sorcha Refit ({ErrorType}).", what, exception.GetType().Name);
            return fallback;
        }
    }
}
