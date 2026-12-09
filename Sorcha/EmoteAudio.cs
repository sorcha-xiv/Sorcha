namespace Sorcha;

// An emote mod's optional audio is on in the studio: some dance mods ship their song as an option. When an emote mod is
// first selected, the option groups whose defaults leave its audio off get a choice that turns it on, which the options
// panel then shows like any choice of the player's. Only groups about audio change: a group named for it ("Audio",
// "Sound effects"), or a single choice whose default option says the audio is off ("No audio"). Any other group keeps
// Penumbra's default.
internal static class EmoteAudio
{
    private static readonly string[] AudioWords = ["audio", "sound", "sfx", "music", "song", "voice", "bgm"];
    private static readonly string[] OffWords = ["no", "off", "none", "without", "disable", "disabled", "mute", "muted", "silent"];

    // One option group: single choice or checkboxes, its options and the ones Penumbra turns on by default.
    internal readonly record struct Group(string Name, bool Single, IReadOnlyList<string> Options, IReadOnlyList<string> Defaults);

    // The choice for each group whose defaults leave the audio off; groups already playing it are left out.
    internal static Dictionary<string, string[]> TurnOn(IEnumerable<Group> groups)
    {
        var choices = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var group in groups)
        {
            var audioGroup = IsAudio(group.Name);
            if (group.Single)
            {
                var current = group.Defaults.FirstOrDefault() ?? group.Options.FirstOrDefault();
                if (current is null || !(audioGroup ? IsOff(current) : IsAudio(current) && IsOff(current)))
                    continue;
                if (group.Options.FirstOrDefault(option => !IsOff(option) && (audioGroup || IsAudio(option))) is { } on)
                    choices[group.Name] = [on];
                continue;
            }
            var added = group.Options
                .Where(option => (audioGroup || IsAudio(option)) && !IsOff(option) && !group.Defaults.Contains(option))
                .ToArray();
            if (added.Length > 0)
                choices[group.Name] = [.. group.Defaults.Intersect(group.Options), .. added];
        }
        return choices;
    }

    private static bool IsAudio(string text) => ModCatalog.ContainsAny(text, AudioWords);

    private static bool IsOff(string text) => ModCatalog.ContainsAny(text, OffWords);

#if DEBUG
    public static void SelfCheck()
    {
        static Dictionary<string, string[]> Of(params Group[] groups) => TurnOn(groups);
        static bool Is(Dictionary<string, string[]> choices, string group, params string[] options)
            => choices.Count == 1 && choices.TryGetValue(group, out var chosen) && chosen.SequenceEqual(options);
        if (!Is(Of(new Group("Audio", true, ["Off", "On"], ["Off"])), "Audio", "On")
            || Of(new Group("Audio", true, ["On", "Off"], [])).Count != 0
            || !Is(Of(new Group("Extras", false, ["Optional Audio", "Hat"], ["Hat"])), "Extras", "Hat", "Optional Audio")
            || !Is(Of(new Group("Version", true, ["No Audio", "With Audio"], ["No Audio"])), "Version", "With Audio")
            || !Is(Of(new Group("Sound", false, ["Music", "Voices", "None"], [])), "Sound", "Music", "Voices")
            || Of(new Group("Style", true, ["A", "B"], ["A"]), new Group("Extras", false, ["Optional Audio"], ["Optional Audio"])).Count != 0
            || Of(new Group("Version", true, ["Short", "Long (no audio)"], ["Short"])).Count != 0)
            throw new InvalidOperationException("An emote mod's audio must be turned on only in groups about audio that leave it off.");
    }
#endif
}
