using System.Buffers.Binary;
using System.Text.RegularExpressions;
using Dalamud.Plugin.Services;
using Penumbra.Api.Enums;

namespace Sorcha;

// Penumbra's texture conversion as Sorcha uses it, so Sorcha holds no image decoder or encoder of its own: any texture
// Penumbra reads is decoded to the uncompressed .tex that TattooBuilder.ReadRgbaTex reads back, and pixels are written as
// a BC7 .tex with mipmaps. Every conversion has a time limit, and a refusal is logged without the paths Penumbra's
// message may hold. Used by TattooBuilder (a tattoo laid over the skin) and DawntrailUpgrade (old textures repacked).
internal sealed partial class PenumbraTextureCodec(PenumbraPreview penumbra, IPluginLog log)
{
    private const int HeaderBytes = 80;
    // For one conversion. BC7 is the slow one.
    private static readonly TimeSpan ConvertLimit = TimeSpan.FromMinutes(3);

    // input: a file on disk or a game path. output: where Penumbra writes the uncompressed copy. action names the step
    // for the player ("read this texture"). Throws InvalidDataException with a message for the player.
    public async Task<TattooBuilder.Image> DecodeAsync(string input, string output, string action, CancellationToken cancellation)
    {
        var source = Path.IsPathFullyQualified(input) ? $"a {Path.GetExtension(input).ToLowerInvariant()} file on disk" : "a game file";
        // Penumbra 1.7.2.1 cannot take mipmaps away (a skin texture has them), and makes them for a picture that has
        // none; a .png has none and needs none. Whichever is asked first, the other is tried when Penumbra refuses.
        var mipMaps = !input.EndsWith(".png", StringComparison.OrdinalIgnoreCase);
        if (!await ConvertAsync(() => penumbra.ConvertToRgba(input, output, mipMaps), action, source, cancellation).ConfigureAwait(false)
            && !await ConvertAsync(() => penumbra.ConvertToRgba(input, output, !mipMaps), action, source, cancellation).ConfigureAwait(false))
            throw new InvalidDataException($"Penumbra could not {action}.");
        if (TattooBuilder.ReadRgbaTex(output) is { } image)
            return image;
        var header = new byte[HeaderBytes];
        using (var stream = File.OpenRead(output))
            stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        log.Warning("Penumbra's uncompressed copy of {Source} was not what Sorcha reads (type {Type:X}, format {Format:X}, {Width} x {Height}, {Bytes} bytes).", source,
            BinaryPrimitives.ReadUInt32LittleEndian(header), BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4)), BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(8)),
            BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(10)), new FileInfo(output).Length);
        throw new InvalidDataException($"Penumbra could not {action}.");
    }

    // Red, green, blue, alpha bytes, width pixels a row, written to output as a .tex of the given kind with mipmaps.
    // Throws InvalidDataException with a message for the player.
    public async Task WriteAsync(byte[] rgba, int width, string output, string action, CancellationToken cancellation, TextureType type = TextureType.Bc7Tex)
    {
        if (!await ConvertAsync(() => penumbra.WriteTexture(rgba, width, output, type), action, "its pixels", cancellation).ConfigureAwait(false))
            throw new InvalidDataException($"Penumbra could not {action}.");
    }

    // One Penumbra conversion, with a time limit. False when Penumbra refused it, which is logged without the paths its
    // message may hold.
    private async Task<bool> ConvertAsync(Func<Task> convert, string action, string source, CancellationToken cancellation)
    {
        try
        {
            await convert().WaitAsync(ConvertLimit, cancellation).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (TimeoutException)
        {
            throw new InvalidDataException($"Penumbra took too long to {action}. Try again.");
        }
        catch (Exception exception)
        {
            log.Warning("Penumbra could not {Action}, from {Source} ({ErrorType}: {Reason}).", action, source, exception.GetType().Name, Reason(exception.Message));
            return false;
        }
    }

    [GeneratedRegex("\"[^\"]*\"|'[^']*'", RegexOptions.CultureInvariant)]
    private static partial Regex Quoted();

    [GeneratedRegex(@"\S*[\\/]", RegexOptions.CultureInvariant)]
    private static partial Regex PathLike();

    // Penumbra's words for a failure, for the log: without what it quotes, and cut where a path starts (a path may hold
    // spaces, so nothing after its start is kept).
    internal static string Reason(string message)
    {
        var text = Quoted().Replace(message, "...");
        if (PathLike().Match(text) is { Success: true } path)
            text = text[..path.Index];
        text = text.ReplaceLineEndings(" ").Trim();
        return text.Length > 160 ? text[..160] : text;
    }

#if DEBUG
    public static void SelfCheck()
    {
        if (Reason("Unable to obtain \"chara/human/x.tex\" from game files.") != "Unable to obtain ... from game files."
            || Reason("Could not read C:\\mods\\My Cool Mod\\x.tex today") != "Could not read" || Reason("Could not find file 'C:\\a b\\c.tex'.") != "Could not find file ....")
            throw new InvalidOperationException("A logged failure reason must hold no path.");
    }
#endif
}
