using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Utility;
using static Sorcha.StudioTheme;

namespace Sorcha;

// XIV Mod Archive's poses (Emotes > Poses): pose files for posing tools, read from a card's download
// (OnlineLibrary.ReadPosesAsync, PosePack) and held on the studio actor through Brio (BrioPreview.Poses.cs). Nothing is
// installed in Penumbra, so the part has no Installed tab. A card's action downloads its file once, then poses the
// character with the file whose name gives its gender and race (PoseNames), else the first; its details list the pack's
// poses. Add partner brings the emote partner (SorchaWindow.Partner.cs) on the file whose name suits it beside the
// actor's, else the pack's next one, standing where that pose's character stood beside the actor's (PosePack.Placement). Leaving Poses, the card's take-off and Exit (BrioPreview.Stop) put the studio's idle back. One
// download runs at a time. A frozen GPose pose the studio keeps (BrioPreview.KeepsPlayerPose) takes no pose.
internal sealed partial class SorchaWindow
{
    private sealed class PoseFetch(OnlineEntry entry)
    {
        public OnlineEntry Entry { get; } = entry;
        public CancellationTokenSource Cancellation { get; } = new();
        public Task<PosePack>? Reading { get; set; }
        // Written by the reading thread, 0 to 1.
        public double Progress;
    }

    // The pose the actor holds: its card (OnlineMod.Key) and the pose's index in that card's pack.
    private sealed record HeldPose(string Key, int Index);

    // Packs read this session, by OnlineMod.Key.
    private readonly Dictionary<string, PosePack> posePacks = new(StringComparer.Ordinal);
    private PoseFetch? poseFetch;
    private HeldPose? actorPose;
    // The partner's pose in the held pack; a new partner starts on the one its name suits (PoseNames.PartnerStart), else
    // the pack's next pose (PosePack.PartnerStart), until the player gives it one (partnerPosePicked).
    private int partnerPoseIndex;
    private bool partnerPosePicked;

    private void ResetPoses()
    {
        CancelPoseFetch();
        posePacks.Clear();
        actorPose = null;
        partnerPoseIndex = 0;
        partnerPosePicked = false;
    }

    private void CancelPoseFetch()
    {
        if (poseFetch is not { } current)
            return;
        poseFetch = null;
        current.Cancellation.Cancel();
    }

    private static bool IsPoseCard(OnlineEntry entry) => OnlineLibrary.TakesPoses(entry.Mod);

    private bool HoldsPoseOf(OnlineEntry entry) => actorPose?.Key == entry.Mod.Key;

    private bool ActorHoldsPose(string key) => actorPose?.Key == key && brio.IsActorPosed;

    // Whether a click poses the character without a download: its pack was read this session or its file is on disk.
    private bool HasPoses(OnlineEntry entry) => posePacks.ContainsKey(entry.Mod.Key) || entry.Downloaded && entry.Package.Kind == PackageKind.Poses;

    // 0 to 1 for the card whose poses are downloading or being read, else null.
    private float? PoseFetchProgress(OnlineEntry entry)
        => poseFetch is { } current && current.Entry.Mod.Key == entry.Mod.Key ? 0.03f + 0.97f * (float)Volatile.Read(ref current.Progress) : null;

    private string PoseRefusal => brio.KeepsPlayerPose
        ? "Your character keeps the pose you set in GPose, so the studio does not pose it."
        : "Brio cannot pose your character right now.";

    // A pose card's action icon and its details' main button: takes the held pose off, or poses the character with the
    // card's first pose, downloading its file first when needed.
    private bool RunPoseAction(OnlineEntry entry)
    {
        if (HoldsPoseOf(entry))
            return TakePoseOff();
        // Opens the player's own browser on the mod's page, on the source's own host, as for any card Sorcha cannot use.
        if (entry.Mod.File.IsPending && entry.Package.Problem.Length > 0 || entry.Downloaded && entry.Package.Kind == PackageKind.Unsupported)
        {
            Util.OpenLink(entry.Mod.PageUrl);
            return false;
        }
        if (!brio.CanPose)
        {
            SetAction(PoseRefusal, false);
            return false;
        }
        if (posePacks.TryGetValue(entry.Mod.Key, out var read))
            return PoseActor(entry.Mod.Key, ActorStartPose(read));
        if (!entry.Downloaded && !entry.Mod.File.IsPending && !entry.Mod.File.IsDownload)
            return false;
        if (poseFetch is { } running)
        {
            SetAction($"Sorcha is still getting {running.Entry.Title}. Try this one when it is done.", false);
            return false;
        }
        var fetch = new PoseFetch(entry);
        fetch.Reading = ReadPosesAsync(entry, value => Volatile.Write(ref fetch.Progress, value), fetch.Cancellation.Token);
        poseFetch = fetch;
        SetAction(entry.Downloaded ? $"Reading {entry.Title}..." : $"Downloading {entry.Title}...", true);
        Trace("poses.start", true, $"Mod {entry.Mod.Key}: {(entry.Downloaded ? "reading its poses from disk" : "downloading its poses")}.");
        return true;
    }

