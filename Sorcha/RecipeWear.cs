using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Glamourer.Api.Enums;
using Glamourer.Api.IpcSubscribers;
using Newtonsoft.Json.Linq;

namespace Sorcha;

// Wears a saved recipe on the player's real character outside the studio, where sync plugins such as Lightless pick
// it up: Glamourer applies the recipe's native appearance to the character, and PenumbraPreview applies its mods as
// temporary settings on the character's own collection. Neither plugin's saved configuration changes. A butt size
// other than 100 is a Customize+ temporary profile (CustomizePlusButt), which Lightless does not send: pairs never see it.
//
// The worn record (recipe id and collection id, RecipeStore) is written before anything is applied. Glamourer state
// and temporary settings do not survive a restart, so the recipe is worn again whenever a character whose collection
// matches the record logs in, and after Sorcha itself reloads. A Glamourer that restarts while the game runs (an update)
// has forgotten the character's state too, though the drawn model keeps it until the next redraw.
internal sealed class RecipeWear : IDisposable
{
    private const int PlayerObjectIndex = 0;
    private const ApplyFlag WearFlags = ApplyFlag.Equipment | ApplyFlag.Customization;
    // Plugins finish loading after the character appears at game start, so a refused re-wear is retried for a while.
    private static readonly TimeSpan RewearRetryInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RewearGiveUpAfter = TimeSpan.FromMinutes(1);

    private readonly IObjectTable objectTable;
    private readonly PenumbraPreview preview;
    private readonly CustomizePlusButt butt;
    private readonly RecipeStore store;
    private readonly IPluginLog log;
    private readonly ApiVersion glamourerVersion;
    private readonly ApplyState applyState;
    private readonly RevertToAutomation revertToAutomation;
    private readonly IDisposable glamourerStarted;
    // Set when Glamourer starts, on whichever thread loads it, until the look is worn again or taken off.
    private volatile bool stateForgotten;
    private bool isOn;
    private bool wasLoggedIn;
    private DateTime? rewearSince;
    private DateTime nextRewearAttempt;

    public RecipeWear(IDalamudPluginInterface pluginInterface, IObjectTable objectTable, PenumbraPreview preview, CustomizePlusButt butt, RecipeStore store, IPluginLog log)
    {
        this.objectTable = objectTable;
        this.preview = preview;
        this.butt = butt;
        this.store = store;
        this.log = log;
        glamourerVersion = new ApiVersion(pluginInterface);
        applyState = new ApplyState(pluginInterface);
        revertToAutomation = new RevertToAutomation(pluginInterface);
        glamourerStarted = Initialized.Subscriber(pluginInterface, () => stateForgotten = true);
        try
        {
            WornRecipeId = store.ReadWorn()?.RecipeId;
        }
        catch (Exception exception)
        {
            HasUnreadableRecord = true;
            Status = "Sorcha could not read which look you are wearing. Type /sorcha takeoff to clear it.";
            log.Warning("Sorcha could not read its worn recipe record ({ErrorType}).", exception.GetType().Name);
        }
    }

    public void Dispose() => glamourerStarted.Dispose();

    // The recipe this game session wears or will wear again at login; null when nothing is worn.
    public string? WornRecipeId { get; private set; }

    // The recipe the character has on now, or null. The recorded one is not on when it could not be worn again (a missing
    // mod), another character is logged in or Glamourer forgot it, so the studio must not take what it shows for that look
    // and save over it.
    public string? WornNowId => isOn && !stateForgotten ? WornRecipeId : null;

    // The worn record exists but cannot be read, so Sorcha does not know what is worn; TakeOff clears it.
    public bool HasUnreadableRecord { get; private set; }

    public string Status { get; private set; } = "No look is worn.";

    // Counts every change Wear or TakeOff asked Glamourer to make to the real character. A studio actor shares that
    // state, so the studio compares it before and after to know when to adopt it (SorchaWindow.ChangeWorn).
    public int NativeChanges { get; private set; }

