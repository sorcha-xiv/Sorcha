using System.Diagnostics;

namespace Sorcha;

// One click on an XIV Mod Archive card (SorchaWindow.Online.cs) installs the mod and previews it: a card read from a
// search page first reads its mod page for the file (XmaSearch.ResolveAsync), OnlineLibrary downloads it, checks the
// package and takes the chosen version out of a bundle, Penumbra's importer installs it, the arrival is matched by
// the package's mod name (AdvanceArrivals), filed under "Sorcha tryouts" in Penumbra's mod list and previewed. A
// tattoo shared as a loose texture is built into a modpack on the way (TattooBuilder), from the skin textures read at
// the click. A mod already installed under that name is previewed at once instead, so going back and forth between
// two mods costs one install each. One tryout runs at a time. Only an arrival claimed here enters the TryoutLedger,
// which is what lets the player remove it again (SorchaWindow.TryoutRemoval.cs). A mod made before Dawntrail is updated
// and installed again before it is shown (SorchaWindow.TryoutUpdate.cs). A shared look's download
// (SorchaWindow.SharedDownloads.cs) runs the same way but is only installed and filed, never previewed: its
// TryoutFinish hears the outcome instead.
// Penumbra reports neither a rejected package nor progress over IPC: the install part of the bar is an estimate from
// the package size, and every install has a time limit.
internal sealed partial class SorchaWindow
{
    private enum TryoutStage
    {
        Preparing,
        Installing,
        // Installed, its files being checked and, for a mod made before Dawntrail, updated (SorchaWindow.TryoutUpdate.cs).
        Updating,
    }

    // What an install-only tryout reports instead of previewing: the installed mod, or the player's message on failure.
    // SharedName is the package the shared look asks for, which picks its version of a bundle; RequiredName, when set,
    // also refuses a package under any other name.
    private sealed record TryoutFinish(string BodyMod, string SharedName, string? RequiredName, Action<ModChoice> Arrived, Action<string> Failed);

    // over: the installed mod that needs this one (SorchaWindow.NeededMods.cs, SorchaWindow.RequiredMods.cs), previewed
    // over it once it arrives; null for a card's own tryout. finish: set for an install-only tryout.
    private sealed class Tryout(OnlineEntry entry, string? over, TryoutFinish? finish = null)
    {
        public OnlineEntry Entry { get; } = entry;
        public string? Over { get; } = over;
        public TryoutFinish? Finish { get; } = finish;
        public CancellationTokenSource Cancellation { get; } = new();
        public TryoutStage Stage { get; set; }
        public Task<PreparedPackage>? Preparing { get; set; }
        public PreparedPackage? Package { get; set; }
        public long Started { get; } = Stopwatch.GetTimestamp();
        public long StageStarted { get; set; } = Stopwatch.GetTimestamp();
        // Written by the preparing thread, 0 to 1.
        public double PrepareProgress;
        // Set by the preparing thread once a tattoo's loose texture is being built into a mod (TattooBuilder).
        public bool Building;
        public bool BuildingShown { get; set; }
        // The Updating stage: the arrival's directory, the pack DawntrailUpgrade writes (null when nothing needed it), and
        // whether the package now installing is that updated pack. Updating is set by the updating thread once it starts.
        public string Arrived { get; set; } = string.Empty;
        // Set when an installed mod's click started the update rather than an install (UpdateInstalledTryout).
        public ModChoice? Replaces { get; init; }
        public Task<string?>? Update { get; set; }
        public bool Updated { get; set; }
        public bool Updating;
        public bool UpdatingShown { get; set; }
    }

    // A later studio session has its own error line and collection offer. Background progress cannot clear them.
    private void SetTryoutAction(Tryout? current, string message, bool success)
    {
        if (current?.Finish is null || ReferenceEquals(sharedDownload?.Target, studioTarget))
            SetAction(message, success);
    }

    // The folder in Penumbra's mod list that holds the mods installed by trying them. They stay there, installed,
    // until the player removes them.
    private const string TryoutFolder = "Sorcha tryouts";
    private static readonly TimeSpan TryoutBaseLimit = TimeSpan.FromSeconds(30);
    // The time limit allows this slow an install; the progress estimate expects this fast a one.
    private const double TryoutSlowestBytesPerSecond = 10_000_000;
    private const double TryoutExpectedBytesPerSecond = 40_000_000;

    private Tryout? tryout;
    // Packages Penumbra had queued when Sorcha stopped waiting for them (the studio closed, or the time limit passed).
    // Penumbra still installs them, so FileLateTryouts files each one at the first catalog reload that finds it. Kept
    // for the plugin's lifetime: after a restart, a late one stays where Penumbra put it.
    private readonly List<(string ModName, string? Picture)> lateTryouts = [];
    // Builds a tattoo's loose texture into a modpack for this character (TattooBuilder).
    private readonly TattooBuilder tattooBuilder;

