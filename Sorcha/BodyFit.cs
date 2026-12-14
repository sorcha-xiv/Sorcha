using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sorcha;

// Fit to my body, its pure part (the flow is SorchaWindow.BodyFit.cs): which garment models the actor draws from a
// clothing mod, which body mod the mod was made on, which size of the character's body mod to refit onto, the request
// Proteus's refit IPC takes (ProteusRefit), and the fit mod's package. The fit mod holds only the refitted models at
// their game paths, so as a layer over the original it changes their shape and nothing else: the original's materials,
// textures and options still apply.
internal static class BodyFit
{
    // A garment model the actor draws from the mod: the file Penumbra serves, the game path it serves, its slot as Proteus
    // names it (_top, _dwn, _glv, _sho) and the model race code (0201 for a Midlander woman).
    internal sealed record Garment(string File, string GamePath, string Slot, string Race);

    // A size Proteus lists for a body mod: Rel names it in a request; Group and Name are the body mod's option group and
    // option that choose it.
    internal sealed record Size(string Rel, string Group, string Name);

    private static readonly Regex GearModel = new(@"^chara/equipment/e\d{4}/model/c(\d{4})e\d{4}_(top|dwn|glv|sho)\.mdl$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly string[] SlotOrder = ["_top", "_glv", "_dwn", "_sho"];

    // loaded: the actor's loaded files (served file -> the game paths it serves), as Penumbra reads them. The gear models
    // among them served from the mod's folder, top first.
    public static Garment[] Garments(IEnumerable<KeyValuePair<string, HashSet<string>>> loaded, string modFolder)
    {
        var prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modFolder)) + Path.DirectorySeparatorChar;
        var garments = new List<Garment>();
        foreach (var (file, gamePaths) in loaded)
        {
            if (!Path.IsPathFullyQualified(file) || !Path.GetFullPath(file).StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                continue;
            foreach (var gamePath in gamePaths)
            {
                if (GearModel.Match(gamePath) is { Success: true } model)
                    garments.Add(new(Path.GetFullPath(file), gamePath.ToLowerInvariant(), "_" + model.Groups[2].Value.ToLowerInvariant(), model.Groups[1].Value));
            }
        }
        return [.. garments.DistinctBy(garment => garment.GamePath).OrderBy(garment => Array.IndexOf(SlotOrder, garment.Slot)).ThenBy(garment => garment.GamePath, StringComparer.Ordinal)];
    }

    // The body mod a clothing mod was made on, as a BodyMods label, else empty: the one body mod its chosen options name (a
    // modpack holding every body's model names them, "Rue+ M"), else the one its name names. Several bodies, or the
    // character's own (bodyLabel), leave nothing to fit.
    public static string SourceBody(string modName, IReadOnlyCollection<string> chosenOptions, string bodyLabel)
    {
        var named = Named(chosenOptions);
        if (named.Length == 0)
            named = Named([modName]);
        return named is [var only] && only != bodyLabel ? only : string.Empty;
    }

    // Whether one of the mod's options is named for the body mod (a BodyMods label): the pack then has its own version for
    // that body, which the body option picking chooses (BodyMods.FittingOption), and nothing needs fitting.
    public static bool HasVersion(IEnumerable<string> optionNames, string bodyLabel)
        => optionNames.Any(option => BodyMods.Fits(option, bodyLabel));

    // What the fit's name says it was made from: the chosen options naming the source body, else that body's label.
    public static string From(IReadOnlyCollection<string> chosenOptions, string sourceBody)
    {
        var body = BodyMods.All.First(candidate => candidate.Label == sourceBody);
        var options = chosenOptions.Where(option => body.Name.IsMatch(option)).Distinct(StringComparer.Ordinal).ToArray();
        return options.Length > 0 ? string.Join(", ", options) : sourceBody;
    }

    // The size of the character's body mod to refit onto: the listed size whose option its settings choose, else the only
    // size listed, else null.
    public static Size? TargetSize(IReadOnlyList<Size> sizes, IReadOnlyDictionary<string, List<string>> chosen)
        => sizes.FirstOrDefault(size => chosen.TryGetValue(size.Group, out var options) && options.Contains(size.Name, StringComparer.Ordinal))
            ?? (sizes.Count == 1 ? sizes[0] : null);

    // "[Veil] Mentally Unstable (Rue+ M on RueXB+ Small)": each variant of the original and each size gets its own fit, so
    // an installed one is reused only when it is that fit.
    public static string ModName(string modName, string from, string bodyLabel, IEnumerable<string> sizes)
        => $"{modName.Trim()} ({from} on {bodyLabel} {string.Join(", ", sizes.Distinct(StringComparer.Ordinal))})";

