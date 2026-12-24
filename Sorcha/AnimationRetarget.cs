using System.Buffers.Binary;

namespace Sorcha;

// A body skeleton's bones in file order with where each rests from its parent, from the game's .sklb.
internal sealed record SkeletonRest((string Name, float X, float Y, float Z)[] Bones)
{
    private const int HavokOffset = 12;

    public static SkeletonRest Read(byte[] sklb)
    {
        if (sklb.Length < HavokOffset + 4 || !sklb.AsSpan().StartsWith("blks0031"u8))
            throw new InvalidDataException("Not a skeleton file.");
        var start = BinaryPrimitives.ReadInt32LittleEndian(sklb.AsSpan(HavokOffset));
        // The other skeletons in the file are its parents, for the game's conversions; the container names the file's own.
        var file = new HavokTagfile(sklb, start, sklb.Length - start);
        var own = file.Objects.FirstOrDefault(value => value.ClassName == "hkaAnimationContainer")?.List<int>("skeletons") is [var first, ..] ? file.At(first) : null;
        var names = own?.List<HavokObject>("bones").Select(bone => bone.Values.GetValueOrDefault("name") as string ?? string.Empty).ToArray() ?? [];
        if (names.Length == 0 || own!.Values.GetValueOrDefault("referencePose") is not HavokVectors rests || rests.Count != names.Length)
            throw new InvalidDataException("The skeleton file has no bones.");
        float Rest(int bone, int axis) => BinaryPrimitives.ReadSingleLittleEndian(sklb.AsSpan(rests.Position(bone) + axis * sizeof(float)));
        return new SkeletonRest([.. names.Select((name, bone) => (name, Rest(bone, 0), Rest(bone, 1), Rest(bone, 2)))]);
    }
}

// An animation made for one race's skeleton, changed to fit another's (PenumbraPreview.Partner.cs). An animation holds
// where each bone sits from its parent as well as how it turns, so on another race it moves the joints to the first race's
// places: a Roegadyn man's shoulders on a Viera man. The turns suit any race, so only the places change, by the difference
// between the two skeletons' rests. The hips keep their place across the ground, which spaces a couple, and their height
// follows the shorter or taller legs. Havok's spline compression keeps a still axis as one number and a moving one as the
// lowest and highest it reaches, and the uncompressed form keeps every place as it is, so both change in a copy of the
// file without compressing anything again. Havok's predictive compression is not read.
internal static class AnimationRetarget
{
    private const int HavokOffset = 18, TimelineOffset = 22, SkeletonOffset = 10;
    private const string Root = "n_root", Hips = "n_hara";
    // The most an axis the file keeps as zero may miss, in the skeleton's meters. Chest, finger and sheath bones and the
    // short side of a shoulder miss by up to this, which does not show; a hip or knee would by far more.
    private const float MaxLost = 0.02f;

