using System.Numerics;
using System.Text;
using System.Text.Json;

namespace Sorcha;

// One pose file of a pack: its label (the file's name), its JSON as Brio loads it (LoadPoseFromJson), and where the
// posing tool's character stood when it was saved: the file's root Position and Rotation, which Brio and Anamnesis write
// and Brio's import leaves alone. Both are null when the file does not say. Legacy: a CMTool pose (.cmp), which Brio
// loads only from a file (CmToolPose); such a file never says where its character stood.
internal sealed record PoseFile(string Label, string Json, Vector3? Position, Quaternion? Rotation, bool Legacy = false);

// A pose card's poses (SorchaWindow.Poses.cs), read from its download (ModPackage's PackageKind.Poses: a .pose alone or
// an archive of them) on a background thread and kept in memory; nothing is installed. A couple pose is one file per
// character saved from one scene, so the partner stands where the second file's character stood relative to the
// first's (Placement).
internal sealed class PosePack(IReadOnlyList<PoseFile> poses)
{
    // What one pack may hold in memory, beyond which its other files are left out.
    private const long MaxTotalBytes = 64L << 20;
    // Characters of one scene stand within this of each other; farther apart, the files were not saved together.
    private const float MaxPartnerMeters = 10f;
    private const string WaistBone = "j_kosi";
    // Where a partner stands when the files do not say: beside the actor, so neither hides the other.
    private static readonly Vector3 BesideActor = new(0.7f, 0f, 0f);

    public IReadOnlyList<PoseFile> Poses { get; } = poses;

    // The poses of a downloaded file. Throws InvalidDataException with words for the player.
    public static PosePack Read(string path)
    {
        var report = ModPackage.Inspect(path, poses: true);
        if (report.Kind != PackageKind.Poses)
            throw new InvalidDataException(report.Problem.Length > 0 ? report.Problem : "This file holds no poses.");
        var poses = new List<PoseFile>();
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (report.Variants is [{ Entry.Length: 0 } single])
            {
                var bytes = new byte[stream.Length];
                stream.ReadExactly(bytes);
                Add(single.Label, bytes);
            }
            else
            {
                using var archive = PackageArchive.Open(stream, ModPackage.MaxEntries);
                long total = 0;
                foreach (var variant in report.Variants)
                {
                    total += variant.Bytes;
                    if (total > MaxTotalBytes)
                        break;
                    if (archive.ReadSmall(variant.Entry, (int)ModPackage.MaxPoseBytes) is { } bytes)
                        Add(variant.Label, bytes);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw new InvalidDataException("Sorcha could not read the downloaded file.");
        }
        return poses.Count > 0 ? new PosePack(poses) : throw new InvalidDataException("None of its pose files could be read.");

        void Add(string label, byte[] bytes)
        {
            if (Parse(label, bytes) is { } pose)
                poses.Add(pose);
        }
    }

    // A pose file Brio can load, else null: a JSON object with bones (Brio's import does nothing with a file without
    // them), or a CMTool pose Brio can read (CmToolPose.IsPose), whatever the file's extension. Many files start with a UTF-8 byte order
    // mark, which the JSON handed to Brio leaves out.
    internal static PoseFile? Parse(string label, byte[] bytes)
    {
        var start = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
        var json = bytes.AsMemory(start);
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;
            if (!root.TryGetProperty("Bones", out var bones) || bones.ValueKind != JsonValueKind.Object || !bones.EnumerateObject().Any())
                return CmToolPose.IsPose(root) ? new PoseFile(label, Encoding.UTF8.GetString(json.Span), null, null, Legacy: true) : null;
            Quaternion? rotation = null;
            if (Values(root, "Rotation", 4) is { } turn && new Quaternion(turn[0], turn[1], turn[2], turn[3]) is var read && read.LengthSquared() > 0.0001f)
                rotation = Quaternion.Normalize(read);
            Vector3? position = Values(root, "Position", 3) is { } at ? new Vector3(at[0], at[1], at[2]) : null;
            return new PoseFile(label, Encoding.UTF8.GetString(json.Span), position, rotation);
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException)
        {
            return null;
        }
    }

    private static float[]? Values(JsonElement root, string name, int count)
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? BrioPoseJson.Values(value.GetString()!, count) : null;

    // A bone the file turns and its rotation, to compare with Brio's export of the posed character: the head for a
    // regular pose; the waist for a CMTool pose (Waist, the game's j_kosi), since many leave the head null. Null when the
    // file has neither.
    public static (string Bone, Quaternion Rotation)? CheckedBone(PoseFile pose)
    {
        if (pose.Legacy)
            return CmToolPose.Rotation(pose.Json, "Waist") is { } waist ? (WaistBone, waist) : null;
        return BrioPoseJson.BoneRotation(pose.Json, BrioPoseJson.HeadBone) is { } head ? (BrioPoseJson.HeadBone, head) : null;
    }

    // Where the partner stands and which way it faces in the actor's own frame: the partner file's character relative to
    // the actor file's. Beside the actor, facing its way, when either file does not say or they were not saved together.
    public static (Vector3 Offset, Quaternion Turn) Placement(PoseFile actor, PoseFile partner)
    {
        if (actor.Position is not { } from || actor.Rotation is not { } facing || partner.Position is not { } to || partner.Rotation is not { } partnerFacing)
            return (BesideActor, Quaternion.Identity);
        var inverse = Quaternion.Inverse(facing);
        var offset = Vector3.Transform(to - from, inverse);
        return offset.Length() <= MaxPartnerMeters
            ? (offset, Quaternion.Normalize(inverse * partnerFacing))
            : (BesideActor, Quaternion.Identity);
    }

