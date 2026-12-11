using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Glamourer.Api.Enums;
using Glamourer.Api.IpcSubscribers;
using Lumina.Excel.Sheets;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Sorcha;

internal enum NativeControlKind
{
    Choices,
    Colors,
    Slider,
}

internal sealed record NativeChoice(string Name, int Value, uint IconId = 0, uint? Color = null);

internal sealed record NativeControl(
    string Name,
    string Field,
    ModCategory Categories,
    NativeControlKind Kind,
    int Maximum,
    IReadOnlyList<NativeChoice> Choices);

internal sealed record NativeItem(
    ulong Id,
    string Name,
    uint IconId,
    ModCategory Categories,
    ApiEquipSlot Slot,
    string? ModelFolder,
    // How many dye channels the game lets the item take (0, 1 or 2).
    byte DyeCount = 0,
    // The model's variant (ModelMain's third byte), which picks its material set (GlamourerPreview.MaterialSet).
    byte Variant = 0);

internal sealed partial class GlamourerPreview
{
    private sealed record MenuData(byte Type, byte Count, uint[] Parameters, string Label);

    private sealed record CustomizeField(string Name, int ByteIndex, byte Mask = byte.MaxValue);

    private const uint Key = 0;
    // The creator's height slider stops at 100, but the game keeps scaling past it and Glamourer takes the value as is
    // (bust size went to 150 that way before BustBoost), so height goes to 200 with no mod (owner's request, 2026-12-10).
    private const int MaxHeight = 200;
    private static readonly ApplyFlag CustomizeFlags = ApplyFlag.Once | ApplyFlag.Customization;
    private static readonly ApplyFlag RestoreFlags = ApplyFlag.Once | ApplyFlag.Customization | ApplyFlag.Equipment;
    private static readonly CustomizeField[] CustomizeFields =
    [
        new("Race", 0), new("Gender", 1), new("BodyType", 2), new("Height", 3), new("Clan", 4),
        new("Face", 5), new("Hairstyle", 6), new("Highlights", 7, 128), new("SkinColor", 8),
        new("EyeColorRight", 9), new("HairColor", 10), new("HighlightsColor", 11),
        new("FacialFeature1", 12, 1), new("FacialFeature2", 12, 2), new("FacialFeature3", 12, 4),
        new("FacialFeature4", 12, 8), new("FacialFeature5", 12, 16), new("FacialFeature6", 12, 32),
        new("FacialFeature7", 12, 64), new("LegacyTattoo", 12, 128), new("TattooColor", 13),
        new("Eyebrows", 14), new("EyeColorLeft", 15), new("EyeShape", 16, 127), new("SmallIris", 16, 128),
        new("Nose", 17), new("Jaw", 18), new("Mouth", 19, 127), new("Lipstick", 19, 128),
        new("LipColor", 20), new("MuscleMass", 21), new("TailShape", 22), new("BustSize", 23),
        new("FacePaint", 24, 127), new("FacePaintReversed", 24, 128), new("FacePaintColor", 25),
    ];

    private readonly IDataManager dataManager;
    private readonly IPluginLog log;
    private readonly ApiVersion apiVersion;
    private readonly GetState getState;
    private readonly ApplyState applyState;
    // The presentation test's color probe only (GlamourerPreview.ColorProbe.cs).
    private readonly RevertState revertState;
    private readonly SetItem setItem;
    private JObject? originalState;
    private JObject? workingState;
    private int? activeObjectIndex;
    private IReadOnlyList<NativeControl> controls = [];
    private Task<IReadOnlyList<NativeItem>>? items;
    // The last item query (a category, or a slot with no category) and its answer.
    private (ModCategory Category, ApiEquipSlot Slot, string Search, NativeItem[] Items) filteredItems = (ModCategory.None, ApiEquipSlot.Unknown, string.Empty, []);
    private readonly byte[] palette;

    public GlamourerPreview(IDalamudPluginInterface pluginInterface, IDataManager dataManager, IPluginLog log)
    {
        this.dataManager = dataManager;
        this.log = log;
        try { palette = dataManager.GetFile("chara/xls/charamake/human.cmp")?.Data ?? []; }
        catch { palette = []; }
        apiVersion = new ApiVersion(pluginInterface);
        getState = new GetState(pluginInterface);
        applyState = new ApplyState(pluginInterface);
        revertState = new RevertState(pluginInterface);
        setItem = new SetItem(pluginInterface);
        setBonusItem = new SetBonusItem(pluginInterface);
        setMetaState = new SetMetaState(pluginInterface);
    }

    // The actor carries a change of Sorcha's, so Cancel has something to restore. That includes only showing the body
    // without its outfit (GlamourerPreview.Bare.cs), which is not a change to the look: HasLookChanges says that.
    public bool IsActive { get; private set; }

    // A preview changed the look itself (a control, an item, a saved state), so there is something to keep.
    public bool HasLookChanges { get; private set; }

    public bool IsReady => workingState is not null && activeObjectIndex.HasValue;

    public string Status { get; private set; } = "Connect a preview actor to load Glamourer options.";

    public IReadOnlyList<NativeControl> ControlsFor(ModCategory category)
        => controls.Where(control => (control.Categories & category) != 0).ToArray();

    // The control of one Customize field, or null when the actor's race and gender have none. Called every frame by a
    // mod's details (SorchaWindow.DrawModGameChoice), so it allocates nothing.
    public NativeControl? Control(string field)
    {
        for (var index = 0; index < controls.Count; index++)
            if (controls[index].Field == field)
                return controls[index];
        return null;
    }

