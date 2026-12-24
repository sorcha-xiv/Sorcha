using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using static Sorcha.StudioTheme;

namespace Sorcha;

// What the studio's partner looks like and plays (SorchaWindow.Partner.cs), chosen in the actor's emote mod's details. A
// pose's details offer the look and height only (SorchaWindow.Poses.cs).
// Every known couple mod is one of these choices on the same path (Add partner, DressPartner with the chosen mod and
// options, both motions started in one frame): the mod, the motion and the options.
// - Partner looks like: the other gender, the actor with its mods, the player's target when the studio opened, or a saved
//   look that kept its files; a pick brings a new partner (for a pose, the partner picked in the cast row, or the next
//   partner's look while the player is picked there). The target's copy is saved as a partner look from Saved looks
//   (SorchaWindow.PartnerLookSave.cs), so a friend can be the partner while offline.
// - Partner height: the actor's or its own (SorchaWindow.PartnerHeight.cs); a pick rescales the partner on stage.
// - Placement, while the partner dances: the partner on the actor's spot or moved, or the actor moved alone or with its
//   partner, saved for the mod (SorchaWindow.PartnerPlacement.cs).
// - Partner plays: an emote or idle pose of the actor's mod (such as two doze poses, one per partner), or of the other
//   installed mods of the same XIV Mod Archive bundle (a couple bundle can install its two loops as two mods). A pick
//   from the same mod only restarts both; a pick from another mod brings a new partner dressed from that mod
//   (PenumbraPreview.DressPartner).
// - For the partner: one dropdown per part group of the mod the partner plays from (AnimationLayout.Parts; XMA 90691's
//   Partner 1 and Partner 2), its preview layer's option until the player picks another; a pick brings a new partner.
// Without a pick the partner plays the actor's mod and emote, with the actor's options. Picks last the session.
// The choices fold under one "Partner options" header, folded when a session starts: most emote mods are for one, and the
// choices rarely change once set. While folded, the header names the choices that differ from their defaults, so a pick
// is never hidden.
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
    // One fold for every mod's details, so opening it once serves a whole session of couple emotes.
    private bool partnerOptionsOpen;

    private void ResetPartnerChoices()
    {
        partnerOptionsOpen = false;
        partnerPicks.Clear();
        partnerParts.Clear();
        partnerMotions.Clear();
    }

    // The emotes a mod replaces, then the idle poses: what the actor (You play) and a partner may play from it.
    private EmoteMotion[] ModMotionsOf(ModChoice mod)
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

    // The Partner options header under Play again and Add partner, and while it is open the choices under it. siblings:
    // the other installed mods of the online bundle the details panel shows (empty on an installed card).
    private void DrawPartnerChoices(ModChoice mod, EmoteMotion actorMotion, IReadOnlyList<ModChoice> siblings)
    {
        ImGui.Spacing();
        if (DrawFoldHeader("Partner options", partnerOptionsOpen, partnerOptionsOpen ? null : PartnerChoicesSummary(mod, actorMotion)))
            partnerOptionsOpen = !partnerOptionsOpen;
        if (!partnerOptionsOpen)
            return;
        DrawPartnerLook("Partner looks like", null, HasPartnerFor(mod) ? () => AddPartner(mod) : null);
        DrawPartnerHeight();
        if (HasPartnerFor(mod) && FirstPartner is { Stage: PartnerStage.Dancing })
            DrawEmotePlacement(mod);
        DrawPartnerEmote(mod, actorMotion, siblings);
        DrawPartnerParts(mod, PartnerSourceMod(mod));
    }

    // A fold's header (Partner options, an installed online card's Description). The whole row is the button: the name at the row's left edge,
    // in line with the panel's text and buttons, and the chevron centered in the row's right-hand icon column, under the
    // panel's close icon. It brightens on hover instead of taking a highlight, which would leave the name flush against the
    // highlight's edge. summary follows the name, muted and cut to fit. Returns whether it was clicked.
    private static bool DrawFoldHeader(string name, bool open, string? summary)
    {
        var start = ImGui.GetCursorScreenPos();
        var height = HeightOf(ButtonHeight.Row);
        var size = new Vector2(MathF.Max(1f, ImGui.GetContentRegionAvail().X), height);
        var clicked = ImGui.InvisibleButton($"##SorchaFold{name}", size);
        var hovered = ImGui.IsItemHovered();
        var draw = ImGui.GetWindowDrawList();
        if (hovered)
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        var textColor = ImGui.GetColorU32(hovered ? ImGuiCol.Text : ImGuiCol.TextDisabled);
        DrawIconCentered(draw, open ? FontAwesomeIcon.ChevronDown : FontAwesomeIcon.ChevronRight,
            new Vector2(start.X + size.X - height / 2f, start.Y + height / 2f), textColor);
        var y = start.Y + (height - ImGui.GetTextLineHeight()) / 2f;
        draw.AddText(new Vector2(start.X, y), textColor, name);
        if (summary is null)
            return clicked;
        var summaryX = start.X + ImGui.CalcTextSize(name).X + ImGui.GetStyle().ItemSpacing.X;
        var room = start.X + size.X - height - summaryX;
        if (room > 0f)
            draw.AddText(new Vector2(summaryX, y), ImGui.GetColorU32(Muted), FitText(summary, room));
        return clicked;
    }

    // A look picked under Partner looks like, in a fold's summary: null for the default, the other gender.
    private string? PartnerLookSummary(PartnerLookChoice choice, string? savedLookId) => choice switch
    {
        PartnerLookChoice.Actor => "Copy of you",
        PartnerLookChoice.Target => targetLook?.Name,
        PartnerLookChoice.Saved => recipeStore.Recipes.FirstOrDefault(recipe => recipe.Id == savedLookId)?.Name,
        _ => null,
    };

    // A look as Partner looks like names it.
    private string PartnerLookLabel(PartnerLookChoice choice, string? savedLookId) => choice switch
    {
        PartnerLookChoice.Actor => "You, with your mods",
        PartnerLookChoice.Target => targetLook is { } target ? $"{target.Name}, with their mods" : "Your target",
        PartnerLookChoice.Saved => recipeStore.Recipes.FirstOrDefault(recipe => recipe.Id == savedLookId)?.Name ?? "A saved look",
        _ => "You, as the other gender",
    };

    // An emote's choices that differ from their defaults, in the order they are drawn, or null when none does.
    private string? PartnerChoicesSummary(ModChoice mod, EmoteMotion actorMotion)
    {
        string? summary = null;
        void Add(string? choice)
        {
            if (choice is not null)
                summary = summary is null ? choice : $"{summary}, {choice}";
        }
        Add(PartnerLookSummary(partnerLookChoice, partnerSavedLookId));
        if (partnerOwnHeight)
            Add("own height");
        var placementKey = EmotePlacementKey(mod.Directory);
        if (HasSavedPlacement(placementKey, placementKey))
            Add("saved placement");
        var source = PartnerSourceMod(mod);
        if (ActivePick(mod.Directory) is { } pick && (pick.Motion.Loop != actorMotion.Loop || !IsSelectedMod(source.Directory, mod.Directory)))
            Add(pick.Motion.Command);
        if (partnerParts.GetValueOrDefault(source.Directory) is { } parts)
            foreach (var option in parts.Values)
                Add(option);
        return summary;
    }

    // title: the row's name; partner: the partner whose look it shows, or null for the look the next partner comes in;
    // bringAgain: brings that partner again in the picked look, null when there is none to bring. A pick becomes the next
    // partner's look too.
    private void DrawPartnerLook(string title, CastPartner? partner, Func<bool>? bringAgain)
    {
        ImGui.Spacing();
        WrappedText(Muted, title);
        var shown = partner?.LookChoice ?? partnerLookChoice;
        var shownId = partner is not null ? partner.SavedLookId : partnerSavedLookId;
        (PartnerLookChoice Choice, string? LookId)? picked = null;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##SorchaPartnerLook", PartnerLookLabel(shown, shownId)))
        {
            CloseOnEscape();
            // Saved looks kept before looks recorded their files cannot dress the partner; saving one again adds them.
            var saved = recipeStore.Recipes.Where(recipe => recipe.Partner is not null).ToArray();
            BeginChoiceSearch(saved.Length);
            foreach (var choice in (ReadOnlySpan<PartnerLookChoice>)[PartnerLookChoice.OtherGender, PartnerLookChoice.Actor, PartnerLookChoice.Target])
                if ((choice != PartnerLookChoice.Target || targetLook is not null)
                    && ImGui.Selectable(PartnerLookLabel(choice, null), choice == shown) && choice != shown)
                    picked = (choice, null);
            AppearanceRecipe? last = null;
            foreach (var recipe in saved)
            {
                if (!ChoiceShows(recipe.Name))
                    continue;
                last = recipe;
                var current = shown == PartnerLookChoice.Saved && shownId == recipe.Id;
                ImGui.PushID(recipe.Id);
                if (ImGui.Selectable(recipe.Name, current) && !current)
                    picked = (PartnerLookChoice.Saved, recipe.Id);
                ImGui.PopID();
            }
            if (ChoiceEntered && last is not null)
            {
                if (shown != PartnerLookChoice.Saved || shownId != last.Id)
                    picked = (PartnerLookChoice.Saved, last.Id);
                ImGui.CloseCurrentPopup();
            }
            ImGui.EndCombo();
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Target someone before opening Sorcha to copy them");
        // Mods are got from Saved looks; the partner shown here updates in place when they arrive.
        if (sharedDownload is { } download && (IsTargetCopy(shown, shownId) ? ReferenceEquals(download.Target, studioTarget) : download.Target.MatchesSaved(shownId)))
            DrawSharedProgress(download);
        if (picked is not { } pick)
            return;
        PickPartnerLook(pick.Choice, pick.LookId);
        bringAgain?.Invoke();
    }

    private bool IsTargetCopy(PartnerLookChoice choice, string? id)
        => choice == PartnerLookChoice.Target || choice == PartnerLookChoice.Saved && studioTarget.MatchesSaved(id);

    // A player's pick of a saved look fills it in from the mods its kept share lists that are installed now; it never
    // downloads (Saved looks' Get missing mods does). The target's copy already gets them at the studio's open
    // (SorchaWindow.SharedDressing.cs). Rebuilding a cast or bringing the same partner back requests nothing.
    private void PickPartnerLook(PartnerLookChoice choice, string? id)
    {
        partnerLookChoice = choice;
        partnerSavedLookId = id;
        if (choice == PartnerLookChoice.Saved && id is not null && !IsTargetCopy(choice, id))
            RequestSavedShare(id, download: false);
    }

    private void DrawPartnerEmote(ModChoice mod, EmoteMotion actorMotion, IReadOnlyList<ModChoice> siblings)
    {
        // Most emote mods replace one motion and come alone: their panel builds no list each frame.
        var own = ModMotionsOf(mod);
        if (own.Length < 2 && siblings.Count == 0)
            return;
        var choices = own.Select(emote => (Mod: mod, Emote: emote))
            .Concat(siblings.Where(sibling => sibling.Categories == ModCategory.Emotes && !IsSelectedMod(sibling.Directory, mod.Directory))
                .SelectMany(sibling => ModMotionsOf(sibling).Select(emote => (Mod: sibling, Emote: emote))))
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
            BeginChoiceSearch(choices.Length);
            (ModChoice Mod, EmoteMotion Emote, bool Selected)? last = null;
            foreach (var choice in choices)
            {
                var label = Label(choice.Mod, choice.Emote);
                if (!ChoiceShows(label))
                    continue;
                var selected = choice.Emote.Loop == current.Loop && IsSelectedMod(choice.Mod.Directory, source.Directory);
                last = (choice.Mod, choice.Emote, selected);
                if (ImGui.Selectable($"{label}##{choice.Mod.Directory}/{choice.Emote.Loop}", selected) && !selected)
                    picked = choice;
            }
            if (ChoiceEntered && last is { } only)
            {
                if (!only.Selected)
                    picked = (only.Mod, only.Emote);
                ImGui.CloseCurrentPopup();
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
        else if (FirstPartner is { Stage: PartnerStage.Dancing } partner && PlayWithPartner(actorMotion, mod.Directory))
        {
            playingEmote = new EmotePlay(actorMotion, mod.Directory);
            ReportUnfitAnimation(partner);
        }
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
                BeginChoiceSearch(group.Options.Length);
                string? last = null;
                foreach (var option in group.Options)
                {
                    if (!ChoiceShows(option.Name))
                        continue;
                    last = option.Name;
                    if (ImGui.Selectable(option.Name, option.Name == current) && option.Name != current)
                        picked = option.Name;
                }
                if (ChoiceEntered && last is not null)
                {
                    if (last != current)
                        picked = last;
                    ImGui.CloseCurrentPopup();
                }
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
