using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Sorcha;

// TexTools' first modpack format (.ttmp), which mods of 2018 to 2020 still come in: the same two files as a .ttmp2, but
// its list holds one JSON object a line and names no mod. Penumbra would name the mod after the file it is handed, which
// is a cache name here, so Sorcha writes the list as a .ttmp2's, with a name, and leaves the data file as it is.
internal static class LegacyTexToolsPack
{
    private const string Extension = ".ttmp";
    private const string ListName = "TTMPL.mpl";
    private const string DataName = "TTMPD.mpd";
    private const int MaxListBytes = 8 << 20;

    public static bool IsName(string fileName) => Path.GetExtension(fileName).Equals(Extension, StringComparison.OrdinalIgnoreCase);

    // Whether the opened archive holds both files.
    public static bool IsComplete(PackageArchive archive)
        => archive.Entries.Any(entry => entry.Name == ListName) && archive.Entries.Any(entry => entry.Name == DataName);

    // Writes the .ttmp at source as a .ttmp2 named name at target, whole or not at all. Throws InvalidDataException for a
    // damaged pack or one whose data is over maxBytes, IOException, or OperationCanceledException.
    public static void Convert(string source, string target, string name, long maxBytes, CancellationToken cancellation)
    {
        byte[] list;
        using (var file = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var archive = PackageArchive.Open(file, ModPackage.MaxEntries))
            list = NewList(archive.ReadSmall(ListName, MaxListBytes) ?? throw new InvalidDataException("The TexTools package list is missing."), name);

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var data = target + ".mpd";
        var part = target + ".part";
        try
        {
            PackageArchive.CopyEntry(source, DataName, data, maxBytes, null, cancellation);
            using (var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(output, ZipArchiveMode.Create))
            {
                using (var entry = zip.CreateEntry(ListName, CompressionLevel.Fastest).Open())
                    entry.Write(list);
                // The game data inside is compressed already.
                zip.CreateEntryFromFile(data, DataName, CompressionLevel.NoCompression);
            }
            File.Move(part, target, overwrite: true);
        }
        finally
        {
            File.Delete(data);
            File.Delete(part);
        }
    }

    // Penumbra tells the two formats apart by the TTMPVersion property, so a pack that has one is a .ttmp2 under the old
    // extension and keeps its list.
    internal static byte[] NewList(byte[] list, string name)
    {
        var text = Encoding.UTF8.GetString(list).TrimStart('\uFEFF');
        if (text.Contains("\"TTMPVersion\"", StringComparison.Ordinal))
            return list;
        var files = new JsonArray();
        try
        {
            foreach (var line in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                files.Add(JsonNode.Parse(line) as JsonObject ?? throw new InvalidDataException("The TexTools package list is invalid."));
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The TexTools package list is invalid.", exception);
        }
        if (files.Count == 0)
            throw new InvalidDataException("The TexTools package list is empty.");
        return JsonSerializer.SerializeToUtf8Bytes(new JsonObject { ["TTMPVersion"] = "1.0s", ["Name"] = name, ["SimpleModsList"] = files });
    }

#if DEBUG
    public static void SelfCheck()
    {
        const string line = """{"Name":"White Happi","Category":"Body","FullPath":"chara/equipment/e6092/model/c0201e6092_top.mdl","ModOffset":128,"ModSize":64,"DatFile":"040000"}""";
        var folder = Path.Combine(Path.GetTempPath(), "sorcha-selfcheck-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(folder);
            var source = Path.Combine(folder, "Happis.ttmp");
            using (var zip = ZipFile.Open(source, ZipArchiveMode.Create))
            {
                using (var writer = new StreamWriter(zip.CreateEntry(ListName).Open()))
                    writer.Write($"{line}\r\n{line}\r\n");
                using (var writer = new StreamWriter(zip.CreateEntry(DataName).Open()))
                    writer.Write("game data");
            }
            var target = Path.Combine(folder, "unpacked", "0.ttmp2");
            Convert(source, target, "Lewd & Happis+", 100, CancellationToken.None);
            if (ModPackage.Inspect(target) is not { Kind: PackageKind.TexTools, ModName: "Lewd & Happis+" })
                throw new InvalidOperationException("An old TexTools pack must become one Penumbra installs under the given name.");
            using (var zip = ZipFile.OpenRead(target))
            {
                using var list = JsonDocument.Parse(new StreamReader(zip.GetEntry(ListName)!.Open()).ReadToEnd());
                var files = list.RootElement.GetProperty("SimpleModsList");
                if (new StreamReader(zip.GetEntry(DataName)!.Open()).ReadToEnd() != "game data" || files.GetArrayLength() != 2 || files[0].GetProperty("ModOffset").GetInt64() != 128)
                    throw new InvalidOperationException("An old TexTools pack must keep its data and every file's place in it.");
            }
            if (Directory.GetFiles(Path.GetDirectoryName(target)!).Length != 1)
                throw new InvalidOperationException("Converting an old TexTools pack must leave only the new one.");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
        var newer = Encoding.UTF8.GetBytes("""{"TTMPVersion":"1.3s","Name":"Own name"}""");
        if (!ReferenceEquals(NewList(newer, "Other"), newer))
            throw new InvalidOperationException("A newer list under the old extension must be kept.");
        foreach (var damaged in new[] { string.Empty, "not json", "[1]", $"{line}\nnull" })
        {
            var refused = false;
            try
            {
                NewList(Encoding.UTF8.GetBytes(damaged), "Name");
            }
            catch (InvalidDataException)
            {
                refused = true;
            }
            if (!refused)
                throw new InvalidOperationException("A damaged TexTools list must be refused.");
        }
    }
#endif
}
