using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Utility;
using static Sorcha.StudioTheme;

namespace Sorcha;

// Online mods on the part list's site tabs (SorchaWindow.PartList.cs): XIV Mod Archive's search pages, which XmaSearch
// reads one page at a time as the player pages, after any XMA listing on disk for the part (only /sorcha test tryout
// lists one); and Glamour Dresser's listing (GlamourDresserMods), filtered here. Two levels like the sites: a card's click opens its details panel
// (SorchaWindow.Selection.cs) with the mod page's pictures, description and tags; its icon does the one-click part:
// download, install and preview (SorchaWindow.Tryouts.cs), preview or take off an installed one, or open a mod Sorcha
// cannot install on its site. Every request to a site goes through OnlineWeb, or for XIV Mod Archive through XmaClient.
internal sealed partial class SorchaWindow
{
    private static readonly string[] OnlineBodies = ["Female", "Male"];
    private const string OnlineFiltersPopup = "OnlineFilters";

    private readonly OnlineWeb web;
    private readonly XmaClient xma;
    private readonly OnlineLibrary online;
    private readonly XmaSearch xmaSearch;
    private readonly GlamourDresserMods glamourDresser;
    private string onlineBody = string.Empty;
    private string onlineRace = string.Empty;
    // An XmaSearch.Sorts key; empty is XMA's first order. Back to it at each studio open.
    private string onlineSort = string.Empty;
    // The body and race filters follow the GPose actor, so a male Au Ra is not first offered female or Lalafell mods
    // whose files would not load on him (the player can still pick Any). They are set again whenever the actor's race,
    // clan or gender changes in the studio.
    private (int Race, int Clan, int Gender)? onlineFiltersSeededFor;
    // A BodyMods label; empty for any. It starts on the body mod the character uses and follows it when that changes
    // (CharacterBodyMod), the player's own pick staying until then.
    private string onlineBodyMod = string.Empty;
    private string? onlineBodyModSeededFor;
    // Whether one of the filter popup's combos was open on the last frame, so Escape closes that combo before the popup.
    private bool onlineFilterComboOpen;
    // The filter icon's tooltip, made again only when a filter or the order changes.
    private (string Body, string BodyMod, string Race, string Sort, bool WithBodyMod)? onlineFiltersSummaryFor;
    private string onlineFiltersSummary = string.Empty;
    // The body mod the character uses (a BodyMods label, empty when unknown): a bundle's version named for it is the one a
    // click installs (BodyMods.FittingVersion) and its row says it fits, and Fit to my body fits onto it. It is detected
    // here rather than by the Online tab's filter, since an installed mod's card can open without that tab ever showing,
    // and from the actor's gender rather than the filter's, which the player may set to any.
    private string CharacterBodyMod
    {
        get
        {
            var gender = glamourer.Identity is { } identity ? OnlineCatalog.BodyFor(identity.Gender) : string.Empty;
            var mods = preview.Mods;
            var layers = preview.ActiveLayers;
            var from = ((object?)mods, (object?)layers, gender);
            if (characterBodyMod is null || from != bodyModDetectedFrom)
            {
                bodyModDetectedFrom = from;
                characterBodyMod = DetectBodyMod(mods, layers, gender);
            }
            return characterBodyMod;
        }
    }
    // Null until detected in this session (Open clears it, as the actor changes).
    private string? characterBodyMod;

    // The index of the downloaded bundle's version a click installs for the character's body mod, else -1.
    private int FittingVersion(OnlineEntry entry)
        => BodyMods.FittingVersion([.. entry.Package.Variants.Select(variant => variant.Label)], CharacterBodyMod);
    // What the last detection read, so Penumbra is asked again only when the mods, layers or gender change.
    private (object? Mods, object? Layers, string Gender) bodyModDetectedFrom;
    // The OnlineMod.Key of the selected online card; empty when none is selected.
    private string selectedOnlineKey = string.Empty;
    // SlotText by OnlineMod.Key.
    private readonly Dictionary<string, string> onlineSlotTexts = new(StringComparer.Ordinal);

    // What an online card is at the moment: its installed mod, whether that is previewed, the tryout's progress, and
    // whether it opens on its site, needs a version chosen, or can be fetched at all.
    private readonly record struct OnlineState(ModChoice? Installed, bool Active, float? Progress, bool OpensOnSite, bool Versions, bool CanFetch);

