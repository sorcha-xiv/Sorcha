using System.Diagnostics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using static Sorcha.AppearanceNavigation;
using static Sorcha.StudioTheme;

namespace Sorcha;

// Report a problem: the bug icon beside the account icon, the flag beside a fit (SorchaWindow.BodyFitAuto.cs) or /sorcha
// report copies what is needed to see the problem again (ProblemReport), and the icon clicked turns into a check for a
// moment. All three copy the same report, which holds the open mod and its fit. It reads the state the studio shows and changes nothing.
// It names the mods in the preview and the body mods, never the character, its world, a saved look or a place on the PC.
internal sealed partial class SorchaWindow
{
    private const string UnreadPart = "This part could not be read";
    // Beside the required plugins, those that change what the studio can do. By internal name.
    private static readonly string[] ReportedPlugins = ["Penumbra", "Glamourer", "Brio", ProteusRefit.InternalName, "ChatTwo", "CustomizePlus"];

    // The tooltip of the button last clicked, and when. Not its icon: a Dalamud type in a tuple field keeps SelfChecks from
    // loading this class without Dalamud.
    private (string Button, long At) reportCopied;
    // Errors no catch of Sorcha's took, already in the log: one that comes back every frame is written once.
    private readonly HashSet<string> uncaughtErrors = new(StringComparer.Ordinal);

    private void DrawReportButton(FontAwesomeIcon icon, string tooltip)
    {
        var copied = reportCopied.Button == tooltip && Stopwatch.GetElapsedTime(reportCopied.At) < CopiedShown;
        if (!(copied ? IconButton(FontAwesomeIcon.Check, "Report copied", Success) : IconButton(icon, tooltip)))
            return;
        CopyReport();
        reportCopied = (tooltip, Stopwatch.GetTimestamp());
    }

    // An exception filter for a frame's work: puts the error in Sorcha's log, and so in the report, and always lets it go on
    // to Dalamud, which logs it under its own name.
    private bool NoteUncaught(string work, Exception exception)
    {
        var error = ErrorPlace.Of(exception);
        if (uncaughtErrors.Add($"{work} {error}"))
            log.Error("Sorcha could not finish {Work} a frame ({Error}).", work, error);
        return false;
    }

    public void ReportByCommand()
    {
        CopyReport();
        chatGui.Print("[Sorcha] Report copied. It names the mods in your preview, not your character. Paste it where you report the problem.");
    }

    private void CopyReport()
    {
        ImGui.SetClipboardText(BuildReport());
        Trace("report.copy", true, "Copied a problem report.");
    }

    private string BuildReport()
        => ProblemReport.Text(
        [
            ReportOn("Versions", ReportVersions),
            ReportOn("Checks", () => Diagnose(preview.IsReady).Select(check => $"{(check.Passed ? "PASS" : "FAIL")} {check.Label}: {check.Detail}")),
            ReportOn("Character", ReportCharacter),
            ReportOn("Studio", ReportStudio),
            ReportOn("Open mod", ReportOpenMod),
            ReportOn("Layers, top first", () => preview.ActiveLayers.Select(layer => $"{layer.ModName}{(layer.Enabled ? string.Empty : " (off)")}{ReportOptions(layer.Options)}")),
            ReportOn("Warnings (UTC)", recentLog.Problems),
            ReportOn("Last steps (UTC)", recentLog.Steps),
        ]);

    // For /sorcha test open: what is wrong with a report made now, with an installed clothing mod's card open, else null.
    private string? ReportFault()
    {
        if (preview.Mods.FirstOrDefault(mod => (mod.Categories & ModCategory.Chest) != 0) is { } mod)
        {
            SelectMod(mod);
            detailsOpen = true;
        }
        var report = BuildReport();
        CloseSelection();
        return report.Contains(UnreadPart, StringComparison.Ordinal) ? "A part of it could not be read."
            : objectTable.LocalPlayer?.Name.TextValue is { Length: > 0 } name && report.Contains(name, StringComparison.OrdinalIgnoreCase) ? "It names the character."
            : report.Contains(":\\", StringComparison.Ordinal) ? "It holds a place on the PC."
            : null;
    }

