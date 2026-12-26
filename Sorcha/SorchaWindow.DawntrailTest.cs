using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Sorcha;

// /sorcha test dawntrail: the tryout test's steps (SorchaWindow.TryoutTest.cs) on a generated mod made the way ear mods
// and gear mods were before Dawntrail: a hair.shpk material with Endwalker's constants and a character.shpk one with its
// colour table, each with its normal map and mask, at paths no game or mod material uses, so installing it changes nothing
// in the game. An option that is off holds a timeline with a prop slot the game lacks (PropSlots), which the update must
// repair. The first click installs it as it came, as tryouts were installed before Sorcha updated mods
// (tryoutTestSkipsUpdate). Taken off, then put on again from the Installed list, it must be updated
// (SorchaWindow.TryoutUpdate.cs), its details staying in place, and the update shown: both installed materials as
// Dawntrail reads them, their textures written again by Penumbra, and the gear's index map added and served. The tryout
// test's last clicks then put it on at once.
// It ends by building the update of every installed mod that needs one into a test folder, without installing anything,
// so real modpacks' layouts and texture formats go through the update too; the trace names them and any that failed.
internal sealed partial class SorchaWindow
{
    private const string DawntrailTestFolder = "chara/human/c9901/obj/zear/z9901";
    private const string DawntrailTestMaterial = $"{DawntrailTestFolder}/material/v0001/mt_c9901z9901_a.mtrl";
    private const string DawntrailTestNormal = $"{DawntrailTestFolder}/texture/c9901z9901_etc_n.tex";
    private const string DawntrailTestMask = $"{DawntrailTestFolder}/texture/c9901z9901_etc_s.tex";
    private const string DawntrailTestTimeline = "chara/action/z9901/sorcha.tmb";
    private const string DawntrailTestGear = "chara/equipment/e9901";
    private const string DawntrailTestGearTexture = $"{DawntrailTestGear}/texture/v01_c9901e9901_top";
    // Penumbra's .tex format numbers (TexFileParser, DXGIFormat.BC7UNorm, BC5UNorm and BC3UNorm).
    private const uint Bc7TexFormat = 0x6432, Bc5TexFormat = 0x6230, Bc3TexFormat = 0x3431;

    private Task<(string[] Updated, string[] Failed, int Checked)>? dawntrailLibraryCheck;

    public void StartDawntrailTest() => StartTryoutTest("dawntrail");

    // Starts building updates for the installed mods; false when the game's sample material is missing.
    private bool StartDawntrailLibraryCheck()
    {
        if (DawntrailSample() is not { } sample)
            return false;
        var mods = preview.Mods.Select(mod => (mod.Name, Folder: preview.FolderOf(mod.Directory))).Where(mod => mod.Folder is not null).ToArray();
        var work = Path.Combine(pluginInterface.GetPluginConfigDirectory(), "tryout-test", "dawntrail-library");
        dawntrailLibraryCheck = Task.Run(async () =>
        {
            var updated = new List<string>();
            var failed = new List<string>();
            foreach (var (name, folder) in mods)
            {
                try
                {
                    if (await dawntrailUpgrade.BuildAsync(folder!, Path.Combine(work, "update.pmp"), sample, () => { }, CancellationToken.None).ConfigureAwait(false) is not null)
                        updated.Add(name);
                }
                catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
                {
                    failed.Add($"{name} ({exception.GetType().Name})");
                }
            }
            if (Directory.Exists(work))
                Directory.Delete(work, recursive: true);
            return (updated.ToArray(), failed.ToArray(), mods.Length);
        });
        return true;
    }

    // The library check's outcome once it is done, else null: it fails when an installed mod's update could not be built,
    // which a player installing that mod would meet too.
    private (bool Passed, string Detail)? DawntrailLibraryResult()
    {
        if (dawntrailLibraryCheck is not { IsCompleted: true } check)
            return null;
        dawntrailLibraryCheck = null;
        if (!check.IsCompletedSuccessfully)
            return (false, $"the installed mods could not be checked ({check.Exception?.GetBaseException().GetType().Name})");
        var (updated, failed, count) = check.Result;
        return (failed.Length == 0, $"of {count} installed mods, {updated.Length} were made before Dawntrail and their updates were built"
            + (updated.Length > 0 ? $" ({string.Join(", ", updated)})" : string.Empty)
            + (failed.Length > 0 ? $"; {failed.Length} could not be updated: {string.Join(", ", failed)}" : "; none failed"));
    }

