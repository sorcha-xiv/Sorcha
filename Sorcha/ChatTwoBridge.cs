using System.Globalization;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;

namespace Sorcha;

internal sealed class ChatTwoBridge
{
    private const string InputStateIpc = "ChatTwo.GetChatInputState";
    private const string ChatWindowName = "Chat 2###chat2";
    private const string ChatWindowSettings = "[Window][###chat2]";
    private const string ToggleCommand = "/chat2 toggle";
    // With no arguments, Chat 2 toggles its settings window (SettingsWindow.Command, Chat 2 1.41.2.0).
    private const string SettingsCommand = "/chat2";
    private const int MaximumToggleAttempts = 2;
    // Chat 2's IPC hands its input state over as a tuple that Dalamud converts on every call, about 5 KB each, and Update
    // and the draw both ask every frame (about half the studio's per-frame allocation). A reading is reused this long;
    // Sorcha's own Chat 2 commands drop it, so only a change the player makes waits for it.
    private const long VisibilityReuseMilliseconds = 150;

    private readonly ICallGateSubscriber<(
        bool InputVisible,
        bool InputFocused,
        bool HasText,
        bool IsTyping,
        int TextLength,
        ushort ChannelType)> inputState;
    private readonly ICommandManager commandManager;
    private readonly IPluginLog log;
    private int toggleAttempts;
    private DateTime nextVisibilityAttempt;
    private bool changedVisibility;
    private bool? originalVisibility;
    // Chat 2 was hidden at the start because GPose hides it ("Hide during cutscenes"), not by the player.
    private bool hiddenByGpose;
    private bool reportedIpcFailure;
    private bool? lastVisibility;
    private long visibilityReadAt;
    private bool layoutCaptured;
    private Vector2 originalPosition;
    private Vector2 originalSize;

    public ChatTwoBridge(
        IDalamudPluginInterface pluginInterface,
        ICommandManager commandManager,
        IPluginLog log)
    {
        inputState = pluginInterface.GetIpcSubscriber<(
            bool,
            bool,
            bool,
            bool,
            int,
            ushort)>(InputStateIpc);
        this.commandManager = commandManager;
        this.log = log;
    }

    public string Status { get; private set; } = "Waiting for Chat 2.";

    public bool IsRestored => !layoutCaptured && !changedVisibility;

    // Whether a Chat 2 with the input-state IPC is running. Chat 2 is optional: without it the studio opens with no chat.
    public bool IsAvailable => inputState.HasFunction;

    // True once Sorcha cannot make Chat 2 visible on its own and the player has to act (see Status). Until then
    // a hidden Chat 2 is routine: GPose hides it and EnsureVisible brings it back within a few frames.
    public bool NeedsPlayer { get; private set; }

    // Records Chat 2's visibility before Sorcha may toggle it. Called every session frame until it
    // succeeds, because the studio can open before Chat 2 has loaded; Restore needs this value.
    // inGpose: the player's own GPose is on, where a hidden Chat 2 is most likely one GPose hides.
    public void BeginSession(bool inGpose)
    {
        if (originalVisibility is not null || !TryGetVisibility(out var visible))
            return;
        originalVisibility = visible;
        hiddenByGpose = inGpose && !visible;
    }

    public bool EnsureVisible()
    {
        if (!TryGetVisibility(out var visible))
        {
            Status = "Chat 2's visibility API is unavailable. Update Chat 2, then retry.";
            NeedsPlayer = true;
            return false;
        }

        if (visible)
        {
            Status = "Chat 2 is visible and ready.";
            NeedsPlayer = false;
            return true;
        }

        if (DateTime.UtcNow < nextVisibilityAttempt)
            return false;

        if (toggleAttempts >= MaximumToggleAttempts)
        {
            Status = "Chat 2 stayed hidden. In Chat 2's settings, under Display, turn off \"Hide during cutscenes\" and \"Hide when game UI is hidden\", then retry.";
            NeedsPlayer = true;
            return false;
        }

        // One toggle overrides GPose's hide. Needing another means the first only cleared the player's own.
        if (toggleAttempts > 0)
            hiddenByGpose = false;
        toggleAttempts++;
        nextVisibilityAttempt = DateTime.UtcNow.AddMilliseconds(500);
        lastVisibility = null;
        if (commandManager.ProcessCommand(ToggleCommand))
        {
            changedVisibility = true;
            Status = "Bringing Chat 2 into the GPose studio";
        }
        else
        {
            Status = "Chat 2 did not accept its visibility command. Retry after confirming the plugin is enabled.";
            NeedsPlayer = true;
        }

        return false;
    }

    public void Retry()
    {
        lastVisibility = null;
        toggleAttempts = 0;
        nextVisibilityAttempt = default;
        NeedsPlayer = false;
        Status = "Retrying Chat 2 visibility";
    }

