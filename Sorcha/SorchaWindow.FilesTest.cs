using System.Text;

namespace Sorcha;

// /sorcha test files: a diagnostic, not a check. Writes every resource Penumbra serves the real character
// (PenumbraPreview.PlayerFiles) to player-files.txt in Sorcha's config folder, one indented line per tree node, so
// Penumbra's On-Screen tab can be read as text without screenshots. The file names mods and files inside
// them, so it stays on the PC and out of the log, which gets counts only. It passes once Penumbra answered.
internal sealed partial class SorchaWindow
{
    private const string PlayerFilesName = "player-files.txt";

    public void StartFilesTest()
    {
        if (preview.PlayerFiles() is not { } files)
        {
            Trace("test.files.finish", false, "Penumbra has no resource tree for the character.");
            return;
        }
        var text = new StringBuilder();
        foreach (var file in files)
            text.Append(' ', file.Depth * 2).Append(file.Type).Append(" | ").Append(file.Name).Append(" | ")
                .Append(file.GamePath).Append(" | ").AppendLine(file.Source);
        RecipeStore.WriteAtomicText(Path.Combine(pluginInterface.GetPluginConfigDirectory(), PlayerFilesName), text.ToString());
        var fromMods = files.Count(file => file.Source.StartsWith("mod ", StringComparison.Ordinal));
        Trace("test.files.finish", true, $"{files.Count} resources ({fromMods} from mods) written to {PlayerFilesName}.");
    }
}
