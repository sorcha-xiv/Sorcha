using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Utility;
using static Sorcha.AppearanceNavigation;
using static Sorcha.StudioTheme;

namespace Sorcha;

// Report a problem: the bug icon beside the account icon, or /sorcha report, copies what is needed to see the problem again
// (ProblemReport) and offers a GitHub issue to paste it into. It reads the state the studio shows and changes nothing. It
// names the mods in the preview, never the character, its world, a saved look or a place on the PC.
internal sealed partial class SorchaWindow
{
    private const string ReportPopup = "##SorchaReport";
    private const string UnreadPart = "This part could not be read";
    // Beside the required plugins, those that change what the studio can do. By internal name.
    private static readonly string[] ReportedPlugins = ["Penumbra", "Glamourer", "Brio", ProteusRefit.InternalName, "ChatTwo", "CustomizePlus"];

    private void DrawReportButton(float scale)
    {
        if (IconButton(FontAwesomeIcon.Bug, "Report a problem"))
        {
            CopyReport();
            ImGui.OpenPopup(ReportPopup);
        }
        ImGui.SetNextWindowPos(new(ImGui.GetItemRectMin().X, ImGui.GetItemRectMax().Y + StudioSpacing.Hairline * scale), ImGuiCond.Appearing);
        if (!ImGui.BeginPopup(ReportPopup))
            return;
        CloseOnEscape();
        ImGui.TextUnformatted("Report copied. Paste it into the GitHub issue, which is public.");
        if (PrimaryButton("Open GitHub", ButtonHeight.Row, FitWidth("Open GitHub")))
        {
            Util.OpenLink(ProblemReport.IssueAddress);
            ImGui.CloseCurrentPopup();
        }
        ImGui.EndPopup();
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
        var others = preview.Mods.Where(mod => BodyMods.IsBodyModTitle(ModCatalog.WithoutCreatorTags(mod.Name)) && !body.Mods.Contains(mod.Name) && IsOnForActor(mod))
            .Select(mod => $"Not counted as a body: {mod.Name} ({ModCatalog.Label(mod.Categories)}, {(preview.ReplacesBody(mod) ? "body models" : "no body models")})");
        return
        [
            $"{OnlineCatalog.RaceFor(identity?.Race, identity?.Clan)} {OnlineCatalog.BodyFor(identity?.Gender)}".Trim() is { Length: > 0 } who ? who : "race and gender unknown",
            $"Body mod: {(body.Label.Length > 0 ? body.Label : "unknown")}, read from {(body.Mods.Length > 0 ? string.Join(", ", body.Mods) : "no mod")}",
            .. others,
        ];
    }

    private IEnumerable<string> ReportStudio()
    {
        if (!isOpen)
            return ["closed"];
        var page = OnPart ? $"{AppearanceSections[selectedSection].Name} > {CurrentCategory.Name}, {ShownPartTab} tab"
            : selectedSection == LooksSection ? "Saved looks" : "Current look";
        return FailedActionStatus is { } failure ? [page, $"Failed: {failure}"] : [page];
    }

    private IEnumerable<string> ReportOpenMod()
    {
        if (!isOpen || !detailsOpen || CurrentSelection() is not { } selection)
            yield break;
        if (selection.Online is { } entry)
            yield return $"{entry.Title}, {entry.Mod.PageUrl}";
        if ((selection.Installed ?? (selection.Online is { } card ? StateOf(card).Installed : null)) is not { } mod)
        {
            yield return "not installed";
            yield break;
        }
        yield return $"{mod.Name}{(mod.XmaId.Length > 0 ? $", {XmaSearch.PageAddress(mod.XmaId)}" : string.Empty)}";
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

    // Everything PlanBodyFit weighs, then what it decided.
    private IEnumerable<string> ReportFit(ModChoice mod, Dictionary<string, List<string>> options)
    {
        var body = CharacterBodyMod;
        var description = ModDescription(mod.Directory);
        var named = BodyFit.MadeFor(mod.Name, BodyFit.DecidingOptions(options, mod.Name, description), description, FitPage(mod));
        var picked = settings.MadeFor(mod.Directory);
        yield return $"Made for: {(named.Length > 0 ? string.Join(", ", named) : "names no body")}{(picked.Length > 0 ? $", picked {picked}" : string.Empty)}";
        if (body.Length > 0)
            yield return $"Has its own {body} version: {(HasOwnVersion(body) ? "yes" : "no")}";
        yield return BodyFitPlanFor(mod) is not { } plan ? $"Fit: not offered{(AsksMadeFor(mod) ? ", asks which body" : string.Empty)}"
            : $"Fit: {plan.From} on {plan.Body}, {(plan.Fit is not null ? "shown" : plan.CanFit ? "can fit" : plan.Blocker)}";
        if (bodyFitDeclined.TryGetValue(mod.Directory, out var failure))
            yield return failure is null ? "Fit switched off" : $"Fit failed: {string.Join(" / ", failure)}";
    }

    private static string ReportOptions<T>(IEnumerable<KeyValuePair<string, T>> options) where T : IEnumerable<string>
        => string.Join("; ", options.Select(option => $"{option.Key} = {string.Join(", ", option.Value.DefaultIfEmpty("none"))}")) is { Length: > 0 } chosen ? $": {chosen}" : string.Empty;
}