    // The pose a partner starts on when no file name says which suits it: the next one after the actor's that no character
    // holds (taken), since a couple or group pack lists one file per character; the actor's next one when every file is
    // held; the same one in a pack of one.
    public static int PartnerStart(int actorIndex, int count, IReadOnlyCollection<int> taken)
    {
        if (count <= 0)
            return 0;
        for (var step = 1; step <= count; step++)
        {
            var index = (actorIndex + step) % count;
            if (!taken.Contains(index))
                return index;
        }
        return (actorIndex + 1) % count;
    }

#if DEBUG
    public static void SelfCheck()
    {
        var bom = Encoding.UTF8.Preamble.ToArray();
        const string Pose = "{\"FileVersion\":3,\"Position\":\"1, 0, 2\",\"Rotation\":\"0, 0.7071068, 0, 0.7071068\",\"Bones\":{\"j_kao\":{\"Rotation\":\"0, 0, 0, 1\"}}}";
        if (Parse("Him", [.. bom, .. Encoding.UTF8.GetBytes(Pose)]) is not { Label: "Him", Position: { } position, Rotation: { } rotation } read
            || position != new Vector3(1, 0, 2) || BrioPoseJson.RotationDistance(rotation, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2)) > 0.00001f
            || read.Json != Pose)
            throw new InvalidOperationException("A pose file's JSON and where its character stood must be read, without its byte order mark.");
        if (Parse("Old", Encoding.UTF8.GetBytes("{\"Bones\":{\"j_kao\":{}},\"Position\":null}")) is not { Position: null, Rotation: null }
            || Parse("Empty", Encoding.UTF8.GetBytes("{\"Bones\":{}}")) is not null
            || Parse("Text", Encoding.UTF8.GetBytes("not json")) is not null
            || Parse("Array", Encoding.UTF8.GetBytes("[]")) is not null)
            throw new InvalidOperationException("Only a JSON object with bones is a pose; a file that does not say where it stood is still one.");

        // A CMTool pose: its race and hex rotations under Anamnesis bone names, nulls for the bones it leaves alone;
        // checked by its waist. CmToolPose.SelfCheck covers what else makes one.
        const string Cmp = "{\"CMPVersion\":\"2.0\",\"Race\":\"04\",\"Neck\":null,\"Waist\":\"00 00 00 00 F3 04 35 3F 00 00 00 00 F3 04 35 3F\"}";
        if (Parse("Her", [.. bom, .. Encoding.UTF8.GetBytes(Cmp)]) is not { Legacy: true, Position: null, Rotation: null } cmp || cmp.Json != Cmp
            || CheckedBone(cmp) is not { Bone: WaistBone } waist
            || BrioPoseJson.RotationDistance(waist.Rotation, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2)) > 0.00001f
            || Parse("Him", Encoding.UTF8.GetBytes(Pose)) is not { Legacy: false } modern || CheckedBone(modern) is not { Bone: BrioPoseJson.HeadBone } head
            || BrioPoseJson.RotationDistance(head.Rotation, Quaternion.Identity) > 0.00001f
            || Parse("NoRace", Encoding.UTF8.GetBytes("{\"Waist\":\"00 00 00 00 00 00 00 00 00 00 00 00 00 00 80 3F\"}")) is not null)
            throw new InvalidOperationException("A CMTool pose Brio can read is a legacy pose, checked by its waist.");

        // The partner's offset and turn, applied to the actor file's character, put it where the partner file's stood.
        var actorFile = new PoseFile("A", "{}", new Vector3(3, 0.5f, -2), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1.1f));
        var partnerFile = new PoseFile("B", "{}", new Vector3(3.6f, 0.5f, -1.2f), Quaternion.CreateFromAxisAngle(Vector3.UnitY, -2f));
        var (offset, turn) = Placement(actorFile, partnerFile);
        var placed = actorFile.Position!.Value + Vector3.Transform(offset, actorFile.Rotation!.Value);
        if (Vector3.Distance(placed, partnerFile.Position!.Value) > 0.0001f
            || BrioPoseJson.RotationDistance(actorFile.Rotation!.Value * turn, partnerFile.Rotation!.Value) > 0.00001f
            || Placement(actorFile, partnerFile with { Position = null }) != (BesideActor, Quaternion.Identity)
            || Placement(actorFile, partnerFile with { Position = new Vector3(40, 0, 0) }) != (BesideActor, Quaternion.Identity)
            || Placement(actorFile, actorFile).Offset.Length() > 0.0001f)
            throw new InvalidOperationException("The partner must stand where its file's character stood relative to the actor's.");
        if (PartnerStart(0, 2, [0]) != 1 || PartnerStart(1, 2, [1]) != 0 || PartnerStart(0, 1, [0]) != 0 || PartnerStart(0, 0, []) != 0
            || PartnerStart(0, 4, [0, 1]) != 2 || PartnerStart(2, 4, [2, 3, 0]) != 1 || PartnerStart(1, 3, [0, 1, 2]) != 2)
            throw new InvalidOperationException("A partner starts on the pack's next pose no one holds, else the actor's next one.");
    }
#endif
}