    // A part that cannot be read says so, and may be the problem itself, so it never keeps the others out of the report.
    private static ProblemReport.Section ReportOn(string title, Func<IEnumerable<string>> read)
    {
        try
        {
            return new(title, [.. read()]);
        }
        catch (Exception exception)
        {
            return new(title, [$"{UnreadPart} ({exception.GetType().Name})"]);
        }
    }

    private IEnumerable<string> ReportVersions()
    {
        yield return $"Sorcha {typeof(SorchaWindow).Assembly.GetName().Version?.ToString(3)}{(pluginInterface.IsDev ? " (dev)" : string.Empty)}";
        // Beside the last steps' times, this tells a fit that never started from one about to start.
        yield return $"Copied {DateTime.UtcNow:HH:mm:ss} UTC";
        var dalamud = pluginInterface.GetDalamudVersion();
        yield return $"Dalamud {dalamud.Version}{(dalamud.BetaTrack is { Length: > 0 } track ? $" ({track})" : string.Empty)}";
        yield return $"Game {dataManager.GameData.Repositories.GetValueOrDefault("ffxiv")?.Version ?? "unknown"}";
        var plugins = pluginInterface.InstalledPlugins.ToArray();
        foreach (var name in ReportedPlugins)
        {
            yield return plugins.FirstOrDefault(plugin => plugin.InternalName == name) is { } plugin
                ? $"{name} {plugin.Version}{(plugin.IsLoaded ? string.Empty : " (off)")}" : $"{name}: not installed";
        }
        yield return $"Refit: {proteusRefit.Check(pluginInterface.UiBuilder.FrameCount)}{(proteusRefit.Version() is { } api ? $", API {api.Major}.{api.Minor}" : string.Empty)}";
    }

    private IEnumerable<string> ReportCharacter()
    {
        if (brio.Actor is null)
            return ["not read: the studio is closed"];
        var identity = glamourer.Identity;
        var body = CurrentBody;
        // On mods named for a body that say nothing of the body worn, which players take for the reason a body is not found.
        var others = preview.Mods.Where(mod => BodyMods.IsBodyModTitle(ModCatalog.WithoutCreatorTags(mod.Name)) && !body.Mods.Contains(mod) && IsOnForActor(mod))
            .Select(mod => $"Not counted as a body: {mod.Name} ({ModCatalog.Label(mod.Categories)}, {(preview.ReplacesBody(mod) ? "body models" : "no body models")})");
        // Their sizes, which a fit goes onto. One line per group, since a body mod has too many for one line.
        var bodyOptions = body.Mods
            .SelectMany(mod => ActorOptions(mod, preview.ActiveLayers.FirstOrDefault(layer => IsSelectedMod(layer.ModDirectory, mod.Directory)))
                .Select(option => $"{mod.Name}{ReportOptions([option])}"));
        return
        [
            $"{OnlineCatalog.RaceFor(identity?.Race, identity?.Clan)} {OnlineCatalog.BodyFor(identity?.Gender)}".Trim() is { Length: > 0 } who ? who : "race and gender unknown",
            $"Body mod: {(body.Label.Length > 0 ? body.Label : "unknown")}, read from {(body.Mods.Length > 0 ? string.Join(", ", body.Mods.Select(mod => mod.Name)) : "no mod")}",
            .. bodyOptions,
            .. others,
        ];
    }

    private IEnumerable<string> ReportStudio()
    {
        if (!isOpen)
            return ["closed"];
        var page = OnPart ? $"{AppearanceSections[selectedSection].Name} > {CurrentCategory.Name}, {ShownPartTab} tab"
            : selectedSection == LooksSection ? "Saved looks" : "Current look";
        return FailedActionStatus is { } failure ? [page, $"Failed: {WithoutLookNames(failure)}"] : [page];
    }

    // A look's name is the player's own words, which can name a person, so a failure that quotes it leaves it out.
    private string WithoutLookNames(string text)
        => recipeStore.Recipes.Select(recipe => recipe.Name).Where(name => name.Length > 0).OrderByDescending(name => name.Length)
            .Aggregate(text, (kept, name) => kept.Replace(name, "(saved look)", StringComparison.Ordinal));

