using Dalamud.Bindings.ImGui;
using static Sorcha.StudioTheme;

namespace Sorcha;

// Emote mods in the studio: previewing a mod that replaces an emote or an idle pose plays it on the character once its
// redraw is done (PreviewMod; ReplacedPose or EmoteMotions.For picks it, BrioPreview.Emotes.cs
// plays it), and the details panel's Play again plays it from the start. The studio goes back to its idle when the mod
// comes off or the player leaves Emotes, so other parts are judged on a still character. A frozen GPose pose the studio
// keeps (BrioPreview.KeepsPlayerPose) plays nothing. A mod replacing several emotes or poses (a couple mod's two doze
// poses, one per partner) lets the player pick the actor's under You play, as Partner plays does for the partner.
internal sealed partial class SorchaWindow
{
    // A preview's Penumbra redraw starts a frame or two after the settings change and restarts the base animation, so
    // the emote waits until the redraw has begun and its model is shown again, at most EmoteRedrawWaitFrames.
    private const ulong EmoteRedrawStartFrames = 4;
    private const ulong EmoteRedrawWaitFrames = 120;

    private sealed record EmoteRequest(ModChoice Mod, ulong RequestedFrame);

    private sealed record EmotePlay(EmoteMotion Emote, string ModDirectory);

    // The Emotes mod waiting for its preview's redraw, and the emote or pose playing; null while the studio holds its idle.
    private EmoteRequest? pendingEmote;
    private EmotePlay? playingEmote;
    // Mod directory -> what its last preview played, for the details panel: a pose is only known once previewed.
    private readonly Dictionary<string, EmoteMotion> previewedMotions = new(StringComparer.OrdinalIgnoreCase);
    // Mod directory -> the emote or pose picked under You play, which the mod's later previews play too. Picks last the
    // session.
    private readonly Dictionary<string, EmoteMotion> actorPicks = new(StringComparer.OrdinalIgnoreCase);

    private void ResetEmotes()
    {
        pendingEmote = null;
        playingEmote = null;
        previewedMotions.Clear();
        actorPicks.Clear();
        ResetPartner();
    }

    // After an Emotes mod's preview: what it replaces plays once the redraw is done.
    private void QueueModEmote(ModChoice mod)
    {
        if (mod.Categories == ModCategory.Emotes && brio.CanPlayEmotes)
            pendingEmote = new EmoteRequest(mod, pluginInterface.UiBuilder.FrameCount);
    }

    // The idle pose a previewed mod replaces for the studio actor: a pose loop its meta.json lists, for the file the
    // actor's race loads (EmoteMotions.LoopFile), that Penumbra now serves the actor from elsewhere. Listing alone is not
    // enough, since the option holding it may be off. Read once the redraw is done, when Penumbra has the new settings.
    private EmoteMotion? ReplacedPose(ModChoice mod)
    {
        var listed = preview.PoseLoopsOf(mod);
        if (listed.Count == 0 || brio.ActorRaceSexId() is not { } race)
            return null;
        foreach (var pose in emotes.Poses())
        {
            if (emotes.LoopFile(pose, race) is not { } file || !listed.Contains(file, StringComparer.OrdinalIgnoreCase))
                continue;
            // Exact: a mod's own file often sits under the same relative path inside its folder.
            if (preview.ServedToPreviewActor(file) is { } served && !served.Replace('\\', '/').Equals(file, StringComparison.OrdinalIgnoreCase))
                return pose;
        }
        return null;
    }