    // The first click's arrival, installed as it came: takes it off, then puts it on from the Installed list, which must
    // update it.
    private void StartDawntrailTestUpdate(ModChoice mod)
    {
        tryoutTestSkipsUpdate = false;
        if (DawntrailTestProblem(mod) is null)
        {
            FailTryoutTest("The first install was updated, though the test asked for it as it came.");
            return;
        }
        if (!ClickTryoutTestOff(mod))
            return;
        tryoutTestClicked = Stopwatch.GetTimestamp();
        selectedOnlineKey = string.Empty;
        if (!ToggleInstalled(mod) || tryout is null)
        {
            FailTryoutTest($"Putting the mod installed as it came on again did not start its update: {actionStatus}");
            return;
        }
        tryoutTestStep = TryoutTestStep.WaitingForUpdate;
    }

    private void AdvanceDawntrailTestUpdate()
    {
        if (tryout is not null)
        {
            if (CurrentSelection()?.Installed is not { } shown || shown.Name != tryoutTestName || UpdateProgress(shown) is null)
                FailTryoutTest("The mod's details did not stay in place, showing its progress, while it was updated.");
            return;
        }
        var waited = Stopwatch.GetElapsedTime(tryoutTestClicked).TotalMilliseconds;
        if (FindTryoutTestMod() is not { } mod || !IsPreviewed(mod) || !tryoutLedger.Contains(mod.Directory) || preview.LibraryPath(mod) != $"{TryoutFolder}/{tryoutTestName}")
        {
            FailTryoutTest($"The update was not installed, recorded, filed under {TryoutFolder} and previewed: {actionStatus}");
            return;
        }
        if (DawntrailTestProblem(mod) is { } problem)
        {
            FailTryoutTest(problem);
            return;
        }
        tryoutTestDetail += $", updated and previewed {waited:F0} ms after the next click";
        Trace("test.dawntrail.updated", true, $"Put on again from the Installed list: updated for Dawntrail, installed again, filed under {TryoutFolder} and previewed {waited:F0} ms after the click.");
        if (ClickTryoutTestOff(mod))
            ClickTryoutTestOnAndRemove(mod);
    }