    private async Task<PosePack> ReadPosesAsync(OnlineEntry entry, Action<double> progress, CancellationToken cancellation)
    {
        if (entry.Mod.File.IsPending)
            entry = await xmaSearch.ResolveAsync(entry, cancellation).ConfigureAwait(false);
        try
        {
            return await online.ReadPosesAsync(entry, progress, cancellation).ConfigureAwait(false);
        }
        finally
        {
            // A search page's card is not in a listing, so OnlineLibrary's reload does not show what the download holds.
            if (entry.Mod.Source == ModSources.XivModArchive)
                xmaSearch.Refresh(entry);
        }
    }

    // Each studio frame: the studio's idle back once the player leaves Poses, and a finished download's first pose on the
    // character while the player still looks at its card.
    private void AdvancePoses()
    {
        if (actorPose is not null && !OnPosesPart)
            TakePoseOff();
        if (poseFetch is not { Reading: { IsCompleted: true } reading } fetch)
            return;
        poseFetch = null;
        var key = fetch.Entry.Mod.Key;
        if (!reading.IsCompletedSuccessfully)
        {
            var error = reading.Exception?.GetBaseException();
            SetAction(error is InvalidDataException ? error.Message : $"{fetch.Entry.Title} could not be read.", false);
            Trace("poses.fail", false, $"Mod {key}: {error?.GetType().Name ?? "Canceled"}.");
            return;
        }
        var pack = reading.Result;
        posePacks[key] = pack;
        Trace("poses.read", true, $"Mod {key}: {pack.Poses.Count} pose(s), {pack.Poses.Count(pose => pose.Position is not null && pose.Rotation is not null)} saying where their character stood.");
        if (OnPosesPart && selectedOnlineKey == key)
            PoseActor(key, ActorStartPose(pack));
        else
            SetAction(string.Empty, true);
    }

    private bool OnPosesPart => selectedSection >= 0 && !ShowsGameOptions && CurrentCategory.Category == ModCategory.Poses;

    private int ActorStartPose(PosePack pack)
        => brio.ActorRaceSexId() is { } actor ? PoseNames.ActorStart(pack.Poses, actor) ?? 0 : 0;

    // The character on the pack's pose at index. A partner on stage for the same pack stays, moved to where its pose's
    // character stood beside this one; another card's partner leaves (KeepPartner).
    private bool PoseActor(string key, int index)
    {
        if (posePacks.GetValueOrDefault(key) is not { } pack || index < 0 || index >= pack.Poses.Count)
            return false;
        var samePack = actorPose?.Key == key;
        if (!brio.PoseActor(pack.Poses[index]))
        {
            TakePoseOff();
            SetAction("Brio could not load this pose on your character.", false);
            Trace("poses.actor", false, $"Mod {key}: Brio refused pose {index + 1} of {pack.Poses.Count}.");
            return false;
        }
        actorPose = new HeldPose(key, index);
        if (!samePack)
        {
            partnerPoseIndex = PosePack.PartnerStart(index, pack.Poses.Count);
            partnerPosePicked = false;
        }
        else if (partnerPose == key && partnerStage == PartnerStage.Dancing)
            PlacePosePartner(pack, actorPose);
        SetAction(string.Empty, true);
        Trace("poses.actor", true, $"Mod {key}: pose {index + 1} of {pack.Poses.Count} on the actor.");
        return true;
    }

    // Back to the studio's idle, without the pose's partner.
    private bool TakePoseOff()
    {
        actorPose = null;
        if (partnerPose is not null)
            RemovePartner();
        if (brio.UnposeActor())
            return true;
        SetAction("Brio could not take the pose off your character.", false);
        return false;
    }

    // A partner for the pose the actor holds, dressed in the picked look; KeepPartner poses it once it is drawn.
    private bool AddPosePartner(string key)
    {
        RemovePartner();
        if (!ActorHoldsPose(key))
        {
            SetAction("Pose your character before adding a partner.", false);
            return false;
        }
        if (!BringPartner((index, look, _) => preview.DressPosePartner(index, look) ? null : "Penumbra could not give the partner its own collection."))
            return false;
        partnerPose = key;
        return true;
    }

    // KeepPartner's last stage for a pose: the partner on its pose, at its spot beside the actor.
    private bool PosePartnerNow()
    {
        if (actorPose is not { } held || posePacks.GetValueOrDefault(held.Key) is not { } pack)
            return false;
        if (!partnerPosePicked && brio.PartnerRaceSexId() is { } partner)
            partnerPoseIndex = PoseNames.PartnerStart(pack.Poses, held.Index, partner, brio.ActorRaceSexId()) ?? partnerPoseIndex;
        partnerPoseIndex = Math.Clamp(partnerPoseIndex, 0, pack.Poses.Count - 1);
        if (!brio.PosePartner(pack.Poses[partnerPoseIndex]))
            return false;
        PlacePosePartner(pack, held);
        return true;
    }

