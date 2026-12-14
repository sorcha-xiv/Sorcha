using System.Numerics;
using System.Text.Json.Serialization;

namespace Sorcha;

// Where a pose's or an emote's partner stands, in the actor's own frame: Side meters along the actor's X axis, Up above its feet,
// Forward in front of it (+Z, the way it faces), Turn degrees about the vertical from the actor's facing, and Height the
// partner's height as a share of the actor's (1 for the same height). Pose files often say only part of this (a .cmp
// says nothing, and none says the heights its creator used), so the player sets the rest (SorchaWindow.PosePlacement.cs).
// The actor's own placement uses the same record in the stage's frame (BrioPreview.ActorPlacement.cs), Height unused.
internal sealed record PosePlacement(float Side, float Up, float Forward, float Turn, float Height)
{
    // The sliders span these ranges, so a narrower range means finer steps when a handle is dragged.
    public const float MaxSide = 2f;
    public const float MaxUp = 1f;
    public const float MaxForward = 2f;
    public const float MinHeight = 0.5f;
    public const float MaxHeight = 2f;

    // Beside the actor, facing its way, as tall: where a partner stands when its files do not say.
    public static readonly PosePlacement Beside = new(0.7f, 0f, 0f, 0f, 1f);

    // In front of the actor, facing it.
    public static readonly PosePlacement FacingYou = new(0f, 0f, 0.45f, 180f, 1f);

    // On the actor's spot, facing its way: where an emote's partner stands unless moved, couple animations being
    // authored around one shared origin.
    public static readonly PosePlacement OnYourSpot = new(0f, 0f, 0f, 0f, 1f);

    [JsonIgnore]
    public Vector3 Offset => new(Side, Up, Forward);

    [JsonIgnore]
    public Quaternion Rotation => Quaternion.CreateFromAxisAngle(Vector3.UnitY, Turn * MathF.PI / 180f);

    // The files' spot (PosePack.Placement) at the actor's height: its turn kept about the vertical only, since a
    // character stands upright.
    public static PosePlacement From(Vector3 offset, Quaternion turn)
    {
        var forward = Vector3.Transform(Vector3.UnitZ, turn);
        return new PosePlacement(offset.X, offset.Y, offset.Z, MathF.Atan2(forward.X, forward.Z) * 180f / MathF.PI, 1f).Clamped();
    }

    // Within the controls' ranges, the turn in (-180, 180].
    public PosePlacement Clamped()
    {
        var turn = Turn % 360f;
        turn = turn > 180f ? turn - 360f : turn <= -180f ? turn + 360f : turn;
        return this with
        {
            Side = Math.Clamp(Side, -MaxSide, MaxSide),
            Up = Math.Clamp(Up, -MaxUp, MaxUp),
            Forward = Math.Clamp(Forward, -MaxForward, MaxForward),
            Turn = turn,
            Height = Math.Clamp(Height, MinHeight, MaxHeight),
        };
    }

    [JsonIgnore]
    public bool IsFinite => float.IsFinite(Side) && float.IsFinite(Up) && float.IsFinite(Forward) && float.IsFinite(Turn) && float.IsFinite(Height);

    // This partner placement moved so the partner stays where it stands while the actor's own placement goes from `from`
    // to `to`; its height is kept.
    public PosePlacement Rebased(PosePlacement from, PosePlacement to)
    {
        var onStage = from.Offset + Vector3.Transform(Offset, from.Rotation);
        var offset = Vector3.Transform(onStage - to.Offset, Quaternion.Inverse(to.Rotation));
        return new PosePlacement(offset.X, offset.Y, offset.Z, Turn + from.Turn - to.Turn, Height).Clamped();
    }

    // This actor placement turned to `turn` about the middle of its group, the actor and its partners at `partners` (in the
    // actor's frame), so the group turns in place instead of swinging around the actor. The middle stays put, so a drag
    // can turn the group a little each frame.
    public PosePlacement TurnedAbout(float turn, IReadOnlyList<PosePlacement> partners)
    {
        var sum = Vector3.Zero;
        foreach (var partner in partners)
            sum += partner.Offset;
        var middle = Vector3.Transform(sum / (partners.Count + 1), Rotation);
        var shift = Offset + middle - Vector3.Transform(middle, Quaternion.CreateFromAxisAngle(Vector3.UnitY, (turn - Turn) * MathF.PI / 180f));
        return (this with { Side = shift.X, Forward = shift.Z, Turn = turn }).Clamped();
    }
}

internal sealed record PosePlacementsFile(int Version, Dictionary<string, PosePlacement> Placements);

// The placements the player set (pose-placements.json), by pose mod key (OnlineMod.Key) or by an emote mod's
// "emote/<Penumbra mod directory>": a pose mod's partner stands there whichever of its poses either character holds, an
// emote mod's whichever motion it plays, until the player resets it. Every error leaves a mod at its own spot. Used on the framework thread only; each change is written at once and atomically.
internal sealed class PosePlacements
{
    private const int CurrentVersion = 1;
    private const int MaxMods = 2_000;
    private const int MaxKeyLength = 256;
    private readonly string path;
    private readonly Dictionary<string, PosePlacement> placements = new(StringComparer.Ordinal);

    public PosePlacements(string configDirectory)
    {
        path = Path.Combine(configDirectory, "pose-placements.json");
        Problem = Load();
    }

    // Empty when the file loaded or did not exist yet; otherwise why it was not read.
    public string Problem { get; private set; }

