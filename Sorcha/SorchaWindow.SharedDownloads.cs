using Dalamud.Game.ClientState.Objects.SubKinds;

namespace Sorcha;

// Saving or updating a partner look from a target that shares its look requests its missing mods, and so does a saved
// look's Get missing mods (SorchaWindow.PartnerLookRows.cs). Requests keep their original target through studio exits.
// Each waits for the previous copy's refresh and Penumbra's page links before planning. One-click pages first, then name
// lookups, all through the regular paced, install-only tryout path. A saved partner look that kept its share, picked in a
// later session, is planned again without downloads, so mods installed since fill it in.
internal sealed partial class SorchaWindow
{
    // Download: false only for a saved look's refresh without downloads (RequestSavedShare).
    private readonly Queue<(SharedTarget Target, string BodyMod, bool Download)> sharedRequests = new();
    private SharedTarget studioTarget = new(null, null);
    private SharedDownload? sharedDownload;
    private SharedTarget? pendingSharedRefresh;
    private bool SharedDownloadBusy => sharedRequests.Count > 0 || sharedDownload is not null || pendingSharedRefresh is not null;

    // Whether a request or the running download is for this saved look; download: only one that downloads counts.
    private bool SharedQueued(string id, bool download)
    {
        if (sharedDownload?.Target.MatchesSaved(id) == true)
            return true;
        foreach (var request in sharedRequests)
            if (request.Target.MatchesSaved(id) && (request.Download || !download))
                return true;
        return false;
    }

    // At the studio's open, beside CopyTargetLook.
    private void ReadTargetShare()
    {
        var share = objectTable.LocalPlayer is { } player && player.TargetObject is IPlayerCharacter target && target.Address != player.Address
            ? SlowStep.Measure(log, "Read the target's shared look", () => lookShare.ReadFrom(target))
            : null;
        studioTarget = new SharedTarget(targetLook, share);
    }

    // The target's copy was just saved or updated as a partner look: get the mods its share lists that are missing.
    private void RequestSharedMods()
    {
        if (studioTarget.HasShare && !ReferenceEquals(sharedDownload?.Target, studioTarget)
            && !sharedRequests.Any(request => ReferenceEquals(request.Target, studioTarget)))
            sharedRequests.Enqueue((studioTarget, CharacterBodyMod, true));
    }

    // A saved partner look that kept its character's share: the share is planned against the library again
    // (SharedTarget.ForSaved) and the look and partners wearing it get what it resolves now. download: its missing mods
    // are downloaded too (Get missing mods); a pick only fills in what is installed. The look saved from this session's
    // target is that target, whose copy already gets what is installed (SorchaWindow.SharedDressing.cs).
    private void RequestSavedShare(string id, bool download)
    {
        if (SharedQueued(id, download))
            return;
        if (studioTarget.MatchesSaved(id))
        {
            if (download)
                RequestSharedMods();
            return;
        }
        if (recipeStore.Recipes.FirstOrDefault(recipe => recipe.Id == id) is not { Share: not null } recipe
            || SlowStep.Measure(log, "Read a saved look's share", () => SharedTarget.ForSaved(recipe)) is not { } target)
            return;
        target.KeepFrom(savedTargets.GetValueOrDefault(id));
        savedTargets[id] = target;
        sharedRequests.Enqueue((target, CharacterBodyMod, download));
    }

    private void StartNextSharedDownload()
    {
        if (sharedRequests.Count == 0 || pendingSharedRefresh is not null || preview.ReadingModFiles)
            return;
        var request = sharedRequests.Dequeue();
        if (!preview.IsReady)
        {
            if (ReferenceEquals(request.Target, studioTarget))
                SetAction("Penumbra is unavailable. Try getting the shared mods again.", false);
        }
        else if (request.Target.PlanFor(preview.Mods) is { } plan)
        {
            if (request.Download && plan.Downloads.Length > 0)
            {
                sharedDownload = new SharedDownload(request.Target, plan.Downloads, request.BodyMod);
                Trace("shared.download.start", true,
                    $"Getting {plan.Downloads.Length} mods of a shared look of {plan.Steps.Length} ({plan.Installed} installed, {plan.ByName} searched by name, {plan.Unavailable} out of reach).");
                return;
            }
            // An early save can still be waiting on the files of mods that were already installed, and a saved look on
            // mods installed since it was saved.
            QueueSharedRefresh(request.Target);
        }
        if (!isOpen || closeAppearanceRestored)
            EndStudioBrowsing();
    }

