using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Sorcha;

// /sorcha test dawntrail: the tryout test's steps (SorchaWindow.TryoutTest.cs) on a generated mod made the way ear mods
// were before Dawntrail: a hair.shpk material with Endwalker's constants and its normal map and mask, at paths no game
// or mod material uses, so installing it changes nothing in the game. The first click installs it as it came, as tryouts
// were installed before Sorcha updated mods (tryoutTestSkipsUpdate). Taken off, then put on again from its card, it must
// be updated (SorchaWindow.TryoutUpdate.cs) and the update shown: the installed material without Endwalker's constants,
// and both textures written again by Penumbra as BC7. The tryout test's last clicks then put it on at once.
// It ends by building the update of every installed mod that needs one into a test folder, without installing anything,
// so real modpacks' layouts and texture formats go through the update too; the trace names them and any that failed.
internal sealed partial class SorchaWindow
{
    private const string DawntrailTestFolder = "chara/human/c9901/obj/zear/z9901";
    private const string DawntrailTestMaterial = $"{DawntrailTestFolder}/material/v0001/mt_c9901z9901_a.mtrl";
    private const string DawntrailTestNormal = $"{DawntrailTestFolder}/texture/c9901z9901_etc_n.tex";
    private const string DawntrailTestMask = $"{DawntrailTestFolder}/texture/c9901z9901_etc_s.tex";
    // Penumbra's .tex format number for BC7 (TexFileParser, DXGIFormat.BC7UNorm).
    private const uint Bc7TexFormat = 0x6432;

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

    // The first click's arrival, installed as it came: takes it off, then puts it on from its card, which must update it.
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
        if (!RunOnlineAction(tryoutTestEntry!) || tryout is null)
        {
            FailTryoutTest($"Putting the mod installed as it came on again did not start its update: {actionStatus}");
            return;
        }
        tryoutTestStep = TryoutTestStep.WaitingForUpdate;
    }

    private void AdvanceDawntrailTestUpdate()
    {
        if (tryout is not null)
            return;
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
        Trace("test.dawntrail.updated", true, $"Put on again from its card: updated for Dawntrail, installed again, filed under {TryoutFolder} and previewed {waited:F0} ms after the click.");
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
                },
                FileSwaps = new Dictionary<string, string>(),
                Manipulations = Array.Empty<object>(),
            })));
            Write("ear/a.mtrl", DawntrailHair.Build(DawntrailHair.ShaderName, [(DawntrailTestNormal, 0), (DawntrailTestMask, 0)], DawntrailHair.EndwalkerConstants,
                DawntrailHair.HairSamplers, [0, 0, 0, 0]));
            Write("ear/etc_n.tex", TattooBuilder.RgbaTex(normal, side, side));
            Write("ear/etc_s.tex", TattooBuilder.RgbaTex(mask, side, side));

            void Write(string entry, byte[] data)
            {
                using var stream = archive.CreateEntry(entry).Open();
                stream.Write(data);
            }
        }
        return TryoutTestEntry(name, directory, path);
    }

    // Why the installed copy is not the update, or null. A test-only read of three small files on the framework thread.
    private string? DawntrailTestProblem(ModChoice mod)
    {
        if (preview.FolderOf(mod.Directory) is not { } folder)
            return "Penumbra did not say where the installed mod is.";
        try
        {
            if (DawntrailHair.Parse(File.ReadAllBytes(Path.Combine(folder, "ear", "a.mtrl"))) is not { } material || DawntrailHair.NeedsUpdate(material))
                return "The installed material still has Endwalker's constants: the mod was not updated.";
            foreach (var texture in new[] { "etc_n.tex", "etc_s.tex" })
            {
                var header = new byte[8];
                using (var stream = File.OpenRead(Path.Combine(folder, "ear", texture)))
                    stream.ReadExactly(header);
                if (BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4)) != Bc7TexFormat)
                    return $"The installed {texture} was not written again: the mod's textures were not updated.";
            }
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return $"The installed mod's files could not be read ({exception.GetType().Name}).";
        }
    }
}
