using Dalamud.Bindings.ImGui;
using static Sorcha.StudioTheme;

namespace Sorcha;

// Fit to my body, what a mod was made for when its own name, options and description name no body mod: the title of the
// site page it was installed from ("[Gen3] Tight&Firm Harbinger Collection" installs as "TightAndFirmDominaNoctis"), else
// the page's tags or description (OnlineMod.Bodies), else the body its models' skin tells (GarmentSkin). The last is only
// likely, as is one body of several named (BodyFit.Likely), so the card then shows a menu naming it: the fit starts from
// it, and the player's pick there, kept in StudioSettings, replaces it. The page is known from the tryout's
// picture (TryoutLedger.Page) or as the installed mod's XMA mod (XmaSearch.InstalledFrom), and only what Sorcha already
// keeps of it is read. BodyFit.SourceBody weighs them.
internal sealed partial class SorchaWindow
{
    // How often a page's text is read again: the card asks every frame, and Glamour Dresser's listing is searched for it.
    private const ulong FitPageFrames = 60;
    private (string Directory, ulong Frame)? fitPageReadFor;
    private string fitPage = string.Empty;
    // The body mods the planned mod's card lets the player pick from, the character's own last, set with the plan
    // (PlanBodyFit); empty when the body is known or the mod needs no fit.
    private string[] bodyFitPicks = [];
    // The one of them the mod is fitted from until the player picks, else empty.
    private string bodyFitLikely = string.Empty;
    // Why the planned mod gets no Fit to switch, set with the plan; empty when it gets one or cannot be fitted at all.
    private string bodyFitNote = string.Empty;
    private const string UnknownBody = "Made for an unknown body";

    // Whether each piercing mod whose card opened goes through the body's skin (BodyPiercings), by mod directory: its models
    // are read once a session, in the background, and count as on the face until then.
    private readonly Dictionary<string, Task<bool>> bodyPiercings = new(StringComparer.OrdinalIgnoreCase);

    // The body each clothing mod's models are likely made on (GarmentSkin), by mod directory, read once a session.
    private readonly Dictionary<string, Task<string>> garmentSkins = new(StringComparer.OrdinalIgnoreCase);

    // Null while the models are read in the background; empty when they tell none.
    private string? ReadGarmentSkin(ModChoice mod)
    {
        if ((mod.Categories & ClothingParts) == 0)
            return string.Empty;
        if (!garmentSkins.TryGetValue(mod.Directory, out var reading))
            garmentSkins[mod.Directory] = reading = preview.FolderOf(mod.Directory) is { } folder ? Task.Run(() => GarmentSkin.In(folder)) : Task.FromResult(string.Empty);
        return !reading.IsCompleted ? null : reading.IsCompletedSuccessfully ? reading.Result : string.Empty;
    }

    private bool IsBodyPiercingMod(ModChoice mod)
    {
        if (!IsPiercingMod(mod))
            return false;
        if (!bodyPiercings.TryGetValue(mod.Directory, out var reading))
            bodyPiercings[mod.Directory] = reading = preview.FolderOf(mod.Directory) is { } folder ? Task.Run(() => BodyPiercings.In(folder)) : Task.FromResult(false);
        return reading.IsCompletedSuccessfully && reading.Result;
    }

    // The title of the site page the mod came from and the bodies the site says it is for, else empty.
    private string FitPage(ModChoice mod)
    {
        var frame = pluginInterface.UiBuilder.FrameCount;
        if (fitPageReadFor is { } read && IsSelectedMod(read.Directory, mod.Directory) && frame < read.Frame + FitPageFrames)
            return fitPage;
        fitPageReadFor = (mod.Directory, frame);
        return fitPage = ReadFitPage(mod);
    }

    private string ReadFitPage(ModChoice mod)
    {
        if (tryoutLedger.Page(mod.Directory) is not { } page)
            return PageText(xmaSearch.InstalledFrom(mod.XmaId, mod.Name)?.Mod);
        return PageText(page.Site == ModSources.XivModArchive.Key ? xmaSearch.KnownMod(page.Id)
            : online.Entries.FirstOrDefault(entry => entry.Mod.Id == page.Id && entry.Mod.Source.Key == page.Site)?.Mod);
    }

    private static string PageText(OnlineMod? listed) => listed is null ? string.Empty : string.Join(", ", listed.Bodies.Prepend(listed.Name));

    // Whether the planned mod's card shows the menu.
    private bool AsksMadeFor(ModChoice mod) => bodyFitPicks.Length > 0 && IsMadePerBody(mod);

    // What the planned mod's card says in place of the switch, so a player can tell clothes that already fit from a fit that
    // is missing. Empty while the card shows the menu, which says it.
    private string FitNote(ModChoice mod) => !AsksMadeFor(mod) && IsMadePerBody(mod) ? bodyFitNote : string.Empty;

    private void DrawFitNote(ModChoice mod)
    {
        if (FitNote(mod) is not { Length: > 0 } note)
            return;
        ImGui.Spacing();
        WrappedText(Muted, note);
    }

    // Above the Fit to switch. A character whose own body is unsettled has neither, and the card says so instead.
    private void DrawMadeFor(ModChoice mod)
    {
        DrawUnsettledBody(mod);
        if (!AsksMadeFor(mod))
            return;
        var made = settings.MadeFor(mod.Directory) is { Length: > 0 } picked ? picked : bodyFitLikely;
        ImGui.Spacing();
        ImGui.BeginDisabled(!CanEdit);
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##SorchaMadeFor", made.Length == 0 ? UnknownBody : $"Made for {made}"))
        {
            CloseOnEscape();
            if (bodyFitLikely.Length == 0 && ImGui.Selectable("Unknown", made.Length == 0))
                requestedAction = () => PickMadeFor(mod, string.Empty);
            foreach (var body in bodyFitPicks)
            {
                if (ImGui.Selectable(body, body == made) && body != made)
                    requestedAction = () => PickMadeFor(mod, body);
            }
            ImGui.EndCombo();
        }
        else if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            ImGui.SetTooltip("The body mod this was made for");
        }
        ImGui.EndDisabled();
    }

    // A fit from the earlier pick leaves first; the card then fits from the new one like any other (WaitToFit).
    private void PickMadeFor(ModChoice mod, string body)
    {
        if (body == settings.MadeFor(mod.Directory))
            return;
        if (BodyFitPlanFor(mod) is { } plan)
            SwitchBodyFitOff(mod, plan.Fit, !plan.CanFit && GettingSourceBody(plan.SourceBody));
        settings.SetMadeFor(mod.Directory, body);
        bodyFitDeclined.Remove(mod.Directory);
        Trace("fit.made-for", true, body.Length == 0 ? "The mod's body was set back to unknown." : $"The mod is fitted as made for {body}.");
    }
}