    // 0 to 1 for the entry's card, or null when no tryout of it is running. Checking the file fills the first
    // third; the install part approaches 0.95 at the expected speed and never stops moving.
    private float? TryoutProgress(OnlineEntry entry)
    {
        if (tryout is not { } current || current.Entry.Mod.Key != entry.Mod.Key)
            return null;
        if (current.Stage == TryoutStage.Preparing)
            return 0.03f + 0.27f * (float)Volatile.Read(ref current.PrepareProgress);
        var expected = 1 + current.Package!.Bytes / TryoutExpectedBytesPerSecond;
        var elapsed = Stopwatch.GetElapsedTime(current.StageStarted).TotalSeconds;
        // An update takes seconds, then the updated pack installs over the last part of the bar.
        var (from, to) = current.Stage == TryoutStage.Updating ? (0.6f, 0.9f) : current.Updated ? (0.9f, 0.97f) : (0.3f, 0.95f);
        return from + (to - from) * (float)(1 - Math.Exp(-elapsed / expected));
    }

    private string TryoutStageText => tryout is not { } current ? "Checking"
        : current.Stage == TryoutStage.Updating ? Volatile.Read(ref current.Updating) ? "Updating" : current.Replaces is null ? "Installing" : "Checking"
        : current.Stage == TryoutStage.Installing ? "Installing"
        : Volatile.Read(ref current.Building) ? "Building"
        : current.Entry.Downloaded ? "Checking" : "Downloading";

    // The installed mod for the entry (one version of it when variant is given), or null when it is not installed.
    // Without a variant, a bundle's version on the character comes first, so the card's icon, its main button and a click
    // on it act on what the character shows rather than on the first installed version.
    private ModChoice? InstalledOnline(OnlineEntry entry, PackageVariant? variant)
    {
        if (variant is not null)
            return online.KnownName(entry, variant) is { } name ? ModNamed(name) : null;
        ModChoice? first = null;
        foreach (var name in online.KnownNames(entry))
        {
            if (ModNamed(name) is not { } mod)
                continue;
            if (IsPreviewed(mod))
                return mod;
            first ??= mod;
        }
        return first;
    }

    private IReadOnlyList<ModChoice>? modsByNameSource;
    private Dictionary<string, ModChoice> modsByName = new(StringComparer.OrdinalIgnoreCase);

