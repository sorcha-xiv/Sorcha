using Dalamud.Game.ClientState.Objects.Types;

namespace Sorcha;

// The character's hairstyle and ears as the game itself has them, whatever Glamourer shows. A hair or ear mod of a worn
// look gives way to them when it comes off, since such a mod has no record of what it replaced
// (SorchaWindow.PreviewSwitches.cs).
internal static class OwnLook
{
    // Null when the look shows another race, clan or gender, whose hairstyles and ears are not the character's.
    public static (int Hairstyle, int EarShape)? Features(ICharacter? player, (int Race, int Clan, int Gender)? shown)
    {
        if (player is null)
            return null;
        var own = player.Customize;
        return own.Length > 22 && shown == (own[0], own[4], own[1]) ? (own[6], own[22]) : null;
    }
}
