using System.Numerics;

namespace Sorcha;

// Whether clothes cover a small piece worn on the body, such as a nipple barbell: on the line from the middle of the
// body outward through each of its points, solid cloth lies just inside the point or a little outside it. Clothes are
// modeled close to the skin and barely thicker than it, so a covered barbell sticks out through them, often whole. That
// looks the same as a brooch worn over a shirt, so only pieces known to be worn on the skin are asked about
// (CoveredPieces). All positions are the models' own, in meters, with the body upright at the origin.
internal static class PieceCover
{
    // How far a covered point may stick out of the cloth, and how far under it one may lie.
    private const float Above = 0.02f;
    private const float Under = 0.05f;
    // The share of a piece's points that must have cloth there.
    private const float CoveredShare = 0.95f;
    // Points farther to the side than this are on the arms or hands, which do not face away from the middle of the body.
    private const float TrunkHalfWidth = 0.25f;
    private const int MostSamples = 96;
    // How much of the light solid cloth stops, of 255. Fishnet, lace and sheer cloth show the piece.
    private const byte Solid = 230;

    // How solid a cloth texture is, one byte a texel, from 0 (a hole) to 255.
    internal sealed record Opacity(byte[] Texels, int Width, int Height)
    {
        public bool IsSolid(Vector2 uv)
        {
            var x = Math.Min((int)((uv.X - MathF.Floor(uv.X)) * Width), Width - 1);
            var y = Math.Min((int)((uv.Y - MathF.Floor(uv.Y)) * Height), Height - 1);
            return Texels[y * Width + x] >= Solid;
        }
    }

    internal sealed record Cloth(ModelFile.Piece Piece, Opacity Opacity);

    // The variant attributes (GearVariant.Bit) of an accessory model whose pieces are all covered, each as its bit. A piece
    // without one always draws, so it is not asked about.
    public static int CoveredAttributes(IReadOnlyList<Cloth> clothes, ModelFile accessory)
    {
        var covered = 0;
        for (var index = 0; index < Math.Min(accessory.Attributes.Length, 32); index++)
        {
            if (GearVariant.Bit(accessory.Attributes[index]) is not { } bit)
                continue;
            var pieces = accessory.Pieces.Where(piece => (piece.Attributes >> index & 1) != 0 && piece.Triangles.Length > 0).ToArray();
            if (pieces.Length > 0 && Share(clothes, pieces) >= CoveredShare)
                covered |= 1 << bit;
        }
        return covered;
    }

    // The share of the pieces' points that are covered, 0 when some are not on the trunk.
    internal static float Share(IReadOnlyList<Cloth> clothes, IReadOnlyList<ModelFile.Piece> pieces)
    {
        var points = pieces.SelectMany(piece => piece.Triangles.Distinct().Select(vertex => piece.Positions[vertex])).ToArray();
        if (points.Length == 0 || points.Any(point => !(MathF.Abs(point.X) <= TrunkHalfWidth)))
            return 0;
        var step = Math.Max(1, points.Length / MostSamples);
        var samples = points.Where((_, index) => index % step == 0).ToArray();
        return (float)samples.Count(point => IsCovered(clothes, point)) / samples.Length;
    }

    private static bool IsCovered(IReadOnlyList<Cloth> clothes, Vector3 point)
    {
        var outward = new Vector3(point.X, 0, point.Z);
        if (outward.LengthSquared() < 1e-6f)
            return false;
        outward = Vector3.Normalize(outward);
        foreach (var (piece, opacity) in clothes)
        {
            for (var index = 0; index < piece.Triangles.Length; index += 3)
            {
                int first = piece.Triangles[index], second = piece.Triangles[index + 1], third = piece.Triangles[index + 2];
                if (Crossing(point, outward, piece.Positions[first], piece.Positions[second], piece.Positions[third]) is var (distance, u, v)
                    && distance is >= -Above and <= Under
                    && opacity.IsSolid(piece.Uvs[first] * (1 - u - v) + piece.Uvs[second] * u + piece.Uvs[third] * v))
                    return true;
            }
        }
        return false;
    }

    // Where a line meets a triangle (Moeller-Trumbore), as the distance along the line and the place in the triangle.
    private static (float Distance, float U, float V)? Crossing(Vector3 origin, Vector3 direction, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 ab = b - a, ac = c - a;
        var p = Vector3.Cross(direction, ac);
        var determinant = Vector3.Dot(ab, p);
        if (MathF.Abs(determinant) < 1e-12f)
            return null;
        var offset = origin - a;
        var u = Vector3.Dot(offset, p) / determinant;
        if (u is < 0 or > 1)
            return null;
        var q = Vector3.Cross(offset, ab);
        var v = Vector3.Dot(direction, q) / determinant;
        return v < 0 || u + v > 1 ? null : (Vector3.Dot(ac, q) / determinant, u, v);
    }

#if DEBUG
    public static void SelfCheck()
    {
        // A cloth square 13 cm in front of the body, and studs around it.
        static ModelFile.Piece Square(float half, float x, float y, float z, uint attributes = 0)
            => new(0, string.Empty, attributes, [new(x - half, y - half, z), new(x + half, y - half, z), new(x + half, y + half, z), new(x - half, y + half, z)],
                [new(0, 0), new(1, 0), new(1, 1), new(0, 1)], [0, 1, 2, 0, 2, 3]);
        var solid = new Opacity([255], 1, 1);
        // Two columns: a hole on the left, cloth on the right.
        var halfOpen = new Opacity([0, 255], 2, 1);
        bool Hidden(Opacity opacity, float x, float y, float z) => Share([new(Square(0.1f, 0, 1.2f, 0.13f), opacity)], [Square(0.005f, x, y, z)]) >= CoveredShare;
        if (!Hidden(solid, 0, 1.2f, 0.12f) || !Hidden(solid, 0.03f, 1.2f, 0.14f)
            // Far under the cloth, far outside it, above its edge, half past its edge, and on the hand.
            || Hidden(solid, 0, 1.2f, 0.05f) || Hidden(solid, 0, 1.2f, 0.17f) || Hidden(solid, 0, 1.4f, 0.12f) || Hidden(solid, 0, 1.3f, 0.12f)
            || Hidden(solid, 0.4f, 1.2f, 0.12f)
            || Hidden(halfOpen, -0.03f, 1.2f, 0.12f) || !Hidden(halfOpen, 0.03f, 1.2f, 0.12f)
            || Share([], [Square(0.005f, 0, 1.2f, 0.12f)]) != 0 || Share([new(Square(0.1f, 0, 1.2f, 0.13f), solid)], []) != 0)
            throw new InvalidOperationException("Only solid cloth next to a piece on the trunk may cover it.");

        // Studs a and d: a has a second part above the shirt, d is all under it. A part without a variant attribute counts for none.
        var studs = new ModelFile(["atr_rv_d", "atr_nek", "atr_rv_a"], [],
            [Square(0.005f, 0, 1.2f, 0.12f, 0b001), Square(0.005f, 0.03f, 1.2f, 0.12f, 0b011), Square(0.005f, 0, 1.2f, 0.12f, 0b100), Square(0.005f, 0, 1.4f, 0.12f, 0b100),
                Square(0.005f, 0, 1.2f, 0.12f, 0b010)]);
        if (CoveredAttributes([new(Square(0.1f, 0, 1.2f, 0.13f), solid)], studs) != 1 << 3 || CoveredAttributes([], studs) != 0
            || !studs.Pieces[1].DrawsWith(0b011) || studs.Pieces[1].DrawsWith(0b001))
            throw new InvalidOperationException("An attribute is covered only when all its pieces are.");
    }
#endif
}
