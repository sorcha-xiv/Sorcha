using Dalamud.Bindings.ImGui;
using static Sorcha.StudioTheme;

namespace Sorcha;

// What the studio's partner plays (SorchaWindow.Partner.cs), chosen in the actor's emote mod's details. Every known
// couple mod is one of these choices on the same path (Add partner, DressPartner with the chosen mod and options, both
// motions started in one frame): the mod, the motion and the options.
// - Partner plays: an emote or idle pose of the actor's mod (such as two doze poses, one per partner), or of the other
//   installed mods of the same XIV Mod Archive bundle (a couple bundle can install its two loops as two mods). A pick
//   from the same mod only restarts both; a pick from another mod brings a new partner dressed from that mod
//   (PenumbraPreview.DressPartner).
// - For the partner: one dropdown per part group of the mod the partner plays from (AnimationLayout.Parts; XMA 90691's
//   Partner 1 and Partner 2), its preview layer's option until the player picks another; a pick brings a new partner.
// Without a pick the partner plays the actor's mod and emote, with the actor's options. Picks last the session.
internal sealed partial class SorchaWindow
{
    // The mod the partner's animations come from and the emote or pose it plays. Poses share Emote row 0, so the motion
    // itself is kept and compared by its timeline (Loop).
    private sealed record PartnerPick(string ModDirectory, EmoteMotion Motion);

    // Actor's mod directory -> the partner's pick.
    private readonly Dictionary<string, PartnerPick> partnerPicks = new(StringComparer.OrdinalIgnoreCase);
    // Mod directory -> part group -> the option picked for the partner when it plays from that mod.
    private readonly Dictionary<string, Dictionary<string, string>> partnerParts = new(StringComparer.OrdinalIgnoreCase);
    // Mod directory -> the emotes and poses it replaces, until Penumbra's mod list changes; the details panel asks each frame.
    private readonly Dictionary<string, EmoteMotion[]> partnerMotions = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<ModChoice>? partnerMotionsSource;

    private void ResetPartnerChoices()
    {
        partnerPicks.Clear();
        partnerParts.Clear();
        partnerMotions.Clear();
    }

    // The emotes a mod replaces, then the idle poses: what a partner may play from it.
    private EmoteMotion[] PartnerMotionsOf(ModChoice mod)
    {
        if (!ReferenceEquals(partnerMotionsSource, preview.Mods))
        {
            partnerMotions.Clear();
            partnerMotionsSource = preview.Mods;
        }
        if (!partnerMotions.TryGetValue(mod.Directory, out var motions))
            partnerMotions[mod.Directory] = motions = [.. emotes.AllFor(mod), .. emotes.PosesIn(preview.PoseLoopsOf(mod))];
        return motions;
    }

    // The pick for the actor's mod while it comes from that mod or from one still installed; otherwise the partner plays
    // the actor's mod and motion.
    private PartnerPick? ActivePick(string actorModDirectory)
        => partnerPicks.GetValueOrDefault(actorModDirectory) is { } pick
            && (IsSelectedMod(pick.ModDirectory, actorModDirectory) || FindInstalled(pick.ModDirectory) is not null)
                ? pick
                : null;

    // The mod the partner plays from beside the actor's mod.
    private ModChoice PartnerSourceMod(ModChoice actorMod)
        => ActivePick(actorMod.Directory) is { } pick && !IsSelectedMod(pick.ModDirectory, actorMod.Directory)
            && FindInstalled(pick.ModDirectory) is { } source
                ? source
                : actorMod;

    // What the partner plays beside the actor's motion: the picked emote or pose, else the actor's.
    private EmoteMotion PartnerMotion(string actorModDirectory, EmoteMotion actorMotion)
        => ActivePick(actorModDirectory)?.Motion ?? actorMotion;

    // The options a mod's preview layer turns on, or null when the mod is not in the preview.
    private Dictionary<string, string[]>? LayerOptionsOf(ModChoice mod)
        => preview.ActiveLayers.FirstOrDefault(layer => IsSelectedMod(layer.ModDirectory, mod.Directory))?.Options;

    // The partner's options in its source mod: that mod's preview layer's (the actor's options when it is the actor's
    // mod), with the part groups picked for the partner over them; other groups take their defaults.
    private Dictionary<string, string[]> PartnerOptions(ModChoice source)
    {
        var options = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (LayerOptionsOf(source) is { } layerOptions)
            foreach (var (group, chosen) in layerOptions)
                options[group] = chosen;
        if (partnerParts.GetValueOrDefault(source.Directory) is { } parts)
            foreach (var (group, option) in parts)
                options[group] = [option];
        return options;
    }