    // Proteus.Refit.Start's request (docs/refit-ipc.md in the Proteus fork). The source size is left for Proteus to read
    // off the garment's own body mesh, and the source body takes its defaults.
    public static string Request(Garment garment, string sourceFolder, string targetFolder, string targetSize, IReadOnlyDictionary<string, List<string>> targetChosen)
        => JsonSerializer.Serialize(new
        {
            garment = garment.File,
            slot = garment.Slot,
            race = garment.Race,
            sourceBody = sourceFolder,
            sourceSize = (string?)null,
            sourceSelected = (object?)null,
            targetBody = targetFolder,
            targetSize,
            targetSelected = targetChosen,
        });

    // A Penumbra modpack whose only content is the models, each at its game path, in the layout TattooBuilder.WritePack
    // uses (meta.json and default_mod.json), written whole or not at all.
    public static void WritePack(string packPath, string modName, string description, IReadOnlyList<(string GamePath, byte[] Model)> models)
    {
        if (models.Count == 0 || models.Any(model => !GearModel.IsMatch(model.GamePath) || model.Model.Length == 0)
            || models.DistinctBy(model => model.GamePath, StringComparer.OrdinalIgnoreCase).Count() != models.Count)
            throw new InvalidDataException("The fitted models could not be saved as a mod.");
        Directory.CreateDirectory(Path.GetDirectoryName(packPath)!);
        var partial = packPath + ".part";
        try
        {
            File.Delete(partial);
            using (var archive = ZipFile.Open(partial, ZipArchiveMode.Create))
            {
                WriteJson(archive, "meta.json", new
                {
                    FileVersion = 3,
                    Name = modName,
                    Author = "Sorcha",
                    Description = description,
                    Version = "1.0",
                    Website = string.Empty,
                    ModTags = new[] { "body fit" },
                });
                WriteJson(archive, "default_mod.json", new
                {
                    Name = string.Empty,
                    Description = string.Empty,
                    Files = models.Select((model, index) => (model.GamePath, Index: index)).ToDictionary(model => model.GamePath, model => $"models\\{model.Index}.mdl"),
                    FileSwaps = new Dictionary<string, string>(),
                    Manipulations = Array.Empty<object>(),
                });
                for (var index = 0; index < models.Count; index++)
                {
                    using var stream = archive.CreateEntry($"models/{index}.mdl", CompressionLevel.Fastest).Open();
                    stream.Write(models[index].Model);
                }
            }
            File.Move(partial, packPath, overwrite: true);
        }
        finally
        {
            File.Delete(partial);
        }
    }

    private static string[] Named(IReadOnlyCollection<string> texts)
        => [.. BodyMods.All.Where(body => texts.Any(body.Name.IsMatch)).Select(body => body.Label)];