    // The file for the target skeleton (its code written in the header), or null when it is not one this can change.
    // The file is a mod's, so whatever it holds ends in null at worst.
    public static byte[]? For(byte[] pap, SkeletonRest source, SkeletonRest target, ushort targetCode)
    {
        if (pap.Length < TimelineOffset + 4 || AnimationSkeletons.MadeFor(pap) is null)
            return null;
        try
        {
            var start = BinaryPrimitives.ReadInt32LittleEndian(pap.AsSpan(HavokOffset));
            var length = BinaryPrimitives.ReadInt32LittleEndian(pap.AsSpan(TimelineOffset)) - start;
            var file = new HavokTagfile(pap, start, length);
            var copy = (byte[])pap.Clone();
            var places = target.Bones.ToDictionary(bone => bone.Name, StringComparer.Ordinal);
            var changed = new HashSet<HavokObject>(ReferenceEqualityComparer.Instance);
            foreach (var binding in file.Objects.Where(value => value.ClassName == "hkaAnimationBinding"))
            {
                if (file.At(binding.Values.GetValueOrDefault("animation")) is not { } animation)
                    return null;
                // Two bindings may share one animation.
                if (!changed.Add(animation))
                    continue;
                var bones = binding.List<int>("transformTrackToBoneIndices");
                // An additive animation holds what it adds to another, which has the places.
                var additive = binding.Int("blendHint") != 0;
                AxisChange ChangeOf(int track)
                {
                    // A mod may animate bones a skeleton mod adds after the game's.
                    var index = bones.Length == 0 ? track : bones[track];
                    if (additive || index < 0 || index >= source.Bones.Length)
                        return AxisChange.None;
                    var bone = source.Bones[index];
                    if (bone.Name == Root || !places.TryGetValue(bone.Name, out var place))
                        return AxisChange.None;
                    return bone.Name == Hips ? new AxisChange(1f, place.Y / bone.Y, 0f, 0f, 0f)
                        : new AxisChange(1f, 1f, place.X - bone.X, place.Y - bone.Y, place.Z - bone.Z);
                }
                switch (animation.ClassName)
                {
                    case "hkaSplineCompressedAnimation":
                        ChangeSpline(copy, animation, ChangeOf);
                        break;
                    case "hkaInterleavedUncompressedAnimation":
                        ChangeUncompressed(copy, animation, ChangeOf);
                        break;
                    default:
                        return null;
                }
            }
            if (changed.Count == 0)
                return null;
            BinaryPrimitives.WriteUInt16LittleEndian(copy.AsSpan(SkeletonOffset), targetCode);
            return copy;
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            return null;
        }
    }

    // How a track's place changes: X and Z by a factor, Y by its own, then each by an amount.
    private readonly record struct AxisChange(float Across, float Up, float X, float Y, float Z)
    {
        public static readonly AxisChange None = new(1f, 1f, 0f, 0f, 0f);

        public float Add(int axis) => axis switch { 0 => X, 1 => Y, _ => Z };

        public float Of(int axis, float value) => value * (axis == 1 ? Up : Across) + Add(axis);
    }

    // Every frame holds each track's transform in turn, its place first.
    private static void ChangeUncompressed(byte[] file, HavokObject animation, Func<int, AxisChange> changeOf)
    {
        var tracks = animation.Int("numberOfTransformTracks");
        if (tracks <= 0 || animation.Values.GetValueOrDefault("transforms") is not HavokVectors transforms || transforms.Count % tracks != 0)
            throw new InvalidDataException("The animation's frames do not add up.");
        var changes = Enumerable.Range(0, tracks).Select(changeOf).ToArray();
        for (var index = 0; index < transforms.Count; index++)
            for (var axis = 0; axis < 3; axis++)
            {
                var number = file.AsSpan(transforms.Position(index) + axis * sizeof(float));
                BinaryPrimitives.WriteSingleLittleEndian(number, changes[index % tracks].Of(axis, BinaryPrimitives.ReadSingleLittleEndian(number)));
            }
    }

    // Changes every track's place in a spline animation's data. Each block holds four bytes a track (how it is stored: number
    // sizes, then which place, turn and scale axes are still or move) and a byte a float track, then each track's place,
    // turn and scale. The float tracks follow at an offset the animation gives, which shows the walk read every size right.
    private static void ChangeSpline(byte[] file, HavokObject animation, Func<int, AxisChange> changeOf)
    {
        if (animation.Values.GetValueOrDefault("data") is not Range range)
            throw new InvalidDataException("The animation has no data.");
        var data = file.AsSpan(range);
        var tracks = animation.Int("numberOfTransformTracks");
        var blocks = animation.List<int>("blockOffsets");
        var floats = animation.List<int>("floatBlockOffsets");
        if (tracks <= 0 || blocks.Length == 0 || blocks.Length != animation.Int("numBlocks") || floats.Length != blocks.Length)
            throw new InvalidDataException("The animation's blocks do not add up.");
        for (var block = 0; block < blocks.Length; block++)
        {
            var masks = blocks[block];
            var at = masks + animation.Int("maskAndQuantizationSize");
            for (var track = 0; track < tracks; track++)
            {
                var mask = data.Slice(masks + track * 4, 4);
                at = WalkVector(data, at, mask[1], (mask[0] & 3) + 1, changeOf(track));
                at = SkipTurn(data, at, mask[2], mask[0] >> 2 & 0xF);
                at = WalkVector(data, at, mask[3], (mask[0] >> 6) + 1, null);
            }
            if (at != masks + floats[block])
                throw new InvalidDataException("The animation's tracks do not end where its float tracks start.");
        }
    }

