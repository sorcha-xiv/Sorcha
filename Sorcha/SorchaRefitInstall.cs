using System.Collections;
using System.Reflection;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace Sorcha;

// Installs or updates Sorcha Refit in place when the player clicks a fit card's button, with the calls Dalamud's own
// installer window makes (PluginInstallerWindow.StartInstall and UpdateSinglePlugin, Dalamud 15.0.4.3): Dalamud's plugin
// manager downloads the package, checks its internal name, version and paths, and loads it. Dalamud has no public API for
// this, so its plugin manager is reached by reflection, and only Sorcha Refit as listed in Sorcha's own repository is ever
// installed. When Dalamud's internals do not match (an update renamed them) or that listing is missing, Start returns null
// and the card opens Dalamud's installer instead (SorchaWindow.RefitSetup.cs), unless Dalamud does not read Sorcha's
// repository at all (RepositoryAdded), since then its installer cannot list Sorcha Refit either.
internal sealed class SorchaRefitInstall(IPluginLog log)
{
    // The repository Sorcha and Sorcha Refit are published in; a listing from anywhere else is never installed.
    private const string RepositoryUrl = "https://raw.githubusercontent.com/sorcha-xiv/Sorcha/main/repo.json";
    private const BindingFlags Instance = BindingFlags.Public | BindingFlags.Instance;
    private const string ManifestType = "Dalamud.Plugin.Internal.Types.Manifest.RemotePluginManifest";
    private const string UpdateType = "Dalamud.Plugin.Internal.Types.AvailablePluginUpdate";

    // Starts installing Sorcha Refit, or updating it (update); the task ends with null once Dalamud loaded it, else why
    // not. Null when Dalamud offers no such install or update this way.
    public Task<string?>? Start(bool update)
    {
        try
        {
            return update ? StartUpdate() : StartInstall();
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha cannot reach Dalamud's plugin manager ({ErrorType}); the card opens Dalamud's installer instead.", exception.GetType().Name);
            return null;
        }
    }

    // Whether Dalamud's plugin manager still has every member Start uses, and what it lists for Sorcha Refit, without
    // installing anything. The doctor reads it, so a Dalamud update that breaks in-place installs shows there first.
    public (bool Reachable, string Detail) Probe()
    {
        try
        {
            var manager = PluginManager(out var managerType);
            InstallMethod(managerType, managerType.Assembly.GetType(ManifestType, throwOnError: true)!);
            UpdateMethod(managerType, managerType.Assembly.GetType(UpdateType, throwOnError: true)!);
            var repository = Items(manager, "Repos").Any(IsSorchaRepository);
            var listed = Items(manager, "AvailablePlugins").Any(IsSorchaRefit);
            var update = Items(manager, "UpdatablePlugins").Any(item => IsSorchaRefit(Value(item, "UpdateManifest")));
            return (true, $"Dalamud's plugin manager answers; {(!repository ? "Sorcha's repository is not added" : listed ? "listed to install" : update ? "an update is listed" : "nothing to install or update")}");
        }
        catch (Exception exception)
        {
            return (false, $"Dalamud's plugin manager does not answer ({exception.GetType().Name}); cards open Dalamud's installer instead");
        }
    }

    // Whether Dalamud reads Sorcha's repository (its Repos holds only enabled ones). True when Dalamud's plugin manager
    // does not answer, so the card still falls back to Dalamud's installer.
    public bool RepositoryAdded()
    {
        try
        {
            return Items(PluginManager(out _), "Repos").Any(IsSorchaRepository);
        }
        catch (Exception)
        {
            return true;
        }
    }

    private static Task<string?>? StartInstall()
    {
        var manager = PluginManager(out var managerType);
        if (Items(manager, "AvailablePlugins").FirstOrDefault(IsSorchaRefit) is not { } manifest)
            return null;
        var install = InstallMethod(managerType, manifest.GetType());
        var testing = (bool)Value(manifest, "IsTestingExclusive");
        return Run(async () => await (Task)install.Invoke(manager, [manifest, testing, PluginLoadReason.Installer])!);
    }

    private static Task<string?>? StartUpdate()
    {
        var manager = PluginManager(out var managerType);
        if (Items(manager, "UpdatablePlugins").FirstOrDefault(item => IsSorchaRefit(Value(item, "UpdateManifest"))) is not { } pending)
            return null;
        var updateOne = UpdateMethod(managerType, pending.GetType());
        return Run(async () =>
        {
            var task = (Task)updateOne.Invoke(manager, [pending, true, false])!;
            await task;
            // PluginUpdateStatus.StatusKind: anything but Success says what went wrong (FailedDownload, FailedLoad...).
            var status = Value(Value(task, "Result"), "Status").ToString();
            if (status != "Success")
                throw new InvalidOperationException($"Dalamud's update ended with {status}.");
        });
    }

    // Off the frame, like Dalamud's installer; a failure becomes its message.
    private static Task<string?> Run(Func<Task> work) => Task.Run(async () =>
    {
        try
        {
            await work();
            return (string?)null;
        }
        catch (Exception exception)
        {
            return (exception is TargetInvocationException { InnerException: { } inner } ? inner : exception).Message;
        }
    });

    private static object PluginManager(out Type type)
    {
        var dalamud = typeof(IDalamudPluginInterface).Assembly;
        type = dalamud.GetType("Dalamud.Plugin.Internal.PluginManager", throwOnError: true)!;
        var service = dalamud.GetType("Dalamud.Service`1", throwOnError: true)!.MakeGenericType(type);
        var get = service.GetMethod("Get", BindingFlags.Public | BindingFlags.Static, Type.EmptyTypes)
            ?? throw new MissingMethodException(service.Name, "Get");
        return get.Invoke(null, null) ?? throw new InvalidOperationException("Dalamud has no plugin manager.");
    }

    // InstallPluginAsync(RemotePluginManifest, bool useTesting, PluginLoadReason).
    private static MethodInfo InstallMethod(Type managerType, Type manifestType)
        => managerType.GetMethod("InstallPluginAsync", Instance, [manifestType, typeof(bool), typeof(PluginLoadReason)])
           ?? throw new MissingMethodException(managerType.Name, "InstallPluginAsync");

    // UpdateSinglePluginAsync(AvailablePluginUpdate, bool notify, bool dryRun).
    private static MethodInfo UpdateMethod(Type managerType, Type updateType)
        => managerType.GetMethod("UpdateSinglePluginAsync", Instance, [updateType, typeof(bool), typeof(bool)])
           ?? throw new MissingMethodException(managerType.Name, "UpdateSinglePluginAsync");

    // The internal name is compared first, so only Sorcha Refit's listings are read further.
    private static bool IsSorchaRefit(object manifest)
        => (string)Value(manifest, "InternalName") == ProteusRefit.InternalName
           && IsSorchaRepository(Value(manifest, "SourceRepo"));

    private static bool IsSorchaRepository(object repository)
        => string.Equals((string)Value(repository, "PluginMasterUrl"), RepositoryUrl, StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<object> Items(object owner, string property) => ((IEnumerable)Value(owner, property)).Cast<object>();

    private static object Value(object owner, string property)
        => owner.GetType().GetProperty(property, Instance)?.GetValue(owner) ?? throw new MissingMemberException(owner.GetType().Name, property);
}
