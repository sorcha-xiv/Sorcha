using System.Diagnostics;

namespace Sorcha;

// Fit to my body (BodyFit), the fit itself: a previewed clothing mod made for another body mod than the character's, with
// no option named for the character's (a pack's own version for it is the body option picking's to choose), is planned
// here, and its fit runs here. When a fit starts, stops or is switched off is SorchaWindow.BodyFitAuto.cs. A fit reads
// the garment models the actor draws from the mod; off the framework thread, Proteus refits each onto the size of the
// character's body mod that its settings choose (a top also onto its legs size, for the hips under its hem; an accessory
// drawn with the outfit, such as tattoos on a ring, or a piercing mod's, onto both), and the models go into a fit mod. Penumbra installs it like a tryout: recorded in the TryoutLedger so the player can remove it,
// filed under "Sorcha tryouts", and shown right over the original (ShowFit), which keeps its materials, textures and
// options. A fit already installed for that variant and size is shown without a refit, unless an older Proteus made it
// (SorchaWindow.BodyFitRenew.cs). One fit runs at a time;
// cancelling it cancels its Proteus job, and a fit Penumbra still installs then is filed later like a late tryout.
internal sealed partial class SorchaWindow
{
    private const string BodyFitFolder = "body-fit";
    private const ModCategory ClothingParts = ModCategory.Clothing | ModCategory.Chest | ModCategory.Hands | ModCategory.Legs | ModCategory.Feet;

    private static bool IsPiercingMod(ModChoice mod) => (mod.Categories & (ClothingParts | ModCategory.Piercings)) == ModCategory.Piercings;

    // Whether the refit serves the mod's kind; a Tattoos mod gets a skin fit instead (SorchaWindow.SkinFit.cs).
    private static bool IsRefittable(ModChoice mod) => (mod.Categories & (ClothingParts | ModCategory.Piercings)) != 0;

    // A refit takes seconds to minutes; Penumbra installs a pack of a few models in about a second.
    private static readonly TimeSpan BodyFitRefitLimit = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan BodyFitInstallLimit = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan BodyFitPoll = TimeSpan.FromMilliseconds(250);
    // A pack older than this was handed to Penumbra long ago, so the next fit deletes it.
    private static readonly TimeSpan BodyFitPackAge = TimeSpan.FromMinutes(10);
    // A fit mod has only its default files, no options.
    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> NoFitOptions = new Dictionary<string, IReadOnlyList<string>>();

    // Body is the character's body mod and SourceBody the one the mod was made on (BodyMods labels); From names the
    // variant (BodyFit.From, a piercing mod's ModelOptions.Drawn). Bodies is null when a fit cannot run, and Blocker then says why: Sorcha Refit offers no
    // refit (Proteus says what stands in the way), or a body mod is missing. GetsSource: the missing body is the source, which
    // Sorcha has not tried to get this session (SorchaWindow.BodyFitSource.cs). Fit is the layer of a fit of the mod shown
    // over it, else null; FitOutdated: an older Proteus made it, or it was made from another variant than the options now
    // show or for another body or size than the character has now, so it is made again (SorchaWindow.BodyFitRenew.cs).
    // FitShowsSkin: that fit shows more skin than the mod as made, which the card warns of.
    // A tattoo's plan (SorchaWindow.SkinFit.cs) names skins ("Gen3 skin") as its bodies and carries Skin, what its fit
    // changes, in place of Bodies.
    private sealed record BodyFitPlan(string Body, string SourceBody, string From, BodyFitBodies? Bodies, RecipeLayer? Fit, string Blocker = "",
        bool GetsSource = false, ProteusRefit.Status Proteus = ProteusRefit.Status.Ready, bool FitOutdated = false, SkinFit.Plan? Skin = null, bool FitShowsSkin = false)
    {
        public bool CanFit => Bodies is not null || Skin is not null;
        // Whether a fit is still to be made, or a body to be got for it.
        public bool WantsFit => (CanFit || GetsSource) && (Fit is null || FitOutdated);
        // What the fit is made from and onto: a failed one is tried again once this changes (IsDeclined).
        public string Made => $"{From} on {SourceBody} to {Body}";
    }