    // Runs on the framework thread after AdvanceTryout, including while the studio is closed.
    private void AdvanceSharedDownload()
    {
        if (sharedDownload is null)
            StartNextSharedDownload();
        if (sharedDownload is not { Installing: false } download || tryout is not null)
            return;
        if (download.Finished)
        {
            FinishSharedDownload(download);
            return;
        }
        var step = download.Steps[download.Next];
        if (download.Resolving is null)
        {
            // Null while XIV Mod Archive's sign-in check runs; asked again next frame.
            download.Resolving = ResolveSharedAsync(step, download.CurrentTitle);
            return;
        }
        if (!download.Resolving.IsCompleted)
            return;
        var resolving = download.Resolving;
        download.Resolving = null;
        if (!resolving.IsCompletedSuccessfully)
        {
            EndSharedStep(download, resolving.Exception?.GetBaseException() is InvalidDataException problem
                ? problem.Message : $"{download.CurrentTitle} could not be read.");
            return;
        }
        var entry = resolving.Result;
        var requiredName = step.RequiredNameFor(entry.Mod);
        if (requiredName is not null)
            log.Information("Shared lookup: checking package name for {Key}.", entry.Mod.Key);
        else if (step.Route == SharedModRoute.XmaByName && preview.Mods.FirstOrDefault(mod => mod.XmaId == entry.Mod.Id) is { } installed)
        {
            SharedModArrived(download, installed);
            return;
        }
        download.Installing = true;
        StartTryout(entry, null, finish: new TryoutFinish(download.BodyMod, step.Mod.Name, requiredName,
            mod => SharedModArrived(download, mod), message => EndSharedStep(download, message)));
    }

    // A Heliosphere page is built like a recolor's original; an XIV Mod Archive page, given or found by name, is read
    // like a card's click. Null while XIV Mod Archive's sign-in check runs.
    private Task<OnlineEntry>? ResolveSharedAsync(SharedModStep step, string title)
    {
        if (step.Route == SharedModRoute.Heliosphere)
            return HeliosphereLink.Parse(step.Key) is { } link
                ? Task.Run(() => xmaSearch.OriginalEntry(link with { Variant = step.Variant }) with { Title = title })
                : Task.FromException<OnlineEntry>(new InvalidDataException($"{title} has no page Sorcha can download from."));
        if (step.Route == SharedModRoute.Patreon)
            return xmaSearch.SharedPost(step.Mod);
        if (!xmaSearch.AccountReady())
            return null;
        if (step.Route == SharedModRoute.XmaHint)
        {
            if (SharedPages.AccessProblem(step.Key, xma.Account.State) is { } problem)
            {
                log.Information("Shared XMA lookup: page {Id} unavailable. {Reason}", step.Key, problem);
                return Task.FromException<OnlineEntry>(new InvalidDataException(problem));
            }
            log.Information("Shared XMA lookup: checking known page {Id}.", step.Key);
        }
        if (step.Route == SharedModRoute.XmaByName)
            return ResolveByNameAsync(step.Mod, title);
        return ResolveXmaAsync(step.Key, title);
    }

    private async Task<OnlineEntry> ResolveByNameAsync(SharedMod mod, string title)
    {
        if (await xmaSearch.IdForName(mod).ConfigureAwait(false) is not { } id)
            throw new InvalidDataException($"No unique match for {title} on XIV Mod Archive.");
        return await ResolveXmaAsync(id, title).ConfigureAwait(false);
    }

    private async Task<OnlineEntry> ResolveXmaAsync(string id, string title)
    {
        var page = await xmaSearch.PageFor(id).ConfigureAwait(false);
        if (page is { Mod: not null, Card: { } card })
            return card;
        log.Information("Shared XMA lookup: no supported file on the page.");
        throw new InvalidDataException($"{title} has no file Sorcha can download in one click.");
    }

    private void SharedModArrived(SharedDownload download, ModChoice mod)
    {
        if (!ReferenceEquals(sharedDownload, download))
            return;
        var step = download.Steps[download.Next];
        download.Target.Record(step, mod);
        EndSharedStep(download, null);
    }

    // problem: the player's message when the step failed, null when its mod is installed.
    private void EndSharedStep(SharedDownload download, string? problem)
    {
        if (!ReferenceEquals(sharedDownload, download))
            return;
        var step = download.Steps[download.Next];
        Trace("shared.download.mod", problem is null, $"Shared mod {download.Next + 1} of {download.Steps.Length} ({step.Route}): "
            + (problem is null ? "installed." : "not installed."));
        if (problem is not null)
            download.Target.Failed(step, problem);
        download.CompleteStep(problem);
    }

    private void QueueSharedRefresh(SharedTarget target)
    {
        if (target.Copy is not null)
            pendingSharedRefresh = target;
    }

    private void FinishSharedDownload(SharedDownload download)
    {
        sharedDownload = null;
        QueueSharedRefresh(download.Target);
        if (!isOpen || closeAppearanceRestored)
            EndStudioBrowsing();
        // The look's row names what is still missing and why (SorchaWindow.PartnerLookRows.cs).
        Trace("shared.download.finish", download.LastProblem is null, $"{download.Installed} of {download.Steps.Length} shared mods installed.");
    }

    // Stop the list at exit. The queued mod pages, account check and browser share a session until the last install.
    private void EndStudioBrowsing()
    {
        if (sharedDownload is not null || sharedRequests.Count > 0)
        {
            xmaSearch.StopBrowsing();
            return;
        }
        xmaSearch.Stop();
        xma.Stop();
    }
}
