using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using Glamourer.Api.Enums;

namespace Sorcha;

// One variant's entry in an accessory model's .imc: its materials, and which of the model's variant attributes
// ("atr_rv_a" to "atr_rv_j") are on, bit 0 to 9. A piece of the model that carries one of them draws only while it is on.
// Mods toggle pieces this way with Penumbra's Imc manipulations, which stand over the game's own file. Penumbra hands a
// collection's manipulations out as text (GetMetaManipulations) and takes a temporary mod's the same way.
internal sealed record GearVariant(byte Material, byte Decal, ushort AttributesAndSound, byte Vfx, byte Animation)
{
    private const int EntryBytes = 6;
    private const int IdentifierBytes = 8;
    private const int AttributeBits = 10;
    private const int AttributesMask = (1 << AttributeBits) - 1;
    // Penumbra's ObjectType.Accessory.
    private const byte Accessory = 3;
    private static ReadOnlySpan<byte> PenumbraVersion1 => "\u0001META0001"u8;

    // An accessory model set, the variant an item wears, and its slot.
    internal sealed record Key(int Set, byte Variant, ApiEquipSlot Slot);

    public int Attributes => AttributesAndSound & AttributesMask;

    public GearVariant Without(int attributes) => this with { AttributesAndSound = (ushort)(AttributesAndSound & ~(attributes & AttributesMask)) };

    // The bit of a variant attribute's name ("atr_rv_d" is 3), or null for any other attribute.
    public static int? Bit(string attribute)
        => attribute.Length == 8 && attribute.StartsWith("atr_", StringComparison.Ordinal) && attribute.AsSpan(5, 2) is "v_"
            && attribute[7] - 'a' is >= 0 and < AttributeBits and var bit ? bit : null;

    // From the model's .imc file in the game: an entry for each slot in its mask, first the default, then each variant.
    public static GearVariant? FromGame(ReadOnlySpan<byte> imc, Key key)
    {
        if (imc.Length < 4 || Part(key.Slot) is not { } part)
            return null;
        int variants = BinaryPrimitives.ReadUInt16LittleEndian(imc), parts = BinaryPrimitives.ReadUInt16LittleEndian(imc[2..]);
        if ((parts >> part & 1) == 0 || key.Variant > variants)
            return null;
        var offset = 4 + EntryBytes * (key.Variant * BitOperations.PopCount((uint)parts) + BitOperations.PopCount((uint)(parts & ((1 << part) - 1))));
        return offset + EntryBytes <= imc.Length ? Entry(imc[offset..]) : null;
    }

    // From a collection's manipulations: base64 of a gzip of the version and, first, the Imc entries by identifier. Null
    // when the collection changes no such variant, or when Penumbra writes another version.
    public static GearVariant? FromPenumbra(string manipulations, Key key)
    {
        try
        {
            using var packed = new GZipStream(new MemoryStream(Convert.FromBase64String(manipulations)), CompressionMode.Decompress);
            var head = new byte[PenumbraVersion1.Length + 4];
            packed.ReadExactly(head);
            if (!head.AsSpan().StartsWith(PenumbraVersion1))
                return null;
            var row = new byte[IdentifierBytes + EntryBytes];
            for (var left = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(PenumbraVersion1.Length)); left > 0; left--)
            {
                packed.ReadExactly(row);
                // Set, variant, kind of object, second id, slot, body slot.
                if (BinaryPrimitives.ReadUInt16LittleEndian(row) == key.Set && row[2] == key.Variant && row[3] == Accessory && row[6] == PenumbraSlot(key.Slot).Id)
                    return Entry(row.AsSpan(IdentifierBytes));
            }
            return null;
        }
        catch (Exception exception) when (exception is FormatException or InvalidDataException or EndOfStreamException)
        {
            return null;
        }
    }

    // The entries as a temporary mod's manipulations, in Penumbra's version 0: its mod files' own JSON. Written field by
    // field, since a serializer compiles itself on its first use, which stalls a frame.
    public static string ToPenumbra(IEnumerable<KeyValuePair<Key, GearVariant>> entries)
    {
        using var bytes = new MemoryStream();
        using (var packed = new GZipStream(bytes, CompressionLevel.Fastest, leaveOpen: true))
        {
            packed.WriteByte(0);
            using var json = new Utf8JsonWriter(packed);
            json.WriteStartArray();
            foreach (var (key, entry) in entries)
            {
                json.WriteStartObject();
                json.WriteString("Type", "Imc");
                json.WriteStartObject("Manipulation");
                json.WriteStartObject("Entry");
                json.WriteNumber("MaterialId", entry.Material);
                json.WriteNumber("DecalId", entry.Decal);
                json.WriteNumber("VfxId", entry.Vfx);
                json.WriteNumber("MaterialAnimationId", entry.Animation);
                json.WriteNumber("AttributeMask", entry.Attributes);
                json.WriteNumber("SoundId", entry.AttributesAndSound >> AttributeBits);
                json.WriteEndObject();
                json.WriteString("ObjectType", "Accessory");
                json.WriteNumber("PrimaryId", key.Set);
                json.WriteNumber("Variant", key.Variant);
                json.WriteNumber("SecondaryId", 0);
                json.WriteString("EquipSlot", PenumbraSlot(key.Slot).Name);
                json.WriteString("BodySlot", "Unknown");
                json.WriteEndObject();
                json.WriteEndObject();
            }
            json.WriteEndArray();
        }
        return Convert.ToBase64String(bytes.ToArray());
    }

    private static GearVariant Entry(ReadOnlySpan<byte> bytes) => new(bytes[0], bytes[1], BinaryPrimitives.ReadUInt16LittleEndian(bytes[2..]), bytes[4], bytes[5]);

    private static int? Part(ApiEquipSlot slot)
        => slot switch
        {
            ApiEquipSlot.Ears => 0,
            ApiEquipSlot.Neck => 1,
            ApiEquipSlot.Wrists => 2,
            ApiEquipSlot.RFinger => 3,
            ApiEquipSlot.LFinger => 4,
            _ => null,
        };

    // Penumbra's EquipSlot of an accessory slot.
    private static (byte Id, string Name) PenumbraSlot(ApiEquipSlot slot)
        => slot switch
        {
            ApiEquipSlot.Ears => (9, "Ears"),
            ApiEquipSlot.Neck => (10, "Neck"),
            ApiEquipSlot.Wrists => (11, "Wrists"),
            ApiEquipSlot.RFinger => (12, "RFinger"),
            ApiEquipSlot.LFinger => (14, "LFinger"),
            _ => (0, "Unknown"),
        };

