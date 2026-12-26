using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace Sorcha;

// The parts of a game model (.mdl) Sorcha reads: the triangles of its most detailed version, piece by piece, with each
// piece's material and attributes, and the names of the bones it moves with. A piece is a submesh, the smallest part the
// game turns on and off: it draws while all its attributes are on. Model files come from mods, so every offset is checked
// against the file; a file that does not add up reads as null.
internal sealed record ModelFile(string[] Attributes, string[] Bones, IReadOnlyList<ModelFile.Piece> Pieces)
{
    private const int HeaderBytes = 68;
    private const int DeclarationBytes = 17 * 8;
    private const int ModelHeaderBytes = 56;
    private const int ElementIdBytes = 32;
    private const int LodBytes = 60;
    private const int ExtraLodBytes = 40;
    private const int MeshBytes = 36;
    private const int TerrainShadowMeshBytes = 20;
    private const int SubmeshBytes = 16;
    private const int TerrainShadowSubmeshBytes = 12;
    private const byte PositionUsage = 0;
    private const byte UvUsage = 4;

    // Material is the material's index in the model and Name its file name. Attributes has a bit for each of the model's
    // attributes the piece carries, by index, like the mask of the attributes the game has on (DrawsWith). Positions and Uvs
    // hold the whole mesh's vertices, shared by the pieces of one mesh; Triangles index into them.
    internal sealed record Piece(int Material, string Name, uint Attributes, Vector3[] Positions, Vector2[] Uvs, int[] Triangles)
    {
        public bool DrawsWith(uint enabled) => Triangles.Length > 0 && (Attributes & enabled) == Attributes;
    }

    public static ModelFile? Parse(ReadOnlySpan<byte> data)
    {
        try
        {
            return Read(data);
        }
        // An offset outside the file: a slice or index past the end, or a sum that wraps.
        catch (Exception exception) when (exception is ArgumentOutOfRangeException or IndexOutOfRangeException or OverflowException)
        {
            return null;
        }
    }

