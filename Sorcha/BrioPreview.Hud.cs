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

        if (SetNativeUiVisible())
            restoreNativeUi = false;
    }

    private void RestoreNativeUiAfterExit()
    {
        if (!restoreNativeUiAfterExit)
            return;

        if (gameGui.GameUiHidden)
        {
            nativeUiVisibleFrames = 0;
            SetNativeUiVisible();
            return;
        }

        if (++nativeUiVisibleFrames >= NativeUiRestoreFrames)
        {
            restoreNativeUiAfterExit = false;
            nativeUiVisibleFrames = 0;
        }
    }

    private unsafe bool SetNativeUiVisible()
    {
        var uiModule = UIModule.Instance();
        var raptureAtkModule = uiModule == null ? null : uiModule->GetRaptureAtkModule();
        if (raptureAtkModule == null)
        {
            log.Warning("Sorcha could not restore FFXIV's native UI because its UI module was unavailable.");
            return false;
        }

        raptureAtkModule->SetUiVisibility(true);
        return true;
    }
}