#if DEBUG
    public static void SelfCheck()
    {
        var ring = new Key(12, 1, ApiEquipSlot.RFinger);
        // Two variants of ears, neck and right ring; attribute mask 0x0408 is attribute d with sound 1.
        var game = new byte[4 + EntryBytes * 9];
        (game[0], game[2]) = (2, 0b01011);
        new byte[] { 7, 0, 0x08, 0x04, 1, 2 }.CopyTo(game, 4 + EntryBytes * 5);
        var entry = FromGame(game, ring);
        if (entry != new GearVariant(7, 0, 0x0408, 1, 2) || entry.Attributes != 8 || entry.Without(8).AttributesAndSound != 0x0400 || entry.Without(4) != entry
            || FromGame(game, ring with { Slot = ApiEquipSlot.LFinger }) is not null || FromGame(game, ring with { Variant = 3 }) is not null
            || FromGame(game.AsSpan(0, 20), ring) is not null
            || Bit("atr_rv_d") != 3 || Bit("atr_rv_a") != 0 || Bit("atr_rv_k") is not null || Bit("atr_nek") is not null || Bit("atrx_chain") is not null)
            throw new InvalidOperationException("An accessory's variant entry must be read from its slot and variant.");

        static string Packed(params byte[][] rows)
        {
            using var bytes = new MemoryStream();
            using (var packed = new GZipStream(bytes, CompressionLevel.Fastest, leaveOpen: true))
            {
                packed.Write(PenumbraVersion1);
                packed.Write(BitConverter.GetBytes(rows.Length));
                foreach (var row in rows)
                    packed.Write(row);
                packed.Write(new byte[36]);
            }
            return Convert.ToBase64String(bytes.ToArray());
        }
        // The same set as body gear, then as the ring.
        var collection = Packed([12, 0, 1, 6, 0, 0, 12, 0, 9, 9, 9, 0, 9, 9], [12, 0, 1, Accessory, 0, 0, 12, 0, 7, 0, 8, 4, 1, 2]);
        if (FromPenumbra(collection, ring) != entry || FromPenumbra(collection, ring with { Variant = 2 }) is not null || FromPenumbra(Packed(), ring) is not null
            || FromPenumbra("not base64", ring) is not null || FromPenumbra("AAAA", ring) is not null || FromPenumbra(string.Empty, ring) is not null)
            throw new InvalidOperationException("A collection's variant entry must be read by its identifier.");

        using var unpacked = new GZipStream(new MemoryStream(Convert.FromBase64String(ToPenumbra([new(ring, entry)]))), CompressionMode.Decompress);
        if (unpacked.ReadByte() != 0)
            throw new InvalidOperationException("A temporary mod's manipulations must start with their version.");
        using var written = JsonDocument.Parse(unpacked);
        var manipulation = written.RootElement[0].GetProperty("Manipulation");
        if (manipulation.GetProperty("Entry").GetProperty("AttributeMask").GetInt32() != 8 || manipulation.GetProperty("Entry").GetProperty("SoundId").GetInt32() != 1
            || manipulation.GetProperty("PrimaryId").GetInt32() != 12 || manipulation.GetProperty("Variant").GetInt32() != 1
            || manipulation.GetProperty("EquipSlot").GetString() != "RFinger")
            throw new InvalidOperationException("A variant entry must be written as Penumbra's Imc manipulation.");
    }
#endif
}