    private OnlineEntry WriteDawntrailTestEntry(string name)
    {
        var directory = Path.Combine(pluginInterface.GetPluginConfigDirectory(), "tryout-test");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, name + ".pmp");
        const int side = 256;
        var normal = new byte[side * side * 4];
        var mask = new byte[side * side * 4];
        for (var index = 0; index < normal.Length; index += 4)
        {
            // Blue, green, red, alpha: a flat normal, and a mask with some of every channel.
            (normal[index], normal[index + 1], normal[index + 2], normal[index + 3]) = (255, 128, 128, 255);
            (mask[index], mask[index + 1], mask[index + 2], mask[index + 3]) = (40, 180, 90, 200);
        }
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            Write("meta.json", Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
            {
                FileVersion = 3,
                Name = name,
                Author = "Sorcha",
                Description = "Created by /sorcha test dawntrail. Safe to delete.",
                Version = "1.0",
                Website = string.Empty,
                ModTags = Array.Empty<string>(),
            })));
            Write("default_mod.json", Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
            {
                Name = string.Empty,
                Description = string.Empty,
                Files = new Dictionary<string, string>
                {
                    [DawntrailTestMaterial] = "ear\\a.mtrl",
                    [DawntrailTestNormal] = "ear\\etc_n.tex",
                    [DawntrailTestMask] = "ear\\etc_s.tex",
                    [$"{DawntrailTestGear}/material/v0001/mt_c9901e9901_top_a.mtrl"] = "top\\a.mtrl",
                    [$"{DawntrailTestGearTexture}_n.tex"] = "top\\top_n.tex",
                    [$"{DawntrailTestGearTexture}_m.tex"] = "top\\top_m.tex",
                },
                FileSwaps = new Dictionary<string, string>(),
                Manipulations = Array.Empty<object>(),
            })));
            // The default plays a sound timeline, so the preview does not turn the crashing one on for want of any.
            Write("group_001_prop.json", Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
            {
                Version = 0,
                Name = "Prop",
                Description = string.Empty,
                Priority = 0,
                Type = "Single",
                DefaultSettings = 0,
                Options = new[] { (Name: "Sound", File: "prop\\sound.tmb"), (Name: "Crashing", File: "prop\\crashing.tmb") }.Select(option => new
                {
                    option.Name,
                    Description = string.Empty,
                    Files = new Dictionary<string, string> { [DawntrailTestTimeline] = option.File },
                    FileSwaps = new Dictionary<string, string>(),
                    Manipulations = Array.Empty<object>(),
                }),
            })));
            Write("prop/sound.tmb", PropSlots.TestTimeline(0));
            Write("prop/crashing.tmb", PropSlots.TestTimeline(8));
            Write("ear/a.mtrl", DawntrailHair.Build(DawntrailHair.ShaderName, [(DawntrailTestNormal, 0), (DawntrailTestMask, 0)], DawntrailHair.EndwalkerConstants,
                DawntrailHair.HairSamplers, [0, 0, 0, 0]));
            Write("ear/etc_n.tex", TattooBuilder.RgbaTex(normal, side, side));
            Write("ear/etc_s.tex", TattooBuilder.RgbaTex(mask, side, side));
            Write("top/a.mtrl", DawntrailGear.BuildOld($"{DawntrailTestGearTexture}_n.tex", $"{DawntrailTestGearTexture}_m.tex"));
            // Half the size, since Penumbra keeps one of two files with the same bytes when it imports a mod.
            Write("top/top_n.tex", TattooBuilder.RgbaTex(normal.AsSpan(0, normal.Length / 2), side, side / 2));
            Write("top/top_m.tex", TattooBuilder.RgbaTex(mask.AsSpan(0, mask.Length / 2), side, side / 2));

            void Write(string entry, byte[] data)
            {
                using var stream = archive.CreateEntry(entry).Open();
                stream.Write(data);
            }
        }
        return TryoutTestEntry(name, directory, path);
    }

    // Why the installed copy is not the update, or null. A test-only read of a few small files on the framework thread.
    private string? DawntrailTestProblem(ModChoice mod)
    {
        if (preview.FolderOf(mod.Directory) is not { } folder)
            return "Penumbra did not say where the installed mod is.";
        try
        {
            if (DawntrailHair.Parse(File.ReadAllBytes(Path.Combine(folder, "ear", "a.mtrl"))) is not { } material || DawntrailHair.NeedsUpdate(material))
                return "The installed material still has Endwalker's constants: the mod was not updated.";
            if (DawntrailHair.Parse(File.ReadAllBytes(Path.Combine(folder, "top", "a.mtrl"))) is not { Shader: DawntrailGear.Shader } gear
                || DawntrailGear.TextureOf(gear, DawntrailGear.IndexSampler) != $"{DawntrailTestGearTexture}_id.tex")
                return "The installed gear material still reads its colours the old way: the mod was not updated.";
            // Each option's timeline by its bytes, since Penumbra may name or merge files its own way on import.
            var timelines = Directory.EnumerateFiles(folder, "*.tmb", SearchOption.AllDirectories).Select(File.ReadAllBytes).ToArray();
            if (timelines.Length == 0 || !timelines.All(timeline => timeline.SequenceEqual(PropSlots.TestTimeline(0))))
                return "The installed timeline still names a prop slot the game lacks: the mod was not repaired.";
            foreach (var (texture, format) in new[] { ("ear/etc_n.tex", Bc7TexFormat), ("ear/etc_s.tex", Bc7TexFormat), ("top/top_m.tex", Bc3TexFormat), ("top/top_id.tex", Bc5TexFormat) })
            {
                var header = new byte[8];
                using (var stream = File.OpenRead(Path.Combine(folder, texture)))
                    stream.ReadExactly(header);
                if (BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4)) != format)
                    return $"The installed {texture} was not written again: the mod's textures were not updated.";
            }
            using var meta = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, "meta.json")));
            return meta.RootElement.GetProperty("DefaultData").GetProperty("Files").TryGetProperty($"{DawntrailTestGearTexture}_id.tex", out _)
                ? null
                : "The installed mod does not serve the index map the update added.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return $"The installed mod's files could not be read ({exception.GetType().Name}).";
        }
    }
}
