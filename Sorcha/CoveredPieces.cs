using System.Text.RegularExpressions;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.FFXIV.Client.System.Resource.Handle;
using Glamourer.Api.Enums;
using Lumina.Data.Files;
using GameObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace Sorcha;

// Hides a mod's piercings under solid clothes, and shows them again when the clothes no longer cover them, on the
// character Sorcha dresses: the studio's actor, or the player in a worn look. Piercings are modeled on bare skin, in an
// accessory slot, so they stick out through any clothes fitted to the body. Only pieces the mod toggles by a variant
// attribute can be hidden (GearVariant); PieceCover decides which are covered, from the models and cloth textures the
// character has loaded now.
//
// Penumbra gets the change as a temporary mod (PenumbraPreview.HideAttributes), so it holds through redraws and pairs
// see it. The model already drawn gets the same attributes at once, so the character does not blink. Neither the saved
// look nor the mod's options change.
internal sealed partial class CoveredPieces(PenumbraPreview preview, IDataManager dataManager, IPluginLog log)
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMilliseconds(250);
    // A character's model slots.
    private const int ChestModel = 1;
    private const int LegsModel = 3;
    private const int FirstAccessoryModel = 5;
    private static readonly ApiEquipSlot[] AccessorySlots = [ApiEquipSlot.Ears, ApiEquipSlot.Neck, ApiEquipSlot.Wrists, ApiEquipSlot.RFinger, ApiEquipSlot.LFinger];
    private const long MostFileBytes = 256 * 1024 * 1024;
    // A cloth texture is read at its first size no wider than this, about 1 mm a texel: finer than a barbell.
    private const int MostTextureWidth = 1024;
    private DateTime nextCheck;
    private int seen;
    private Task<Found>? finding;
    private Guid hiddenOn;
    // What is hidden now, by accessory model slot.
    private Dictionary<int, Hidden> hidden = [];

    // A drawn garment: its model file, the attributes the game has on, and each material's file with its loaded textures.
    private sealed record Garment(string File, uint Enabled, (string File, string[] Textures)[] Materials);
    internal sealed record Piercing(int Model, GearVariant.Key Variant, string File);
    private sealed record Found(int Seen, (Piercing Piercing, string[] Attributes, int Covered)[] Piercings);
    // Covered has a bit for each variant attribute turned off, of those the mod's options have on.
    internal sealed record Hidden(Piercing Piercing, string[] Attributes, int Covered);

    // One hidden piercing, or null when none is, for the covered test.
    public Hidden? FirstHidden => hidden.Values.FirstOrDefault();

    // Whether the character's drawn model has all the pieces of a piercing on (true) or off (false); null when only some
    // are, or it draws another model.
    public static unsafe bool? Draws(IGameObject character, Hidden piercing)
    {
        var model = ModelIn(HumanOf(character), piercing.Piercing.Model);
        if (model == null || model->ModelResourceHandle == null || FileOf((ResourceHandle*)model->ModelResourceHandle) != piercing.Piercing.File)
            return null;
        var enabled = model->EnabledAttributeIndexMask;
        var on = piercing.Attributes.Index().Where(entry => entry.Index < 32 && GearVariant.Bit(entry.Item) is { } bit && (piercing.Covered >> bit & 1) != 0)
            .Select(entry => (enabled >> entry.Index & 1) != 0).Distinct().ToArray();
        return on is [var only] ? only : null;
    }

    // Whether a mod's own piercing is hidden now. folder: the mod's on disk (PenumbraPreview.FolderOf).
    public bool HidesPiecesOf(string? folder)
    {
        if (folder is not null)
            foreach (var entry in hidden.Values)
                if (Path.GetFullPath(entry.Piercing.File).StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return true;
        return false;
    }

    // Whether an accessory file is a piercing's, by the mod's own words in its folder or file names. The shape does not
    // tell: a brooch or a belt worn over clothes sits as close to them as a piercing that sticks out.
    [GeneratedRegex("pierc|nipple", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PiercingName();

    // Called every frame with the character Sorcha dresses.
    public void Update(IGameObject? character)
    {
        if (finding is { IsCompleted: true } done)
        {
            finding = null;
            if (done.IsCompletedSuccessfully && character is not null && StateOf(character) == done.Result.Seen)
                SlowStep.Measure(log, "covered.apply", () => Apply(character, done.Result.Piercings));
            // The look changed meanwhile: it is read again below.
            else if (done.IsCompletedSuccessfully)
                seen = 0;
            else if (done.Exception is { } exception)
                log.Warning("Sorcha could not check for covered piercings ({ErrorType}).", exception.GetBaseException().GetType().Name);
        }
        if (finding is not null || DateTime.UtcNow < nextCheck)
            return;
        nextCheck = DateTime.UtcNow + CheckInterval;
        if (preview.DressedCollection is not { } collection || character is null)
        {
            ShowAll(character);
            return;
        }
        if (hidden.Count > 0 && hiddenOn != collection)
            ShowAll(character);
        var state = StateOf(character);
        // Not drawn (0), or nothing changed.
        if (state == 0 || state == seen)
            return;
        seen = state;
        var (clothes, piercings) = ReadLook(character);
        if (piercings.Length == 0)
        {
            ShowAll(character);
            return;
        }
        finding = Task.Run(() => new Found(state, Find(clothes, piercings)));
    }

    // On unload: the hidden pieces show again from the next redraw.
    public void Stop()
    {
        if (hidden.Count > 0)
            preview.ShowAttributes(hiddenOn);
        hidden = [];
    }

    private void ShowAll(IGameObject? character)
    {
        if (hidden.Count == 0)
            return;
        if (character is null || StateOf(character) == 0 || preview.DressedCollection is { } collection && collection != hiddenOn)
        {
            Stop();
            return;
        }
        Apply(character, [.. hidden.Values.Select(entry => (entry.Piercing, entry.Attributes, 0))]);
    }

    private void Apply(IGameObject character, IReadOnlyList<(Piercing Piercing, string[] Attributes, int Covered)> piercings)
    {
        // Most looks: nothing was hidden and nothing is covered.
        if (hidden.Count == 0 && piercings.All(entry => entry.Covered == 0))
            return;
        var collection = preview.DressedCollection ?? hiddenOn;
        var before = hidden;
        hidden = [];
        var own = preview.HideAttributes(collection, character.ObjectIndex, piercings.ToDictionary(entry => entry.Piercing.Variant, entry => entry.Covered), GameVariant);
        if (own is null)
            return;
        hiddenOn = collection;
        foreach (var (piercing, attributes, covered) in piercings)
        {
            if (!own.TryGetValue(piercing.Variant, out var entry))
                continue;
            var turnedOff = covered & entry.Attributes;
            var changed = turnedOff | (before.TryGetValue(piercing.Model, out var earlier) ? earlier.Covered : 0);
            SetDrawn(character, piercing, attributes, changed, entry.Attributes & ~turnedOff);
            if (turnedOff != 0)
                hidden[piercing.Model] = new Hidden(piercing, attributes, turnedOff);
        }
        seen = StateOf(character);
        log.Debug("Sorcha hides covered piercings on {Count} accessory model(s).", hidden.Count);
    }

    private GearVariant? GameVariant(GearVariant.Key key)
        => dataManager.GetFile($"chara/accessory/a{key.Set:D4}/a{key.Set:D4}.imc") is { } file ? GearVariant.FromGame(file.Data, key) : null;

    // Changes with the models drawn, their materials and attributes, and the mods the character is dressed in. 0 while no
    // human model is drawn.
    private unsafe int StateOf(IGameObject character)
    {
        var human = HumanOf(character);
        if (human == null)
            return 0;
        var state = new HashCode();
        state.Add((nint)human);
        state.Add(preview.DressedVersion);
        for (var slot = ChestModel; slot < FirstAccessoryModel + AccessorySlots.Length; slot++)
        {
            var model = ModelIn(human, slot);
            state.Add((nint)model);
            if (model == null)
                continue;
            state.Add((nint)model->ModelResourceHandle);
            state.Add(model->EnabledAttributeIndexMask);
            for (var index = 0; index < model->MaterialCount; index++)
                state.Add(model->Materials == null ? 0 : (nint)model->Materials[index]);
        }
        return state.ToHashCode() is var hash && hash == 0 ? 1 : hash;
    }

    // The clothes on the trunk and the piercings as the character has them loaded; piercings empty when there are none.
    private unsafe (Garment[] Clothes, Piercing[] Piercings) ReadLook(IGameObject character)
    {
        var human = HumanOf(character);
        var piercings = new List<Piercing>();
        for (var index = 0; index < AccessorySlots.Length; index++)
        {
            var model = ModelIn(human, FirstAccessoryModel + index);
            if (model == null || model->ModelResourceHandle == null)
                continue;
            var file = FileOf((ResourceHandle*)model->ModelResourceHandle);
            if (!Path.IsPathFullyQualified(file) || !PiercingName().IsMatch(file) && !MaterialsOf(model).Any(material => PiercingName().IsMatch(material.File)))
                continue;
            var worn = AccessorySlots[index] switch
            {
                ApiEquipSlot.Ears => human->Ear,
                ApiEquipSlot.Neck => human->Neck,
                ApiEquipSlot.Wrists => human->Wrist,
                ApiEquipSlot.RFinger => human->RFinger,
                _ => human->LFinger,
            };
            piercings.Add(new Piercing(FirstAccessoryModel + index, new GearVariant.Key(worn.Id, worn.Variant, AccessorySlots[index]), file));
        }
        var clothes = new List<Garment>();
        if (piercings.Count > 0)
            foreach (var slot in (ReadOnlySpan<int>)[ChestModel, LegsModel])
                if (ModelIn(human, slot) is var model && model != null && model->ModelResourceHandle != null)
                    clothes.Add(new Garment(FileOf((ResourceHandle*)model->ModelResourceHandle), model->EnabledAttributeIndexMask, MaterialsOf(model)));
        return ([.. clothes], [.. piercings]);
    }

    private static unsafe (string File, string[] Textures)[] MaterialsOf(Model* model)
    {
        var materials = new (string File, string[] Textures)[model->Materials == null ? 0 : model->MaterialCount];
        for (var index = 0; index < materials.Length; index++)
        {
            var handle = model->Materials[index] == null ? null : model->Materials[index]->MaterialResourceHandle;
            materials[index] = (string.Empty, []);
            if (handle == null)
                continue;
            var textures = new string[handle->TextureCount];
            for (var texture = 0; texture < textures.Length; texture++)
                textures[texture] = FileOf((ResourceHandle*)handle->Textures[texture].TextureResourceHandle);
            materials[index] = (FileOf((ResourceHandle*)handle), textures);
        }
        return materials;
    }

    // Turns the changed variant attributes of the piercing's drawn model on or off as its entry says.
    private static unsafe void SetDrawn(IGameObject character, Piercing piercing, string[] attributes, int changed, int enabled)
    {
        var model = ModelIn(HumanOf(character), piercing.Model);
        if (model == null || model->ModelResourceHandle == null || FileOf((ResourceHandle*)model->ModelResourceHandle) != piercing.File)
            return;
        for (var index = 0; index < Math.Min(attributes.Length, 32); index++)
        {
            if (GearVariant.Bit(attributes[index]) is not { } bit || (changed >> bit & 1) == 0)
                continue;
            if ((enabled >> bit & 1) != 0)
                model->EnabledAttributeIndexMask |= 1u << index;
            else
                model->EnabledAttributeIndexMask &= ~(1u << index);
        }
    }

    private static unsafe Human* HumanOf(IGameObject character)
    {
        var native = character.IsValid() ? (GameObject*)character.Address : null;
        if (native == null || native->DrawObject == null || !native->IsReadyToDraw() || !native->IsCharacter())
            return null;
        var model = (CharacterBase*)native->DrawObject;
        return model->GetModelType() == CharacterBase.ModelType.Human ? (Human*)model : null;
    }

    private static unsafe Model* ModelIn(Human* human, int slot)
        => human == null || human->Models == null || slot >= human->SlotCount ? null : human->Models[slot];

    // The file a loaded resource came from: a game path, or a file on disk after Penumbra's prefix ("|...|").
    private static unsafe string FileOf(ResourceHandle* handle)
        => handle == null ? string.Empty : handle->FileName.ToString() is var name && name.StartsWith('|') ? name[(name.LastIndexOf('|') + 1)..] : name;

    // The rest runs on a background thread.
    private (Piercing Piercing, string[] Attributes, int Covered)[] Find(Garment[] garments, Piercing[] piercings)
    {
        var clothes = new List<PieceCover.Cloth>();
        foreach (var garment in garments)
        {
            if (Read(garment.File) is not { } data || ModelFile.Parse(data) is not { } model)
                continue;
            var opacities = new Dictionary<int, PieceCover.Opacity?>();
            foreach (var piece in model.Pieces.Where(piece => piece.Material < garment.Materials.Length && piece.DrawsWith(garment.Enabled)))
            {
                if (!opacities.TryGetValue(piece.Material, out var opacity))
                    opacities[piece.Material] = opacity = OpacityOf(garment.Materials[piece.Material]);
                if (opacity is not null)
                    clothes.Add(new PieceCover.Cloth(piece, opacity));
            }
        }
        return [.. piercings.Select(piercing => Read(piercing.File) is { } data && ModelFile.Parse(data) is { } model
            ? (piercing, model.Attributes, PieceCover.CoveredAttributes(clothes, model)) : (piercing, [], 0))];
    }

    // A cloth material's opacity: the blue of its normal map, as the game's two gear shaders read it. Null for skin, glass,
    // tights and other shaders, which show what is under them, and for a material that cannot be read.
    private PieceCover.Opacity? OpacityOf((string File, string[] Textures) material)
    {
        if (Read(material.File) is not { } data || DawntrailHair.Parse(data) is not { Shader: "character.shpk" or "characterlegacy.shpk" } parsed
            || DawntrailHair.NormalIndex(parsed) is not { } normal || normal >= material.Textures.Length)
            return null;
        try
        {
            var file = material.Textures[normal];
            var texture = Path.IsPathFullyQualified(file) ? dataManager.GameData.GetFileFromDisk<TexFile>(file) : dataManager.GetFile<TexFile>(file);
            if (texture is null)
                return null;
            var mip = 0;
            while (mip + 1 < texture.Header.MipCount && texture.TextureBuffer.WidthOfMipmap(mip) > MostTextureWidth)
                mip++;
            var pixels = texture.TextureBuffer.Filter(mip, 0, TexFile.TextureFormat.B8G8R8A8);
            var blue = new byte[pixels.Width * pixels.Height];
            for (var index = 0; index < blue.Length; index++)
                blue[index] = pixels.RawData[4 * index];
            return blue.Length == 0 ? null : new PieceCover.Opacity(blue, pixels.Width, pixels.Height);
        }
        // A mod's file can hold anything; the decoder throws whatever its reads do. What it cannot read covers nothing.
        catch (Exception exception)
        {
            log.Debug("Sorcha could not read a cloth texture ({ErrorType}).", exception.GetType().Name);
            return null;
        }
    }

    private byte[]? Read(string file)
    {
        try
        {
            if (!Path.IsPathFullyQualified(file))
                return file.Length == 0 ? null : dataManager.GetFile(file)?.Data;
            return new FileInfo(file) is { Exists: true, Length: <= MostFileBytes } ? File.ReadAllBytes(file) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

#if DEBUG
    public static void SelfCheck()
    {
        if (!PiercingName().IsMatch(@"E:\mods\Pierce Me Pretty\a0012\model\c0201a0012_rir.mdl") || !PiercingName().IsMatch(@"C:\m\Set\Nipples\ring.mdl")
            || PiercingName().IsMatch(@"E:\mods\Full Harness\Large\a0141\model\c0201a0141_wrs.mdl"))
            throw new InvalidOperationException("A piercing must be known by the mod's own names.");
    }
#endif
}