    // Whether XIV Mod Archive has mods for the part: it can be searched for it, or an XMA listing on disk has some. Its
    // tab shows only then.
    private bool HasXmaForPart()
    {
        if (selectedSection < 0)
            return false;
        if (XmaSearch.QueryFor(CurrentCategory.Category, string.Empty, string.Empty, string.Empty, string.Empty) is not null)
            return true;
        var any = new OnlineFilter(string.Empty, string.Empty, string.Empty);
        return online.Entries.Any(entry => entry.Mod.Source != ModSources.GlamourDresser && OnlineCatalog.Matches(entry.Mod, CurrentCategory.Category, any));
    }

    // Whether Glamour Dresser has a category or gear slot for the part, so its tab shows there, even before its index
    // has loaded. Never on an online-only part (Poses), which it has none for.
    private bool HasGlamourDresserForPart()
        => selectedSection >= 0 && !CurrentCategory.OnlineOnly && (CurrentCategory.Category & GlamourDresserIndex.ListedParts) != 0;

    // Gender, body mod (on the parts BodyMods applies to), race and, on XIV Mod Archive, order for the online cards, in a
    // popup under the filter icon at the search field's right, so they take no row of their own; true when one changed.
    // The filters are shared by both site tabs; Glamour Dresser's list has one order, newest first. The icon is gold
    // while a filter narrows the list, and its tooltip names the filters and order in use. A signed-in player's NSFW mods
    // come mixed with the others, with no filter of their own, since players do not search NSFW mods alone
    // (XmaSearch.Feed.cs). The filters start from the character (onlineFiltersSeededFor, SeedBodyMod) every frame the
    // tab shows, whether the popup is open or not.
    private bool DrawOnlineFilters(float scale, bool withSort)
    {
        if (glamourer.Identity is { } identity && identity != onlineFiltersSeededFor)
        {
            onlineBody = OnlineCatalog.BodyFor(identity.Gender);
            onlineRace = OnlineCatalog.RaceFor(identity.Race, identity.Clan);
            onlineFiltersSeededFor = identity;
        }
        var companion = (CurrentCategory.Category & ModCatalog.Companions) != 0;
        var changed = !companion && SeedBodyMod();
        var withBodyMod = BodyMods.AppliesTo(CurrentCategory.Category);
        var current = withSort ? Math.Max(0, Array.FindIndex(XmaSearch.Sorts, sort => sort.Key == onlineSort)) : -1;
        var narrowed = onlineBody.Length > 0 || onlineRace.Length > 0 || (withBodyMod && onlineBodyMod.Length > 0);
        var tooltip = companion ? withSort ? XmaSearch.Sorts[current].Label : "Newest first" : OnlineFiltersSummary(withBodyMod, current);
        if (IconButton(FontAwesomeIcon.Filter, tooltip, !companion && narrowed ? AccentGoldBright : null))
            ImGui.OpenPopup(OnlineFiltersPopup);
        ImGui.SetNextWindowPos(new Vector2(ImGui.GetItemRectMax().X, ImGui.GetItemRectMax().Y + StudioSpacing.Hairline * scale), ImGuiCond.Appearing, new Vector2(1f, 0f));
        if (!ImGui.BeginPopup(OnlineFiltersPopup))
        {
            onlineFilterComboOpen = false;
            return changed;
        }
        if (!onlineFilterComboOpen)
            CloseOnEscape();
        onlineFilterComboOpen = false;
        var width = 240f * scale;
        if (!companion)
        {
            changed |= FilterCombo("##SorchaOnlineBody", "Any gender", OnlineBodies, ref onlineBody, width);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Mods made for this gender");
            if (withBodyMod)
            {
                changed |= FilterCombo("##SorchaOnlineBodyMod", "Any body mod", BodyMods.Labels, ref onlineBodyMod, width);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Mods tagged for this body mod");
            }
            changed |= FilterCombo("##SorchaOnlineRace", "Any race", OnlineCatalog.Races, ref onlineRace, width);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Mods made for this race");
        }
        if (!withSort)
        {
            ImGui.EndPopup();
            return changed;
        }
        ImGui.SetNextItemWidth(width);
        if (ImGui.BeginCombo("##SorchaOnlineSort", XmaSearch.Sorts[current].Label))
        {
            onlineFilterComboOpen = true;
            CloseOnEscape();
            for (var index = 0; index < XmaSearch.Sorts.Length; index++)
            {
                if (ImGui.Selectable(XmaSearch.Sorts[index].Label, index == current) && index != current)
                {
                    onlineSort = XmaSearch.Sorts[index].Key;
                    changed = true;
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(XmaSearch.Sorts[index].Tooltip);
            }
            ImGui.EndCombo();
        }
        else if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(XmaSearch.Sorts[current].Tooltip);
        }
        ImGui.EndPopup();
        return changed;
    }