    // Partner plays, then For the partner, under Play again and Add partner. siblings: the other installed mods of the
    // online bundle the details panel shows (empty on an installed card).
    private void DrawPartnerChoices(ModChoice mod, EmoteMotion actorMotion, IReadOnlyList<ModChoice> siblings)
    {
        DrawPartnerEmote(mod, actorMotion, siblings);
        DrawPartnerParts(mod, PartnerSourceMod(mod));
    }

    private void DrawPartnerEmote(ModChoice mod, EmoteMotion actorMotion, IReadOnlyList<ModChoice> siblings)
    {
        // Most emote mods replace one motion and come alone: their panel builds no list each frame.
        var own = PartnerMotionsOf(mod);
        if (own.Length < 2 && siblings.Count == 0)
            return;
        var choices = own.Select(emote => (Mod: mod, Emote: emote))
            .Concat(siblings.Where(sibling => sibling.Categories == ModCategory.Emotes && !IsSelectedMod(sibling.Directory, mod.Directory))
                .SelectMany(sibling => PartnerMotionsOf(sibling).Select(emote => (Mod: sibling, Emote: emote))))
            .ToArray();
        if (choices.Length < 2)
            return;
        ImGui.Spacing();
        WrappedText(Muted, "Partner plays");
        var source = PartnerSourceMod(mod);
        var current = PartnerMotion(mod.Directory, actorMotion);
        string Label(ModChoice from, EmoteMotion emote)
            => IsSelectedMod(from.Directory, mod.Directory) ? $"{emote.Command} ({emote.Name})" : $"{emote.Command} ({emote.Name}), from {from.Name}";
        (ModChoice Mod, EmoteMotion Emote)? picked = null;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##SorchaPartnerEmote", Label(source, current)))
        {
            CloseOnEscape();
            foreach (var choice in choices)
            {
                var selected = choice.Emote.Loop == current.Loop && IsSelectedMod(choice.Mod.Directory, source.Directory);
                if (ImGui.Selectable($"{Label(choice.Mod, choice.Emote)}##{choice.Mod.Directory}/{choice.Emote.Loop}", selected) && !selected)
                    picked = choice;
            }
            ImGui.EndCombo();
        }
        if (picked is not { } pick)
            return;
        partnerPicks[mod.Directory] = new PartnerPick(pick.Mod.Directory, pick.Emote);
        if (!HasPartnerFor(mod))
            return;
        if (!IsSelectedMod(partnerSource ?? string.Empty, pick.Mod.Directory))
            AddPartner(mod);
        else if (partnerStage == PartnerStage.Dancing && PlayWithPartner(actorMotion, mod.Directory))
            playingEmote = new EmotePlay(actorMotion, mod.Directory);
    }

    private void DrawPartnerParts(ModChoice mod, ModChoice source)
    {
        foreach (var group in preview.PartsOf(source))
        {
            ImGui.PushID(group.Name);
            ImGui.Spacing();
            WrappedText(Muted, $"For the partner: {group.Name.TrimEnd(':', ' ')}");
            var current = PartnerPart(source, group);
            string? picked = null;
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##SorchaPartnerPart", current ?? "Default"))
            {
                CloseOnEscape();
                foreach (var option in group.Options)
                    if (ImGui.Selectable(option.Name, option.Name == current) && option.Name != current)
                        picked = option.Name;
                ImGui.EndCombo();
            }
            ImGui.PopID();
            if (picked is null)
                continue;
            if (!partnerParts.TryGetValue(source.Directory, out var parts))
                partnerParts[source.Directory] = parts = new Dictionary<string, string>(StringComparer.Ordinal);
            parts[group.Name] = picked;
            if (HasPartnerFor(mod))
                AddPartner(mod);
        }
    }

    // The partner's option in a part group of its source mod: the player's pick, else the mod's preview layer's, else
    // the option Penumbra turns on by default.
    private string? PartnerPart(ModChoice source, AnimationGroup group)
        => partnerParts.GetValueOrDefault(source.Directory)?.GetValueOrDefault(group.Name)
            ?? (LayerOptionsOf(source)?.GetValueOrDefault(group.Name) is [var chosen, ..]
                ? chosen
                : preview.OptionDefaults(source).GetValueOrDefault(group.Name)?.FirstOrDefault());
}