    public IReadOnlyList<NativeItem> ItemsFor(ModCategory category, string search)
        => HasItems(category) ? FilterItems(category, ApiEquipSlot.Unknown, search) : [];

    // One slot's items, for its row on Character > Outfit (SorchaWindow.GameItems.cs).
    public IReadOnlyList<NativeItem> ItemsFor(ApiEquipSlot slot, string search)
        => FilterItems(ModCategory.None, slot, search);

    // Called every frame while an item grid is drawn; filters only when the query changes. A query names either a
    // category (slot Unknown) or a slot (category None); a slot's list starts with its Nothing item when it has one.
    private NativeItem[] FilterItems(ModCategory category, ApiEquipSlot slot, string search)
    {
        if (filteredItems.Category != category || filteredItems.Slot != slot || filteredItems.Search != search)
            filteredItems = (category, slot, search, (NothingFor(slot) is { } nothing ? new[] { nothing } : [])
                .Concat(Items.Where(item => slot == ApiEquipSlot.Unknown ? (item.Categories & category) != 0 : item.Slot == slot))
                .Where(item => string.IsNullOrWhiteSpace(search) || item.Name.Contains(search, StringComparison.OrdinalIgnoreCase))
                .ToArray());
        return filteredItems.Items;
    }

    public int GetValue(NativeControl control)
    {
        var value = workingState?["Customize"]?[control.Field]?["Value"];
        if (value?.Type != JTokenType.Boolean)
            return value?.Value<int>() ?? 0;

        return value.Value<bool>()
            ? control.Choices.FirstOrDefault(choice => choice.Value != 0)?.Value ?? 1
            : 0;
    }

    public int? ActorValue(string field)
    {
        if (activeObjectIndex is not { } objectIndex)
            return null;

        try
        {
            var (result, state) = getState.Invoke(objectIndex, Key);
            if (result != GlamourerApiEc.Success || state?["Customize"]?[field]?["Value"] is not { } value)
                return null;

            return value.Type == JTokenType.Boolean ? value.Value<bool>() ? 1 : 0 : value.Value<int>();
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not verify Glamourer field {Field} ({ErrorType}).", field, exception.GetType().Name);
            return null;
        }
    }

    // The race, clan and gender the studio actor shows, from the state Sorcha tracks (no Glamourer call, so it is cheap
    // enough to read every frame); null before an actor is connected.
    public (int Race, int Clan, int Gender)? Identity
        => workingState?["Customize"] is JObject
            ? (Value(workingState, "Race"), Value(workingState, "Clan"), Value(workingState, "Gender"))
            : null;

    public bool IsSelected(NativeItem item)
        => HasEquipment(workingState, item);

    public IReadOnlyList<NativeItem> EquipmentFor(ModChoice mod)
        => Items.Where(item => mod.EquipmentItemIds.Contains((uint)item.Id)).ToArray();

    // Waits only if the catalog is needed before its background load (started by Refresh) finishes.
    private IReadOnlyList<NativeItem> Items => (items ??= Task.Run(LoadItems)).GetAwaiter().GetResult();

    private static bool HasEquipment(JObject? state, NativeItem item)
        => state?["Equipment"]?[item.Slot.ToString()]?["ItemId"]?.Value<ulong>() == item.Id;

    private bool CheckApi()
    {
        if (apiVersion.Valid && apiVersion.Invoke().Major == 1 && getState.Valid && applyState.Valid && setItem.Valid)
            return true;
        Status = "Sorcha requires Glamourer API version 1. Update Glamourer and refresh.";
        return false;
    }