    private static void WriteJson(ZipArchive archive, string entry, object value)
    {
        using var writer = new StreamWriter(archive.CreateEntry(entry).Open(), new UTF8Encoding(false));
        writer.Write(JsonSerializer.Serialize(value));
    }

#if DEBUG
    public static void SelfCheck()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"sorcha-fit-{Guid.NewGuid():N}");
        var mod = Path.Combine(folder, "Dress");
        var loaded = new Dictionary<string, HashSet<string>>
        {
            [Path.Combine(mod, "legs", "pants.mdl")] = ["chara/equipment/e6101/model/c0201e6101_dwn.mdl"],
            [Path.Combine(mod, "top", "rue_m.mdl")] = ["chara/equipment/e6100/model/c0201e6100_top.mdl", "chara/equipment/e6100/model/c0201e6100_top.mdl"],
            [Path.Combine(mod, "top", "fabric.tex")] = ["chara/equipment/e6100/texture/v01_c0201e6100_top_d.tex"],
            [Path.Combine(folder, "Dress Two", "top.mdl")] = ["chara/equipment/e6102/model/c0201e6102_top.mdl"],
            ["chara/equipment/e0001/model/c0201e0001_sho.mdl"] = ["chara/equipment/e0001/model/c0201e0001_sho.mdl"],
        };
        var garments = Garments(loaded, mod + Path.DirectorySeparatorChar);
        if (garments.Length != 2 || garments[0] is not { Slot: "_top", Race: "0201", GamePath: "chara/equipment/e6100/model/c0201e6100_top.mdl" }
            || garments[1].Slot != "_dwn" || !garments[0].File.EndsWith("rue_m.mdl", StringComparison.Ordinal))
            throw new InvalidOperationException("A fit must take only the gear models the actor draws from the mod's own folder, top first.");

        if (SourceBody("[Veil] Mentally Unstable", ["Rue+ M", "Off"], "RueXB+") != "RUE+" || SourceBody("[Veil] Mentally Unstable", ["YAB M"], "YAB") != string.Empty
            || SourceBody("Hanzo Dojo - Platforms Rue", [], "RueXB+") != "RUE+" || SourceBody("[Pocky] Aviator Jacket Rue-Yab S-M-L", [], "RueXB+") != string.Empty
            || SourceBody("Plain Dress", ["Red"], "RueXB+") != string.Empty || SourceBody("Dress for YAB", ["Rue+ M"], "RueXB+") != "RUE+"
            || SourceBody("Dress", ["Rue+ M", "YAB heels"], "RueXB+") != string.Empty)
            throw new InvalidOperationException("A fit's source must be the one other body the chosen options, else the mod's name, name.");
        // Mentally Unstable's Body group: a version for YAB, none for RueXB+.
        string[] veil = ["Rue+ S", "Rue+ M", "Rue+ L", "YAB S", "YAB M", "YAB L", "Off"];
        if (!HasVersion(veil, "YAB") || HasVersion(veil, "RueXB+") || HasVersion(["Rue+ M"], "LaRue") || HasVersion([], "YAB"))
            throw new InvalidOperationException("A pack has a version for a body only when an option names that body.");
        if (From(["Rue+ M", "Off"], "RUE+") != "Rue+ M" || From(["Red"], "RUE+") != "RUE+")
            throw new InvalidOperationException("A fit's name must say which variant it was made from.");

        Size[] sizes = [new("chest/small.mdl", "Chest", "Small"), new("chest/exqb.mdl", "Chest", "EXQB")];
        if (TargetSize(sizes, new Dictionary<string, List<string>> { ["Chest"] = ["EXQB"] }) != sizes[1]
            || TargetSize(sizes, new Dictionary<string, List<string>> { ["Legs"] = ["Gen A"] }) is not null
            || TargetSize(sizes[..1], new Dictionary<string, List<string>>()) != sizes[0] || TargetSize([], new Dictionary<string, List<string>>()) is not null)
            throw new InvalidOperationException("A fit must go onto the size the body mod's settings choose.");
        if (ModName(" Dress ", "Rue+ M", "RueXB+", ["Small", "Gen A", "Small"]) != "Dress (Rue+ M on RueXB+ Small, Gen A)")
            throw new InvalidOperationException("A fit's name must name its variant, body and sizes once each.");

        using (var request = JsonDocument.Parse(Request(garments[0], "C:/mods/Rue+", "C:/mods/RUEXB+", "chest/small.mdl", new Dictionary<string, List<string>> { ["Chest"] = ["Small"] })))
        {
            var root = request.RootElement;
            if (root.GetProperty("slot").GetString() != "_top" || root.GetProperty("race").GetString() != "0201"
                || root.GetProperty("sourceSize").ValueKind != JsonValueKind.Null || root.GetProperty("targetSelected").GetProperty("Chest")[0].GetString() != "Small")
                throw new InvalidOperationException("A refit request must name the garment, its slot and race, and the chosen target size.");
        }

        try
        {
            var pack = Path.Combine(folder, "fit.pmp");
            WritePack(pack, "Dress (Rue+ M on RueXB+ Small)", "d", [(garments[0].GamePath, [1, 2, 3]), (garments[1].GamePath, [4])]);
            using (var archive = ZipFile.OpenRead(pack))
            {
                using var reader = new StreamReader(archive.GetEntry("default_mod.json")!.Open());
                using var manifest = JsonDocument.Parse(reader.ReadToEnd());
                var files = manifest.RootElement.GetProperty("Files");
                if (files.GetProperty(garments[0].GamePath).GetString() != "models\\0.mdl" || archive.GetEntry("models/1.mdl")?.Length != 1)
                    throw new InvalidOperationException("A fit mod must hold each model at its game path.");
            }
            var refused = 0;
            foreach (var bad in new (string, byte[])[][] { [], [("chara/equipment/e6100/texture/x.tex", [1])], [(garments[0].GamePath, [1]), (garments[0].GamePath, [2])], [(garments[0].GamePath, [])] })
            {
                try
                {
                    WritePack(Path.Combine(folder, "bad.pmp"), "Bad", "d", bad);
                }
                catch (InvalidDataException)
                {
                    refused++;
                }
            }
            if (refused != 4 || File.Exists(Path.Combine(folder, "bad.pmp")))
                throw new InvalidOperationException("A fit mod must refuse anything but distinct gear models.");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
#endif
}