    // Hides Chat 2 while the studio's panels are hidden for screenshots, and shows it again with them, through Chat 2's own
    // commands. Restore still gives back the visibility the player had before the session.
    // In GPose, Chat 2's "show" only clears the player's hide: with "Hide during cutscenes" on, Chat 2 hides itself again and
    // only a toggle overrides that (HideStateHelper, Chat 2 1.41.2.0). So the show gives EnsureVisible fresh toggle attempts
    // (the session's first ones were spent bringing Chat 2 into GPose) and waits before the first: Chat 2 takes the show a
    // frame or more later, and a toggle sent sooner hid it again. Without both, showing the panels put the "Chat 2 stayed
    // hidden" card over the studio.
    public void SetShownForCaptures(bool shown)
    {
        lastVisibility = null;
        toggleAttempts = 0;
        nextVisibilityAttempt = DateTime.UtcNow.AddMilliseconds(500);
        if (commandManager.ProcessCommand(shown ? "/chat2 show" : "/chat2 hide"))
            changedVisibility = true;
        else
            log.Warning("Chat 2 did not take its {Command} command.", shown ? "show" : "hide");
    }

    // Opens or closes Chat 2's settings window; false when Chat 2 did not take the command.
    public bool ToggleSettings() => commandManager.ProcessCommand(SettingsCommand);

    // ImGui frames since Chat 2's chat window was last drawn, or null when it has never been drawn. Read-only use of the
    // same window-name seam as the layout below (Chat 2 has no IPC that says whether it draws): ChatTwoHudCheck reads it.
    public static int? FramesSinceWindowDrawn()
    {
        var window = ImGuiP.FindWindowByName(ChatWindowName);
        return window.IsNull ? null : ImGui.GetFrameCount() - window.LastFrameActive;
    }

    public void ApplyStudioLayout(
        Vector2 position,
        Vector2 size)
    {
        // Chat 2 has no placement IPC, so keep this window-name seam isolated and reversible.
        if (!layoutCaptured)
        {
            if (!TryReadLayout(ImGui.SaveIniSettingsToMemory(), out originalPosition, out originalSize))
                return;

            layoutCaptured = true;
        }

        ImGui.SetWindowPos(ChatWindowName, position, ImGuiCond.Always);
        ImGui.SetWindowSize(ChatWindowName, size, ImGuiCond.Always);
    }

    // A Chat 2 turned off since has no visibility to give back; waiting for it would keep the studio from closing.
    // One that GPose hid gets "show": it hides itself again for the rest of GPose and comes back after it, while "hide"
    // would be the player's own hide, which outlasts GPose.
    public void Restore()
    {
        if (layoutCaptured)
        {
            try
            {
                ImGui.SetWindowPos(ChatWindowName, originalPosition, ImGuiCond.Always);
                ImGui.SetWindowSize(ChatWindowName, originalSize, ImGuiCond.Always);
                layoutCaptured = false;
            }
            catch (Exception exception)
            {
                Status = "Chat 2's original layout could not be restored. Retry Cancel.";
                log.Warning("Sorcha could not restore Chat 2's original layout ({ErrorType}).", exception.GetType().Name);
                return;
            }
        }

        if (changedVisibility && IsAvailable)
        {
            if (originalVisibility is not { } visible)
            {
                Status = "Chat 2's original visibility could not be confirmed. Retry Cancel.";
                return;
            }

            lastVisibility = null;
            if (!commandManager.ProcessCommand(visible || hiddenByGpose ? "/chat2 show" : "/chat2 hide"))
            {
                Status = "Chat 2 did not accept its restore command. Retry Cancel.";
                return;
            }
        }

        toggleAttempts = 0;
        nextVisibilityAttempt = default;
        changedVisibility = false;
        originalVisibility = null;
        hiddenByGpose = false;
        NeedsPlayer = false;
        Status = "Waiting for Chat 2.";
    }

    private static bool TryReadLayout(string settings, out Vector2 position, out Vector2 size)
    {
        position = default;
        size = default;
        var inChatWindow = false;
        var hasPosition = false;
        var hasSize = false;

        foreach (var rawLine in settings.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (line.Length > 0 && line[0] == '[')
            {
                inChatWindow = line == ChatWindowSettings;
                continue;
            }

            if (!inChatWindow)
                continue;

            if (line.StartsWith("Pos=", StringComparison.Ordinal))
                hasPosition = TryParseVector(line.AsSpan(4), out position);
            else if (line.StartsWith("Size=", StringComparison.Ordinal))
                hasSize = TryParseVector(line.AsSpan(5), out size);

            if (hasPosition && hasSize)
                return size.X > 0f && size.Y > 0f;
        }

        return false;
    }

    private static bool TryParseVector(ReadOnlySpan<char> value, out Vector2 result)
    {
        result = default;
        var separator = value.IndexOf(',');
        if (separator < 1 ||
            !float.TryParse(value[..separator], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ||
            !float.TryParse(value[(separator + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) ||
            !float.IsFinite(x) ||
            !float.IsFinite(y))
            return false;

        result = new Vector2(x, y);
        return true;
    }

    public bool TryGetVisibility(out bool visible)
    {
        var now = Environment.TickCount64;
        if (lastVisibility is { } known && now - visibilityReadAt < VisibilityReuseMilliseconds)
        {
            visible = known;
            return true;
        }
        lastVisibility = null;
        try
        {
            if (inputState.HasFunction)
            {
                visible = inputState.InvokeFunc().InputVisible;
                reportedIpcFailure = false;
                lastVisibility = visible;
                visibilityReadAt = now;
                return true;
            }
        }
        catch (Exception exception)
        {
            if (!reportedIpcFailure)
            {
                log.Warning("Sorcha could not read Chat 2's public input state ({ErrorType}).", exception.GetType().Name);
                reportedIpcFailure = true;
            }
        }

        visible = false;
        return false;
    }
}