    // The installed body mods' folders, the character's body mod's options, and the mod's own (Worn).
    private sealed record BodyFitBodies(string SourceFolder, string TargetFolder, Dictionary<string, List<string>> TargetChosen, Dictionary<string, List<string>> Worn);

    // PackPath is null when a fit by that name was already installed at the start. Refits: Proteus's message for each
    // model, which names the sizes it went from and onto; Skipped: why each model left as it is was not refitted (a plain
    // shoe that reaches no legs, a reading Proteus could not settle), while the rest are fitted; Kept: why each accessory
    // stays as made (jewellery, which does not lie on the skin).
    private sealed record BodyFitOutcome(string ModName, string? PackPath, int Models, string[] Refits, string[] Skipped, string[] Kept);

    // No garment could be refitted. Message is for the status line; Notes says why for each garment, for a report.
    private sealed class BodyFitRefusedException(string message, string[] notes) : Exception(message)
    {
        public string[] Notes { get; } = notes;
    }

    private sealed class BodyFitJob(ModChoice source, string made, Task<BodyFitOutcome> work, CancellationTokenSource cancellation)
    {
        public ModChoice Source { get; } = source;
        // BodyFitPlan.Made.
        public string Made { get; } = made;
        public Task<BodyFitOutcome> Work { get; } = work;
        public CancellationTokenSource Cancellation { get; } = cancellation;
        // Set once Penumbra has the pack: the name its arrival is matched by.
        public string? Installing { get; set; }
        public string? PackPath { get; set; }
        public long InstallStarted { get; set; }
    }

    private readonly ProteusRefit proteusRefit;
    private BodyFitJob? bodyFit;
    // The last plan, made again only when the mod, the stack, the library, Penumbra's settings, the character's
    // body mod, Proteus's availability, the skin fits' read, the XMA sign-in, the mod's site page, the player's pick or its
    // models' skin (Page, Picked and Garment, SorchaWindow.BodyFitMadeFor.cs) changes, since the card asks every frame and a
    // plan reads Penumbra settings.
    private (string Directory, object Layers, object Mods, int Settings, string Body, ProteusRefit.Status Proteus, int Skins, int Account, bool Serves, string Page, string Picked, string? Garment)? bodyFitPlannedFor;
    private BodyFitPlan? bodyFitPlan;
    // Mods the refit left as made since nothing of them reaches the legs or arms (BodyFit.NeedsNoFit), by directory, with
    // what the fit was to be made from (BodyFitPlan.Made).
    private readonly Dictionary<string, string> unneededFits = new(StringComparer.OrdinalIgnoreCase);
    // Mod descriptions the plan read (BodyFit.MadeFor), by mod directory: read from disk once a session.
    private readonly Dictionary<string, string> bodyFitDescriptions = new(StringComparer.OrdinalIgnoreCase);

    private BodyFitPlan? BodyFitPlanFor(ModChoice mod)
    {
        var body = CharacterBodyMod;
        var proteus = proteusRefit.Check(pluginInterface.UiBuilder.FrameCount);
        // Whether the running Sorcha Refit is new enough for what the mod needs besides a clothing refit.
        var serves = IsPiercingMod(mod) ? proteusRefit.RefitsPiercings : (mod.Categories & ModCategory.Tattoos) != 0 && proteusRefit.ConvertsSkinTextures;
        var (page, picked) = (FitPage(mod), settings.MadeFor(mod.Directory));
        (string, object, object, int, string, ProteusRefit.Status, int, int, bool, string, string, string?) key = (mod.Directory, preview.ActiveLayers, preview.Mods,
            preview.SettingsVersion, body, proteus, skinFitNeedsVersion, xma.Account.Version, serves, page, picked, ReadGarmentSkin(mod));
        if (bodyFitPlannedFor == key)
            return bodyFitPlan;
        bodyFitPlannedFor = key;
        return bodyFitPlan = PlanBodyFit(mod, body, proteus, serves, page, picked, key.Item12);
    }

