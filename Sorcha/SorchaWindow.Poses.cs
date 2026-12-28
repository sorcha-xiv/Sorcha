using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Utility;
using static Sorcha.StudioTheme;

namespace Sorcha;

// XIV Mod Archive's poses (Emotes > Poses): pose files for posing tools, read from a card's download
// (OnlineLibrary.ReadPosesAsync, PosePack) and held on the studio actor through Brio (BrioPreview.Poses.cs). Nothing is
// installed in Penumbra, so the part has no Installed tab. A card's action downloads its file once, then poses the
// character with the file whose name gives its gender and race (PoseNames), else the first; its details list the pack's
// poses. The cast row under them (SorchaWindow.PoseCast.cs) brings partners (SorchaWindow.Partner.cs), each on the file
// whose name suits it among those no one holds, else the pack's next free one, standing where that pose's character stood
// beside the actor's (PosePack.Placement). A row's click gives its pose to the character picked in the cast row. Leaving
// Poses, the card's take-off and Exit (BrioPreview.Stop) put the studio's idle back. One download runs at a time. A frozen GPose pose the studio keeps (BrioPreview.KeepsPlayerPose) takes no pose.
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

    private void ResetPoses()
    {
        CancelPoseFetch();
        posePacks.Clear();
        actorPose = null;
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
        SetAction(entry.Downloaded ? $"Reading {entry.Title}" : $"Downloading {entry.Title}", true);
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

    // The character on the pack's pose at index. Partners on stage for the same pack stay, moved to where their poses'
    // characters stood beside this one; another card's partners leave (KeepPartner).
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
        if (samePack && partnerPose == key)
            PlacePosePartners(pack, actorPose);
        SetAction(string.Empty, true);
        Trace("poses.actor", true, $"Mod {key}: pose {index + 1} of {pack.Poses.Count} on the actor.");
        return true;
    }

    // Back to the studio's idle, without the pose's partners.
    private bool TakePoseOff()
    {
        actorPose = null;
        if (partnerPose is not null)
            RemovePartners();
        if (brio.UnposeActor())
            return true;
        SetAction("Brio could not take the pose off your character.", false);
        return false;
    }

    // One more partner for the pose the actor holds, in the look picked for the next partner; KeepPartner poses it once it
    // is drawn. Another card's partners leave first.
    private CastPartner? AddPosePartner(string key)
    {
        if (!ActorHoldsPose(key))
        {
            SetAction("Pose your character before adding a partner.", false);
            return null;
        }
        if (partnerPose != key)
            RemovePartners();
        return BringPosePartner(key, partnerLookChoice, partnerSavedLookId, cast.Count);
    }

    // A pose partner in a look, at position at among the cast.
    private CastPartner? BringPosePartner(string key, PartnerLookChoice choice, string? savedLookId, int at)
    {
        if (BringPartner(choice, savedLookId, at, (index, look, _) => preview.DressPosePartner(index, look) ? null : "Penumbra could not give the partner its own collection.") is not { } partner)
            return null;
        partnerPose = key;
        return partner;
    }

    // A pose partner brought again in the look just picked for it, in its place in the cast, on the pose it held and at its
    // own saved placement.
    private bool RelookPosePartner(CastPartner partner)
    {
        var at = cast.IndexOf(partner);
        if (partnerPose is not { } key || at < 0)
            return false;
        var selected = selectedCast;
        RemoveCastPartner(partner);
        if (BringPosePartner(key, partnerLookChoice, partnerSavedLookId, at) is not { } relooked)
            return false;
        (relooked.PoseIndex, relooked.PosePicked, relooked.PlacementNumber) = (partner.PoseIndex, partner.PosePicked, partner.PlacementNumber);
        selectedCast = selected;
        return true;
    }

    // KeepPartner's last stage for a pose: the partner on its pose, at its spot beside the actor. Its first pose is the
    // file its name suits among those no other character holds (PoseNames.PartnerStart), else the next free one.
    private bool PosePartnerNow(CastPartner partner)
    {
        if (actorPose is not { } held || posePacks.GetValueOrDefault(held.Key) is not { } pack)
            return false;
        if (partner.PoseIndex is null)
        {
            var taken = new HashSet<int> { held.Index };
            foreach (var other in cast)
                if (other.PoseIndex is { } index && !ReferenceEquals(other, partner))
                    taken.Add(index);
            partner.PoseIndex = (brio.PartnerRaceSexId(partner.Character) is { } race
                    ? PoseNames.PartnerStart(pack.Poses, taken, held.Index, race, brio.ActorRaceSexId())
                    : null)
                ?? PosePack.PartnerStart(held.Index, pack.Poses.Count, taken);
        }
        var poseIndex = Math.Clamp(partner.PoseIndex.Value, 0, pack.Poses.Count - 1);
        partner.PoseIndex = poseIndex;
        if (!brio.PosePartner(partner.Character, pack.Poses[poseIndex]))
            return false;
        PlacePosePartner(pack, held, partner);
        return true;
    }

    // A pose card's details under its main button, once its poses were read: the pack's poses as rows, then, while the
    // character holds one of them, the cast row (SorchaWindow.PoseCast.cs) and the Partner options fold shared with
    // emotes, for the character picked in the cast row: a partner's look and its placement while it holds a pose
    // (SorchaWindow.PosePlacement.cs), or with the player picked, the look the next partner comes in. A pose partner's
    // height is part of its placement, so the emotes' Partner height is not shown. Folded, the header also says when the
    // picked partner has a saved placement.
    private void DrawPoseDetail(OnlineEntry entry)
    {
        var key = entry.Mod.Key;
        if (posePacks.GetValueOrDefault(key) is not { } pack)
            return;
        var held = HoldsPoseOf(entry) ? actorPose : null;
        var castHere = partnerPose == key;
        if (pack.Poses.Count > 1)
            DrawPoseRows(key, pack, held, castHere);
        if (held is null || !brio.CanPose)
            return;
        ImGui.Spacing();
        DrawPoseCast(key, pack, castHere);
        ImGui.Spacing();
        var selected = castHere ? SelectedPartner : null;
        if (DrawFoldHeader("Partner options", partnerOptionsOpen, partnerOptionsOpen ? null : PosePartnerSummary(key, selected)))
            partnerOptionsOpen = !partnerOptionsOpen;
        if (!partnerOptionsOpen)
            return;
        DrawPartnerLook(selected is null && castHere ? "Next partner looks like" : "Partner looks like", selected,
            selected is null ? null : () => RelookPosePartner(selected));
        if (selected is { Stage: PartnerStage.Dancing })
            DrawPosePlacement(key, pack, held, selected);
    }

    // The picked partner's look and saved placement (its own or the actor's), or with the player picked, the next
    // partner's look and the first partner's or the actor's saved placement.
    private string? PosePartnerSummary(string key, CastPartner? selected)
    {
        var look = selected is null ? PartnerLookSummary(partnerLookChoice, partnerSavedLookId) : PartnerLookSummary(selected.LookChoice, selected.SavedLookId);
        if (!HasSavedPlacement(key, PosePlacementKey(key, selected?.PlacementNumber ?? 1)))
            return look;
        return look is null ? "saved placement" : $"{look}, saved placement";
    }

    // The pack's poses as framed rows, like a bundle's versions: the pose's name on the left, cut to fit, and who holds it
    // on the right. A click gives the pose to the character picked in the cast row; the rows that character holds are
    // highlighted.
    private void DrawPoseRows(string key, PosePack pack, HeldPose? held, bool castHere)
    {
        ImGui.Spacing();
        var height = HeightOf(ButtonHeight.Row);
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var padding = ImGui.GetStyle().FramePadding;
        var draw = ImGui.GetWindowDrawList();
        var selected = castHere && held is not null ? SelectedPartner : null;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(spacing, RowGap));
        for (var index = 0; index < pack.Poses.Count; index++)
        {
            var pose = pack.Poses[index];
            var yours = held?.Index == index;
            var picked = selected is null ? yours : selected.PoseIndex == index;
            var state = PoseHolders(index, yours, castHere);
            var width = ImGui.GetContentRegionAvail().X;
            ImGui.PushID(index);
            var start = ImGui.GetCursorScreenPos();
            if (picked)
                ImGui.PushStyleColor(ImGuiCol.Button, SelectionBackground);
            var clicked = SurfaceButton("##Pose", new Vector2(width, height));
            if (picked)
                ImGui.PopStyleColor();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(picked ? pose.Label : selected is null ? $"{pose.Label}\nPose your character" : $"{pose.Label}\nPose partner {PartnerNumber(selected)}");
            if (clicked && !picked)
                GivePose(key, index, selected);
            var stateSize = ImGui.CalcTextSize(state);
            var stateStart = new Vector2(start.X + width - padding.X - stateSize.X, start.Y + padding.Y);
            if (state.Length > 0)
                draw.AddText(stateStart, ImGui.GetColorU32(Muted), state);
            draw.PushClipRect(start, new Vector2(stateStart.X - padding.X, start.Y + height), true);
            draw.AddText(start + padding, ImGui.GetColorU32(ImGuiCol.Text), pose.Label);
            draw.PopClipRect();
            ImGui.PopID();
        }
        ImGui.PopStyleVar();
    }

    // Who holds a row's pose, as its right-hand text: "you", the numbers of the partners holding it, or both ("you, 2").
    // Built only for a row someone holds, so a long pack's rows allocate nothing.
    private string PoseHolders(int index, bool yours, bool castHere)
    {
        var holders = yours ? "you" : null;
        if (castHere)
        {
            for (var number = 1; number <= cast.Count; number++)
            {
                if (cast[number - 1] is { Stage: PartnerStage.Dancing } partner && partner.PoseIndex == index)
                    holders = holders is null ? CastNumbers[number - 1] : $"{holders}, {CastNumbers[number - 1]}";
            }
        }
        return holders ?? string.Empty;
    }

    // A row's click: the pose on the actor, or on the picked partner, which keeps it from then on.
    private void GivePose(string key, int index, CastPartner? partner)
    {
        if (partner is null)
        {
            PoseActor(key, index);
            return;
        }
        (partner.PoseIndex, partner.PosePicked) = (index, true);
        if (partner.Stage == PartnerStage.Dancing && !PosePartnerNow(partner))
            SetAction("Brio could not load this pose on the partner.", false);
    }
}