    // "Female, Au Ra, Popular": what the filter icon's popup holds now; sort is -1 where the list has one order.
    private string OnlineFiltersSummary(bool withBodyMod, int sort)
    {
        var inputs = (onlineBody, onlineBodyMod, onlineRace, onlineSort, withBodyMod);
        if (onlineFiltersSummaryFor != inputs)
        {
            onlineFiltersSummaryFor = inputs;
            var parts = new List<string> { onlineBody.Length > 0 ? onlineBody : "Any gender" };
            if (withBodyMod)
                parts.Add(onlineBodyMod.Length > 0 ? onlineBodyMod : "Any body mod");
            parts.Add(onlineRace.Length > 0 ? onlineRace : "Any race");
            if (sort >= 0)
                parts.Add(XmaSearch.Sorts[sort].Label);
            onlineFiltersSummary = $"Filters: {string.Join(", ", parts)}";
        }
        return onlineFiltersSummary;
    }

    // Sets the body mod filter to the body mod the character uses whenever that changes; true when it did.
    private bool SeedBodyMod()
    {
        var detected = CharacterBodyMod;
        if (detected == onlineBodyModSeededFor)
            return false;
        onlineBodyModSeededFor = detected;
        var changed = onlineBodyMod != detected;
        onlineBodyMod = detected;
        return changed;
    }

    // The body mod the character uses: an installed Body mod whose name BodyMods recognizes and that is on for the actor,
    // through a studio or worn layer, else in its own Penumbra collection (body mods usually stay on there).
    private string DetectBodyMod(IReadOnlyList<ModChoice> mods, IReadOnlyList<RecipeLayer> layers, string gender)
    {
        var names = mods
            .Where(mod => (mod.Categories & ModCategory.Body) != 0 && BodyMods.IsBodyModName(mod.Name))
            .Where(mod => layers.FirstOrDefault(layer => layer.ModDirectory.Equals(mod.Directory, StringComparison.OrdinalIgnoreCase)) is { } layer
                ? layer.Enabled
                : preview.IsEnabledFor(brio.Actor, mod.Directory))
            .Select(mod => mod.Name);
        return BodyMods.Detect(names, gender);
    }

    // The listed mods of one site tab for the current part that pass the search and filters: Glamour Dresser's (as their
    // link reads left them, without those an earlier session found holding no file), else every other listing's. XIV Mod
    // Archive's search applies the body mod filter itself. The part list calls this only when its view or the listings
    // change (SorchaWindow.PartList.cs).
    private IReadOnlyList<OnlineEntry> OnlineMatches(bool glamourDresserTab)
    {
        if (selectedSection < 0)
            return [];
        var bodyMod = glamourDresserTab && BodyMods.AppliesTo(CurrentCategory.Category) ? onlineBodyMod : string.Empty;
        var filter = new OnlineFilter(CompanionQuery(partSearch), onlineBody, onlineRace, bodyMod);
        return online.Entries
            .Where(entry => (entry.Mod.Source == ModSources.GlamourDresser) == glamourDresserTab && OnlineCatalog.Matches(entry.Mod, CurrentCategory.Category, filter)
                && !(glamourDresserTab && glamourDresser.IsLeftOut(entry)))
            .Select(entry => glamourDresserTab ? glamourDresser.Current(entry) : entry)
            .ToArray();
    }

    // The online card of this key: as a Glamour Dresser link read left it, in a listing, or on an XIV Mod Archive page
    // read this session. The couple test's card is in no list, but its details show while the test holds its pose
    // (SorchaWindow.CoupleTest.cs).
    private OnlineEntry? OnlineEntryByKey(string key)
        => glamourDresser.Chosen.GetValueOrDefault(key) ?? online.Entries.FirstOrDefault(entry => entry.Mod.Key == key) ?? xmaSearch.Find(key)
            ?? (coupleTestEntry?.Mod.Key == key ? coupleTestEntry : null);

    private OnlineState StateOf(OnlineEntry entry)
    {
        // Never installed: active while the character holds one of its poses (SorchaWindow.Poses.cs).
        if (IsPoseCard(entry))
            return new OnlineState(null, HoldsPoseOf(entry), PoseFetchProgress(entry),
                entry.Mod.File.IsPending ? entry.Package.Problem.Length > 0 : entry.Downloaded && entry.Package.Kind == PackageKind.Unsupported,
                false, entry.Mod.File.IsPending || entry.Downloaded || entry.Mod.File.IsDownload);
        var installed = InstalledOnline(entry, null);
        return new OnlineState(
            installed,
            IsPreviewed(installed),
            TryoutProgress(entry),
            entry.Mod.File.IsPending ? entry.Package.Problem.Length > 0 : entry.Downloaded && entry.Package.Kind == PackageKind.Unsupported,
            entry.Downloaded && entry.Package.Kind is PackageKind.Bundle or PackageKind.Textures && entry.Package.Variants.Count > 1,
            entry.Mod.File.IsPending || entry.Downloaded || entry.Mod.File.IsDownload);
    }

