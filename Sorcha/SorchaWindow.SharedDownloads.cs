using System.Text;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Objects.SubKinds;
using static Sorcha.StudioTheme;

namespace Sorcha;

// Getting the mods of a look the target shares (LookShare): read once at the studio's open, like the target's copied
// look, and planned against the library (SharedLookPlan). Get <name>'s mods, in Saved looks and Partner options, downloads
// the mods that have a one-click page, then those found on XIV Mod Archive by name (XmaSearch.IdForName), one at a time
// through the tryout path in its install-only mode: each is filed under "Sorcha tryouts" and recorded in the
// TryoutLedger, never previewed on the character. A card's own tryout goes first; the queue waits for it. XIV Mod
// Archive is read through XmaSearch, so its pacing applies. The queue keeps its original target through studio exits
// and ends on completion or plugin unload. The installed mods dress the partner (SorchaWindow.SharedDressing.cs).
internal sealed partial class SorchaWindow
{
    private sealed class SharedDownload(SharedTarget target, SharedModStep[] steps, string bodyMod)
    {
        public SharedTarget Target { get; } = target;
        public string BodyMod { get; } = bodyMod;
        public SharedModStep[] Steps { get; } = steps;
        // The step being fetched; Steps.Length once every step is done.
        public int Next { get; set; }
        public Task<OnlineEntry>? Resolving { get; set; }
        public bool Installing { get; set; }
        public int Installed { get; set; }
        public List<string> Problems { get; } = [];
    }

    private SharedTarget studioTarget = new(null, null);
    private SharedDownload? sharedDownload;
    private SharedTarget? pendingSharedRefresh;
    private bool SharedDownloadBusy => sharedDownload is not null || pendingSharedRefresh is not null;

    // At the studio's open, beside CopyTargetLook.
    private void ReadTargetShare()
    {
        var share = objectTable.LocalPlayer is { } player && player.TargetObject is IPlayerCharacter target && target.Address != player.Address
            ? SlowStep.Measure(log, "Read the target's shared look", () => lookShare.ReadFrom(target))
            : null;
        studioTarget = new SharedTarget(targetLook, share);
    }

    private void DrawGetSharedMods()
    {
        var ready = !preview.ReadingModFiles;
        if (studioTarget.PlanFor(preview.Mods) is not { } plan)
            return;
        var label = sharedDownload is { } download
            ? $"Getting {download.Target.Copy?.Name ?? "a partner"}'s mods ({Math.Min(download.Next + 1, download.Steps.Length)}/{download.Steps.Length})###shared-mods"
            : $"Get {targetLook?.Name ?? "your target"}'s mods###shared-mods";
        ImGui.BeginDisabled(SharedDownloadBusy || !ready || plan.Downloads.Length == 0 || !CanEdit);
        if (SecondaryButton(label, ButtonHeight.Row))
            StartSharedDownload(plan);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(sharedDownload is { } running && !ReferenceEquals(running.Target, studioTarget)
                ? "The previous look is still downloading. You can get this one when it finishes."
                : ready ? SharedPlanText(plan) : "Waiting for the installed mods' page links.");
    }

    private static string SharedPlanText(SharedLookPlan plan)
    {
        var text = new StringBuilder($"{plan.Installed} of the {plan.Steps.Length} mods they share are installed.");
        if (plan.Downloads.Length > plan.ByName)
            text.Append($"\n{plan.Downloads.Length - plan.ByName} can be downloaded from their page.");
        if (plan.ByName > 0)
            text.Append($"\n{plan.ByName} have no page Sorcha can download from (").AppendJoin(", ", ReasonText(plan, SharedModRoute.XmaByName))
                .Append("). Sorcha looks each up on XIV Mod Archive by name and downloads it when one mod has that exact title.");
        if (plan.Unavailable > 0)
            text.Append($"\n{plan.Unavailable} have neither a page nor a name to search for.");
        if (plan.Downloads.Length > 0)
            text.Append($"\nDownloads go one at a time into {TryoutFolder}.");
        return text.Append("\nDownloads continue after you close the studio and update the partner look you save in this session.").ToString();
    }

    private static IEnumerable<string> ReasonText(SharedLookPlan plan, SharedModRoute route)
        => plan.ByReason(route).Select(group => $"{group.Count} {group.Reason}");

    private void StartSharedDownload(SharedLookPlan plan)
    {
        sharedDownload = new SharedDownload(studioTarget, plan.Downloads, CharacterBodyMod);
        Trace("shared.download.start", true,
            $"Getting {plan.Downloads.Length} mods of a shared look of {plan.Steps.Length} ({plan.Installed} installed, {plan.ByName} searched by name, {plan.Unavailable} out of reach).");
    }