    // Set when the last Wear was refused because the character shares its collection
    // (PenumbraPreview.SharedCollectionRefusal); the studio shows one button for it.
    public PenumbraPreview.CollectionRefusal? SharedCollectionRefusal { get; private set; }

    // shownOnActor: the studio's GPose actor already shows this look (Keep this look), so its mods need no redraw now
    // (PenumbraPreview.Wear).
    // again: the recorded look at a login, not the player's click. Glamourer can refuse while the character still loads,
    // so the record stays and Update tries again.
    public bool Wear(AppearanceRecipe recipe, bool shownOnActor = false, bool again = false)
    {
        SharedCollectionRefusal = null;
        // A copied character saved for the studio's partner, often a friend's: never put on the player.
        if (recipe.PartnerOnly)
        {
            Status = $"{recipe.Name} is a partner look: pick it under Partner looks like in a couple emote's details.";
            return false;
        }
        if (objectTable.LocalPlayer is null)
        {
            Status = "Log in with your character before wearing a look.";
            return false;
        }
        if (!glamourerVersion.Valid || glamourerVersion.Invoke().Major != 1 || !applyState.Valid || !revertToAutomation.Valid)
        {
            Status = "Wearing a look requires Glamourer API version 1. Update Glamourer and try again.";
            return false;
        }
        if (!preview.IsReady && !preview.Refresh())
        {
            Status = preview.Status;
            return false;
        }
        var missing = preview.MissingParts(recipe);
        if (missing.Count > 0)
        {
            Status = $"{recipe.Name} cannot be worn: {string.Join("; ", missing)}.";
            return false;
        }
        if (preview.CrashingMod(recipe.Layers) is { } crashing)
        {
            Status = crashing;
            return false;
        }
        if (preview.PlayerCollection() is not { } collection)
        {
            Status = preview.Status;
            SharedCollectionRefusal = preview.SharedCollectionRefusal;
            return false;
        }

        try
        {
            SlowStep.Measure(log, "wear.write-record", () => store.SetWorn(new WornRecipe(recipe.Id, collection)));
            WornRecipeId = recipe.Id;
            isOn = false;
            var state = JObject.Parse(recipe.GlamourerState);
            GlamourerPreview.MarkApplied(state);
            NativeChanges++;
            var result = SlowStep.Measure(log, "wear.glamourer-apply", () => applyState.Invoke(state, PlayerObjectIndex, 0, WearFlags));
            if (result is not (GlamourerApiEc.Success or GlamourerApiEc.NothingDone))
            {
                if (!again)
                    TakeOff();
                Status = $"Glamourer rejected {recipe.Name}: {result}.";
                return false;
            }
            if (!SlowStep.Measure(log, "wear.penumbra-wear", () => preview.Wear(collection, recipe.Layers, shownOnActor)))
            {
                var status = preview.Status;
                TakeOff();
                Status = status;
                return false;
            }

            isOn = true;
            stateForgotten = false;
            rewearSince = null;
            // Without Customize+ the rest of the look is still worn; refusing it all would cost more than the butt size.
            Status = SlowStep.Measure(log, "wear.customizeplus", () => butt.Wear(recipe.ButtPercent))
                ? $"Wearing {recipe.Name} on your character."
                : $"Wearing {recipe.Name} without its butt size. {butt.Status}";
            return true;
        }
        catch (Exception exception)
        {
            TakeOff();
            Status = $"Sorcha could not wear {recipe.Name}.";
            log.Warning("Sorcha could not wear a recipe ({Error}).", ErrorPlace.Of(exception));
            return false;
        }
    }