    // Null when the mod is not a clothing or piercing layer of the stack made for one other body mod, or it has a version for the
    // character's (HasOwnVersion); a Tattoos layer is planned as a skin fit (SorchaWindow.SkinFit.cs). It is any layer, not
    // only the open card's (AdvanceWantedFits), so it reads nothing the card selected. garment: ReadGarmentSkin. Sets
    // bodyFitPicks, bodyFitLikely and bodyFitNote.
    private BodyFitPlan? PlanBodyFit(ModChoice mod, string body, ProteusRefit.Status proteus, bool serves, string page, string picked, string? garment)
    {
        bodyFitPicks = [];
        bodyFitLikely = bodyFitNote = string.Empty;
        var layers = preview.ActiveLayers;
        var at = -1;
        for (var index = 0; index < layers.Count && at < 0; index++)
        {
            if (layers[index].Enabled && IsSelectedMod(layers[index].ModDirectory, mod.Directory))
                at = index;
        }
        if (at < 0)
            return null;
        if (!IsRefittable(mod))
            return (mod.Categories & ModCategory.Tattoos) != 0 ? PlanSkinFit(mod, layers, at, proteus, serves) : null;
        // A recolor has no model to refit, and jewellery alone none that a clothing refit takes.
        if (preview.ModelOptionsOf(mod) is { ByDefault: false, Groups.Length: 0 } || !IsPiercingMod(mod) && !BodyFit.HasGarment(preview.GearModelsOf(mod)))
            return null;
        if (body.Length == 0 || IsPiercingMod(mod) && !preview.GearModelsOf(mod).Any(path => path.StartsWith("chara/accessory/", StringComparison.Ordinal)))
            return null;
        var layer = layers[at];
        var worn = ActorOptions(mod, layer);
        if (HasOwnVersion(mod, body))
        {
            bodyFitNote = preview.ModelOptionsOf(mod) is { } options && !BodyFit.HasVersion(options.NamesOn(worn), body) ? $"Pick its {body} version in the options" : $"Has a {body} version";
            return null;
        }
        var description = ModDescription(mod.Directory);
        // ActiveLayers[0] is on top: only a fit above the mod shows.
        var fit = layers.Take(at).FirstOrDefault(candidate => candidate.Enabled && BodyFit.FittedTo(candidate.ModName, mod.Name) is not null);
        // A piercing pack holds one model per option and names its body only once, so the option names the variant.
        var models = IsPiercingMod(mod) ? preview.ModelOptionsOf(mod) : null;
        var drawn = models?.Drawn(worn);
        // Every piercing is switched off in the options.
        if (fit is null && drawn is null && models is { ByDefault: false })
            return null;
        var chosen = BodyFit.DecidingOptions(worn, mod.Name, description);
        var named = BodyFit.MadeFor(mod.Name, chosen, description, page);
        // A mod for both a woman's and a man's body is one of them here.
        string[] madeFor = [.. named.Where(label => BodyMods.SameGender(label, body))];
        if (named.Length > 0 && madeFor.Length == 0)
        {
            bodyFitNote = $"Made for {string.Join(", ", named)}";
            return null;
        }
        var unsettled = BodyFit.IsUnsettled(madeFor, body);
        if (unsettled && BodyMods.OthersFor(body) is { Length: > 0 } others)
        {
            // The card asks only once its models' skin is read, so the menu never comes up for an answer on its way.
            if (madeFor.Length == 0 && garment is null)
                return null;
            bodyFitPicks = [.. others, body];
            // The skin of shoes or gloves alone says too little to fit them by.
            bodyFitLikely = BodyFit.Likely(madeFor, body, [.. preview.ModelOptionsOf(mod)?.Names ?? []], BodyFit.IsOnTrunk(GearSlotsOf(mod)) ? garment! : string.Empty);
        }
        var sourceBody = BodyFit.SourceBody(madeFor, body, picked, bodyFitLikely);
        if (sourceBody.Length == 0)
        {
            bodyFitNote = unsettled ? UnknownBody : $"Made for your {body}";
            return null;
        }
        var from = drawn ?? BodyFit.From(chosen, worn.Values.SelectMany(options => options), sourceBody);
        // Proteus refits from the source body's own sizes, so that body must be installed, not only named; a missing one is
        // got first (GetsSource).
        if (proteus != ProteusRefit.Status.Ready)
            return new(body, sourceBody, from, null, fit, ProteusStep(proteus).Blocker, Proteus: proteus);
        if (IsPiercingMod(mod) && !serves)
            return new(body, sourceBody, from, null, fit, $"{ProteusRefit.Name} is too old to fit piercings", Proteus: ProteusRefit.Status.Old);
        if (InstalledBodyMod(sourceBody, onlyWorn: false) is not { } source)
        {
            return WhySourceMissing(sourceBody) is { } tried ? new(body, sourceBody, from, null, fit, tried)
                : new(body, sourceBody, from, null, fit, $"{sourceBody} is not installed", GetsSource: true);
        }
        if (InstalledBodyMod(body, onlyWorn: true) is not { } target
            || preview.FolderOf(source.Directory) is not { } sourceFolder || preview.FolderOf(target.Directory) is not { } targetFolder)
            return new(body, sourceBody, from, null, fit, "Penumbra did not say where the body mods are");
        var targetChosen = ActorOptions(target, layers.FirstOrDefault(candidate => IsSelectedMod(candidate.ModDirectory, target.Directory)));
        BodyFitPlan plan = new(body, sourceBody, from, new(sourceFolder, targetFolder, targetChosen, worn), fit,
            FitOutdated: fit is not null && (!BodyFit.IsFrom(fit.ModName, mod.Name, from) || !BodyFit.IsOnto(fit.ModName, mod.Name, body)
                || HasBodySizeChanged(fit.ModDirectory, target, targetChosen) || FindInstalled(fit.ModDirectory) is { } shown && IsOutdatedFit(shown)),
            FitShowsSkin: fit is not null && FitShowsSkin(fit.ModDirectory));
        if (fit is not null || unneededFits.GetValueOrDefault(mod.Directory) != plan.Made)
            return plan;
        bodyFitNote = "Fits every body as made";
        return null;
    }