    // Each studio frame: plays a queued emote once its redraw is done, and stops an emote whose mod came off or whose
    // part the player left.
    private void KeepEmotePlaying()
    {
        var directory = pendingEmote?.Mod.Directory ?? playingEmote?.ModDirectory;
        if (directory is null)
            return;
        if (selectedSection < 0 || CurrentCategory.Category != ModCategory.Emotes
            || !preview.ActiveLayers.Any(layer => IsSelectedMod(layer.ModDirectory, directory)))
        {
            pendingEmote = null;
            if (playingEmote is not null)
            {
                playingEmote = null;
                brio.StopEmote();
            }
            return;
        }
        if (pendingEmote is not { } pending)
            return;
        var waited = pluginInterface.UiBuilder.FrameCount - pending.RequestedFrame;
        if (waited < EmoteRedrawStartFrames
            || waited < EmoteRedrawWaitFrames && (brio.IsCatchingUpAfterRedraw || brio.IsLocalActorModelShown() != true))
            return;
        pendingEmote = null;
        // The player's pick, else a pose first: a sitting pose's mod also names the sitting emote, whose own loop is
        // another pose.
        var motion = ActorPick(pending.Mod) ?? ReplacedPose(pending.Mod) ?? emotes.For(pending.Mod);
        if (motion is null)
        {
            previewedMotions.Remove(pending.Mod.Directory);
            return;
        }
        previewedMotions[pending.Mod.Directory] = motion;
        playingEmote = PlayWithPartner(motion, pending.Mod.Directory) ? new EmotePlay(motion, pending.Mod.Directory) : null;
    }

    // An emote mod's line in the details panel: the emote or pose it replaces, with its chat command, and Play again while
    // it is previewed, with the partner's controls. siblings: the other installed mods of the online bundle shown, which
    // the partner may play from. False for any other mod.
    private bool DrawEmoteDetail(ModChoice mod, IReadOnlyList<ModChoice> siblings)
    {
        if ((previewedMotions.GetValueOrDefault(mod.Directory) ?? emotes.For(mod)) is not { } emote)
            return false;
        var playable = IsPreviewed(mod) && brio.CanPlayEmotes;
        if (!playable || !DrawActorMotion(mod, emote))
            WrappedText(Muted, $"Replaces {emote.Command} ({emote.Name})");
        if (playable)
        {
            ImGui.Spacing();
            if (SecondaryButton("Play again", ButtonHeight.Row, ShareWidth(0.5f)) && PlayWithPartner(emote, mod.Directory))
            {
                pendingEmote = null;
                playingEmote = new EmotePlay(emote, mod.Directory);
            }
            ImGui.SameLine();
            ImGui.BeginDisabled(!brio.CanSpawnPartner || playingEmote is null);
            var hasPartner = HasPartnerFor(mod);
            if (SecondaryButton(hasPartner ? "Remove partner" : "Add partner", ButtonHeight.Row))
            {
                if (hasPartner)
                    RemovePartners();
                else
                    AddPartner(mod);
            }
            ImGui.EndDisabled();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Adds a partner for emotes made for two");
            DrawPartnerChoices(mod, emote, siblings);
        }
        return true;
    }

    // The pick under You play while the mod still offers it.
    private EmoteMotion? ActorPick(ModChoice mod)
        => actorPicks.GetValueOrDefault(mod.Directory) is { } pick && ModMotionsOf(mod).Any(motion => motion.Loop == pick.Loop)
            ? pick
            : null;

    // You play: the emote or pose the actor plays, when its mod replaces more than one. A pick plays at once, with the
    // partner's beside it. False when the mod replaces one, which its Replaces line names instead.
    private bool DrawActorMotion(ModChoice mod, EmoteMotion current)
    {
        var motions = ModMotionsOf(mod);
        if (motions.Length < 2)
            return false;
        WrappedText(Muted, "You play");
        EmoteMotion? picked = null;
        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##SorchaActorEmote", $"{current.Command} ({current.Name})"))
        {
            CloseOnEscape();
            BeginChoiceSearch(motions.Length);
            EmoteMotion? last = null;
            foreach (var motion in motions)
            {
                var label = $"{motion.Command} ({motion.Name})";
                if (!ChoiceShows(label))
                    continue;
                last = motion;
                var selected = motion.Loop == current.Loop;
                if (ImGui.Selectable($"{label}##{motion.Loop}", selected) && !selected)
                    picked = motion;
            }
            if (ChoiceEntered && last is not null)
            {
                if (last.Loop != current.Loop)
                    picked = last;
                ImGui.CloseCurrentPopup();
            }
            ImGui.EndCombo();
        }
        if (picked is null)
            return true;
        actorPicks[mod.Directory] = picked;
        previewedMotions[mod.Directory] = picked;
        if (PlayWithPartner(picked, mod.Directory))
        {
            pendingEmote = null;
            playingEmote = new EmotePlay(picked, mod.Directory);
        }
        return true;
    }
}