    // A place or scale: past its knots when an axis moves, a number for each still axis (bits 0 to 2) and two for each
    // moving one (bits 4 to 6), then the moving axes' points of size bytes, which lie between those two numbers.
    private static int WalkVector(Span<byte> data, int at, byte axes, int size, AxisChange? change)
    {
        var moving = 0;
        for (var axis = 0; axis < 3; axis++)
            moving += axes >> (axis + 4) & 1;
        var points = 0;
        if (moving > 0)
            at = SkipKnots(data, at, 4, out points);
        for (var axis = 0; axis < 3; axis++)
        {
            var numbers = (axes >> (axis + 4) & 1) != 0 ? 2 : axes >> axis & 1;
            if (numbers == 0 && change is { } lost && MathF.Abs(lost.Add(axis)) > MaxLost)
                throw new InvalidDataException("The animation keeps no place for an axis the other skeleton needs.");
            for (; numbers > 0; numbers--, at += 4)
                if (change is { } to)
                    BinaryPrimitives.WriteSingleLittleEndian(data[at..], to.Of(axis, BinaryPrimitives.ReadSingleLittleEndian(data[at..])));
        }
        return Aligned(at + points * moving * size, 4);
    }

    private static int SkipTurn(Span<byte> data, int at, byte parts, int kind)
    {
        var (size, align) = kind switch
        {
            0 => (4, 4),
            1 => (5, 1),
            2 => (6, 2),
            3 => (3, 1),
            4 => (2, 2),
            5 => (16, 4),
            _ => throw new InvalidDataException("The animation stores turns in an unknown way."),
        };
        if ((parts & 0xF0) != 0)
        {
            at = SkipKnots(data, at, align, out var points);
            at += points * size;
        }
        else if ((parts & 0xF) != 0)
        {
            at += size;
        }
        return Aligned(at, 4);
    }

    // A curve's header: its last point's number, its degree and its knots.
    private static int SkipKnots(Span<byte> data, int at, int align, out int points)
    {
        points = BinaryPrimitives.ReadUInt16LittleEndian(data[at..]) + 1;
        return Aligned(at + 3 + points + data[at + 2] + 1, align);
    }

    private static int Aligned(int at, int to) => (at + to - 1) / to * to;

#if DEBUG
    // The smallest files with each kind of animation: hips held at a height of 1, then an arm moving from 0.1 to 0.3 with a
    // still turn.
    public static void SelfCheck()
    {
        var source = new SkeletonRest([(Hips, 0f, 2f, 0f), ("arm", 0.1f, 0f, 0f)]);
        var target = new SkeletonRest([(Hips, 0f, 1f, 0f), ("arm", 0.2f, 0f, 0f)]);
        var raised = new SkeletonRest([(Hips, 0f, 1f, 0f), ("arm", 0.2f, 0.1f, 0f)]);
        static byte[] Numbers(params float[] values) => [.. values.SelectMany(BitConverter.GetBytes)];
        static byte[] Data(float hips, float low, float high)
            => [0, 2, 0, 0, 4, 0x10, 0xF, 0, .. Numbers(hips), 1, 0, 1, 0, 0, 1, 1, 0, .. Numbers(low, high), 0, 255, 0, 0, 1, 2, 3, 4, 5, 0, 0, 0];
        static byte[] Frame(float hips, float arm) => Numbers(0f, hips, 0f, 0f, 0f, 0f, 0f, 1f, 1f, 1f, 1f, 0f, arm, 0f, 0f, 0f, 0f, 0f, 0f, 1f, 1f, 1f, 1f, 0f);
        var spline = Sample(false, 40, Data(1f, 0.1f, 0.3f), 901, 0);
        var plain = Sample(true, 0, Frame(1f, 0.3f), 901, 0);
        var additive = Sample(false, 40, Data(1f, 0.1f, 0.3f), 901, 1);
        static bool Same(byte[]? file, byte[] expected) => file is not null && file.AsSpan().SequenceEqual(expected);
        if (!Same(For(spline, source, target, 101), Sample(false, 40, Data(0.5f, 0.1f + 0.1f, 0.3f + 0.1f), 101, 0))
            || !Same(For(plain, source, target, 101), Sample(true, 0, Frame(0.5f, 0.3f + 0.1f), 101, 0))
            || !Same(For(additive, source, target, 101), Sample(false, 40, Data(1f, 0.1f, 0.3f), 101, 1)))
            throw new InvalidOperationException("An animation must move to another skeleton's joints and keep everything else.");
        if (For(spline, source, raised, 101) is not null || For(Sample(false, 36, Data(1f, 0.1f, 0.3f), 901, 0), source, target, 101) is not null
            || For([], source, target, 101) is not null || Enumerable.Range(0, spline.Length).Any(length => For(spline[..length], source, target, 101) is not null))
            throw new InvalidOperationException("An animation that cannot be changed, or is cut short, must be refused.");
        // Any damaged byte ends in a copy or a refusal, never another failure.
        for (var at = 0; at < spline.Length; at++)
            foreach (var value in (byte[])[0, 0x7F, 0x80, 0xFF])
            {
                var damaged = (byte[])spline.Clone();
                damaged[at] = value;
                For(damaged, source, target, 101);
            }
    }