    // Whether the mod names the body mod in an option that holds a model, or in such an option's group: a color or a texture
    // named for a body is no version of the clothes for it. A mod whose files are unknown is told by all its options' names.
    private bool HasOwnVersion(ModChoice mod, string body)
        => BodyFit.HasVersion(preview.ModelOptionsOf(mod) is { } models ? models.Names : preview.GetOptions(mod).SelectMany(group => group.Options.Prepend(group.Name)), body);

    private string ModDescription(string directory)
    {
        if (!bodyFitDescriptions.TryGetValue(directory, out var description))
        {
            description = preview.FolderOf(directory) is { } folder ? SlowStep.Measure(log, "studio.fit-description", () => BodyFit.Description(folder)) : string.Empty;
            bodyFitDescriptions[directory] = description;
        }
        return description;
    }

    // The options the actor wears of a mod. A stack layer is a temporary setting that sends only the layer's own choices,
    // so every other group takes the mod's defaults, never its collection's choice (a layer often stores none); a mod
    // outside the stack wears its collection's setting.
    private Dictionary<string, List<string>> ActorOptions(ModChoice mod, RecipeLayer? layer)
    {
        if (layer is null)
            return preview.ChosenOptions(brio.Actor, mod.Directory);
        var options = preview.OptionDefaults(mod).ToDictionary(pair => pair.Key, pair => pair.Value.ToList(), StringComparer.Ordinal);
        foreach (var (group, chosen) in layer.Options)
            options[group] = [.. chosen];
        return options;
    }

    // The installed Body mod named for the body mod (a BodyMods label), the shortest name first since add-ons name their
    // body too, and only one that replaces the body itself, since a skin named for it has no size to fit; onlyWorn keeps
    // only one that is on for the actor, as CurrentBody reads it.
    private ModChoice? InstalledBodyMod(string label, bool onlyWorn)
    {
        var body = BodyMods.All.First(candidate => candidate.Label == label);
        return preview.Mods
            .Where(mod => IsBodyMod(mod) && body.Name.IsMatch(mod.Name) && preview.ReplacesBody(mod))
            .OrderBy(mod => mod.Name.Length)
            .FirstOrDefault(mod => !onlyWorn || IsOnForActor(mod));
    }

