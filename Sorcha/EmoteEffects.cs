using System.Text;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace Sorcha;

// Which playable emotes show each of the game's emote effects (vfx/emote_sp/<name>/...), from the animation files that
// start them. Penumbra names an emote for animation and timeline files only, so without this a mod that changes just an
// emote's effect (/dote's hearts) would name none and its preview would play nothing.
internal sealed class EmoteEffects
{
    // Effects elsewhere are left out: emotes also start a few under vfx/common, which dozens of them share.
    private const string Root = "vfx/emote_sp/";

    // Emote sheet rows by effect path and by effect folder ("vfx/emote_sp/nage_kiss/").
    private readonly Dictionary<string, SortedSet<uint>> emotes = new(StringComparer.Ordinal);

    private EmoteEffects(IEnumerable<(uint Emote, byte[] File)> animations)
    {
        foreach (var (emote, file) in animations)
            foreach (var effect in EffectsIn(file))
                if (FolderOf(effect) is { } folder)
                {
                    Add(effect, emote);
                    Add(folder, emote);
                }

        void Add(string key, uint emote)
        {
            if (!emotes.TryGetValue(key, out var rows))
                emotes[key] = rows = [];
            rows.Add(emote);
        }
    }

    // The emotes a mod's game paths (lower case, forward slashes) change the effects of, lowest row first. An effect no
    // animation names, such as another race's, or a file an effect loads (its textures) counts for its folder's emotes,
    // unless another path names an emote exactly: the glow sticks of twelve cheers share a folder, one effect per color.
    public uint[] EmotesOf(IReadOnlyCollection<string> paths)
        => Rows(paths) is { Length: > 0 } exact ? exact : Rows(paths.Select(FolderOf).OfType<string>());

    private uint[] Rows(IEnumerable<string> keys)
        => [.. keys.SelectMany(key => emotes.GetValueOrDefault(key) ?? []).Distinct().Order()];

    // Reads over 500 animation files, so it never runs on the game thread. Hyur Midlander male's are enough: every emote
    // with an effect has one, and the other races' effects sit in the same folders.
    public static EmoteEffects Read(IDataManager dataManager, IPluginLog log)
    {
        try
        {
            return new EmoteEffects(Animations(dataManager));
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not read the game's emote effects ({ErrorType}).", exception.GetType().Name);
            return new EmoteEffects([]);
        }
    }

    private static IEnumerable<(uint Emote, byte[] File)> Animations(IDataManager dataManager)
    {
        foreach (var emote in dataManager.GetExcelSheet<Emote>().Where(EmoteMotions.IsPlayable))
            foreach (var timeline in emote.ActionTimeline)
            {
                if (timeline.RowId == 0 || timeline.ValueNullable is not { } row)
                    continue;
                var path = $"chara/human/c0101/animation/a0001/bt_common/{row.Key.ToString()}.pap";
                if (dataManager.FileExists(path) && dataManager.GetFile(path) is { } file)
                    yield return (emote.RowId, file.Data);
            }
    }

    // The effect paths an animation file holds: its embedded timeline keeps them as zero-terminated text.
    private static List<string> EffectsIn(byte[] file)
    {
        var effects = new List<string>();
        var from = 0;
        while (file.AsSpan(from).IndexOf(".avfx\0"u8) is var at and >= 0)
        {
            var start = from + at;
            from = start + ".avfx".Length;
            while (start > 0 && file[start - 1] is > (byte)' ' and < 0x7F)
                start--;
            effects.Add(Encoding.ASCII.GetString(file, start, from - start).Replace('\\', '/').ToLowerInvariant());
        }
        return effects;
    }

    private static string? FolderOf(string path)
        => path.StartsWith(Root, StringComparison.Ordinal) && path.IndexOf('/', Root.Length) is var end and > 0 ? path[..(end + 1)] : null;

#if DEBUG
    public static void SelfCheck()
    {
        static byte[] Animation(params string[] effects) => Encoding.ASCII.GetBytes("pap \x01" + string.Concat(effects.Select(effect => effect + "\0")) + "TMLB");
        var effects = new EmoteEffects([
            (146, Animation("vfx/emote_sp/nage_kiss/eff/nk_emosp04_t0p.avfx", "vfx/common/eff/sync.avfx")),
            (67, Animation("vfx/emote_sp/cyalume_emt/eff/em_cyalu_red0f.avfx")),
            (65, Animation("VFX/emote_sp/cyalume_emt/eff/em_cyalu_blue0f.avfx")),
            (323, Animation("vfx/emote_sp/cyalume_emt/eff/em_cyalu_blue0f.avfx")),
            (16, Animation()),
        ]);
        if (!effects.EmotesOf(["vfx/emote_sp/nage_kiss/eff/nk_emosp04_t0p.avfx"]).SequenceEqual([146u])
            || !effects.EmotesOf(["vfx/emote_sp/cyalume_emt/eff/em_cyalu_blue0f.avfx", "vfx/emote_sp/cyalume_emt/texture/a.atex"]).SequenceEqual([65u, 323u])
            || !effects.EmotesOf(["vfx/emote_sp/cyalume_emt/texture/a.atex"]).SequenceEqual([65u, 67u, 323u])
            || effects.EmotesOf(["vfx/common/eff/sync.avfx", "vfx/emote_sp/other/eff/a.avfx", "chara/a.tex"]).Length != 0)
            throw new InvalidOperationException("An emote effect must name the emotes whose animations start it, else its folder's.");
    }
#endif
}
