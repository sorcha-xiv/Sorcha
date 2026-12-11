using Dalamud.Plugin;

namespace Sorcha;

// The plugins the studio needs before it opens, and the session's optional Chat 2.
internal sealed partial class SorchaWindow
{
    // A plugin the studio cannot work without: its Dalamud internal name, the name players know and what Sorcha uses it
    // for. All of them come from the Sea of Stars repository; the installer finds them once the player has added it.
    private readonly record struct RequiredPlugin(string InternalName, string Name, string Reason);

    private const string SeaOfStarsPage = "https://github.com/Ottermandias/SeaOfStars";

    // In onboarding order. The studio opens only once all three are loaded: without Penumbra or Glamourer it would enter
    // GPose and show every control disabled under one status line. Chat 2 is optional (UsesChatTwo).
    private static readonly RequiredPlugin[] RequiredPlugins =
    [
        new("Penumbra", "Penumbra", "Shows the mods you try on your character, and installs the ones you pick."),
        new("Glamourer", "Glamourer", "Changes your character's face, hair, body and gear while you try them."),
        new("Brio", "Brio", "Controls FFXIV's existing GPose actor without creating a duplicate character."),
    ];

    // Chat 2 is optional. While it runs, the studio keeps it visible and places it in the left column; without it, or once
    // the player pressed a Chat 2 card's Open without chat (for this session), the studio opens with no chat and leaves
    // Chat 2 as the player had it: EnsureVisible may already have toggled it while the check ran (GPose hides it), so
    // declining restores it at once. Restore still runs at every exit.
    private bool chatTwoDeclined;

    private bool UsesChatTwo => !chatTwoDeclined && chatTwo.IsAvailable;

    // A Chat 2 card's Open without chat.
    private void DeclineChatTwo()
    {
        chatTwoDeclined = true;
        chatTwo.Restore();
        Trace("chat2.declined", true, "Opening the studio without Chat 2 for this session.");
    }

    // Advances the session's Chat 2 check (ChatTwoHudCheck) and traces its result once. The actor connects only when Chat 2
    // stays with the HUD hidden, or when the check has no answer; otherwise the onboarding card asks the player.
    private bool ChatTwoStaysWithHud()
    {
        if (chatTwoHudCheck.Outcome != ChatTwoHudCheck.Result.Pending)
            return chatTwoHudCheck.Outcome != ChatTwoHudCheck.Result.HidesWithHud;
        var outcome = chatTwoHudCheck.Advance();
        if (outcome == ChatTwoHudCheck.Result.Pending)
            return false;
        Trace("chat2.hud", outcome != ChatTwoHudCheck.Result.HidesWithHud, outcome switch
        {
            ChatTwoHudCheck.Result.Stays => "Chat 2 stays visible with the HUD hidden.",
            ChatTwoHudCheck.Result.HidesWithHud => "Chat 2 hides with the HUD; asking the player to change its setting.",
            _ => "Chat 2's window did not draw, so its HUD setting is unknown; opening as usual.",
        });
        return outcome != ChatTwoHudCheck.Result.HidesWithHud;
    }

    // The first required plugin that is not loaded, with its onboarding step (from 1) and whether it is installed at
    // all; null when all are loaded. Worked out again only when the studio opens and when Dalamud reports a change to
    // its active plugins: reading InstalledPlugins builds a wrapper for every installed plugin, and Update and the draw
    // both ask every frame. While one is missing the onboarding card shows, and it is checked again every second, since
    // installing a plugin without enabling it changes no active plugin.
    private const ulong MissingPluginRecheckFrames = 60;
    private (RequiredPlugin Plugin, int Step, bool Installed)? missingPlugin;
    private volatile bool pluginsChanged = true;
    private ulong missingPluginCheckedFrame;

    // Dalamud may raise it off the framework thread; the next MissingPlugin call reads the plugins again.
    private void OnActivePluginsChanged(IActivePluginsChangedEventArgs args) => pluginsChanged = true;

    private (RequiredPlugin Plugin, int Step, bool Installed)? MissingPlugin()
    {
        var frame = pluginInterface.UiBuilder.FrameCount;
        if (pluginsChanged || (missingPlugin is not null && frame >= missingPluginCheckedFrame + MissingPluginRecheckFrames))
        {
            pluginsChanged = false;
            missingPluginCheckedFrame = frame;
            missingPlugin = FindMissingPlugin();
        }
        return missingPlugin;
    }

    private (RequiredPlugin Plugin, int Step, bool Installed)? FindMissingPlugin()
    {
        var plugins = pluginInterface.InstalledPlugins.ToArray();
        for (var index = 0; index < RequiredPlugins.Length; index++)
        {
            var name = RequiredPlugins[index].InternalName;
            if (!plugins.Any(plugin => plugin.InternalName == name && plugin.IsLoaded))
                return (RequiredPlugins[index], index + 1, plugins.Any(plugin => plugin.InternalName == name));
        }
        return null;
    }
}