    // Deferred to Update, like every action that changes the stack. While the actor draws none of the mod's models (they
    // are still loading, or another mod or the player's own gear covers them) the fit stays wanted and starts once it does
    // (CanTryFit).
    private void StartBodyFit(ModChoice mod)
    {
        if (bodyFit is not null)
            return;
        if (BodyFitPlanFor(mod) is { Skin: { } skin })
        {
            StartSkinFit(mod, skin);
            return;
        }
        if (BodyFitPlanFor(mod) is not { Bodies: { } bodies } plan || brio.Actor is not { } actor)
            return;
        var version = proteusRefit.Version();
        var garments = SlowStep.Measure(log, "studio.fit-garments", () => preview.GarmentsFrom(actor, mod.Directory, IsPiercingMod(mod)));
        if (!ProteusRefit.RefitsAccessories(version))
            garments = [.. garments.Where(garment => !BodyFit.IsAccessory(garment.Slot))];
        if (garments.Length == 0)
        {
            NoteUndrawn(mod);
            return;
        }
        undrawnFits.Remove(mod.Directory);
        var outdated = OutdatedFitNames(mod);
        var installed = preview.Mods.Select(candidate => candidate.Name.Trim()).Where(name => !outdated.Contains(name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var stamp = BodyFit.Stamp(version ?? (0, 0));
        var folder = Path.Combine(pluginInterface.GetPluginConfigDirectory(), BodyFitFolder);
        var cancellation = new CancellationTokenSource();
        var modFolder = preview.FolderOf(mod.Directory);
        // The installed body mods a garment may be made from, by label: a pack can mix them (BodyFit.MadeOn).
        var sources = new Dictionary<string, string>(StringComparer.Ordinal) { [plan.SourceBody] = bodies.SourceFolder };
        foreach (var label in BodyFit.OtherSources(bodies.Worn, plan.SourceBody, plan.Body))
        {
            if (InstalledBodyMod(label, onlyWorn: false) is { } other && preview.FolderOf(other.Directory) is { } otherFolder)
                sources[label] = otherFolder;
        }
        var work = Task.Run(() => RefitAsync(mod.Name, modFolder, plan, bodies, sources, garments, installed, stamp,
            version, folder, cancellation.Token), cancellation.Token);
        bodyFit = new BodyFitJob(mod, plan.Made, work, cancellation);
        Trace("fit.start", true, $"Refitting {garments.Length} model(s) made on {plan.SourceBody} onto {plan.Body}.");
    }

    // Off the framework thread: each garment's size (and a top's or an accessory's legs size), the bare body's first (BareBodyFiles, its
    // meta.json read here), then one refit after another, then the pack. The size the mod names goes along as a hint, by the
    // garment where Proteus reads any words (BodyFit.SizeWords), else the word beside its source body's name (SizeHint, its
    // description read here too). sources: the folders of the body mods a garment may be made from (BodyFit.MadeOn), by label.
    // installed leaves out the outdated fits this one replaces; stamp is the fit's mod version (BodyFit.Stamp); version is
    // the refit API that will make it, which says what a request may name (ProteusRefit).
    private async Task<BodyFitOutcome> RefitAsync(string modName, string? modFolder, BodyFitPlan plan, BodyFitBodies bodies, IReadOnlyDictionary<string, string> sources, BodyFit.Garment[] garments,
        IReadOnlySet<string> installed, string stamp, (int Major, int Minor)? version, string folder, CancellationToken cancellation)
    {
        var sized = new List<(BodyFit.Garment Garment, BodyFit.Size Size, BodyFit.Size? Legs)>();
        var bare = BareBodyFiles.Read(bodies.TargetFolder, bodies.TargetChosen);
        foreach (var garment in garments)
        {
            cancellation.ThrowIfCancellationRequested();
            if (BodyFit.TargetSize(proteusRefit.Sizes(bodies.TargetFolder, BodyFit.SizeSlot(garment.Slot), garment.Race), bodies.TargetChosen, bare) is not { } size)
                continue;
            var hips = BodyFit.TakesLegs(garment.Slot) ? BodyFit.TargetSize(proteusRefit.Sizes(bodies.TargetFolder, "_dwn", garment.Race), bodies.TargetChosen, bare) : null;
            sized.Add((garment, size, hips));
        }
        if (sized.Count == 0)
            throw new InvalidDataException($"{ProteusRefit.Name} finds no size of {plan.Body} for these clothes. Choose your body's size in Penumbra.");
        var name = BodyFit.ModName(modName, plan.From, plan.Body, sized.SelectMany(entry => entry.Legs is { } hips ? [entry.Size.Name, hips.Name] : new[] { entry.Size.Name }));
        if (installed.Contains(name))
            return new(name, null, 0, [], [], []);

        var description = modFolder is null ? null : BodyFit.Description(modFolder);
        var readsWords = ProteusRefit.ReadsSizeWords(version);
        var served = readsWords && modFolder is not null ? ModOptionFiles.Read(modFolder, bodies.Worn) : [];
        string MadeOn(BodyFit.Garment garment)
            => modFolder is null ? plan.SourceBody : BodyFit.MadeOn(plan.SourceBody, [.. sources.Keys], garment, served, modFolder);
        string? Hint(BodyFit.Garment garment)
        {
            var hint = BodyFit.SizeHint(MadeOn(garment), [plan.From, modName, description]);
            return readsWords && modFolder is not null ? BodyFit.SizeWords(MadeOn(garment), garments, garment, served, modFolder, hint) : hint;
        }
        BodyFit.Garment? Drawn(string slot, string race) => garments.FirstOrDefault(garment => garment.Slot == slot && garment.Race == race);
        var models = new List<(string GamePath, byte[] Model)>();
        var refits = new List<string>();
        var skipped = new List<string>();
        var kept = new List<string>();
        var refusal = string.Empty;
        foreach (var (garment, size, hips) in sized)
        {
            cancellation.ThrowIfCancellationRequested();
            var byOutfit = ProteusRefit.ReadsEndsByOutfit(version) || !BodyFit.IsEnd(garment.Slot);
            // A piece read by the outfit's top is named by it too, and was made on its body.
            var named = BodyFit.IsAccessory(garment.Slot) || garment.Slot == "_glv" ? Drawn("_top", garment.Race) ?? garment : garment;
            var waist = readsWords && garment.Slot == "_dwn"
                ? BodyFit.TargetSize(proteusRefit.Sizes(bodies.TargetFolder, "_top", garment.Race), bodies.TargetChosen, bare) : null;
            var source = MadeOn(named);
            var legs = Drawn("_dwn", garment.Race);
            // Legs made on another body say nothing of the hips this piece was made on, nor a top of the chest legs were.
            var legsBody = legs is not null && MadeOn(legs) is var beneath && beneath != source ? sources[beneath] : null;
            var withLegs = byOutfit && (legsBody is null || ProteusRefit.ReadsLegsBody(version));
            var withTop = byOutfit && (Drawn("_top", garment.Race) is not { } top || MadeOn(top) == source);
            var (job, message) = proteusRefit.Start(BodyFit.Request(garment, sources[source], bodies.TargetFolder, size.Rel, bodies.TargetChosen,
                hips?.Rel, withLegs ? BodyFit.OutfitLegs(garments, garment) : null, Hint(named), withTop ? BodyFit.OutfitTop(garments, garment) : null,
                readsWords && legs is not null ? Hint(legs) : null, waist?.Rel, legsBody));
            if (job == 0)
            {
                refusal = message;
                (BodyFit.IsAccessory(garment.Slot) ? kept : skipped).Add($"{garment.Slot}: {message}");
                continue;
            }
            var started = Stopwatch.GetTimestamp();
            while (true)
            {
                try
                {
                    await Task.Delay(BodyFitPoll, cancellation).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Proteus would otherwise go on refitting a garment nobody waits for, ahead of the next fit.
                    proteusRefit.Cancel(job);
                    throw;
                }
                var (state, detail, model) = proteusRefit.Result(job);
                if (state == ProteusRefit.Done && model is { Length: > 0 })
                {
                    models.Add((garment.GamePath, model));
                    refits.Add($"{garment.Slot}: {detail}");
                    break;
                }
                if (!ProteusRefit.IsWaiting(state))
                {
                    refusal = detail;
                    (BodyFit.IsAccessory(garment.Slot) ? kept : skipped).Add($"{garment.Slot}: {detail}");
                    break;
                }
                if (Stopwatch.GetElapsedTime(started) > BodyFitRefitLimit)
                {
                    proteusRefit.Cancel(job);
                    refusal = $"{ProteusRefit.Name} took too long.";
                    (BodyFit.IsAccessory(garment.Slot) ? kept : skipped).Add($"{garment.Slot}: {refusal}");
                    break;
                }
            }
        }
        if (models.Count == 0)
            throw new BodyFitRefusedException($"{ProteusRefit.Name} could not fit it: {refusal}", [.. skipped, .. kept]);

        DeleteOldFitPacks(folder);
        var pack = Path.Combine(folder, $"{Guid.NewGuid():N}.pmp");
        BodyFit.WritePack(pack, name, $"Made by Sorcha with Proteus from {modName} ({plan.From}) for {plan.Body}, for your own use. "
            + "Its author's permissions and the Proteus Licence's content rules apply; do not share it.", stamp, [.. refits, .. skipped, .. kept], models);
        return new(name, pack, models.Count, [.. refits], [.. skipped], [.. kept]);
    }

    private static void DeleteOldFitPacks(string folder)
    {
        if (!Directory.Exists(folder))
            return;
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles())
        {
            if (DateTime.UtcNow - file.LastWriteTimeUtc > BodyFitPackAge)
                DeleteFitPack(file.FullName);
        }
    }

    private static void DeleteFitPack(string? path)
    {
        try
        {
            if (path is not null)
                File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Deleted by the next fit instead (DeleteOldFitPacks).
        }
    }

    // Runs every frame with the downloads: a fit left without its card starts (AdvanceWantedFits), a Keep this look waiting
    // for the fits goes on once none is due, a fit whose source was taken off or covered is cancelled, a finished refit's
    // pack goes to Penumbra, and the install's limit holds. The arrival is matched in ClaimBodyFitArrival.
    private void AdvanceBodyFit()
    {
        AdvanceWantedFits();
        ResumeKeepAfterFit();
        if (bodyFit is not { } current)
            return;
        if (current.Installing is { } name)
        {
            if (Stopwatch.GetElapsedTime(current.InstallStarted) > BodyFitInstallLimit)
            {
                lateTryouts.Add((name, null));
                FailBodyFit($"Penumbra did not install the fit of {current.Source.Name} in time. Penumbra's import window may say why.", "time limit");
            }
            return;
        }
        if (BodyFitLeft(current.Source))
        {
            CancelBodyFit();
            return;
        }
        if (!current.Work.IsCompleted)
            return;
        if (!current.Work.IsCompletedSuccessfully)
        {
            var error = current.Work.Exception?.GetBaseException();
            if (error is BodyFitRefusedException { Notes: var said } && BodyFit.NeedsNoFit(said))
            {
                bodyFit = null;
                unneededFits[current.Source.Directory] = current.Made;
                bodyFitPlannedFor = null;
                Trace("fit.unneeded", true, string.Join(" ", said));
                return;
            }
            FailBodyFit(error is InvalidDataException or BodyFitRefusedException ? error.Message
                : error is IOException or UnauthorizedAccessException ? "Sorcha could not save the fit. Check that your disk has free space."
                : $"{current.Source.Name} could not be fitted.", error is null ? "Canceled" : ErrorPlace.Of(error), (error as BodyFitRefusedException)?.Notes);
            return;
        }
        var outcome = current.Work.Result;
        // A fit by that name is reused, unless this refit was made to replace it (an older Proteus made it).
        var existing = ModNamed(outcome.ModName);
        if (existing is not null && outcome.PackPath is not null && IsOutdatedFit(existing))
        {
            if (!DeleteOutdatedFit(existing))
            {
                DeleteFitPack(outcome.PackPath);
                FailBodyFit($"Penumbra did not delete the older fit of {current.Source.Name}, so the new one was not installed.", "outdated fit kept");
                return;
            }
            existing = null;
        }
        if (existing is not null)
        {
            bodyFit = null;
            DeleteFitPack(outcome.PackPath);
            Trace("fit.reuse", true, "The fit for this variant and size is already installed.");
            ShowFit(current.Source.Directory, existing);
            return;
        }
        if (outcome.PackPath is null)
        {
            FailBodyFit($"The fit of {current.Source.Name} left Penumbra. Switch the fit on again.", "installed fit gone");
            return;
        }
        if (!preview.InstallPackage(outcome.PackPath))
        {
            DeleteFitPack(outcome.PackPath);
            FailBodyFit("Penumbra did not accept the fit. Check that Penumbra is running.", "InstallMod refused");
            return;
        }
        current.Installing = outcome.ModName;
        current.PackPath = outcome.PackPath;
        current.InstallStarted = Stopwatch.GetTimestamp();
        foreach (var refit in outcome.Refits)
            Trace("fit.refit", true, refit);
        foreach (var skip in outcome.Skipped)
            Trace("fit.refit", false, $"{skip} It shows as made.");
        foreach (var keep in outcome.Kept)
            Trace("fit.refit", true, keep);
        Trace("fit.install", true, $"{outcome.Models} file(s) fitted; Penumbra queued the fit.");
    }

    // Called by AdvanceArrivals with the mods that just arrived: the fit being installed is recorded, filed and shown over
    // the original.
    private void ClaimBodyFitArrival(IReadOnlyList<ModChoice> arrived)
    {
        if (bodyFit is not { Installing: { } name } current
            || arrived.LastOrDefault(mod => string.Equals(mod.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)) is not { } fit)
            return;
        bodyFit = null;
        RecordTryout(fit, InstalledPicture(current.Source));
        var filed = preview.MoveInLibrary(fit, TryoutFolder);
        DeleteFitPack(current.PackPath);
        Trace("fit.installed", filed, filed ? $"The fit arrived and was filed under {TryoutFolder}." : $"The fit arrived; Penumbra did not file it under {TryoutFolder}.");
        ShowFit(current.Source.Directory, fit);
    }

    // The fit goes right over the original: it replaces the original's models at the same game paths, so the original
    // above it would hide it. An earlier fit of the original (another variant or size) leaves the stack. The fit is part of
    // the preview that started it, so it joins that undo step: undoing it alone would only start the fit again. The card
    // stays on the original, whose switch turns the fit off. ShowArrival previews the other way round (a waiting recolor
    // over the base that arrived).
    private bool ShowFit(string sourceDirectory, ModChoice fit)
    {
        if (FindInstalled(sourceDirectory) is not { } source || !CanEdit)
        {
            // Shown on the next start, which finds it installed (RefitAsync).
            Trace("fit.show", false, "The fit is installed, but the studio could not show it now.");
            return false;
        }
        var earlier = preview.ActiveLayers
            .Where(layer => !IsSelectedMod(layer.ModDirectory, fit.Directory) && BodyFit.FittedTo(layer.ModName, source.Name) is not null)
            .Select(layer => layer.ModDirectory)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var status = string.Empty;
        joinUndoStep = true;
        var shown = RunPreview(() =>
        {
            var applied = preview.PreviewOver(fit, NoFitOptions, source, brio.Actor, earlier);
            status = preview.Status;
            return applied;
        }, () => status);
        // A stack that refuses the fit would refuse it again, so the player's switch asks for it next.
        if (shown)
            NoteBodySize(fit.Directory);
        else
            DeclineBodyFit(sourceDirectory, ["The fit is installed, but could not be put over the mod."]);
        return shown;
    }

    // Stops waiting for a fit and cancels its Proteus job. A pack Penumbra already has still installs; FileLateTryouts
    // files it later.
    private void CancelBodyFit()
    {
        if (bodyFit is not { } current)
            return;
        bodyFit = null;
        current.Cancellation.Cancel();
        if (current.Installing is { } name)
            lateTryouts.Add((name, null));
        Trace("fit.cancel", true, current.Installing is null ? "Stopped waiting for the refit." : "Stopped waiting for Penumbra to install the fit.");
    }

    // A failed fit is switched off (DeclineBodyFit), so it is not tried again on its own as it was. notes: why each
    // garment was refused, when that is what failed it.
    private void FailBodyFit(string message, string reason, string[]? notes = null)
    {
        var current = bodyFit;
        bodyFit = null;
        current?.Cancellation.Cancel();
        if (current is not null)
            DeclineBodyFit(current.Source.Directory, notes ?? [message], current.Made);
        SetAction(message, false);
        Trace("fit.fail", false, $"{reason}.");
    }
}