    private IEnumerable<string> ReportOpenMod()
    {
        if (!isOpen || !detailsOpen || CurrentSelection() is not { } selection)
            yield break;
        if (selection.Online is { } entry)
            yield return $"{entry.Title}, {entry.Mod.PageUrl}";
        // A card with several versions on shows the settings of one of them (SelectedOnlineVersion), not of the first.
        if ((selection.Installed ?? FindInstalled(selectedModDirectory) ?? (selection.Online is { } card ? StateOf(card).Installed : null)) is not { } mod)
        {
            yield return "not installed";
            yield break;
        }
        var page = mod.XmaId.Length > 0 ? mod.XmaId : xmaSearch.InstalledFrom(mod.XmaId, mod.Name)?.Mod.Id;
        yield return $"{mod.Name}{(page is null ? string.Empty : $", {XmaSearch.PageAddress(page)}")}";
        yield return $"Parts: {ModCatalog.Label(mod.Categories)}";
        var layer = preview.ActiveLayers.FirstOrDefault(candidate => IsSelectedMod(candidate.ModDirectory, mod.Directory));
        yield return layer is null ? "Not previewed" : layer.Enabled ? "Previewed" : "Previewed, off";
        var options = ActorOptions(mod, layer);
        yield return $"Options{ReportOptions(options)}";
        if (RequirementOf(mod) is { NeedsBase: true } need)
            yield return $"Needs another mod, which is {(need.Met ? "on" : "not on")}";
        if (!IsRefittable(mod) && (mod.Categories & ModCategory.Tattoos) == 0)
            yield break;
        foreach (var line in ReportFit(mod, options))
            yield return line;
    }

    // Everything PlanBodyFit weighs, what it decided, then what was said of each garment of the fit that shows or failed.
    private IEnumerable<string> ReportFit(ModChoice mod, Dictionary<string, List<string>> options)
    {
        var body = CharacterBodyMod;
        var description = ModDescription(mod.Directory);
        var named = BodyFit.MadeFor(mod.Name, BodyFit.DecidingOptions(options, mod.Name, description), description, FitPage(mod));
        var picked = settings.MadeFor(mod.Directory);
        yield return $"Made for: {(named.Length > 0 ? string.Join(", ", named) : "names no body")}{(picked.Length > 0 ? $", picked {picked}" : string.Empty)}";
        if (body.Length > 0)
            yield return $"Has its own {body} version: {(HasOwnVersion(mod, body) ? "yes" : "no")}";
        var plan = BodyFitPlanFor(mod);
        if (bodyFitLikely.Length > 0 && picked.Length == 0)
            yield return $"Taken as made for: {bodyFitLikely}";
        yield return plan is null ? $"Fit: not offered{(AsksMadeFor(mod) ? ", asks which body" : FitNote(mod) is { Length: > 0 } said ? $", says \"{said}\"" : string.Empty)}"
            : $"Fit: {plan.From} on {plan.Body}, {(plan.Fit is not null ? "shown" : plan.CanFit ? "can fit" : plan.Blocker)}";
        if (bodyFit is { } running)
            yield return $"Fitting now: {running.Source.Name}";
        if (undrawnFits.TryGetValue(mod.Directory, out var undrawn))
            yield return $"None of its models drawn yet, looked {undrawn.Tries} time(s)";
        if (plan?.Fit is { } fit && preview.FolderOf(fit.ModDirectory) is { } folder)
        {
            yield return $"Shown fit: {fit.ModName}, {BodyFit.Version(folder)}";
            foreach (var note in FitNotes.Read(folder))
                yield return note;
        }
        if (!bodyFitDeclined.TryGetValue(mod.Directory, out var declined))
            yield break;
        yield return declined.Failure is null ? "Fit switched off" : "Fit failed";
        foreach (var note in declined.Failure ?? [])
            yield return note;
    }

    private static string ReportOptions<T>(IEnumerable<KeyValuePair<string, T>> options) where T : IEnumerable<string>
        => string.Join("; ", options.Select(option => $"{option.Key} = {string.Join(", ", option.Value.DefaultIfEmpty("none"))}")) is { Length: > 0 } chosen ? $": {chosen}" : string.Empty;
}
