using FFXIVClientStructs.FFXIV.Client.UI;

namespace Sorcha;

// The game's own HUD hidden for the studio and shown again after it.
internal sealed partial class BrioPreview
{
    private unsafe void HideNativeUi(bool restoreAfterExit = true)
    {
        if (gameGui.GameUiHidden)
            return;

        var uiModule = UIModule.Instance();
        var raptureAtkModule = uiModule == null ? null : uiModule->GetRaptureAtkModule();
        if (raptureAtkModule == null)
        {
            log.Warning("Sorcha could not hide the native GPose UI because FFXIV's UI module was unavailable.");
            return;
        }

        raptureAtkModule->SetUiVisibility(false);
        restoreNativeUi = true;
        restoreNativeUiAfterExit |= restoreAfterExit;
    }

    private unsafe void RestoreNativeUi()
    {
        if (!restoreNativeUi)
            return;

        if (SetNativeUiVisibility(true))
            restoreNativeUi = false;
    }

    // Dalamud draws its own windows, the plugin installer among them, only while the game's UI shows
    // (DalamudInterface.OnDraw stops on GameGui.GameUiHidden, Dalamud 15.0.4.3), and the studio hides it. The studio shows
    // it while the installer is needed and hides it again after (SorchaWindow.RefitSetup.cs). True only when it was hidden
    // and shows now, the one case to hide again. The restore flags stay: the studio's exit shows the UI either way.
    public bool ShowHudForDalamud() => gameGui.GameUiHidden && SetNativeUiVisibility(true);

    public void HideHudAfterDalamud() => SetNativeUiVisibility(false);

    private void RestoreNativeUiAfterExit()
    {
        if (!restoreNativeUiAfterExit)
            return;

        if (gameGui.GameUiHidden)
        {
            nativeUiVisibleFrames = 0;
            SetNativeUiVisibility(true);
            return;
        }

        if (++nativeUiVisibleFrames >= NativeUiRestoreFrames)
        {
            restoreNativeUiAfterExit = false;
            nativeUiVisibleFrames = 0;
        }
    }

    private unsafe bool SetNativeUiVisibility(bool visible)
    {
        var uiModule = UIModule.Instance();
        var raptureAtkModule = uiModule == null ? null : uiModule->GetRaptureAtkModule();
        if (raptureAtkModule == null)
        {
            log.Warning("Sorcha could not {Change} FFXIV's native UI because its UI module was unavailable.", visible ? "show" : "hide");
            return false;
        }

        raptureAtkModule->SetUiVisibility(visible);
        return true;
    }
}