    // preview: false inside the details panel (CardLook.Preview).
    private bool DrawOnlineCard(OnlineEntry entry, float width, float imageHeight, float scale, bool preview = true)
    {
        var state = StateOf(entry);
        var site = entry.Mod.Source.Name;
        var picture = online.Picture(entry);
        NoteSlowPicture(entry, picture);
        if (state.Installed is { } installed)
            NoteTryoutPicture(installed, picture);
        var checking = state.Progress is null && state.Installed is null && (xmaSearch.IsChecking(entry) || glamourDresser.IsChecking(entry));
        var (icon, tooltip, color) =
            state.Progress is not null || checking ? (default(FontAwesomeIcon), string.Empty, (System.Numerics.Vector4?)null)
            : state.Active ? (FontAwesomeIcon.EyeSlash, "Take it off your character", Success)
            : state.Installed is not null ? (FontAwesomeIcon.Eye, "Preview on your character", null)
            : state.OpensOnSite ? (FontAwesomeIcon.ExternalLinkAlt, $"Open on {site}", Muted)
            : IsPoseCard(entry) && HasPoses(entry) ? (FontAwesomeIcon.Eye, "Pose your character", null)
            : state.Versions && FittingVersion(entry) < 0 ? (FontAwesomeIcon.List, "Choose which version to try", null)
            : !state.CanFetch ? (default(FontAwesomeIcon), string.Empty, null)
            : IsPoseCard(entry) ? (FontAwesomeIcon.Download, $"Download from {entry.Mod.FileSite} and pose", null)
            : (FontAwesomeIcon.Download, entry.Downloaded ? "Install and preview" : $"Download from {entry.Mod.FileSite} and preview", null);
        return DrawCard(
            $"Online{entry.Mod.Key}",
            new CardLook(entry.Title, picture, entry.Mod.Parts, state.Active, detailsOpen && entry.Mod.Key == selectedOnlineKey,
                OnlineSummary(entry, state), state.Progress, icon, tooltip, color, () => LargeOnlinePicture(entry), preview,
                PictureComing: online.PictureComing(entry), ActionChecking: checking),
            width,
            imageHeight,
            scale,
            () => RunOnlineAction(entry));
    }

    // The mod page's first picture (1920x1080) for the hover preview, once the player opened the card in this session or
    // an earlier one; the details panel fetched it then and OnlineLibrary keeps it on disk, so this costs no request.
    // Null otherwise: the preview keeps the card's thumbnail.
    private string? LargeOnlinePicture(OnlineEntry entry)
        => xmaSearch.KnownPicture(entry) is { } url ? online.PagePicture(entry, url) : null;

    // Online cards' hover texts by mod key, each kept while its entry, its state and whether the item names have loaded
    // (SlotText) stay the same: every card is drawn every frame, but the text shows on hover only.
    private const int MaxOnlineSummaries = 512;
    private readonly Dictionary<string, (OnlineEntry Entry, OnlineState State, bool Slots, string Text)> onlineSummaries = new(StringComparer.Ordinal);

    private string OnlineSummary(OnlineEntry entry, OnlineState state)
    {
        var slots = glamourer.GearNames is not null;
        if (onlineSummaries.TryGetValue(entry.Mod.Key, out var known) && ReferenceEquals(known.Entry, entry) && known.State == state && known.Slots == slots)
            return known.Text;
        if (onlineSummaries.Count >= MaxOnlineSummaries)
            onlineSummaries.Clear();
        var text = BuildOnlineSummary(entry, state);
        onlineSummaries[entry.Mod.Key] = (entry, state, slots, text);
        return text;
    }

    // The hover preview's lines: who made it where, what it is made for, then its state or size.
    private string BuildOnlineSummary(OnlineEntry entry, OnlineState state)
    {
        var mod = entry.Mod;
        var status = state.Progress is { } progress ? $"{TryoutStageText} {progress * 100:0}%"
            : state.Active ? "On your character"
            : state.Installed is not null ? "Installed"
            : state.OpensOnSite ? $"Opens on {mod.Source.Name}"
            : entry.Downloaded && entry.Package.Kind == PackageKind.Poses ? entry.Package.Variants.Count == 1 ? "1 pose" : $"{entry.Package.Variants.Count} poses"
            : state.Versions ? $"{entry.Package.Variants.Count} versions"
            : !state.CanFetch ? "Not downloaded"
            : mod.File.Bytes > 0 ? OnlineCatalog.Size(mod.File.Bytes)
            : string.Empty;
        var lines = new List<string>
        {
            $"by {OnlineCatalog.DisplayText(mod.Author)} on {mod.Source.Name}",
            $"{mod.BaseModel}  |  {OnlineCatalog.RaceSummary(mod.Races)}",
        };
        if (SlotText(mod) is { Length: > 0 } slots)
            lines.Add(slots);
        if (status.Length > 0)
            lines.Add(status);
        return string.Join('\n', lines);
    }