    // A .pap of one animation of two tracks: plain, one frame of transforms; else spline compressed, its float tracks at
    // floats.
    private static byte[] Sample(bool plain, int floats, byte[] data, ushort skeleton, int blend)
    {
        var havok = new List<byte>([0x1E, 0x0D, 0xB0, 0xCA, 0xCE, 0xFA, 0x11, 0xD0]);
        void Add(params int[] values)
        {
            foreach (var value in values)
            {
                havok.Add((byte)((value & 0x3F) << 1 | (value > 0x3F ? 0x80 : 0)));
                if (value > 0x3F)
                    havok.Add((byte)(value >> 6));
            }
        }
        void Name(string text)
        {
            Add(text.Length);
            havok.AddRange(System.Text.Encoding.UTF8.GetBytes(text));
        }
        void Declare(string name, params (string Name, int Type)[] members)
        {
            Add(2);
            Name(name);
            Add(0, 0, members.Length);
            foreach (var (member, type) in members)
            {
                Name(member);
                Add(type);
                if (type == 8)
                    Name("hkaAnimation");
            }
        }
        Add(1, 3);
        Declare("hkaAnimationBinding", ("animation", 8), ("transformTrackToBoneIndices", 0x12), ("blendHint", 2));
        if (plain)
            Declare("hkaInterleavedUncompressedAnimation", ("numberOfTransformTracks", 2), ("transforms", 0x16));
        else
            Declare("hkaSplineCompressedAnimation", ("numberOfTransformTracks", 2), ("numBlocks", 2), ("maskAndQuantizationSize", 2),
                ("blockOffsets", 0x12), ("floatBlockOffsets", 0x12), ("data", 0x11));
        // The binding: the second object, then two tracks for bones 0 and 1.
        Add(3, 1);
        havok.Add(0b111);
        Add(2, 2, 4, 0, 1, blend, 3, 2);
        havok.Add(plain ? (byte)0b11 : (byte)0b111111);
        if (plain)
            Add(2, 2);
        else
            Add(2, 1, 8, 1, 4, 0, 1, 4, floats, data.Length);
        havok.AddRange(data);
        Add(7);
        var pap = new List<byte>("pap "u8.ToArray());
        pap.AddRange([1, 0, 2, 0, 1, 0]);
        pap.AddRange(BitConverter.GetBytes(skeleton));
        pap.AddRange([0, 0, .. BitConverter.GetBytes(26), .. BitConverter.GetBytes(26), .. BitConverter.GetBytes(26 + havok.Count)]);
        return [.. pap, .. havok];
    }
#endif
}