    // Runs on the framework thread after AdvanceTryout, including while the studio is closed.
    private void AdvanceSharedDownload()
    {
        if (sharedDownload is not { Installing: false } download || tryout is not null)
            return;
        if (download.Next >= download.Steps.Length)
        {
            FinishSharedDownload(download);
            return;
        }
        var step = download.Steps[download.Next];
        if (download.Resolving is null)
        {
            // Null while XIV Mod Archive's sign-in check runs; asked again next frame.
            download.Resolving = ResolveSharedAsync(step);
            return;
        }
        if (!download.Resolving.IsCompleted)
            return;
        var resolving = download.Resolving;
        download.Resolving = null;
        if (!resolving.IsCompletedSuccessfully)
        {
            EndSharedStep(download, resolving.Exception?.GetBaseException() is InvalidDataException problem
                ? problem.Message : $"{OnlineCatalog.DisplayText(step.Mod.Name)} could not be read.");
            return;
        }
        // A name can lead to an XIV Mod Archive mod installed under another name.
        if (step.Route == SharedModRoute.XmaByName && preview.Mods.FirstOrDefault(mod => mod.XmaId == resolving.Result.Mod.Id) is { } installed)
        {
            SharedModArrived(download, installed);
            return;
        }
        download.Installing = true;
        StartTryout(resolving.Result, null, finish: new TryoutFinish(download.BodyMod, mod => SharedModArrived(download, mod), message => EndSharedStep(download, message)));
    }

    // A Heliosphere page is built like a recolor's original; an XIV Mod Archive page, given or found by name, is read
    // like a card's click. Null while XIV Mod Archive's sign-in check runs.
    private Task<OnlineEntry>? ResolveSharedAsync(SharedModStep step)
    {
        var title = OnlineCatalog.DisplayText(step.Mod.Name);
        if (step.Route == SharedModRoute.Heliosphere)
            return HeliosphereLink.Parse(step.Key) is { } link
                ? Task.FromResult(xmaSearch.OriginalEntry(link) with { Title = title })
                : Task.FromException<OnlineEntry>(new InvalidDataException($"{title} has no page Sorcha can download from."));
        if (!xmaSearch.AccountReady())
            return null;
        if (step.Route == SharedModRoute.XmaByName)
            return ResolveByNameAsync(xmaSearch.IdForName(step.Key), title);
        return ResolveXmaAsync(step.Key, title);
    }

    private async Task<OnlineEntry> ResolveByNameAsync(Task<string?> search, string title)
        => await search.ConfigureAwait(false) is { } id ? await ResolveXmaAsync(id, title).ConfigureAwait(false)
            : throw new InvalidDataException($"{title} is not on XIV Mod Archive under that exact name.");

    private async Task<OnlineEntry> ResolveXmaAsync(string id, string title)
    {
        var page = await xmaSearch.PageFor(id).ConfigureAwait(false);
        return page is { Mod: not null, Card: { } card } ? card
            : throw new InvalidDataException($"{title} has no file Sorcha can download in one click.");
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
        if (problem is null)
            download.Installed++;
        else
            download.Problems.Add(problem);
        Trace("shared.download.mod", problem is null, $"Shared mod {download.Next + 1} of {download.Steps.Length} ({step.Route}): "
            + (problem is null ? "installed." : "not installed."));
        download.Installing = false;
        // XIV Mod Archive not answering ends the queue: the mods left would only ask it again, a second apart.
        download.Next = problem is XmaSearch.NotAnswering or XmaSearch.NotUnderstood ? download.Steps.Length : download.Next + 1;
    }

    private void FinishSharedDownload(SharedDownload download)
    {
        sharedDownload = null;
        if (download.Installed > 0 && download.Target.Copy is not null)
            pendingSharedRefresh = download.Target;
        if (!isOpen || closeAppearanceRestored)
            EndStudioBrowsing();
        var failed = download.Problems.Count;
        Trace("shared.download.finish", failed == 0, $"{download.Installed} of {download.Steps.Length} shared mods installed" + (failed > 0 ? $", {failed} not." : "."));
        if (ReferenceEquals(download.Target, studioTarget))
            SetAction(failed == 0 ? $"{download.Installed} mods installed under {TryoutFolder}."
                : $"{download.Installed} of {download.Steps.Length} mods installed. {download.Problems[^1]}", failed == 0);
    }

    // Stop the list at exit. The queued mod pages, account check and browser share a session until the last install.
    private void EndStudioBrowsing()
    {
        if (sharedDownload is not null)
        {
            xmaSearch.StopBrowsing();
            return;
        }
        xmaSearch.Stop();
        xma.Stop();
    }
}
