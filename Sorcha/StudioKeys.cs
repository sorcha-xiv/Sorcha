using Dalamud.Game.ClientState.Keys;
using Dalamud.Plugin.Services;

namespace Sorcha;

// The studio's keys outside a text field: Escape, Ctrl+S (save), Ctrl+Z (undo) and Ctrl+H (hide or show the panels).
// Dalamud hands ImGui ordinary keys only while a text field has the keyboard, so ImGui.IsKeyPressed never sees them
// anywhere else. SorchaWindow.Update reads them here from the game's key buffer and takes them out of it while the
// studio is open: the game reads that buffer in the tick right after Update, and in GPose answers Escape with its exit
// prompt and Ctrl+S with its own action. Ctrl+W, which moves the GPose camera the other way, is taken out too without an action of its own, so Ctrl
// does neither half of that while the studio is open. Clearing a key is the only change Dalamud allows to it, so Ctrl
// itself stays with the game. Only a key down that was not down at the last Update counts, so a key the game keeps
// reporting as held counts once. DrawFrame calls TakeFrame, so the next drawn frame sees a press for that frame only.
internal sealed class StudioKeys(IKeyState keyState)
{
    private readonly Key escape = new(VirtualKey.ESCAPE);
    private readonly Key save = new(VirtualKey.S);
    private readonly Key undo = new(VirtualKey.Z);
    private readonly Key hidePanels = new(VirtualKey.H);

    internal bool EscapePressed { get; private set; }
    internal bool SavePressed { get; private set; }
    internal bool UndoPressed { get; private set; }
    internal bool HidePanelsPressed { get; private set; }

    internal void Read(bool open)
    {
        var ctrl = open && keyState[VirtualKey.CONTROL];
        Read(escape, open);
        Read(save, ctrl);
        Read(undo, ctrl);
        Read(hidePanels, ctrl);
        if (ctrl)
            keyState[VirtualKey.W] = false;
    }

    internal void TakeFrame()
    {
        EscapePressed = escape.Take();
        SavePressed = save.Take();
        UndoPressed = undo.Take();
        HidePanelsPressed = hidePanels.Take();
    }

    private void Read(Key key, bool active)
    {
        var down = active && keyState[key.Code];
        if (down)
        {
            keyState[key.Code] = false;
            key.Queued |= !key.WasDown;
        }
        key.WasDown = down;
    }

    private sealed class Key(VirtualKey code)
    {
        internal VirtualKey Code { get; } = code;
        internal bool Queued { get; set; }
        internal bool WasDown { get; set; }

        internal bool Take()
        {
            var queued = Queued;
            Queued = false;
            return queued;
        }
    }
}