    // A pose card's details under its main button, once its poses were read: the pack's poses as rows, then, while the
    // character holds one of them, Add partner and the Partner options fold shared with emotes: the partner's look, and its
    // placement while it holds a pose (SorchaWindow.PosePlacement.cs). A pose partner's height is part of its placement,
    // so the emotes' Partner height is not shown. Folded, the header also says when the mod has a saved placement.
    private void DrawPoseDetail(OnlineEntry entry)
    {
        var key = entry.Mod.Key;
        if (posePacks.GetValueOrDefault(key) is not { } pack)
            return;
        var held = HoldsPoseOf(entry) ? actorPose : null;
        var partnerHere = partnerPose == key;
        if (pack.Poses.Count > 1)
            DrawPoseRows(key, pack, held, partnerHere && partnerStage == PartnerStage.Dancing);
        if (held is null || !brio.CanPose)
            return;
        ImGui.Spacing();
        ImGui.BeginDisabled(!brio.CanSpawnPartner);
        if (SecondaryButton(partnerHere ? "Remove partner" : "Add partner", ButtonHeight.Row))
        {
            if (partnerHere)
                RemovePartner();
            else
                AddPosePartner(key);
        }
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip("For poses made for two: a character of the other gender on the pose made for it, where its character stood beside yours.");
        ImGui.Spacing();
        if (DrawFoldHeader("Partner options", partnerOptionsOpen, partnerOptionsOpen ? null : PosePartnerSummary(key)))
            partnerOptionsOpen = !partnerOptionsOpen;
        if (!partnerOptionsOpen)
            return;
        DrawPartnerLook(partnerHere ? () => AddPosePartner(key) : null);
        if (partnerHere && partnerStage == PartnerStage.Dancing)
            DrawPosePlacement(key, pack, held);
    }

    private string? PosePartnerSummary(string key)
    {
        var summary = PartnerChoicesSummary(null, null);
        if (posePlacements.Get(key) is null)
            return summary;
        return summary is null ? "saved placement" : $"{summary}, saved placement";
    }

    // The pack's poses as framed rows, like a bundle's versions: the pose's name on the left, cut to fit, and who holds it
    // on the right. A click poses the character with it; with a partner on stage, the icon at the row's right gives it to
    // the partner instead.
    private void DrawPoseRows(string key, PosePack pack, HeldPose? held, bool partnerPosed)
    {
        ImGui.Spacing();
        var height = HeightOf(ButtonHeight.Row);
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var padding = ImGui.GetStyle().FramePadding;
        var draw = ImGui.GetWindowDrawList();
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(spacing, RowGap));
        for (var index = 0; index < pack.Poses.Count; index++)
        {
            var pose = pack.Poses[index];
            var yours = held?.Index == index;
            var partners = partnerPosed && partnerPoseIndex == index;
            var state = yours && partners ? "you and partner" : yours ? "you" : partners ? "partner" : string.Empty;
            var width = ImGui.GetContentRegionAvail().X - (partnerPosed ? height + spacing : 0f);
            ImGui.PushID(index);
            var start = ImGui.GetCursorScreenPos();
            if (yours)
                ImGui.PushStyleColor(ImGuiCol.Button, SelectionBackground);
            var clicked = SurfaceButton("##Pose", new Vector2(width, height));
            if (yours)
                ImGui.PopStyleColor();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(yours ? pose.Label : $"{pose.Label}\nPose your character");
            if (clicked && !yours)
                PoseActor(key, index);
            var stateSize = ImGui.CalcTextSize(state);
            var stateStart = new Vector2(start.X + width - padding.X - stateSize.X, start.Y + padding.Y);
            if (state.Length > 0)
                draw.AddText(stateStart, ImGui.GetColorU32(Muted), state);
            draw.PushClipRect(start, new Vector2(stateStart.X - padding.X, start.Y + height), true);
            draw.AddText(start + padding, ImGui.GetColorU32(ImGuiCol.Text), pose.Label);
            draw.PopClipRect();
            if (partnerPosed)
            {
                ImGui.SameLine(0, spacing);
                if (IconButton(FontAwesomeIcon.UserFriends, $"{pose.Label}\nGive this pose to the partner", partners ? Success : null) && !partners)
                {
                    partnerPoseIndex = index;
                    partnerPosePicked = true;
                    if (!PosePartnerNow())
                        SetAction("Brio could not load this pose on the partner.", false);
                }
            }
            ImGui.PopID();
        }
        ImGui.PopStyleVar();
    }
}
