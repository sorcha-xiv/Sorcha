using Dalamud.Bindings.ImGui;
using static Sorcha.StudioTheme;

namespace Sorcha;

// The mod a previewed mod needs (SorchaWindow.Requirements.cs) when none is installed: the preview's click gets it too, as
// a tryout put under the mod once it arrives (Tryout.Over, ShowUnder). It is the one XIV Mod Archive page the mod's own
// description calls required, else the one Heliosphere mod it links, else the one mod its own XIV Mod Archive page calls
// required. Several are alternatives or parts Sorcha cannot tell apart, so none is got by itself: the player picks among
// the linked cards. A body mod is never got, since it would replace the look's body. Each mod's need is looked for once a
// session, and once more after a sign-in, one page read and one download at a time after any other; the card's button asks
// again. The mod taken off before its need arrives stays off, and what arrived stays installed.
internal sealed partial class SorchaWindow
{
    private const string NeedMissingNote = "This mod needs another mod, which you don't have.";

    // Exactly one of Original, Page and OwnPage is set. Page: the needed mod's XMA id. OwnPage: the needing mod's, whose
    // description may name one. Alone: it is the only mod the description names, so a preview gets it by itself.
    private sealed record NeededSource(HeliosphereLink? Original, string Page, string OwnPage, bool Alone);

    private sealed class NeededFetch(ModChoice mod, NeededSource source)
    {
        public ModChoice Mod { get; } = mod;
        public NeededSource Source { get; } = source;
        // Null when the mod's own page names no needed mod.
        public Task<OnlineEntry?>? Resolving { get; set; }
    }

    private NeededFetch? neededFetch;
    // The mods whose need was looked for this session, by directory, with the XIV Mod Archive sign-in it was looked for
    // under (XmaAccount.Version): signing in can show the page that was hidden.
    private readonly Dictionary<string, int> neededTried = new(StringComparer.OrdinalIgnoreCase);

    private bool WasNeedTried(ModChoice mod) => neededTried.TryGetValue(mod.Directory, out var account) && account == xma.Account.Version;

    // At a session's start and end, and when a test fails.
    private void ResetNeeded()
    {
        neededFetch = null;
        neededTried.Clear();
        if (tryout?.Over is not null)
            CancelTryout();
    }

    private NeededSource? NeededSourceOf(ModChoice mod)
    {
        if (preview.RequiredPageOf(mod) is { Length: > 0 } page)
            return new(null, page, string.Empty, true);
        var originals = preview.OriginalsOf(mod);
        if (originals.Count > 0)
            return new(originals[0], string.Empty, string.Empty, originals.Count == 1);
        return xmaSearch.InstalledFrom(mod.XmaId, mod.Name) is { } own && XmaSearch.IsXmaId(own.Mod.Id)
            ? new(null, string.Empty, own.Mod.Id, true) : null;
    }

    private bool LacksNeeded(ModChoice mod)
        => preview.Requirements.TryGetValue(mod.Directory, out var bases) && bases.Length == 0;

    // After a mod's preview, and once Sorcha learns that a mod just installed and previewed needs another.
    private void GetNeeded(ModChoice mod)
    {
        // A test installs nothing it does not delete again; the fit test does for the mod it was given.
        if (IsTestRunning && fitTestNamed is null || WasNeedTried(mod) || !LacksNeeded(mod)
            || neededFetch is { } going && IsSelectedMod(going.Mod.Directory, mod.Directory)
            || NeededSourceOf(mod) is not { Alone: true } source)
            return;
        neededFetch = new NeededFetch(mod, source);
    }