    // Takes the mods off and returns the character's native appearance to what Glamourer would show without Sorcha
    // (its automation, or the game's own state), then forgets the record.
    public bool TakeOff()
    {
        rewearSince = null;
        isOn = false;
        var modsOff = SlowStep.Measure(log, "takeoff.penumbra", preview.TakeOff);
        var buttOff = butt.TakeOff();
        var nativeOff = true;
        if ((WornRecipeId is not null || HasUnreadableRecord) && objectTable.LocalPlayer is not null)
        {
            NativeChanges++;
            try
            {
                nativeOff = SlowStep.Measure(log, "takeoff.glamourer-revert", () => revertToAutomation.Invoke(PlayerObjectIndex, 0, WearFlags))
                    is GlamourerApiEc.Success or GlamourerApiEc.NothingDone;
            }
            catch (Exception exception)
            {
                nativeOff = false;
                log.Warning("Sorcha could not revert the worn native appearance ({ErrorType}).", exception.GetType().Name);
            }
        }
        if (!modsOff || !nativeOff || !buttOff)
        {
            Status = !modsOff ? preview.Status : !nativeOff ? "Glamourer could not take off the worn appearance. Try again." : butt.Status;
            return false;
        }

        try
        {
            SlowStep.Measure(log, "takeoff.clear-record", store.ClearWorn);
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not clear its worn recipe record ({ErrorType}).", exception.GetType().Name);
        }
        WornRecipeId = null;
        HasUnreadableRecord = false;
        Status = "Look taken off; your character is back to its usual appearance.";
        return true;
    }

    // Called every frame. Wears the recorded recipe again after a login, after Sorcha (re)loads or after Glamourer
    // restarts, and keeps its mods on when Penumbra drops their settings. The studio's actor shares the character's state,
    // so a restart while the studio is open waits for it to close.
    public void Update(IReadOnlyList<AppearanceRecipe> recipes, bool studioOpen)
    {
        preview.KeepWornRecolorsOverBases();
        preview.KeepWornSettings();
        var loggedIn = objectTable.LocalPlayer is not null;
        if (loggedIn && !wasLoggedIn && WornRecipeId is not null)
        {
            isOn = false;
            rewearSince = DateTime.UtcNow;
        }
        wasLoggedIn = loggedIn;
        if (stateForgotten && loggedIn && !studioOpen)
        {
            stateForgotten = false;
            if (WornRecipeId is not null)
            {
                isOn = false;
                rewearSince = DateTime.UtcNow;
            }
        }
        if (rewearSince is not { } since || !loggedIn || DateTime.UtcNow < nextRewearAttempt)
            return;

        nextRewearAttempt = DateTime.UtcNow + RewearRetryInterval;
        if (Rewear(recipes) || DateTime.UtcNow - since > RewearGiveUpAfter)
            rewearSince = null;
    }

    // True when the attempt is settled: worn again, or deliberately not worn (another character, a missing recipe).
    private bool Rewear(IReadOnlyList<AppearanceRecipe> recipes)
    {
        WornRecipe? worn;
        try
        {
            worn = store.ReadWorn();
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not read its worn recipe record, so nothing is worn again ({ErrorType}).", exception.GetType().Name);
            return true;
        }
        if (worn is null)
            return true;
        if (recipes.FirstOrDefault(recipe => recipe.Id == worn.RecipeId) is not { } recipe)
        {
            Status = "The worn look was deleted; nothing is worn.";
            WornRecipeId = null;
            try
            {
                store.ClearWorn();
            }
            catch (Exception exception)
            {
                // Thrown from here it would reach the framework update, and the attempt would repeat every two seconds.
                log.Warning("Sorcha could not clear its worn recipe record ({ErrorType}).", exception.GetType().Name);
            }
            return true;
        }
        // Another character (its own collection) logged in: keep the record for the character that wore it. Its mods go off
        // that character's collection, or the studio would show them as this one's; the next login there wears them again.
        preview.LeaveOtherCollection();
        if (preview.PlayerCollection() is { } collection && collection != worn.CollectionId)
        {
            Status = "The worn look belongs to another character's collection; it is not worn on this one.";
            return true;
        }
        return Wear(recipe, again: true);
    }
}