    public bool TryCaptureState(out string state)
    {
        state = string.Empty;
        if (activeObjectIndex is not { } objectIndex)
        {
            Status = "Connect the Brio GPose actor before saving an appearance.";
            return false;
        }

        try
        {
            if (!CheckApi())
                return false;
            var (result, current) = getState.Invoke(objectIndex, Key);
            if (result != GlamourerApiEc.Success || current is null)
            {
                Status = $"Glamourer could not capture the actor: {result}.";
                return false;
            }

            state = WithLookGear(current).ToString(Formatting.None);
            return true;
        }
        catch (Exception exception)
        {
            Status = "Glamourer could not capture the current appearance.";
            log.Warning("Sorcha could not capture the Glamourer recipe state ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

    // lookChanges: whether the state differs from the look the studio started from (false for a state that only hid
    // the outfit, GlamourerPreview.Bare.cs), so Keep this look stays off after a rollback or undo to such a state.
    public bool ApplySavedState(string state, bool lookChanges = true)
    {
        if (activeObjectIndex is not { } objectIndex)
        {
            Status = "Connect the Brio GPose actor before activating a recipe.";
            return false;
        }

        try
        {
            if (!CheckApi())
                return false;
            var candidate = JObject.Parse(state);
            if (originalState is null)
                throw new InvalidOperationException("No original appearance is available for restoration.");
            MarkApplied(candidate);
            IsActive = true;
            HasLookChanges = lookChanges;
            var result = applyState.Invoke(candidate, objectIndex, Key, RestoreFlags);
            if (result is not (GlamourerApiEc.Success or GlamourerApiEc.NothingDone))
            {
                Status = $"Glamourer rejected the saved appearance: {result}.";
                return false;
            }

            // The whole state went on, gear included, so no slot shows invisible gear any more.
            ClearBare();
            workingState = candidate;
            controls = BuildControls();
            Status = "Saved native appearance active.";
            return true;
        }
        catch (Exception exception)
        {
            Status = "Glamourer could not activate the saved appearance.";
            log.Warning("Sorcha could not apply the Glamourer recipe state ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

    public bool PreviewHairstyle(int value)
    {
        var control = controls.FirstOrDefault(candidate => candidate.Field == "Hairstyle");
        if (control is null || !AllowsValue(control, value))
        {
            Status = $"Hairstyle {value} is not available for this race and gender.";
            return false;
        }

        return Preview(control, value);
    }

    public bool PreviewEarShape(int value)
    {
        var control = controls.FirstOrDefault(candidate => candidate.Field == "TailShape" && (candidate.Categories & ModCategory.Ears) != 0);
        if (control is null || !AllowsValue(control, value))
        {
            Status = $"Ear shape {value} is not available for this race and gender.";
            return false;
        }

        return GetValue(control) == value || Preview(control, value);
    }

    public static bool HasItems(ModCategory category)
        => (category & (ModCategory.Clothing | ModCategory.Headwear | ModCategory.Chest | ModCategory.Hands | ModCategory.Legs | ModCategory.Feet | ModCategory.Accessories | ModCategory.Other)) != 0;

    public bool Refresh(IGameObject? target)
    {
        if (IsActive && !Cancel())
            return false;

        if (target is null)
        {
            ClearActor();
            Status = "Connect the Brio GPose actor before loading native options.";
            return false;
        }

        try
        {
            if (!CheckApi())
                return false;
            var objectIndex = (int)target.ObjectIndex;
            var (result, state) = getState.Invoke(objectIndex, Key);
            if (result != GlamourerApiEc.Success || state is null)
            {
                ClearActor();
                Status = $"Glamourer could not read the actor: {result}.";
                return false;
            }

            originalState = (JObject)state.DeepClone();
            workingState = (JObject)state.DeepClone();
            activeObjectIndex = objectIndex;
            ClearBare();
            controls = BuildControls();
            // Build the equipment catalog off the game thread while the studio fades in.
            items ??= Task.Run(LoadItems);
            bareItems ??= Task.Run(LoadBareItems);
            gearNames ??= Task.Run(LoadGearNames);
            dyes ??= Task.Run(LoadDyes);
            Status = $"Connected to Glamourer. {controls.Count} native controls are available for this actor.";
            return true;
        }
        catch (Exception exception)
        {
            ClearActor();
            Status = "Glamourer is unavailable. Confirm that it is installed and enabled.";
            log.Warning("Sorcha could not read the Glamourer state ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

    public bool Preview(NativeControl control, int value)
    {
        if (workingState is null || activeObjectIndex is not { } objectIndex)
        {
            Status = "Connect the Brio GPose actor before changing native options.";
            return false;
        }

        var currentControl = controls.FirstOrDefault(candidate => candidate.Field == control.Field);
        if (currentControl is null || !AllowsValue(currentControl, value))
        {
            Status = $"{control.Name} is not a valid option for this actor.";
            return false;
        }

        control = currentControl;

        try
        {
            if (!CheckApi())
                return false;
            var candidate = (JObject)workingState.DeepClone();
            if (control.Field is "Race" or "Gender" or "Clan")
            {
                if (!(control.Field == "Clan" ? ApplyClan(candidate, value) : ApplyIdentityPreset(candidate, control.Field, value)))
                {
                    Status = $"FFXIV did not expose a valid {control.Name.ToLowerInvariant()} preset.";
                    return false;
                }
            }
            else
            {
                if (candidate["Customize"]?[control.Field] is not JObject field || field["Value"] is not { } oldValue)
                {
                    Status = $"Glamourer did not expose {control.Name} for this actor.";
                    return false;
                }

                field["Value"] = oldValue.Type == JTokenType.Boolean ? value != 0 : value;
                field["Apply"] = true;
            }
            // The colors this edit decides take the game's values; the advanced customizations read back with the state
            // would otherwise be sent too and keep drawing the old ones (NativeColors).
            NativeColors.Follow(candidate, workingState, palette);

            IsActive = true;
            HasLookChanges = true;
            var result = applyState.Invoke(candidate, objectIndex, Key, CustomizeFlags);
            if (result is not (GlamourerApiEc.Success or GlamourerApiEc.NothingDone))
            {
                var restored = Cancel();
                Status = restored
                    ? $"Glamourer rejected {control.Name}: {result}."
                    : $"Glamourer rejected {control.Name}: {result}. Restoration is not confirmed; retry Cancel.";
                return false;
            }

            var (readResult, appliedState) = getState.Invoke(objectIndex, Key);
            if (readResult != GlamourerApiEc.Success || appliedState is null)
                throw new InvalidOperationException($"Glamourer could not read back the actor: {readResult}.");

            // Track what the actor actually shows, even when Glamourer adjusted the requested value; only the
            // customization was applied, so the look keeps its gear where the actor shows invisible pieces.
            workingState = WithLookGear(appliedState);
            if (control.Field is "Race" or "Gender" or "Clan" or "Face" or "Highlights" or "Lipstick" or "FacePaint" ||
                control.Field.StartsWith("FacialFeature", StringComparison.Ordinal))
                controls = BuildControls();
            if (!JToken.DeepEquals(appliedState["Customize"]?[control.Field]?["Value"], candidate["Customize"]?[control.Field]?["Value"]))
            {
                Status = $"Glamourer did not confirm the requested {control.Name.ToLowerInvariant()}.";
                return false;
            }
            Status = $"Native preview active: {control.Name}.";
            return true;
        }
        catch (Exception exception)
        {
            var restored = Cancel();
            Status = restored
                ? $"Glamourer could not preview {control.Name}; the original appearance was restored."
                : $"Glamourer could not preview {control.Name}; restoration is not confirmed. Retry Cancel.";
            log.Warning("Sorcha could not preview Glamourer field {Field} ({ErrorType}).", control.Field, exception.GetType().Name);
            return false;
        }
    }

    // Puts the item on with the dyes its slot already has, so switching items (an Outfit slot row, a mod's gear) keeps the
    // player's colors. A dye an item cannot take does not show on it.
    public bool Preview(NativeItem item) => Wear(item, DyesOn(item.Slot));

    private bool Wear(NativeItem item, (byte First, byte Second) dyes)
    {
        if (activeObjectIndex is not { } objectIndex)
        {
            Status = "Connect the Brio GPose actor before changing equipment.";
            return false;
        }

        try
        {
            if (!CheckApi())
                return false;
            IsActive = true;
            HasLookChanges = true;
            var result = setItem.Invoke(objectIndex, item.Slot, item.Id, new List<byte> { dyes.First, dyes.Second }, Key, ApplyFlag.Once);
            if (result is not (GlamourerApiEc.Success or GlamourerApiEc.NothingDone))
            {
                var restored = Cancel();
                Status = restored
                    ? $"Glamourer rejected {item.Name}: {result}."
                    : $"Glamourer rejected {item.Name}: {result}. Restoration is not confirmed; retry Cancel.";
                return false;
            }

            var (readResult, current) = getState.Invoke(objectIndex, Key);
            if (readResult != GlamourerApiEc.Success || !HasEquipment(current, item))
                throw new InvalidOperationException("Glamourer did not confirm the requested equipment.");
            // The chosen item shows in its slot even where the outfit was hidden; the other hidden slots keep the look's gear.
            Uncover(item.Slot);
            workingState = WithLookGear(current!);
            Status = $"Native preview active: {item.Name}.";
            return true;
        }
        catch (Exception exception)
        {
            var restored = Cancel();
            Status = restored
                ? $"Glamourer could not preview {item.Name}; the original appearance was restored."
                : $"Glamourer could not preview {item.Name}; restoration is not confirmed. Retry Cancel.";
            log.Warning("Sorcha could not preview a Glamourer item ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

    public bool Cancel()
    {
        if (!IsActive)
            return true;

        if (originalState is null || activeObjectIndex is not { } objectIndex)
        {
            Status = "The original Glamourer state is unavailable; the preview remains active.";
            return false;
        }

        try
        {
            var restore = (JObject)originalState.DeepClone();
            if (!CheckApi())
                return false;
            MarkApplied(restore);
            var result = applyState.Invoke(restore, objectIndex, Key, RestoreFlags);
            if (result is not (GlamourerApiEc.Success or GlamourerApiEc.NothingDone or GlamourerApiEc.ActorNotFound))
            {
                Status = $"Glamourer could not restore the actor: {result}.";
                return false;
            }

            if (result == GlamourerApiEc.ActorNotFound)
            {
                ClearActor();
                Status = "The preview actor is gone; its temporary native appearance no longer exists.";
                return true;
            }

            workingState = (JObject)originalState.DeepClone();
            IsActive = false;
            HasLookChanges = false;
            ClearBare();
            controls = BuildControls();
            Status = "Native appearance restored.";
            return true;
        }
        catch (Exception exception)
        {
            if (!IsActive)
            {
                controls = [];
                Status = "Native appearance restored, but its controls could not be rebuilt.";
                log.Warning("Sorcha restored Glamourer but could not rebuild its controls ({ErrorType}).", exception.GetType().Name);
                return true;
            }

            Status = "Glamourer could not restore the actor; the preview remains active.";
            log.Warning("Sorcha could not restore the Glamourer state ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

    private IReadOnlyList<NativeControl> BuildControls() => BuildControls(workingState);

    // The controls for a state's race, clan and gender, with the choices the game offers them.
    private IReadOnlyList<NativeControl> BuildControls(JObject? state)
    {
        if (state?["Customize"] is not JObject customize)
            return [];

        var race = Value(state, "Race");
        var clan = Value(state, "Clan");
        var gender = Value(state, "Gender");
        var menus = BuildMenus(race, clan, gender, Value(state, "Face"), out var featureIcons);
        var result = new List<NativeControl>();
        var makeRows = dataManager.GetExcelSheet<CharaMakeType>()
            .Where(row => row.Race.RowId > 0 && row.Tribe.RowId > 0 && row.Gender is 0 or 1)
            .ToArray();
        var raceSheet = dataManager.GetExcelSheet<Race>();
        var raceChoices = makeRows
            .Select(row => row.Race.RowId)
            .Distinct()
            .Order()
            .Select(rowId => new NativeChoice(RaceName(rowId), (int)rowId))
            .ToArray();
        var genderChoices = makeRows
            .Where(row => row.Race.RowId == race)
            .Select(row => (int)row.Gender)
            .Distinct()
            .Order()
            .Select(value => new NativeChoice(value == 1 ? "Female" : "Male", value))
            .ToArray();
        var tribeSheet = dataManager.GetExcelSheet<Tribe>();
        var clanChoices = makeRows
            .Where(row => row.Race.RowId == race && row.Gender == gender)
            .Select(row => row.Tribe.RowId)
            .Distinct()
            .Order()
            .Select(rowId => new NativeChoice(TribeName(rowId), (int)rowId))
            .ToArray();
        var isHrothgar = race == 7;
        var hasEarOptions = race is 2 or 3 or 8;

        // Listed in the character creator's order. A control's categories pick its Character page (AppearanceNavigation):
        // Body and Skin go on Body; the face preset and its features, Chin, Nose and Ears on Face; Eyebrows and Eyes on
        // Eyes; Lips on Mouth; Hair on Hair; face paint, a HeadDetails control, on Paint.
        AddChoices("Race", "Race", ModCategory.Body, raceChoices);
        AddChoices("Clan", "Clan", ModCategory.Body, clanChoices);
        AddChoices("Gender", "Gender", ModCategory.Body, genderChoices);
        AddMenu("Height", "Height", ModCategory.Body);
        AddMenu("Bust size", "BustSize", ModCategory.Body);
        AddMenu("Skin color", "SkinColor", ModCategory.Skin);
        if (isHrothgar)
            AddMenu("Fur pattern", "LipColor", ModCategory.Skin, useGameLabel: true);

        AddMenu("Face", "Face", ModCategory.Face);
        for (var index = 0; index < 7; index++)
            if (featureIcons.ElementAtOrDefault(index) is var icon && icon != 0)
                AddToggle($"Facial feature {index + 1}", $"FacialFeature{index + 1}", ModCategory.Face, 1 << index, icon);
        // Legacy tattoo and Wetness have no toggle: rarely used rows would crowd the panel. A look
        // that already has the legacy tattoo keeps it and its Tattoo color row; Glamourer can still change both.
        if (Value(state, "LegacyTattoo") != 0 || Enumerable.Range(1, 7).Any(index => Value(state, $"FacialFeature{index}") != 0))
            AddMenu("Tattoo color", "TattooColor", ModCategory.Face);
        AddMenu("Hairstyle", "Hairstyle", ModCategory.Hair);
        AddMenu("Hair color", "HairColor", ModCategory.Hair);
        AddToggle("Highlights", "Highlights", ModCategory.Hair, 128);
        if (Value(state, "Highlights") != 0)
            AddMenu("Highlight color", "HighlightsColor", ModCategory.Hair);
        AddMenu("Eyebrows", "Eyebrows", ModCategory.Eyebrows);
        AddMenu("Eye shape", "EyeShape", ModCategory.Eyes);
        AddMenu("Right eye color", "EyeColorRight", ModCategory.Eyes);
        AddMenu("Left eye color", "EyeColorLeft", ModCategory.Eyes);
        AddToggle("Small irises", "SmallIris", ModCategory.Eyes, 128);
        AddMenu("Nose", "Nose", ModCategory.Nose);
        AddMenu("Jaw", "Jaw", ModCategory.Chin);
        AddMenu("Mouth", "Mouth", ModCategory.Lips);
        if (!isHrothgar)
        {
            AddToggle("Lipstick", "Lipstick", ModCategory.Lips, 128);
            if (Value(state, "Lipstick") != 0)
                AddMenu("Lip color", "LipColor", ModCategory.Lips);
        }
        // Ears for Elezen, Lalafell and Viera (on Head), the body's muscles and tail for the others (on Body).
        AddMenu("Muscle mass", "MuscleMass", hasEarOptions ? ModCategory.Ears : ModCategory.Body, useGameLabel: true);
        AddMenu("Tail shape", "TailShape", hasEarOptions ? ModCategory.Ears : ModCategory.Body, useGameLabel: true);
        AddMenu("Face paint", "FacePaint", ModCategory.HeadDetails);
        if (Value(state, "FacePaint") != 0)
        {
            AddToggle("Reverse face paint", "FacePaintReversed", ModCategory.HeadDetails, 128);
            AddMenu("Face paint color", "FacePaintColor", ModCategory.HeadDetails);
        }
        return result;

        string RaceName(uint rowId)
        {
            var row = raceSheet.GetRowOrDefault(rowId);
            var name = (gender == 1 ? row?.Feminine : row?.Masculine)?.ToString();
            return string.IsNullOrWhiteSpace(name) ? $"Race {rowId}" : name;
        }

        string TribeName(uint rowId)
        {
            var row = tribeSheet.GetRowOrDefault(rowId);
            var name = (gender == 1 ? row?.Feminine : row?.Masculine)?.ToString();
            return string.IsNullOrWhiteSpace(name) ? $"Clan {rowId}" : name;
        }

        void AddChoices(string name, string field, ModCategory categories, IReadOnlyList<NativeChoice> choices)
        {
            if (customize[field] is not null && choices.Count > 0)
                result.Add(new NativeControl(name, field, categories, NativeControlKind.Choices, 0, choices));
        }

        void AddToggle(string name, string field, ModCategory categories, int enabledValue, uint icon = 0)
            => AddChoices(name, field, categories, [new("Off", 0), new("On", enabledValue, icon)]);

        void AddMenu(string name, string field, ModCategory categories, bool useGameLabel = false)
        {
            var rawIndex = field switch
            {
                "EyeColorLeft" => 9,
                "HighlightsColor" => 10,
                _ => CustomizeFields.FirstOrDefault(candidate => candidate.Name == field)?.ByteIndex ?? -1,
            };
            if (customize[field] is null || !menus.TryGetValue(rawIndex, out var menu))
                return;

            if (menu.Count == 0)
                return;
            if (useGameLabel && !string.IsNullOrWhiteSpace(menu.Label))
                name = menu.Label;

            if (menu.Type == 5)
            {
                // Bust size past the creator's range is Sorcha's bust size mod, not Glamourer (BustBoost).
                result.Add(new NativeControl(name, field, categories, NativeControlKind.Slider, field == "Height" ? MaxHeight : menu.Count, []));
                return;
            }

            if (menu.Type is 2 or 3)
            {
                var choices = NativePalette.Choices(palette, name, field, clan, gender);
                result.Add(new NativeControl(name, field, categories, NativeControlKind.Colors, Math.Max(0, menu.Count - 1), choices));
                return;
            }

            var menuChoices = menu.Type == 0
                ? NumberedChoices(name, menu.Count, FirstNumberedValue(rawIndex))
                : MenuChoices(name, menu);
            AddChoices(name, field, categories, field == "FacePaint" ? [new("None", 0), .. menuChoices.Where(choice => choice.Value != 0)] : menuChoices);
        }
    }

    private bool ApplyIdentityPreset(JObject candidate, string field, int value)
    {
        if (candidate["Customize"] is not JObject customize)
            return false;

        var currentRace = Read("Race");
        var currentClan = Read("Clan");
        var currentGender = Read("Gender");
        var targetRace = field == "Race" ? value : currentRace;
        var targetGender = field == "Gender" ? value : currentGender;
        if (dataManager.GetExcelSheet<CharaMakeType>()
                .Where(row => row.Race.RowId == targetRace && row.Gender == targetGender)
                .OrderBy(row => row.Tribe.RowId == currentClan ? 0 : 1)
                .ThenBy(row => row.Tribe.RowId)
                .Cast<CharaMakeType?>()
                .FirstOrDefault() is not { } make)
            return false;

        foreach (var customizeField in CustomizeFields)
            Set(customizeField.Name, 0);

        foreach (var (byteIndex, defaultValue) in CreatorDefaults(make, HairRow((int)make.Race.RowId, (int)make.Tribe.RowId, make.Gender)))
            SetDefault(byteIndex, defaultValue);

        Set("Race", (int)make.Race.RowId);
        Set("Gender", make.Gender);
        Set("BodyType", 1);
        Set("Clan", (int)make.Tribe.RowId);
        return true;

        int Read(string name)
            => customize[name]?["Value"]?.Value<int>() ?? 0;

        void SetDefault(int rawIndex, int defaultValue)
        {
            foreach (var customizeField in CustomizeFields.Where(candidate => candidate.ByteIndex == rawIndex))
                Set(customizeField.Name, defaultValue & customizeField.Mask);
        }

        void Set(string name, int newValue) => SetField(customize, name, newValue);
    }

    // Sets one customization field of a state's Customize object, marked for applying; a boolean field takes on/off.
    private static void SetField(JObject customize, string name, int newValue)
    {
        if (customize[name] is not JObject target || target["Value"] is not { } oldValue)
            return;

        target["Value"] = oldValue.Type == JTokenType.Boolean ? newValue != 0 : newValue;
        target["Apply"] = true;
    }

    private Dictionary<int, MenuData> BuildMenus(int race, int clan, int gender, int faceValue, out uint[] featureIcons)
    {
        var menus = new Dictionary<int, MenuData>();
        if (MakeRow(race, clan, gender) is { } make)
        {
            foreach (var entry in make.CharaMakeStruct)
                if (entry.SubMenuNum > 0)
                    menus[(int)entry.Customize] = new MenuData(entry.SubMenuType, entry.SubMenuNum, entry.SubMenuParam.Take(entry.SubMenuNum).ToArray(), entry.Menu.ValueNullable?.Text.ToString() ?? string.Empty);
        }

        var hair = HairRow(race, clan, gender);
        if (hair is { } hairRow)
        {
            foreach (var entry in hairRow.CharaMakeStruct)
                if (entry.SubMenuNum > 0)
                    menus[(int)entry.Customize] = new MenuData(entry.SubMenuType, entry.SubMenuNum, entry.SubMenuParam.Take(entry.SubMenuNum).ToArray(), entry.Menu.ValueNullable?.Text.ToString() ?? string.Empty);

            // The generated HairMakeType collection stops at 100 entries. Read the complete
            // sheet columns for styles/paint, as Glamourer does, including later unlockable styles.
            var raw = dataManager.GetExcelSheet<Lumina.Excel.RawRow>(name: "HairMakeType").GetRow(hairRow.RowId);
            foreach (var (field, countColumn, firstColumn) in new[] { (6, 30, 66), (24, 37, 73) })
            {
                if (!menus.TryGetValue(field, out var menu))
                    continue;
                var parameters = Enumerable.Range(0, raw.ReadUInt8Column(countColumn))
                    .Select(index => raw.ReadUInt32Column(firstColumn + index * 9))
                    .ToArray();
                menus[field] = menu with { Parameters = parameters };
            }
        }

        var face = Math.Max(0, faceValue - 1);
        if (hair is not { FacialFeatureOption.Count: > 0 } featureRow)
        {
            featureIcons = [];
        }
        else
        {
            var features = featureRow.FacialFeatureOption[Math.Min(face, featureRow.FacialFeatureOption.Count - 1)];
            featureIcons = [(uint)features.Option1, (uint)features.Option2, (uint)features.Option3, (uint)features.Option4, (uint)features.Option5, (uint)features.Option6, (uint)features.Option7];
        }

        return menus;
    }

    // Row 0 of CharaMakeType and HairMakeType is Midlander male, so RowId 0 cannot mean "missing": these return null
    // when the game has no row for the race, clan and gender.
    private CharaMakeType? MakeRow(int race, int clan, int gender)
        => dataManager.GetExcelSheet<CharaMakeType>().Cast<CharaMakeType?>()
            .FirstOrDefault(row => row!.Value.Race.RowId == race && row.Value.Tribe.RowId == clan && row.Value.Gender == gender);

    private HairMakeType? HairRow(int race, int clan, int gender)
        => dataManager.GetExcelSheet<HairMakeType>().Cast<HairMakeType?>()
            .FirstOrDefault(row => row!.Value.Race.RowId == race && row.Value.Tribe.RowId == clan && row.Value.Gender == gender);

    private IReadOnlyList<NativeChoice> MenuChoices(string name, MenuData menu)
    {
        var options = dataManager.GetExcelSheet<CharaMakeCustomize>();
        return menu.Parameters.Select((parameter, index) =>
        {
            if (options.GetRowOrDefault(parameter) is { } option)
                return new NativeChoice($"{name} {option.FeatureID}", option.FeatureID, option.Icon);
            return new NativeChoice($"{name} {index + 1}", index + 1, parameter);
        }).Where(choice => choice.IconId is > 0 and < uint.MaxValue).DistinctBy(choice => choice.Value).ToArray();
    }

    private static NativeChoice[] NumberedChoices(string name, int count, int firstValue)
        => Enumerable.Range(0, count).Select(index => new NativeChoice($"{name} {index + 1}", index + firstValue)).ToArray();

    // Runs on a background thread: it must not touch Status or other state read by the render thread.
    private IReadOnlyList<NativeItem> LoadItems()
    {
        try
        {
            return dataManager.GetExcelSheet<Item>()
                .Where(item => item.RowId > 0 && item.Icon > 0 && item.ModelMain != 0 && item.EquipSlotCategory.RowId > 0)
                .SelectMany(item => Slots(item.EquipSlotCategory.Value).Select(slot => new NativeItem(
                    item.RowId,
                    item.Name.ToString(),
                    item.Icon,
                    CategoryFor(slot),
                    slot,
                    ReshapedModels.Folder(slot, item.ModelMain),
                    item.DyeCount,
                    (byte)(item.ModelMain >> 16))))
                .Where(item => !string.IsNullOrWhiteSpace(item.Name) && item.Categories != ModCategory.None)
                .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not build the native equipment catalog ({ErrorType}).", exception.GetType().Name);
            return [];
        }
    }

    private static IEnumerable<ApiEquipSlot> Slots(EquipSlotCategory slots)
    {
        if (slots.MainHand > 0) yield return ApiEquipSlot.MainHand;
        if (slots.OffHand > 0) yield return ApiEquipSlot.OffHand;
        if (slots.Head > 0) yield return ApiEquipSlot.Head;
        if (slots.Body > 0) yield return ApiEquipSlot.Body;
        if (slots.Gloves > 0) yield return ApiEquipSlot.Hands;
        if (slots.Legs > 0) yield return ApiEquipSlot.Legs;
        if (slots.Feet > 0) yield return ApiEquipSlot.Feet;
        if (slots.Ears > 0) yield return ApiEquipSlot.Ears;
        if (slots.Neck > 0) yield return ApiEquipSlot.Neck;
        if (slots.Wrists > 0) yield return ApiEquipSlot.Wrists;
        if (slots.FingerR > 0) yield return ApiEquipSlot.RFinger;
        if (slots.FingerL > 0) yield return ApiEquipSlot.LFinger;
    }

    private static ModCategory CategoryFor(ApiEquipSlot slot)
        => slot switch
        {
            ApiEquipSlot.MainHand or ApiEquipSlot.OffHand => ModCategory.Other,
            ApiEquipSlot.Head => ModCategory.Clothing | ModCategory.Headwear,
            ApiEquipSlot.Body => ModCategory.Clothing | ModCategory.Chest,
            ApiEquipSlot.Hands => ModCategory.Clothing | ModCategory.Hands,
            ApiEquipSlot.Legs => ModCategory.Clothing | ModCategory.Legs,
            ApiEquipSlot.Feet => ModCategory.Clothing | ModCategory.Feet,
            ApiEquipSlot.Ears or ApiEquipSlot.Neck or ApiEquipSlot.Wrists or ApiEquipSlot.RFinger or ApiEquipSlot.LFinger
                => ModCategory.Clothing | ModCategory.Accessories,
            _ => ModCategory.None,
        };

    private static int Value(JObject? state, string field)
    {
        var token = state?["Customize"]?[field]?["Value"];
        return token?.Type == JTokenType.Boolean ? token.Value<bool>() ? 1 : 0 : token?.Value<int>() ?? 0;
    }

    private static bool AllowsValue(NativeControl control, int value)
        => control.Kind == NativeControlKind.Slider
            ? value >= 0 && value <= control.Maximum
            : control.Choices.Any(choice => choice.Value == value);

    // Wearing or taking off a look changes the real character's Glamourer state, and the studio's actor shares that one
    // state: Glamourer gives a GPose actor its parent's identity (Penumbra.GameData's ActorIdentifierFactory.FromObject
    // goes through HandleCutscene). So the actor already shows the change, and it becomes the studio's starting point;
    // otherwise Exit (Cancel) would put the appearance from before the studio back on both and undo the wear. Mods are
    // unaffected, since they are Penumbra settings.
    public bool AdoptCurrentState()
    {
        if (activeObjectIndex is not { } objectIndex)
            return true;
        try
        {
            var (result, state) = getState.Invoke(objectIndex, Key);
            if (result != GlamourerApiEc.Success || state is null)
                throw new InvalidOperationException($"Glamourer could not read the actor: {result}.");
            originalState = (JObject)state.DeepClone();
            workingState = (JObject)state.DeepClone();
            IsActive = false;
            HasLookChanges = false;
            ClearBare();
            controls = BuildControls();
            return true;
        }
        catch (Exception exception)
        {
            // Without the actor's new state, Exit must not restore the old one over the worn look.
            ClearActor();
            Status = "Glamourer could not read your character after the change; reopen the studio to edit it.";
            log.Warning("Sorcha could not read the actor after wearing a look ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

    // The real character (object 0) wears this item in Glamourer's state; /sorcha test wear checks kept gear with it.
    public bool PlayerWears(NativeItem item)
    {
        try
        {
            var (result, state) = getState.Invoke(0, Key);
            return result == GlamourerApiEc.Success && HasEquipment(state, item);
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not read the character's Glamourer state ({ErrorType}).", exception.GetType().Name);
            return false;
        }
    }

    private void ClearActor()
    {
        originalState = null;
        workingState = null;
        activeObjectIndex = null;
        controls = [];
        IsActive = false;
        HasLookChanges = false;
        ClearBare();
    }

    // Marks every field of a captured state for applying; Glamourer applies only fields whose Apply flags are set.
    internal static void MarkApplied(JToken token)
    {
        if (token is JObject obj)
            foreach (var property in obj.Properties().Where(property => property.Name is "Apply" or "ApplyStain" or "ApplyCrest"))
                property.Value = true;
        foreach (var child in token.Children())
            MarkApplied(child);
    }

#if DEBUG
    public static void SelfCheck()
    {
        var mouths = NumberedChoices("Mouth", 4, 0);
        var tails = NumberedChoices("Tail", 4, 1);
        if (!mouths.Select(choice => choice.Value).SequenceEqual([0, 1, 2, 3])
            || mouths.Any(choice => choice.IconId != 0)
            || !tails.Select(choice => choice.Value).SequenceEqual([1, 2, 3, 4]))
            throw new InvalidOperationException("Native numbered menu mapping failed.");
        var original = JObject.Parse("{\"Equipment\":{\"Body\":{\"ItemId\":123,\"Apply\":false,\"ApplyStain\":false,\"ApplyCrest\":false,\"Stain\":[2,3]}}}");
        var restored = (JObject)original.DeepClone();
        MarkApplied(restored);
        if (!HasEquipment(restored, new NativeItem(123, "Fixture", 0, ModCategory.Chest, ApiEquipSlot.Body, "e0001"))
            || restored["Equipment"]?["Body"]?["ApplyStain"]?.Value<bool>() != true
            || restored["Equipment"]?["Body"]?["ApplyCrest"]?.Value<bool>() != true
            || !JToken.DeepEquals(original["Equipment"]?["Body"]?["Stain"], restored["Equipment"]?["Body"]?["Stain"])
            || original["Equipment"]?["Body"]?["Apply"]?.Value<bool>() != false)
            throw new InvalidOperationException("Equipment restoration planning failed.");
        var slider = new NativeControl("Height", "Height", ModCategory.Body, NativeControlKind.Slider, 100, []);
        var choices = new NativeControl("Toggle", "Toggle", ModCategory.Other, NativeControlKind.Choices, 0, [new("Off", 0), new("On", 128)]);
        if (CustomizeFields.Length != 36
            || CustomizeFields.Single(field => field.Name == "Eyebrows").ByteIndex != 14
            || CustomizeFields.Single(field => field.Name == "SmallIris") is not { ByteIndex: 16, Mask: 128 }
            || CustomizeFields.Single(field => field.Name == "FacePaintColor").ByteIndex != 25
            || CategoryFor(ApiEquipSlot.Head) != (ModCategory.Clothing | ModCategory.Headwear)
            || CategoryFor(ApiEquipSlot.LFinger) != (ModCategory.Clothing | ModCategory.Accessories)
            || NothingFor(ApiEquipSlot.Body)?.Id != 4294967163UL
            || NothingFor(ApiEquipSlot.LFinger) is not { Id: 4294967155UL, Slot: ApiEquipSlot.LFinger }
            || NothingFor(ApiEquipSlot.RFinger)?.Id != 4294967155UL
            || CategoryFor(ApiEquipSlot.MainHand) != ModCategory.Other
            || CategoryFor(ApiEquipSlot.Unknown) != ModCategory.None
            || !AllowsValue(slider, 100)
            || AllowsValue(slider, 101)
            || !AllowsValue(choices, 128)
            || AllowsValue(choices, 1))
            throw new InvalidOperationException("Glamourer self-check failed.");
        CheckLookGear();
        CheckDyes();
        CheckClan();
        CheckCreatorDefaults();
        CheckGlasses();
    }
#endif
}
