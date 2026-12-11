using Dalamud.Game.ClientState.Objects.SubKinds;
using Glamourer.Api.Enums;
using Glamourer.Api.IpcSubscribers;
using Penumbra.Api.IpcSubscribers;

namespace Sorcha;

// /sorcha test clone: a survey, not a check, of what a partner cloned from a character on screen could copy. For the
// player's target, or the player when no player is targeted, it asks each plugin for that character's appearance and
// traces counts and result codes only, never names or paths:
// - Penumbra: the files the character loads now (from disk, swapped to another game file, or the game's own) and the
//   meta of its collection. Both reflect a temporary collection a sync plugin assigned.
// - Glamourer: whether the state reads without a key. A sync plugin locks the state it applies to a pair.
// - Customize+: whether a profile reads. Customize+ reads skip temporary profiles, which is how a pair's profile is
//   applied (see CustomizePlusButt).
// - Lightless: whether the character is one of its pairs.
// Simple Heels is not asked: its IPC reads the local player's offset only. It passes once Penumbra answered, and prints
// the same summary in chat.
internal sealed partial class SorchaWindow
{
    private const int CustomizePlusSuccess = 0;

    public void StartCloneTest()
    {
        if (objectTable.LocalPlayer is not { } player)
        {
            FinishCloneTest(false, "No character is logged in.");
            return;
        }
        var character = player.TargetObject as IPlayerCharacter ?? player;
        var index = character.ObjectIndex;
        var kind = CloneTargetKind(player, character);
        Trace("test.clone.target", true, $"{kind}, object {index}.");
        var (files, filesDetail) = CloneRead("Penumbra", () => CloneFiles(index));
        Trace("test.clone.penumbra", files, filesDetail);
        var (state, stateDetail) = CloneRead("Glamourer", () =>
        {
            var (result, _) = new GetStateBase64(pluginInterface).Invoke(index);
            return (result == GlamourerApiEc.Success, $"Glamourer state read without a key: {result}.");
        });
        Trace("test.clone.glamourer", state, stateDetail);
        var (profile, profileDetail) = CloneRead("Customize+", () => CloneProfile(index));
        Trace("test.clone.customize", profile, profileDetail);
        FinishCloneTest(files, $"Target: {kind}. Mod files and meta: {CloneAnswer(files)}. Glamourer: {CloneAnswer(state)}. Customize+: {CloneAnswer(profile)}.");
    }

    private static string CloneAnswer(bool readable) => readable ? "readable" : "not readable";

    private void FinishCloneTest(bool passed, string detail)
    {
        Trace("test.clone.finish", passed, detail);
        chatGui.Print($"[Sorcha clone] {(passed ? "PASS" : "FAIL")} - {detail} See dalamud.log for the sanitized trace.");
    }

    private string CloneTargetKind(IPlayerCharacter player, IPlayerCharacter character)
    {
        if (character.Address == player.Address)
            return "the player";
        var (paired, _) = CloneRead("Lightless", () =>
            (pluginInterface.GetIpcSubscriber<List<nint>>("LightlessSync.GetHandledAddresses").InvokeFunc().Contains(character.Address), string.Empty));
        return paired ? "a Lightless pair" : "another player, not a Lightless pair";
    }

    private (bool Readable, string Detail) CloneFiles(ushort index)
    {
        if (new GetGameObjectResourcePaths(pluginInterface).Invoke(index) is not [{ } paths])
            return (false, "Penumbra has no resource paths for the character.");
        int disk = 0, swapped = 0, game = 0;
        foreach (var (actual, gamePaths) in paths)
        {
            if (Path.IsPathRooted(actual))
                disk++;
            // Penumbra hands game files back with backslashes.
            else if (gamePaths.Contains(actual.Replace('\\', '/'), StringComparer.OrdinalIgnoreCase))
                game++;
            else
                swapped++;
        }
        var meta = new GetMetaManipulations(pluginInterface).Invoke(index);
        return (true, $"{disk} files from disk, {swapped} swapped to other game files, {game} game files; meta {meta.Length} characters.");
    }

    private (bool Readable, string Detail) CloneProfile(ushort index)
    {
        var (result, id) = pluginInterface.GetIpcSubscriber<ushort, (int, Guid?)>("CustomizePlus.Profile.GetActiveProfileIdOnCharacter").InvokeFunc(index);
        if (result != CustomizePlusSuccess || id is not { } profileId)
            return (false, $"No profile read (Customize+ answer {result}).");
        var (read, json) = pluginInterface.GetIpcSubscriber<Guid, (int, string?)>("CustomizePlus.Profile.GetByUniqueId").InvokeFunc(profileId);
        return read == CustomizePlusSuccess && !string.IsNullOrEmpty(json)
            ? (true, $"Profile read, {json.Length} characters.")
            : (false, $"Profile found but not read (Customize+ answer {read}).");
    }

    // A plugin that is missing or throws counts as not readable, with the exception's type only.
    private static (bool Readable, string Detail) CloneRead(string plugin, Func<(bool, string)> read)
    {
        try
        {
            return read();
        }
        catch (Exception exception)
        {
            return (false, $"{plugin} did not answer ({exception.GetType().Name}).");
        }
    }
}
