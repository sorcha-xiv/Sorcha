using Glamourer.Api.Enums;
using Newtonsoft.Json.Linq;

namespace Sorcha;

// The look of the studio's partner (SorchaWindow.Partner.cs): the studio actor's outfit on the other gender of its race,
// with the character creator's defaults for that gender (ApplyIdentityPreset, as the Gender picker does). The partner is a
// Brio actor with its own Glamourer identity, so nothing here reaches the player's look, and Revert puts the clone back
// before Brio deletes it: Glamourer keeps states by identity, and Brio names its actors by slot, so a later Brio actor in
// that slot would otherwise inherit the partner's look.
internal sealed partial class GlamourerPreview
{
    // The partner's gender (0 male, 1 female), or null when Glamourer refused.
    public int? DressPartner(int partnerIndex, int actorIndex)
    {
        try
        {
            var (result, state) = getState.Invoke(actorIndex, Key);
            if (result != GlamourerApiEc.Success || state?["Customize"]?["Gender"]?["Value"]?.Value<int>() is not { } gender)
            {
                log.Warning("Glamourer gave no state for the studio actor ({Result}).", result);
                return null;
            }
            var other = 1 - gender;
            if (!ApplyIdentityPreset(state, "Gender", other))
            {
                log.Warning("The game has no creator row for the partner's gender.");
                return null;
            }
            var applied = applyState.Invoke(state, partnerIndex, Key, RestoreFlags);
            if (applied == GlamourerApiEc.Success)
                return other;
            log.Warning("Glamourer refused the partner's look ({Result}).", applied);
            return null;
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not dress the partner through Glamourer ({ErrorType}).", exception.GetType().Name);
            return null;
        }
    }

    public bool RevertPartner(int partnerIndex)
    {
        try
        {
            var result = revertState.Invoke(partnerIndex, Key, RestoreFlags);
            return result is GlamourerApiEc.Success or GlamourerApiEc.NothingDone or GlamourerApiEc.ActorNotFound;
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not revert the partner through Glamourer ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

    // Test support: a Customize field of any actor's state, or null.
    public int? ValueOf(int objectIndex, string field)
    {
        try
        {
            var (result, state) = getState.Invoke(objectIndex, Key);
            return result == GlamourerApiEc.Success && state?["Customize"]?[field]?["Value"] is JValue { Type: JTokenType.Integer } value
                ? value.Value<int>()
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