    // "Slot: Hands" for a gear card whose affects text names game items (GearSlots), else empty. Worked out once per card,
    // after the item names have loaded, since the hover preview asks every frame.
    private string SlotText(OnlineMod mod)
    {
        if ((mod.Parts & (ModCategory.Clothing | ModCategory.Piercings)) == 0 || mod.Affects.Length == 0)
            return string.Empty;
        if (onlineSlotTexts.TryGetValue(mod.Key, out var known))
            return known;
        if (glamourer.GearNames is not { } names)
            return string.Empty;
        var slots = names.Find(mod.Affects);
        var text = slots == ModCategory.None ? string.Empty
            : $"{(System.Numerics.BitOperations.PopCount((uint)slots) > 1 ? "Slots" : "Slot")}: {GearSlots.Describe(slots)}";
        onlineSlotTexts[mod.Key] = text;
        return text;
    }

    // The card's click: its details, with its installed mod's settings when it is installed.
    private void SelectOnline(OnlineEntry entry)
        => ToggleDetails($"Online{entry.Mod.Key}", () =>
        {
            if (selectedOnlineKey != entry.Mod.Key)
                ClearSelectedMod();
            selectedOnlineKey = entry.Mod.Key;
            if (InstalledOnline(entry, null) is { } installed)
                SelectMod(installed);
        });

    // The card's action icon, and the details panel's main button.
    private bool RunOnlineAction(OnlineEntry entry)
    {
        if (selectedOnlineKey != entry.Mod.Key)
            ClearSelectedMod();
        selectedOnlineKey = entry.Mod.Key;
        if (IsPoseCard(entry))
            return RunPoseAction(entry);
        // A tryout installed before Sorcha updated mods is updated before it goes on (SorchaWindow.TryoutUpdate.cs).
        if (InstalledOnline(entry, null) is { } installed)
            return UpdateInstalledTryout(entry, installed, null) || ToggleMod(installed);
        // Opens the player's own browser; the page is on the source's own host (OnlineCatalog refuses any other).
        if (entry.Mod.File.IsPending && entry.Package.Problem.Length > 0)
        {
            Util.OpenLink(entry.Mod.PageUrl);
            return false;
        }
        if (entry.Mod.File.IsPending || !entry.Downloaded && entry.Mod.File.IsDownload)
            return StartTryout(entry, null);
        // A listing on disk without its file; such a card has no action icon and no main button (CanFetch).
        if (!entry.Downloaded)
            return false;
        switch (entry.Package.Kind)
        {
            case PackageKind.Bundle or PackageKind.Textures when entry.Package.Variants.Count == 1:
                return StartTryout(entry, entry.Package.Variants[0]);
            case PackageKind.Bundle or PackageKind.Textures when FittingVersion(entry) is >= 0 and var fitting:
                return StartTryout(entry, entry.Package.Variants[fitting]);
            case PackageKind.Bundle or PackageKind.Textures:
                // Its details list the versions.
                detailsOpen = true;
                return false;
            case PackageKind.Unsupported:
                Util.OpenLink(entry.Mod.PageUrl);
                return false;
            default:
                return StartTryout(entry, null);
        }
    }