    private static ModelFile? Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderBytes)
            return null;
        int declarations = U16(data, 12);
        var vertexData = I32(data, 16);
        var indexData = I32(data, 28);
        var at = checked(HeaderBytes + declarations * DeclarationBytes);
        var stringBytes = I32(data, at + 4);
        var strings = data.Slice(at + 8, stringBytes);
        at += 8 + stringBytes;

        var header = data.Slice(at, ModelHeaderBytes);
        int meshCount = U16(header, 4), attributeCount = U16(header, 6), submeshCount = U16(header, 8), materialCount = U16(header, 10), boneCount = U16(header, 12);
        int elementIds = U16(header, 24), terrainShadowMeshes = header[26], terrainShadowSubmeshes = U16(header, 38);
        var extraLods = (header[27] & 0x10) != 0;
        at += ModelHeaderBytes + elementIds * ElementIdBytes;
        int firstMesh = U16(data, at), lodMeshes = U16(data, at + 2);
        at += 3 * LodBytes + (extraLods ? 3 * ExtraLodBytes : 0);
        var meshes = data.Slice(at, meshCount * MeshBytes);
        at += meshes.Length;
        var attributes = Names(data, at, attributeCount, strings);
        at += attributeCount * 4 + terrainShadowMeshes * TerrainShadowMeshBytes;
        var submeshes = data.Slice(at, submeshCount * SubmeshBytes);
        at += submeshes.Length + terrainShadowSubmeshes * TerrainShadowSubmeshBytes;
        var materials = Names(data, at, materialCount, strings);
        var bones = Names(data, at + materialCount * 4, boneCount, strings);

        var pieces = new List<Piece>();
        for (var index = firstMesh; index < firstMesh + lodMeshes; index++)
        {
            var mesh = meshes.Slice(index * MeshBytes, MeshBytes);
            var declaration = data.Slice(HeaderBytes + index * DeclarationBytes, DeclarationBytes);
            if (Vertices(data, mesh, declaration, vertexData) is not var (positions, uvs))
                return null;
            int firstSubmesh = U16(mesh, 10), meshSubmeshes = U16(mesh, 12);
            int material = U16(mesh, 8);
            // A mesh without submeshes draws whole.
            if (meshSubmeshes == 0)
                pieces.Add(new Piece(material, materials[material], 0, positions, uvs, Triangles(data, indexData, I32(mesh, 16), I32(mesh, 4), positions.Length)));
            for (var part = firstSubmesh; part < firstSubmesh + meshSubmeshes; part++)
            {
                var submesh = submeshes.Slice(part * SubmeshBytes, SubmeshBytes);
                pieces.Add(new Piece(material, materials[material], BinaryPrimitives.ReadUInt32LittleEndian(submesh[8..]), positions, uvs,
                    Triangles(data, indexData, I32(submesh, 0), I32(submesh, 4), positions.Length)));
            }
        }
        return new ModelFile(attributes, bones, pieces);
    }

    // The mesh's positions and first UVs, or null when it has none or in a format gear does not use.
    private static (Vector3[] Positions, Vector2[] Uvs)? Vertices(ReadOnlySpan<byte> data, ReadOnlySpan<byte> mesh, ReadOnlySpan<byte> declaration, int vertexData)
    {
        int count = U16(mesh, 0);
        var positions = new Vector3[count];
        var uvs = new Vector2[count];
        var hasPositions = false;
        for (var element = 0; element < DeclarationBytes; element += 8)
        {
            int stream = declaration[element], offset = declaration[element + 1], type = declaration[element + 2], usage = declaration[element + 3];
            if (stream == 0xFF)
                break;
            if (stream > 2 || usage is not (PositionUsage or UvUsage) || declaration[element + 4] != 0)
                continue;
            var start = checked(vertexData + I32(mesh, 20 + 4 * stream) + offset);
            int stride = mesh[32 + stream];
            for (var vertex = 0; vertex < count; vertex++)
            {
                if (Value(data[checked(start + vertex * stride)..], type) is not { } value)
                    return null;
                if (usage == PositionUsage)
                    positions[vertex] = value;
                else
                    uvs[vertex] = new Vector2(value.X, value.Y);
            }
            hasPositions |= usage == PositionUsage;
        }
        return hasPositions || count == 0 ? (positions, uvs) : null;
    }

    // The game's vertex types that hold positions and UVs: 1 to 3 are floats, 13 and 14 half floats.
    private static Vector3? Value(ReadOnlySpan<byte> data, int type)
        => type switch
        {
            1 => new Vector3(Single(data, 0), Single(data, 4), 0),
            2 or 3 => new Vector3(Single(data, 0), Single(data, 4), Single(data, 8)),
            13 => new Vector3(Half(data, 0), Half(data, 2), 0),
            14 => new Vector3(Half(data, 0), Half(data, 2), Half(data, 4)),
            _ => null,
        };

    private static int[] Triangles(ReadOnlySpan<byte> data, int indexData, int first, int count, int vertices)
    {
        var bytes = data.Slice(checked(indexData + 2 * first), checked(2 * count));
        var triangles = new int[count - count % 3];
        for (var index = 0; index < triangles.Length; index++)
        {
            triangles[index] = U16(bytes, 2 * index);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(triangles[index], vertices);
        }
        return triangles;
    }

    private static string[] Names(ReadOnlySpan<byte> data, int at, int count, ReadOnlySpan<byte> strings)
    {
        var names = new string[count];
        for (var index = 0; index < count; index++)
        {
            var text = strings[I32(data, at + 4 * index)..];
            names[index] = Encoding.ASCII.GetString(text[..text.IndexOf((byte)0)]);
        }
        return names;
    }

    private static ushort U16(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);
    private static int I32(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadInt32LittleEndian(data[at..]);
    private static float Single(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadSingleLittleEndian(data[at..]);
    private static float Half(ReadOnlySpan<byte> data, int at) => (float)BinaryPrimitives.ReadHalfLittleEndian(data[at..]);

#if DEBUG
    public static void SelfCheck()
    {
        // One mesh of four corners, positions as floats and UVs as half floats in a second stream, cut in two pieces: the
        // first always draws, the second with attribute b.
        var strings = Encoding.ASCII.GetBytes("atr_a\0atr_b\0/mt.mtrl\0j_kosi\0");
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        void Zeros(int count) => writer.Write(new byte[count]);
        const int structureBytes = HeaderBytes + DeclarationBytes + 8 + 28 + ModelHeaderBytes + 3 * LodBytes + MeshBytes + 8 + 2 * SubmeshBytes + 8;
        const int indexStart = structureBytes + 4 * 12 + 4 * 4;
        Zeros(12);
        writer.Write((ushort)1);
        Zeros(2);
        writer.Write(structureBytes);
        Zeros(8);
        writer.Write(indexStart);
        Zeros(HeaderBytes - 32);
        writer.Write([0, 0, 2, PositionUsage, 0, 0, 0, 0, 1, 0, 13, UvUsage, 0, 0, 0, 0, 0xFF]);
        Zeros(DeclarationBytes - 17);
        Zeros(4);
        writer.Write(strings.Length);
        writer.Write(strings);
        Zeros(4);
        foreach (var count in (ushort[])[1, 2, 2, 1, 1])
            writer.Write(count);
        Zeros(ModelHeaderBytes - 14);
        writer.Write((ushort)0);
        writer.Write((ushort)1);
        Zeros(3 * LodBytes - 4);
        foreach (var value in (ushort[])[4, 0, 6, 0, 0, 0, 2, 0])
            writer.Write(value);
        writer.Write(0);
        foreach (var offset in (int[])[0, 48, 0])
            writer.Write(offset);
        writer.Write([12, 4, 0, 2]);
        writer.Write(0);
        writer.Write(6);
        foreach (var value in (int[])[0, 3, 0, 0, 3, 3, 0b10, 0, 12, 21])
            writer.Write(value);
        foreach (var value in (float[])[0, 0, 0, 1, 0, 0, 1, 1, 0, 0, 1, 0.5f])
            writer.Write(value);
        foreach (var value in (float[])[0, 0, 1, 0, 1, 1, 0, 0.5f])
            writer.Write((Half)value);
        foreach (var index in (ushort[])[0, 1, 2, 0, 2, 3])
            writer.Write(index);

        var file = stream.ToArray();
        if (Parse(file) is not { Attributes: ["atr_a", "atr_b"], Bones: ["j_kosi"], Pieces: [var always, var toggled] } || always.Name != "/mt.mtrl"
            || !always.Triangles.SequenceEqual([0, 1, 2]) || !toggled.Triangles.SequenceEqual([0, 2, 3])
            || toggled.Positions[3] != new Vector3(0, 1, 0.5f) || toggled.Uvs[3] != new Vector2(0, 0.5f)
            || !always.DrawsWith(0) || toggled.DrawsWith(0b01) || !toggled.DrawsWith(0b10))
            throw new InvalidOperationException("A model's pieces must be read with their attributes, corners and UVs, and its bones by name.");
        for (var length = 0; length < file.Length; length++)
            if (Parse(file.AsSpan(0, length)) is not null)
                throw new InvalidOperationException("A model file cut short must read as none.");
    }
#endif
}
