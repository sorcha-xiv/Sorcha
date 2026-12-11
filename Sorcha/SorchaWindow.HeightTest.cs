using Dalamud.Game.ClientState.Objects.SubKinds;

namespace Sorcha;

// /sorcha test height: a survey, not a check, of what CharacterHeight reads, for the player and up to eight player
// characters drawn nearby. Each line has the model race code, the character creator's height (0 to 100), the head's
// height in the skeleton's reference pose, the render skeleton's scale and the model's own scale; never a name. Within
// one race code, a skeleton scale that rises with the creator's height shows the race's height is in it.
internal sealed partial class SorchaWindow
{
    private const int HeightSurveyLimit = 9;

    public void StartHeightTest()
    {
        if (objectTable.LocalPlayer is not { } player)
        {
            Trace("test.height.finish", false, "No character is logged in.");
            return;
        }
        var read = 0;
        foreach (var character in objectTable.OfType<IPlayerCharacter>().Where(character => character.Address != player.Address)
            .Prepend(player).Take(HeightSurveyLimit))
        {
            if (CharacterHeight.Read(character.Address) is not { } height)
                continue;
            read++;
            var who = character.Address == player.Address ? "the player" : $"player {read - 1}";
            Trace("test.height.character", true, $"{who}: model c{BrioPreview.RaceSexId(character):D4}, creator height {character.Customize[3]}, "
                + $"head {height.ModelHead:F3} in the reference pose, skeleton scale {height.SkeletonScale:F3}, model scale {height.ModelScale:F3}, height {height.Meters:F3} m.");
        }
        var detail = $"Read {read} character(s).";
        Trace("test.height.finish", read > 0, detail);
        chatGui.Print($"[Sorcha height] {(read > 0 ? "PASS" : "FAIL")} - {detail} See dalamud.log for the sanitized trace.");
    }
}