    // The details panel of an online card: the mod page's pictures (the card's thumbnail until they load), the main
    // action, the mods an installed recolor needs (SorchaWindow.Requirements.cs), what it is made for, versions, the creator's description and tags, the
    // installed mod's settings, then the mods its description links to (XmaSearch.Linked.cs) and the page's similar mods.
    // Once the mod is installed the description folds under a Description header, folded for each new selection: the
    // player comes back for the settings under it, and a long description would push them out of view.
    private void DrawOnlineDetail(OnlineEntry entry, float scale)
    {
        var mod = entry.Mod;
        var state = StateOf(entry);
        var site = mod.Source.Name;
        var view = mod.Source == ModSources.XivModArchive ? xmaSearch.DetailsFor(entry) : null;
        var (picture, coming, pictures) = PagePicture(entry, view, online.Picture(entry), online.PictureComing(entry));
        DrawDetailsPicture(new CardLook(entry.Title, picture, mod.Parts, false, false, string.Empty, state.Progress, PictureComing: coming),
            scale, pictures);

        ImGui.Spacing();
        DrawOnlineActions(entry, state, site, view?.Details);
        if (state.Installed is { } installedMod)
            DrawRequirement(installedMod);

        DrawOnlineByline(mod);
        if ((entry.Downloaded || mod.File.IsPending) && entry.Package.Kind == PackageKind.Unsupported && entry.Package.Problem.Length > 0)
        {
            WrappedText(Warning, entry.Package.Problem);
        }
        if (state.Versions)
            DrawOnlineVersions(entry);
        if (IsPoseCard(entry))
            DrawPoseDetail(entry);

        if (view is { } details)
        {
            if (state.Installed is null)
                DrawXmaText(entry, details);
            else
                DrawDescriptionFold(entry, details);
        }
        else if (state.Installed is null && mod.Affects.Length > 0)
            ImGui.TextWrapped(OnlineCatalog.DisplayText(mod.Affects));

        // Options, gear and emote controls of the installed version the player last clicked, as on an installed card. A
        // bundle's version rows select their own mod, so this follows the row, not the bundle's first installed version.
        if (SelectedOnlineVersion(entry, state) is { } installed)
        {
            ImGui.Spacing();
            DrawModDetail(installed.Mod, installed.Siblings);
        }

        if (view is not null)
            DrawPageMods(entry, view, scale);
    }

    // The panel's picture from the mod page's pictures (view), the one detailsPicture points at, else the card's own
    // (fallback, fallbackComing while it is on its way). Coming: the picture on screen is on its way (the frame's
    // spinner): fetched from the site, size-checked or loaded. Count: the page's pictures, for the arrows and dots.
    private (string? Picture, bool Coming, int Count) PagePicture(OnlineEntry entry, XmaSearch.DetailsView? view, string? fallback, bool fallbackComing)
    {
        var pictures = view?.Details?.Pictures ?? [];
        if (pictures.Length == 0)
            return (fallback, fallbackComing, 0);
        detailsPicture = Math.Clamp(detailsPicture, 0, pictures.Length - 1);
        var url = pictures[detailsPicture];
        var picture = online.PagePicture(entry, url);
        var coming = picture is null ? online.PictureComing(entry, url) : PictureLoading(picture);
        // The first page picture replaces the card's own only once its texture is drawable. Between its download and that,
        // the size check and the texture load take a few frames, during which the panel would show its empty frame and the
        // picture would flicker.
        if (detailsPicture == 0 && GetTexture(picture)?.GetWrapOrDefault() is null)
            return (fallback, coming || fallbackComing, pictures.Length);
        return (picture, coming, pictures.Length);
    }