    // Runs every frame with the downloads.
    private void AdvanceNeeded()
    {
        if (neededFetch is not { } current)
            return;
        if (!IsPreviewed(current.Mod) || !LacksNeeded(current.Mod))
        {
            neededFetch = null;
            return;
        }
        if (tryout is not null || sharedDownload is not null)
            return;
        if (current.Resolving is null)
        {
            // False while XIV Mod Archive's sign-in check runs.
            if (current.Source.Original is not null || xmaSearch.AccountReady())
                current.Resolving = ResolveNeededAsync(current.Source);
            return;
        }
        if (!current.Resolving.IsCompleted)
            return;
        neededFetch = null;
        neededTried[current.Mod.Directory] = xma.Account.Version;
        if (!current.Resolving.IsCompletedSuccessfully)
        {
            var problem = current.Resolving.Exception?.GetBaseException() is InvalidDataException said ? said.Message : "XIV Mod Archive could not be read.";
            SetAction($"Sorcha could not get the mod {current.Mod.Name} needs. {problem}", false);
            Trace("needed.fail", false, "The needed mod's page gave no file.");
            return;
        }
        // One already installed is not read as this mod's base, so getting it again would change nothing.
        if (current.Resolving.Result is not { } entry || InstalledOnline(entry, null) is not null)
            return;
        if ((entry.Mod.Parts & ModCategory.Body) != 0 || BodyMods.IsBodyModTitle(ModCatalog.WithoutCreatorTags(entry.Title)))
        {
            Trace("needed.body", true, $"Mod {entry.Mod.Key} is a body mod, so it is left to the player.");
            return;
        }
        Trace("needed.start", true, $"Getting mod {entry.Mod.Key}, which a previewed mod needs.");
        StartTryout(entry, null, current.Mod.Directory);
    }

    private async Task<OnlineEntry?> ResolveNeededAsync(NeededSource source)
    {
        if (source.Original is { } original)
            return xmaSearch.OriginalEntry(original);
        var id = source.Page;
        if (id.Length == 0)
        {
            if ((await xmaSearch.PageFor(source.OwnPage, retryFailed: true).ConfigureAwait(false)).Details.Required is not [var only])
                return null;
            id = only;
        }
        var page = await xmaSearch.PageFor(id, retryFailed: true).ConfigureAwait(false);
        if (page is { Mod: not null, Card: { } card })
            return card;
        throw new InvalidDataException(page.Card is null && !xma.Account.IncludesNsfw ? "Sign in to XIV Mod Archive, with NSFW Content on, to get it."
            : "XIV Mod Archive has no file of it Sorcha can download in one click.");
    }

    // A tryout's mod under the mod that waited for it (over), as part of the preview it completes. The card that is open
    // stays open. Nothing changes when that mod came off meanwhile, or for a body mod, which its card then offers.
    private bool ShowUnder(string over, ModChoice mod)
    {
        if (!CanEdit || FindInstalled(over) is not { } waiting || !IsPreviewed(waiting) || IsBodyMod(mod))
            return false;
        var open = FindInstalled(selectedModDirectory);
        // The preview puts the waiting mod on top, over its own fit, which then goes back over it.
        var fit = FitShownOver(waiting);
        joinUndoStep = true;
        var shown = PreviewMod(waiting, mod);
        if (shown && fit is not null)
            ShowFit(waiting.Directory, fit);
        if (open is null)
            ClearSelectedMod();
        else if (!IsSelectedMod(open.Directory, mod.Directory))
            SelectMod(open);
        return shown;
    }

    private ModChoice? FitShownOver(ModChoice mod)
        => preview.ActiveLayers.TakeWhile(layer => !IsSelectedMod(layer.ModDirectory, mod.Directory))
            .Where(layer => layer.Enabled && BodyFit.FittedTo(layer.ModName, mod.Name) is not null)
            .Select(layer => FindInstalled(layer.ModDirectory)).FirstOrDefault();

    // In the details of a mod without an installed base: the wait while Sorcha gets it, else what is missing, with a button
    // when Sorcha knows where it is. Nothing before a preview that will get it.
    private void DrawMissingBase(ModChoice mod)
    {
        var coming = tryout is { Over: { } over } current && IsSelectedMod(over, mod.Directory) ? current.Entry.Title : null;
        if (coming is not null || neededFetch is { } going && IsSelectedMod(going.Mod.Directory, mod.Directory))
        {
            ImGui.Spacing();
            WorkingText(coming is null ? "Finding the mod it needs" : $"Getting {coming}");
            return;
        }
        var source = NeededSourceOf(mod);
        if (source is { Alone: true } && !IsPreviewed(mod) && !WasNeedTried(mod))
            return;
        ImGui.Spacing();
        WrappedText(Warning, NeedMissingNote);
        if (source is { OwnPage.Length: 0 }
            && SecondaryButton($"Get it from {(source.Original is null ? ModSources.XivModArchive.Name : HeliosphereLink.Name)}", ButtonHeight.Row)
            && (IsPreviewed(mod) || PreviewMod(mod)))
        {
            neededFetch = new NeededFetch(mod, source);
        }
    }
}