    public PosePlacement? Get(string key) => placements.GetValueOrDefault(key);

    // False only when the change could not be written; a value that is not a number is never kept.
    public bool Set(string key, PosePlacement placement)
    {
        if (key.Length is 0 or > MaxKeyLength || !placement.IsFinite || !placements.ContainsKey(key) && placements.Count >= MaxMods)
            return false;
        placements[key] = placement.Clamped();
        return Save();
    }

    public bool Forget(string key) => !placements.Remove(key) || Save();

    private string Load()
    {
        if (!File.Exists(path))
            return string.Empty;
        try
        {
            var file = RecipeStore.Read<PosePlacementsFile>(path);
            if (file.Version != CurrentVersion)
                return $"pose-placements.json has version {file.Version}.";
            foreach (var (key, placement) in file.Placements.Take(MaxMods))
            {
                if (key.Length is > 0 and <= MaxKeyLength && placement is { IsFinite: true })
                    placements[key] = placement.Clamped();
            }
            return string.Empty;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            return $"pose-placements.json could not be read ({exception.GetType().Name}).";
        }
    }

    private bool Save()
    {
        try
        {
            RecipeStore.WriteAtomic(path, new PosePlacementsFile(CurrentVersion, new Dictionary<string, PosePlacement>(placements, StringComparer.Ordinal)));
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

#if DEBUG
    public static void SelfCheck()
    {
        var facing = PosePlacement.From(new Vector3(0.1f, 0f, 0.5f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI));
        if (MathF.Abs(MathF.Abs(facing.Turn) - 180f) > 0.01f || facing.Height != 1f || facing.Offset != new Vector3(0.1f, 0f, 0.5f)
            || BrioPoseJson.RotationDistance(facing.Rotation, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI)) > 0.00001f)
            throw new InvalidOperationException("A file's spot must become the same placement.");
        if (new PosePlacement(9f, -9f, 9f, 540f, 9f).Clamped() != new PosePlacement(PosePlacement.MaxSide, -PosePlacement.MaxUp, PosePlacement.MaxForward, 180f, PosePlacement.MaxHeight)
            || new PosePlacement(0f, 0f, 0f, -190f, 0.1f).Clamped() is not { Turn: 170f, Height: PosePlacement.MinHeight })
            throw new InvalidOperationException("A placement must stay within the controls' ranges.");

        // The actor moving and turning under "You" leaves its partner where it stood.
        var actorFrom = new PosePlacement(0.1f, 0f, -0.2f, 30f, 1f);
        var actorTo = new PosePlacement(-0.4f, -0.3f, 0.5f, -75f, 1f);
        var partnerAt = new PosePlacement(0.7f, 0.1f, 0.2f, 160f, 0.9f);
        var rebased = partnerAt.Rebased(actorFrom, actorTo);
        if (Vector3.Distance(actorFrom.Offset + Vector3.Transform(partnerAt.Offset, actorFrom.Rotation), actorTo.Offset + Vector3.Transform(rebased.Offset, actorTo.Rotation)) > 0.0001f
            || BrioPoseJson.RotationDistance(actorFrom.Rotation * partnerAt.Rotation, actorTo.Rotation * rebased.Rotation) > 0.00001f || rebased.Height != partnerAt.Height)
            throw new InvalidOperationException("A partner must stay where it stands while the actor moves alone.");

        // Turning a pair half around under "Both" swaps their spots about their middle.
        var pair = PosePlacement.Beside with { Side = 1f };
        var turned = PosePlacement.OnYourSpot.TurnedAbout(180f, [pair]);
        if (Vector3.Distance(turned.Offset, new Vector3(1f, 0f, 0f)) > 0.0001f || turned.Turn != 180f
            || Vector3.Distance(turned.Offset + Vector3.Transform(pair.Offset, turned.Rotation), Vector3.Zero) > 0.0001f
            || PosePlacement.OnYourSpot.TurnedAbout(90f, []) is not { Side: 0f, Forward: 0f, Turn: 90f })
            throw new InvalidOperationException("A group must turn about its middle.");

        var root = Path.Combine(Path.GetTempPath(), $"SorchaPosePlacements-{Guid.NewGuid():N}");
        try
        {
            var store = new PosePlacements(root);
            var placed = new PosePlacement(0.2f, 0.05f, 0.4f, 175f, 1.1f);
            if (!store.Set("xma/1", placed) || !store.Set("xma/2", PosePlacement.Beside) || store.Set("xma/3", placed with { Side = float.NaN })
                || store.Set(string.Empty, placed))
                throw new InvalidOperationException("Placements must be kept by mod, never one that is not a number.");
            var reloaded = new PosePlacements(root);
            if (reloaded.Problem.Length > 0 || reloaded.Get("xma/1") != placed || reloaded.Get("xma/3") is not null
                || !reloaded.Forget("xma/1") || new PosePlacements(root).Get("xma/1") is not null || new PosePlacements(root).Get("xma/2") != PosePlacement.Beside)
                throw new InvalidOperationException("Placements must survive a reload and go when forgotten.");
            File.WriteAllText(Path.Combine(root, "pose-placements.json"), "not json");
            if (new PosePlacements(root) is not { Problem.Length: > 0 } broken || broken.Get("xma/2") is not null)
                throw new InvalidOperationException("An unreadable file must leave every mod at its files' spot.");
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }
#endif
}