    // The mod's creator, base model, races, slots and file size; its version and update day as the tooltip.
    private void DrawOnlineByline(OnlineMod mod)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, Muted);
        var size = mod.File.Bytes > 0 ? $"  |  {OnlineCatalog.Size(mod.File.Bytes)}" : string.Empty;
        var slots = SlotText(mod) is { Length: > 0 } slotText ? $"  |  {slotText}" : string.Empty;
        ImGui.TextWrapped($"by {OnlineCatalog.DisplayText(mod.Author)}  |  {mod.BaseModel}  |  {OnlineCatalog.RaceSummary(mod.Races)}{slots}{size}");
        ImGui.PopStyleColor();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(mod.Version.Length > 0 ? $"Version {OnlineCatalog.DisplayText(mod.Version)}, updated {mod.Updated:yyyy-MM-dd}" : $"Updated {mod.Updated:yyyy-MM-dd}");
    }

    // An installed mod's page description under a Description header, folded for each new selection.
    private void DrawDescriptionFold(OnlineEntry entry, XmaSearch.DetailsView view)
    {
        ImGui.Spacing();
        if (DrawFoldHeader("Description", descriptionOpen, null))
            descriptionOpen = !descriptionOpen;
        if (descriptionOpen)
            DrawXmaText(entry, view);
    }

    // Under the mod's settings: the mods its page's description links to (XmaSearch.Linked.cs), then the page's similar
    // mods.
    private void DrawPageMods(OnlineEntry entry, XmaSearch.DetailsView view, float scale)
    {
        // Not filtered: a link is usually the mod this one needs, whatever body it was made for.
        if (view.Details is { } page && xmaSearch.LinkedFor(entry, page) is { Count: > 0 } linked)
            DrawModCards("LINKED MODS", linked, scale);

        // Under the list's body and race filters, like the list's own cards.
        var filter = new OnlineFilter(string.Empty, onlineBody, onlineRace);
        var fitting = view.Similar.Where(similar => OnlineCatalog.Matches(similar.Mod, similar.Mod.Parts, filter)).ToArray();
        if (fitting.Length > 0)
            DrawSimilarMods(fitting, scale);
    }

    // The selected mod when it is one of this card's installed versions, with the card's other installed versions. When
    // none is selected (Remove just deleted the selected version, or a tryout cleared the selection), the card's own
    // installed version (InstalledOnline: the one on the character, else the first) is selected, so its settings and
    // Remove from Penumbra show without another click. Not while a tryout runs: its arrival is selected when it is shown.
    private (ModChoice Mod, ModChoice[] Siblings)? SelectedOnlineVersion(OnlineEntry entry, OnlineState state)
    {
        ModChoice[] versions = !state.Versions ? state.Installed is { } only ? [only] : []
            : entry.Package.Variants.Select(variant => InstalledOnline(entry, variant)).OfType<ModChoice>().ToArray();
        if (versions.FirstOrDefault(version => IsSelectedMod(selectedModDirectory, version.Directory)) is not { } selected)
        {
            if (state.Installed is not { } shown || tryout is not null)
                return null;
            selected = shown;
            SelectMod(selected);
        }
        return (selected, versions.Where(version => !ReferenceEquals(version, selected)).ToArray());
    }

    // The mod page's similar mods (read with it, no extra request) as cards in the panel's own grid.
    private void DrawSimilarMods(IReadOnlyList<OnlineEntry> similar, float scale) => DrawModCards("SIMILAR MODS", similar, scale);

    // Cards in the details panel's own grid under a heading: a click opens their details in place of this mod's, their
    // icon installs and previews like a list card's. The heading scopes the cards' ids, since a mod can be both linked
    // and similar.
    private void DrawModCards(string heading, IReadOnlyList<OnlineEntry> cards, float scale)
    {
        ImGui.Spacing();
        ImGui.TextColored(AccentGold, heading);
        ImGui.PushID(heading);
        DrawCardGrid(cards, scale, (entry, width, imageHeight, cardScale) => DrawOnlineCard(entry, width, imageHeight, cardScale, preview: false), SelectOnline);
        ImGui.PopID();
    }

    // One row: the main action filling it, and an icon that opens the mod's page in the player's own browser (the page
    // is on the source's own host; OnlineCatalog refuses any other). A mod with no main action gets the page as a
    // button. With an XMA page's details, the main action also gets the mods its description calls required
    // (SorchaWindow.RequiredMods.cs).
    private void DrawOnlineActions(OnlineEntry entry, OnlineState state, string site, XmaSearch.Details? details)
    {
        var label =
            state.Active ? "Take it off"
            : state.Installed is not null ? "Preview on your character"
            : state.OpensOnSite || state.Versions || !state.CanFetch ? null
            : IsPoseCard(entry) ? HasPoses(entry) ? "Pose your character" : "Download and pose"
            : entry.Downloaded ? "Install and preview" : "Download and preview";
        // Beside the working mark only the share done, since the player just clicked the download; the stage is its tooltip.
        var progress = state.Progress is { } share ? new Working(IsPoseCard(entry) ? "Downloading" : TryoutStageText, $"{share * 100:0}%") : null;
        if (label is null && progress is null)
        {
            if (state.OpensOnSite ? PrimaryButton($"Open on {site}", ButtonHeight.Row) : SecondaryButton($"Open on {site}", ButtonHeight.Row))
                Util.OpenLink(entry.Mod.PageUrl);
            return;
        }
        ImGui.BeginDisabled(state.Progress is not null || (IsPoseCard(entry) ? poseFetch is not null : tryout is not null && state.Installed is null));
        if (PrimaryButton(label ?? "##Progress", ButtonHeight.Row, ImGui.GetContentRegionAvail().X - HeightOf(ButtonHeight.Row) - ImGui.GetStyle().ItemSpacing.X,
                progress))
            RunOnlineActionWithRequired(entry, state.Installed is null ? details : null);
        if (state.Installed is null)
            DrawRequiredTooltip(entry, details);
        ImGui.EndDisabled();
        ImGui.SameLine();
        if (IconButton(FontAwesomeIcon.ExternalLinkAlt, $"Open on {site}"))
            Util.OpenLink(entry.Mod.PageUrl);
    }

    // The second level of an XIV Mod Archive card: its page's description (paragraphs, headings and links kept, SiteText)
    // and tags, read once when the card is first opened (XmaSearch.DetailsFor); its pictures are the panel's picture
    // above.
    private void DrawXmaText(OnlineEntry entry, XmaSearch.DetailsView view)
    {
        ImGui.Spacing();
        if (view.Details is not { } details)
        {
            if (view.Loading)
            {
                WorkingText("Loading its page");
                return;
            }
            WrappedText(Warning, view.Problem);
            if (SecondaryButton("Try again##XmaDetails", ButtonHeight.Row, FitWidth("Try again")))
                xmaSearch.RetryDetails(entry);
            return;
        }
        SiteText.Draw(details.Text);
        if (details.Tags.Length > 0)
        {
            ImGui.Spacing();
            WrappedText(Muted, OnlineCatalog.DisplayText(string.Join(", ", details.Tags)));
        }
    }

    // A bundle's versions as framed rows like the picker rows, so they read as buttons: the version's name on the left,
    // cut to fit; on the right its size or state, and the card's icon
    // for what a click does (download, preview, take off), in the card's colors. The one on the character keeps the
    // selection background. A version named for the character's body mod says so before its size.
    private void DrawOnlineVersions(OnlineEntry entry)
    {
        ImGui.Spacing();
        var busy = tryout is not null;
        var width = ImGui.GetContentRegionAvail().X;
        var height = HeightOf(ButtonHeight.Row);
        var padding = ImGui.GetStyle().FramePadding;
        var draw = ImGui.GetWindowDrawList();
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(ImGui.GetStyle().ItemSpacing.X, RowGap));
        foreach (var variant in entry.Package.Variants)
        {
            var installed = InstalledOnline(entry, variant);
            var active = IsPreviewed(installed);
            var fits = BodyMods.Fits(variant.Label, CharacterBodyMod) ? $"fits your {CharacterBodyMod}" : null;
            var (icon, state, action, iconColor) =
                active ? (FontAwesomeIcon.EyeSlash, "on your character", "Take it off your character", Success)
                : installed is not null ? (FontAwesomeIcon.Eye, "installed", "Preview on your character", AccentGoldBright)
                : (FontAwesomeIcon.Download, fits is null ? OnlineCatalog.Size(variant.Bytes) : $"{fits}  |  {OnlineCatalog.Size(variant.Bytes)}",
                    "Install and preview", AccentGoldBright);
            var disabled = busy && installed is null;
            // Drawn over the frame by hand, so the disabled dimming is applied here too.
            var alpha = disabled ? ImGui.GetStyle().DisabledAlpha : 1f;
            uint Color(Vector4 color) => ImGui.GetColorU32(color with { W = color.W * alpha });

            ImGui.PushID(variant.Entry);
            var start = ImGui.GetCursorScreenPos();
            ImGui.BeginDisabled(disabled);
            if (active)
                ImGui.PushStyleColor(ImGuiCol.Button, SelectionBackground);
            var clicked = SurfaceButton("##Version", new Vector2(width, height));
            if (active)
                ImGui.PopStyleColor();
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip(disabled ? $"{variant.Label}\nAfter the current download" : $"{variant.Label}\n{action}");
            ImGui.PopID();
            if (clicked)
            {
                if (installed is not null)
                {
                    if (!UpdateInstalledTryout(entry, installed, null))
                        ToggleMod(installed);
                }
                else
                    StartTryout(entry, variant);
            }

            // The icon in a row-high square at the right, like the picker rows' chevron; the state ends at that square.
            DrawIconCentered(draw, icon, start + new Vector2(width - height / 2f, height / 2f), Color(iconColor));
            var stateSize = ImGui.CalcTextSize(state);
            var stateStart = new Vector2(start.X + width - height - stateSize.X, start.Y + padding.Y);
            draw.AddText(stateStart, Color(Muted), state);
            draw.PushClipRect(start, new Vector2(stateStart.X - padding.X, start.Y + height), true);
            draw.AddText(start + padding, ImGui.GetColorU32(ImGuiCol.Text, alpha), variant.Label);
            draw.PopClipRect();
        }
        ImGui.PopStyleVar();
    }

    private bool FilterCombo(string id, string anyLabel, IReadOnlyList<string> values, ref string value, float width)
    {
        ImGui.SetNextItemWidth(width);
        if (!ImGui.BeginCombo(id, value.Length == 0 ? anyLabel : value))
            return false;
        onlineFilterComboOpen = true;
        CloseOnEscape();
        var changed = false;
        if (ImGui.Selectable(anyLabel, value.Length == 0))
        {
            value = string.Empty;
            changed = true;
        }
        foreach (var option in values)
        {
            if (!ImGui.Selectable(option, value == option))
                continue;
            value = option;
            changed = true;
        }
        ImGui.EndCombo();
        return changed;
    }
}