    // Penumbra names an imported mod after the package's own name (meta.json or TTMPL.mpl, Penumbra 1.7.2.1
    // TexToolsImporter); ModPackage trims it, so names compare trimmed and ignoring case. Rebuilt only when
    // Penumbra's catalog was reloaded; the XIV Mod Archive cards ask for every card on every frame.
    private ModChoice? ModNamed(string name)
    {
        var mods = preview.Mods;
        if (!ReferenceEquals(mods, modsByNameSource))
        {
            modsByName = mods
                .GroupBy(mod => mod.Name.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
            modsByNameSource = mods;
        }
        return modsByName.GetValueOrDefault(name.Trim());
    }

    // over: see Tryout. Such a tryout keeps the details of the mod that needs it on screen. finish: see Tryout; such a
    // tryout leaves the studio's selection alone.
    private bool StartTryout(OnlineEntry entry, PackageVariant? variant, string? over = null, TryoutFinish? finish = null)
    {
        var ownsSelection = over is null && finish is null;
        if (ownsSelection)
            selectedOnlineKey = entry.Mod.Key;
        if (finish?.RequiredName is null && InstalledOnline(entry, variant) is { } installed)
        {
            if (finish is null)
                return UpdateInstalledTryout(entry, installed, over) || ShowArrival(over, installed);
            finish.Arrived(installed);
            return true;
        }
        if (tryout is not null)
        {
            SetAction($"Sorcha is still getting {tryout.Entry.Title}. Try this one when it is done.", false);
            return false;
        }

        var current = new Tryout(entry, over, finish);
        // A tattoo may turn out to be a loose texture, which is laid over the skin the character has now; Penumbra is
        // asked for that skin here, on the framework thread. Not for another player's look, whose skin is not this one.
        var tattoo = finish is null && OnlineLibrary.TakesLooseTextures(entry.Mod) ? new TattooRequest(tattooBuilder, SlowStep.Measure(log, "tryout.skin-textures", () => preview.BodySkinTextures(brio.Actor)), () => Volatile.Write(ref current.Building, true))
            : null;
        current.Preparing = PrepareTryoutAsync(entry, variant, tattoo, finish?.BodyMod ?? CharacterBodyMod, finish?.SharedName,
            value => Volatile.Write(ref current.PrepareProgress, value), current.Cancellation.Token);
        tryout = current;
        if (ownsSelection)
            ClearSelectedMod();
        // A card whose file is not known yet may turn out to come from Heliosphere, Mega, Google Drive or Patreon, so it names
        // no site.
        SetTryoutAction(current, entry.Downloaded ? $"Checking {entry.Title}"
            : entry.Mod.File.IsPending ? $"Downloading {entry.Title}"
            : $"Downloading {entry.Title} from {entry.Mod.FileSite}", true);
        Trace("tryout.start", true, entry.Downloaded
            ? $"Mod {entry.Mod.Key}: checking a {entry.Package.Kind} package of {OnlineCatalog.Size(entry.Mod.File.Bytes)}."
            : $"Mod {entry.Mod.Key}: downloading its package from {entry.Mod.FileSite}.");
        return true;
    }

    private async Task<PreparedPackage> PrepareTryoutAsync(OnlineEntry entry, PackageVariant? variant, TattooRequest? tattoo, string bodyMod,
        string? sharedName, Action<double> progress, CancellationToken cancellation)
    {
        // XMA's search cards name no file until the mod page is read; Glamour Dresser's linked cards until the link is.
        if (entry.Mod.Source == ModSources.GlamourDresser)
            entry = await glamourDresser.ResolveAsync(entry, cancellation).ConfigureAwait(false);
        else if (entry.Mod.File.IsPending)
            entry = await xmaSearch.ResolveAsync(entry, cancellation).ConfigureAwait(false);
        try
        {
            return await online.PrepareAsync(entry, variant, progress, cancellation, tattoo, bodyMod, sharedName).ConfigureAwait(false);
        }
        finally
        {
            // A search page's card and a link read's card are in no listing, so OnlineLibrary's reload does not show what
            // the download holds.
            if (entry.Mod.Source == ModSources.XivModArchive)
                xmaSearch.Refresh(entry);
            else if (entry.Mod.Source == ModSources.GlamourDresser)
                glamourDresser.Refresh(entry);
        }
    }

    // Runs every frame during a tryout: hands a checked package to Penumbra and enforces the time limit.
    // The arrival itself is matched in AdvanceArrivals.
    private void AdvanceTryout()
    {
        if (tryout is not { } current)
            return;
        if (current.Stage == TryoutStage.Preparing)
        {
            if (!current.Preparing!.IsCompleted)
            {
                if (Volatile.Read(ref current.Building) && !current.BuildingShown)
                {
                    current.BuildingShown = true;
                    SetAction($"Building {current.Entry.Title} for your character's skin", true);
                }
                return;
            }
            if (!current.Preparing.IsCompletedSuccessfully)
            {
                var error = current.Preparing.Exception?.GetBaseException();
                // The versions are listed in the card's details, unless the player went on to another card meanwhile.
                if (error is ChooseVersionException && current is { Over: null, Finish: null } && selectedOnlineKey == current.Entry.Mod.Key)
                    detailsOpen = true;
                FailTryout(error is InvalidDataException or ChooseVersionException ? error.Message : $"{current.Entry.Title} could not be prepared.", error?.GetType().Name ?? "Canceled");
                return;
            }

            var package = current.Preparing.Result;
            // The selected variant's own metadata is available only after preparation. Check it
            // before either reusing an installed copy or handing the package to Penumbra.
            if (!SharedModMatch.AcceptsPackage(current.Finish?.RequiredName, package.ModName))
            {
                FailTryout($"The package for {current.Entry.Title} did not match the shared mod.", "Shared package name mismatch");
                return;
            }
            current.Package = package;
            // A version installed earlier, by Sorcha or by hand, is not installed twice.
            if (ModNamed(package.ModName) is { } existing)
            {
                tryout = null;
                if (current.Finish is not null || !UpdateInstalledTryout(current.Entry, existing, current.Over))
                    FinishTryout(current, existing);
                return;
            }
            if (!preview.InstallPackage(package.Path))
            {
                FailTryout("Penumbra did not accept the package. Check that Penumbra is running.", "InstallMod refused");
                return;
            }
            current.Stage = TryoutStage.Installing;
            current.StageStarted = Stopwatch.GetTimestamp();
            SetTryoutAction(current, $"Installing {current.Entry.Title}", true);
            Trace("tryout.install", true, $"Mod {current.Entry.Mod.Key}: Penumbra queued {OnlineCatalog.Size(package.Bytes)} after {Stopwatch.GetElapsedTime(current.Started).TotalMilliseconds:F0} ms of checks.");
            return;
        }
        if (current.Stage == TryoutStage.Updating)
        {
            AdvanceTryoutUpdate(current);
            return;
        }

        var limit = TryoutBaseLimit + TimeSpan.FromSeconds(current.Package!.Bytes / TryoutSlowestBytesPerSecond);
        if (Stopwatch.GetElapsedTime(current.StageStarted) > limit)
        {
            RememberLateTryout(current);
            FailTryout($"Penumbra did not install {current.Entry.Title} within {limit.TotalSeconds:F0} seconds. Penumbra's import window may say why.", "time limit");
        }
    }

    // A shared install has no card on screen to request a thumbnail for.
    private string? TryoutPicture(Tryout current)
        => current.Finish is null ? online.Picture(current.Entry) : current.Entry.ThumbnailPath;

    private void RememberLateTryout(Tryout current)
    {
        if (current is { Stage: TryoutStage.Installing, Package: { } package })
            lateTryouts.Add((package.ModName, TryoutPicture(current)));
    }

    // After a catalog reload: records and files the late tryouts that have arrived since, like ClaimTryoutArrival.
    private void FileLateTryouts()
    {
        for (var index = lateTryouts.Count - 1; index >= 0; index--)
        {
            var (name, picture) = lateTryouts[index];
            if (ModNamed(name) is not { } mod)
                continue;
            lateTryouts.RemoveAt(index);
            if (tryoutLedger.Contains(mod.Directory))
                continue;
            RecordTryout(mod, picture);
            var filed = preview.MoveInLibrary(mod, TryoutFolder);
            Trace("tryout.late", filed, filed
                ? $"A tryout that installed after Sorcha stopped waiting was filed under {TryoutFolder}."
                : $"A tryout that installed after Sorcha stopped waiting could not be filed under {TryoutFolder}.");
        }
    }

    // Called by AdvanceArrivals with the mods that just arrived: the one the running tryout waits for is recorded, filed
    // and previewed.
    private void ClaimTryoutArrival(IReadOnlyList<ModChoice> arrived)
    {
        if (tryout is not { Stage: TryoutStage.Installing, Package: { } package } current
            || arrived.LastOrDefault(mod => string.Equals(mod.Name.Trim(), package.ModName, StringComparison.OrdinalIgnoreCase)) is not { } mod)
            return;

        // Recorded and filed before anything else, so a tryout stopped while it is being updated stays removable.
        RecordTryout(mod, TryoutPicture(current));
        var filed = preview.MoveInLibrary(mod, TryoutFolder);
        Trace("tryout.installed", filed, $"Mod {current.Entry.Mod.Key}: {(current.Updated ? "its update " : string.Empty)}installed {Stopwatch.GetElapsedTime(current.StageStarted).TotalMilliseconds:F0} ms after the request"
            + (filed ? $", filed under {TryoutFolder}." : $"; Penumbra did not file it under {TryoutFolder}."));
        if (current.Updated)
        {
            dawntrailChecked.Add(mod.Directory);
            DeleteUpdatePack(package.Path);
        }
        else if (!tryoutTestSkipsUpdate && StartTryoutUpdate(current, mod))
            return;
        tryout = null;
        FinishTryout(current, mod);
    }

    // The end of a tryout whose mod is installed: reported to its TryoutFinish, else shown (ShowArrival).
    private void FinishTryout(Tryout current, ModChoice mod)
    {
        if (current.Finish is { } finish)
        {
            finish.Arrived(mod);
            return;
        }
        ShowArrival(current.Over, mod);
        ContinueRequired(current, mod);
    }

    // A tryout's mod on the character: alone, or under the mod that waited for it (over).
    private bool ShowArrival(string? over, ModChoice mod)
        => over is null ? ShowTryout(mod) : ShowUnder(over, mod);

    // Previews an installed tryout on the character, or says why it cannot right now.
    private bool ShowTryout(ModChoice mod)
    {
        if (!CanEdit)
        {
            SelectMod(mod);
            // Shown like a failure: the click did not end in a preview, so the player must know why.
            SetAction($"{mod.Name} is installed. Click it again to preview it.", false);
            return false;
        }
        return PreviewMod(mod);
    }

    // Stops waiting for a tryout. A package Penumbra already queued still installs; FileLateTryouts files it later.
    private void CancelTryout()
    {
        if (tryout is not { } current)
            return;
        tryout = null;
        requiredChain = null;
        RememberLateTryout(current);
        current.Cancellation.Cancel();
        // The update was not done, so the mod's next preview checks for it again.
        if (current is { Stage: TryoutStage.Updating, Arrived: { } arrived })
            dawntrailChecked.Remove(arrived);
        Trace("tryout.cancel", true, $"Mod {current.Entry.Mod.Key}: stopped waiting during {current.Stage}.");
    }

    private void FailTryout(string message, string reason)
    {
        var current = tryout;
        tryout = null;
        if (current?.Finish is null)
            requiredChain = null;
        SetTryoutAction(current, message, false);
        Trace("tryout.fail", false, $"Mod {current?.Entry.Mod.Key}: {reason}.");
        current?.Finish?.Failed(message);
    }
}
