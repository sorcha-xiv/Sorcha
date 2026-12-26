using System.Text.Json;

namespace Sorcha;

// The files a mod's chosen options serve, read from its meta.json, where Penumbra keeps a mod's groups (ReshapedModels):
// which size a body mod puts on the bare body (BareBodyFiles), and how a clothing mod names the size of a garment it
// draws (BodyFit.SizeWords). Read off the draw thread.
internal static class ModOptionFiles
{
    private const long MaxMetaBytes = 4 * 1024 * 1024;
    private static readonly JsonDocumentOptions MetaOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    // One file of an option: the game path it serves and the mod's file, both as Normal gives them.
    internal sealed record Served(string Group, string Option, string GamePath, string File);

    // A mod-relative file or a game path as compared here: forward slashes, lower case.
    public static string Normal(string file) => file.Replace('\\', '/').ToLowerInvariant();

    // modFolder: the mod's own folder; chosen: its chosen options by group. An unreadable or oversized meta.json gives none.
    public static IReadOnlyList<Served> Read(string modFolder, IReadOnlyDictionary<string, List<string>> chosen)
    {
        try
        {
            var meta = new FileInfo(Path.Combine(modFolder, "meta.json"));
            if (!meta.Exists || meta.Length > MaxMetaBytes || (meta.Attributes & FileAttributes.ReparsePoint) != 0)
                return [];
            using var stream = meta.OpenRead();
            using var document = JsonDocument.Parse(stream, MetaOptions);
            return Of(document.RootElement, chosen);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    internal static List<Served> Of(JsonElement root, IReadOnlyDictionary<string, List<string>> chosen)
    {
        var served = new List<Served>();
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Groups", out var groups) || groups.ValueKind != JsonValueKind.Array)
            return served;
        foreach (var group in groups.EnumerateArray())
        {
            if (group.ValueKind != JsonValueKind.Object
                || !group.TryGetProperty("Name", out var name) || name.ValueKind != JsonValueKind.String
                || !chosen.TryGetValue(name.GetString()!, out var options)
                || !group.TryGetProperty("Options", out var list) || list.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var option in list.EnumerateArray())
            {
                if (option.ValueKind != JsonValueKind.Object
                    || !option.TryGetProperty("Name", out var optionName) || optionName.ValueKind != JsonValueKind.String
                    || !options.Contains(optionName.GetString()!, StringComparer.Ordinal)
                    || !option.TryGetProperty("Files", out var replaced) || replaced.ValueKind != JsonValueKind.Object)
                    continue;
                foreach (var file in replaced.EnumerateObject())
                {
                    if (file.Value.ValueKind == JsonValueKind.String)
                        served.Add(new(name.GetString()!, optionName.GetString()!, Normal(file.Name), Normal(file.Value.GetString()!)));
                }
            }
        }
        return served;
    }
}
