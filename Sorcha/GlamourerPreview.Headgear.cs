using Glamourer.Api.Enums;
using Glamourer.Api.IpcSubscribers;
using Newtonsoft.Json.Linq;

namespace Sorcha;

// The look's headgear visibility (Glamourer's Equipment.Hat.Show). A look that hides it shows nothing of a hat mod
// previewed on it; PreviewCheck says so and the details panel shows it again through SetHeadgearShown, a look change like
// any other (Undo, Undo every change, Keep this look). Glamourer's SetMetaState changes it; applying the state with Hat.Show set
// does not.
internal sealed partial class GlamourerPreview
{
    private readonly SetMetaState setMetaState;

    // False when the look hides headgear; null when Glamourer's state does not say.
    public bool? HeadgearShown => workingState?["Equipment"]?["Hat"]?["Show"]?.Value<bool>();

    // Whether the look is a man's (Customize Gender 0), for PreviewCheck; null when Glamourer's state does not say.
    public bool? IsMale => workingState?["Customize"]?["Gender"]?["Value"]?.Value<int>() is { } gender ? gender == 0 : null;

    // The look's race (Customize Race: Hyur 1 to Viera 8), for GearCover's earrings; 0 when Glamourer's state does not say.
    public int Race => workingState?["Customize"]?["Race"]?["Value"]?.Value<int>() ?? 0;

    // Shows or hides the look's headgear; taking off a mod whose preview showed it hides it again
    // (SorchaWindow.PreviewSwitches.cs).
    public bool SetHeadgearShown(bool show)
    {
        if (workingState is null || activeObjectIndex is not { } objectIndex)
        {
            Status = "Connect the Brio GPose actor before changing what it wears.";
            return false;
        }
        if (!CheckApi())
            return false;
        try
        {
            IsActive = true;
            HasLookChanges = true;
            var result = setMetaState.Invoke(objectIndex, MetaFlag.HatState, show, Key, ApplyFlag.Once);
            var (readResult, current) = getState.Invoke(objectIndex, Key);
            var verb = show ? "show" : "hide";
            if (result is not (GlamourerApiEc.Success or GlamourerApiEc.NothingDone) || readResult != GlamourerApiEc.Success
                || current?["Equipment"]?["Hat"]?["Show"]?.Value<bool>() != show)
            {
                var restored = Cancel();
                Status = restored
                    ? $"Glamourer did not {verb} your headgear."
                    : $"Glamourer did not {verb} your headgear, and restoration is not confirmed. Retry Cancel.";
                return false;
            }
            workingState = WithLookGear(current!);
            Status = show ? "Headgear shown." : "Headgear hidden.";
            return true;
        }
        catch (Exception exception)
        {
            var restored = Cancel();
            Status = restored
                ? "Glamourer could not change your headgear; the original appearance was restored."
                : "Glamourer could not change your headgear; restoration is not confirmed. Retry Cancel.";
            log.Warning("Sorcha could not change the headgear's visibility ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }
}
