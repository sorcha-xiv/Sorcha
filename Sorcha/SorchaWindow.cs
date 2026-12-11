using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Interface.Utility;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Glamourer.Api.Enums;
using static Sorcha.AppearanceNavigation;
using static Sorcha.StudioTheme;

namespace Sorcha;

// Owns the studio session: open/close lifecycle, per-frame update and draw, shared preview rollback, and cleanup.
internal sealed partial class SorchaWindow
{
    // What Draw put on screen. Each change is traced, so the log shows the exact sequence a player saw.
    private enum StudioView
    {
        Closed,
        Onboarding,
        Loading,
        Studio,
    }

    // A plugin the studio cannot work without: its Dalamud internal name, the name players know and what Sorcha uses it
    // for. All of them come from the Sea of Stars repository; the installer finds them once the player has added it.
    private readonly record struct RequiredPlugin(string InternalName, string Name, string Reason);

    private const string SeaOfStarsPage = "https://github.com/Ottermandias/SeaOfStars";

    // In onboarding order. The studio opens only once all three are loaded: without Penumbra or Glamourer it would enter
    // GPose and show every control disabled under one status line. Chat 2 is optional (UsesChatTwo).
    private static readonly RequiredPlugin[] RequiredPlugins =
    [
        new("Penumbra", "Penumbra", "Shows the mods you try on your character, and installs the ones you pick."),
        new("Glamourer", "Glamourer", "Changes your character's face, hair, body and gear while you try them."),
        new("Brio", "Brio", "Controls FFXIV's existing GPose actor without creating a duplicate character."),
    ];

    // selectedSection for the Saved looks page, which has no categories.
    private const int LooksSection = -1;
    private const ulong StudioTransitionFrames = 30;
    // Exit fades the studio to black first, so the camera and actor restore out of sight, then fades back in.
    private const ulong CloseFadeFrames = 15;
    private const ulong ConnectionRetryFrames = 180;
    // Brio exposes the GPose actor a few frames after GPose starts; a failed lookup is cheap, so retry quickly.
    private const ulong ActorRetryFrames = 10;
    // Black frames between preparing the actor and starting the fade-in. Recordings (tools\Record-Sorcha.ps1)
    // show the reset actor blending from the reset pose into idle for about 50 frames. The hold hides the blend, and
    // BrioPreview.HurryIntoIdle runs it fast enough to finish within it.
    private const ulong ActorSettleFrames = 20;
    // Exit's black hold for an actor redrawn by cleanup (see IsActorReadyForReveal).
    private const ulong RedrawRevealFrames = 15;
    private const ulong RevealWaitLimitFrames = 60;
    // Penumbra redraws the actor a few frames after a change and its models and textures stream in after that;
    // measuring which files are on screen sooner would undercount the newest layer.
    private const ulong VisibleFilesSettleFrames = 60;
    private const ulong VisibleFilesDrawnLimitFrames = 900;
    private const int CardsPerPage = 12;
    private static readonly TimeSpan StartupFeedbackDelay = TimeSpan.FromSeconds(2);

    private readonly IDalamudPluginInterface pluginInterface;
    private readonly PenumbraPreview preview;
    private readonly GlamourerPreview glamourer;
    private readonly BrioPreview brio;
    private readonly ChatTwoBridge chatTwo;
    private readonly ChatTwoHudCheck chatTwoHudCheck;
    private readonly RecipeStore recipeStore;
    private readonly RecipeWear wear;
    private readonly CustomizePlusButt butt;
    private readonly ITextureProvider textureProvider;
    private readonly ITextureReadbackProvider textureReadback;
    private readonly DrawablePictures drawablePictures;
    private readonly IChatGui chatGui;
    private readonly IKeyState keyState;
    private readonly IDataManager dataManager;
    private readonly IPluginLog log;
    private readonly EmoteMotions emotes;
    private bool isOpen;
    private int selectedSection;
    private int selectedCategory;
    private string selectedModDirectory = string.Empty;
    private IReadOnlyList<ModOptionGroup> modOptionGroups = [];
    // The selected mod's options Penumbra turns on for a group without a choice (PenumbraPreview.OptionDefaults).
    private IReadOnlyDictionary<string, string[]> modOptionDefaults = ModFiles.None.Defaults;
    private IReadOnlyList<NativeItem> modEquipment = [];
    // The items the selected mod's preview puts on, one per Gear row that is not kept with the player's own gear.
    private Dictionary<ApiEquipSlot, NativeItem> selectedEquipment = [];
    // The Gear rows set to Keep your own, by mod directory, for this session (SorchaWindow.ModBrowser.cs).
    private readonly Dictionary<string, HashSet<ApiEquipSlot>> keptGear = new(StringComparer.OrdinalIgnoreCase);
    // The last action's outcome. Only a failure is drawn (FailedActionStatus); tests read the message either way.
    private string actionStatus = string.Empty;
    private bool actionFailed;
    private bool closeRequested;
    private readonly Dictionary<string, HashSet<string>> selectedOptions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string[]> recipeProblems = new(StringComparer.Ordinal);
    private string? deleteRecipeId;
    // Saved looks (SorchaWindow.Recipes.cs): the list as the player just dragged or renamed it, shown until the background
    // write publishes it, so a dropped row or a new name never flicks back for a frame.
    private AppearanceRecipe[]? shownLooks;
    private string? draggedLookId;
    private string? renamingLookId;
    private string renameText = string.Empty;
    private bool renameWasActive;
    private int renameFocusFrames;
    private Task<AppearanceRecipe>? pendingRecipeSave;
    // What happens to the look once pendingRecipeSave has written it (SorchaWindow.Recipes.cs).
    private Action<AppearanceRecipe>? afterRecipeSave;
    private Task? pendingRecipeIo;
    private Action? requestedAction;
    private bool closeCleanupComplete;
    // The exit's first half (RestoreAppearance) ran at this frame; the second waits for its redraws (CloseRedrawSettled).
    private bool closeAppearanceRestored;
    private ulong closeAppearanceFrame;
    private int closeDrawnFrames;
    private bool resetOptionsScroll;
    private ulong nextConnectionAttemptFrame;
    private bool waitingForGpose;
    // Why the game refused GPose at the last request; empty once it accepts. The loading screen shows it.
    private string gposeRefusal = string.Empty;
    // Start of the current black transition (opening or closing); status text appears only if it runs long.
    private DateTime transitionStartedAt;
    private ulong studioSettledFrame;
    // The session's last frame was fully black, so closing fades out instead of cutting to the game.
    private bool drewBlackOverlay;
    // Zero until the exit fade starts; the fade spans StudioTransitionFrames after that.
    private ulong exitFadeEndFrame;
    // Cleanup waits for this frame, when the closing fade to black is complete.
    private ulong closeFadeEndFrame;
    // Exit's reveal wait for a redrawn actor (RedrawRevealFrames): when it started, whether the model was seen
    // hidden, and when it was shown again; zero or false until known.
    private ulong revealWaitStart;
    private bool revealSawRedraw;
    private ulong revealModelShown;
    private int traceSequence;
    private StudioView drawnView;
    private int visibleFilesVersion = -1;
    private ulong visibleFilesDueFrame;

    public SorchaWindow(
        IDalamudPluginInterface pluginInterface,
        PenumbraPreview preview,
        GlamourerPreview glamourer,
        BrioPreview brio,
        ChatTwoBridge chatTwo,
        IObjectTable objectTable,
        ITextureProvider textureProvider,
        ITextureReadbackProvider textureReadback,
        IChatGui chatGui,
        IKeyState keyState,
        IDataManager dataManager,
        IPluginLog log)
    {
        this.pluginInterface = pluginInterface;
        this.preview = preview;
        this.glamourer = glamourer;
        this.brio = brio;
        this.chatTwo = chatTwo;
        chatTwoHudCheck = new ChatTwoHudCheck(brio);
        recipeStore = new RecipeStore(pluginInterface.GetPluginConfigDirectory());
        settings = new StudioSettings(pluginInterface.GetPluginConfigDirectory(), log);
        if (recipeStore.Rejected > 0)
            log.Warning("Sorcha ignored {Count} saved look file(s) it could not read.", recipeStore.Rejected);
        web = new OnlineWeb();
        // The browser's profile (XMA's cookies and cache) stays apart from the listings under online\, with the record of
        // the player's XMA sign-in beside it (XmaAccount).
        var browserFolder = Path.Combine(pluginInterface.GetPluginConfigDirectory(), "browser");
        xma = new XmaClient(web, Path.Combine(browserFolder, "xma"), Path.Combine(browserFolder, "xma-account.json"), pluginInterface.AssemblyLocation.DirectoryName!, log);
        online = new OnlineLibrary(pluginInterface.GetPluginConfigDirectory(), web, xma, log);
        xmaSearch = new XmaSearch(xma, online, online.Root, log);
        tryoutLedger = new TryoutLedger(pluginInterface.GetPluginConfigDirectory());
        var textureCodec = new PenumbraTextureCodec(preview, log);
        tattooBuilder = new TattooBuilder(textureCodec, log);
        dawntrailUpgrade = new DawntrailUpgrade(textureCodec, log);
        if (tryoutLedger.Problem.Length > 0)
            log.Warning("Sorcha starts with no removable tryouts: {Problem}", tryoutLedger.Problem);
        butt = new CustomizePlusButt(pluginInterface, log);
        wear = new RecipeWear(pluginInterface, objectTable, preview, butt, recipeStore, log);
        this.textureProvider = textureProvider;
        this.textureReadback = textureReadback;
        drawablePictures = new DrawablePictures(log);
        this.chatGui = chatGui;
        this.keyState = keyState;
        this.dataManager = dataManager;
        this.log = log;
        emotes = new EmoteMotions(dataManager, log);
        pluginInterface.ActivePluginsChanged += OnActivePluginsChanged;
    }

    public void Open()
    {
        if (isOpen || closeRequested)
            return;
        SetAction(string.Empty, true);
        onlineFiltersSeededFor = null;
        onlineBodyModSeededFor = null;
        partTab = PartTab.Online;
        onlineSort = string.Empty;
        brio.BeginSession();
        isOpen = true;
        selectedSection = 0;
        selectedCategory = 0;
        ResetModSelection();
        ResetEmotes();
        ResetBareBody();
        ResetTattooFit();
        ClearUndo();
        discardThen = null;
        lookPictureDue = null;
        lookPicturesTaken.Clear();
        staleTattoos.Clear();
        FoldAllParts();
        ResetSlowPictures();
        nextConnectionAttemptFrame = 0;
        waitingForGpose = false;
        gposeRefusal = string.Empty;
        chatTwoHudCheck.Reset();
        chatTwoDeclined = false;
        transitionStartedAt = DateTime.UtcNow;
        studioSettledFrame = 0;
        drewBlackOverlay = false;
        exitFadeEndFrame = 0;
        revealWaitStart = 0;
        pluginsChanged = true;
        Trace("session.open", true, "Opening the appearance session.");
    }

    public void Close()
    {
        CancelTryout();
        if (!closeRequested)
        {
            transitionStartedAt = DateTime.UtcNow;
            // Only a visible studio needs the fade; onboarding and the black loading screen close at once.
            closeFadeEndFrame = pluginInterface.UiBuilder.FrameCount + (isOpen && brio.IsActive && brio.IsGPosing ? CloseFadeFrames : 0);
        }
        closeRequested = true;
        SetAction("Restoring the session...", true);
    }

    private void CompleteClose()
    {
        if (!closeCleanupComplete)
        {
            if (!closeAppearanceRestored)
            {
                if (!RestoreAppearance())
                {
                    FailClose();
                    return;
                }
                closeAppearanceRestored = true;
                closeAppearanceFrame = pluginInterface.UiBuilder.FrameCount;
                closeDrawnFrames = 0;
                return;
            }
            if (!CloseRedrawSettled())
                return;
            closeCleanupComplete = StopSession();
            if (!closeCleanupComplete)
            {
                FailClose();
                return;
            }
        }
        if (!brio.GposeRestored)
            return;
        // GPose is back as the player had it: reveal the scene while the HUD check below finishes.
        if (exitFadeEndFrame == 0 && drewBlackOverlay)
        {
            if (!IsActorReadyForReveal())
                return;
            exitFadeEndFrame = pluginInterface.UiBuilder.FrameCount + StudioTransitionFrames;
        }
        if (!IsSessionRestored)
            return;
        isOpen = false;
        closeRequested = false;
        closeCleanupComplete = false;
        closeAppearanceRestored = false;
        Trace("session.close", true, "Appearance, actor, Chat 2, HUD, and GPose restored.");
        if (guidedTestStep != GuidedTestStep.Idle)
            CompleteGuidedEscape(guidedTestStep == GuidedTestStep.WaitingForEscape);
    }

    private void FailClose()
    {
        closeRequested = false;
        closeAppearanceRestored = false;
        SetAction("Restoration is not confirmed. Retry Exit and restore.", false);
        Trace("session.close", false, "Session restoration failed.");
    }

    // Restoring the look redraws the GPose actor, and ending GPose while that redraw still loads crashes the game (Exit,
    // Discard, or a reload with the studio open): a native fault in a render job reading a visual effect bound to a
    // character skeleton that GPose's exit has freed. So the exit waits, behind its black screen, until the actor's model
    // has been drawn again for CloseRedrawSettleFrames frames in a row, at least CloseRedrawMinimumFrames after the
    // restore so the queued redraw has begun, and at most CloseRedrawLimitFrames.
    private const int CloseRedrawMinimumFrames = 20;
    private const int CloseRedrawSettleFrames = 20;
    private const int CloseRedrawLimitFrames = 300;

    private bool CloseRedrawSettled()
    {
        closeDrawnFrames = brio.IsActorDrawn() ? closeDrawnFrames + 1 : 0;
        var waited = pluginInterface.UiBuilder.FrameCount - closeAppearanceFrame;
        if (waited >= CloseRedrawLimitFrames)
        {
            log.Warning("[Exit] The actor was not drawn again within {Frames} frames of the restore; leaving GPose anyway.", CloseRedrawLimitFrames);
            return true;
        }
        return waited >= CloseRedrawMinimumFrames && closeDrawnFrames >= CloseRedrawSettleFrames;
    }

    public void Dispose()
    {
        pluginInterface.ActivePluginsChanged -= OnActivePluginsChanged;
        // Its download or checks must not outlive the plugin.
        CancelTryout();
        try
        {
            pendingRecipeSave?.GetAwaiter().GetResult();
            pendingRecipeIo?.GetAwaiter().GetResult();
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha recipe I/O failed during unload ({ErrorType}).", exception.GetType().Name);
        }
        xmaSearch.Dispose();
        xma.Dispose();
        web.Dispose();
        // A closed studio has nothing to restore, and cleanup would also end a GPose the user started.
        if (!isOpen)
            return;
        if (!RestoreAndStop(unloading: true))
            log.Warning("Sorcha could not confirm complete session restoration during unload.");
        brio.CompleteGposeExit();
    }

    public void Toggle()
    {
        if (isOpen)
            RequestExit();
        else
            Open();
    }

    public void Update(IFramework framework)
    {
        AdvanceRecipeIo();
        AdvanceTryoutLedger();
        wear.Update(recipeStore.Recipes);
        brio.CompleteGposeExit();
        if (!RecipeBusy && requestedAction is { } action)
        {
            requestedAction = null;
            if (!closeRequested)
                action();
        }
        if (closeRequested && !RecipeBusy && pluginInterface.UiBuilder.FrameCount >= closeFadeEndFrame)
            CompleteClose();
        AdvancePresentationTest();
        AdvanceGuidedTest();
        AdvanceRecipeTest();
        AdvancePoseTest();
        AdvanceOpenTest();
        AdvanceStageTest();
        AdvanceWearTest();
        AdvanceEditTest();
        AdvanceBrowseTest();
        AdvanceArrivalTest();
        AdvanceTryoutTest();
        AdvanceXmaTest();
        AdvanceHeliosphereTest();
        AdvanceMegaTest();
        AdvanceDriveTest();
        AdvancePatreonTest();
        AdvanceHostSurveyTest();
        AdvanceRecolorTest();
        AdvanceClothesTest();
        AdvanceEmoteTest();
        AdvanceAnimationTest();
        AdvancePairTest();
        AdvanceBustTest();
        AdvanceEarsTest();
        AdvanceOutfitTest();

        // Escape belongs to the studio while it is open (DrawFrame reads it from ImGui, which has its own key state).
        // The game reads its key buffer in the tick that runs right after this Update, and in GPose it answers Escape
        // with its exit prompt over the studio, so the key is taken out of that buffer. Clearing a key is the only
        // change Dalamud allows to it; a held key is cleared again at each repeat.
        if (isOpen && keyState[VirtualKey.ESCAPE])
            keyState[VirtualKey.ESCAPE] = false;

        if (!isOpen || closeRequested)
            return;
        if (brio.IsActive && !brio.IsGPosing)
        {
            Close();
            return;
        }
        // Nothing enters GPose or touches the character until the use notice is accepted.
        if (NeedsUseNotice || MissingPlugin() is not null)
            return;
        chatTwo.BeginSession();
        if (brio.IsGPosing)
            gposeRefusal = string.Empty;
        if (!brio.IsGPosing && pluginInterface.UiBuilder.FrameCount >= nextConnectionAttemptFrame)
            RequestGpose();
        else if (brio.IsGPosing && (!UsesChatTwo || chatTwo.EnsureVisible()) && !brio.IsActive && (!UsesChatTwo || ChatTwoStaysWithHud()))
        {
            if (waitingForGpose)
            {
                waitingForGpose = false;
                nextConnectionAttemptFrame = 0;
            }
            if (pluginInterface.UiBuilder.FrameCount >= nextConnectionAttemptFrame)
                StartActor();
        }
        // The black hold before the fade-in is over: the actor's blend into idle has run fast enough to finish.
        if (studioSettledFrame != 0 && pluginInterface.UiBuilder.FrameCount + StudioTransitionFrames >= studioSettledFrame)
            brio.EndHurryIntoIdle();
        brio.KeepModelTransform();
        brio.HideCrowd();
        brio.KeepLookingAhead();
        brio.AdvanceCameraGlide();
        FollowStageCenter();
        AdvanceBareBody();
        AdvanceVisibleFiles();
        AdvanceTattooFit();
        AdvanceTryout();
        AdvanceArrivals();
        EnsureBustMod();
        KeepRecolorsOverBases();
        AdvanceLookPicture();
        KeepEmotePlaying();
        KeepPartner();
    }

    // Chat 2 is optional. While it runs, the studio keeps it visible and places it in the left column; without it, or once
    // the player pressed a Chat 2 card's Open without chat (for this session), the studio opens with no chat and leaves
    // Chat 2 as the player had it: EnsureVisible may already have toggled it while the check ran (GPose hides it), so
    // declining restores it at once. Restore still runs at every exit.
    private bool chatTwoDeclined;

    private bool UsesChatTwo => !chatTwoDeclined && chatTwo.IsAvailable;

    // A Chat 2 card's Open without chat.
    private void DeclineChatTwo()
    {
        chatTwoDeclined = true;
        chatTwo.Restore();
        Trace("chat2.declined", true, "Opening the studio without Chat 2 for this session.");
    }

    // Advances the session's Chat 2 check (ChatTwoHudCheck) and traces its result once. The actor connects only when Chat 2
    // stays with the HUD hidden, or when the check has no answer; otherwise the onboarding card asks the player.
    private bool ChatTwoStaysWithHud()
    {
        if (chatTwoHudCheck.Outcome != ChatTwoHudCheck.Result.Pending)
            return chatTwoHudCheck.Outcome != ChatTwoHudCheck.Result.HidesWithHud;
        var outcome = chatTwoHudCheck.Advance();
        if (outcome == ChatTwoHudCheck.Result.Pending)
            return false;
        Trace("chat2.hud", outcome != ChatTwoHudCheck.Result.HidesWithHud, outcome switch
        {
            ChatTwoHudCheck.Result.Stays => "Chat 2 stays visible with the HUD hidden.",
            ChatTwoHudCheck.Result.HidesWithHud => "Chat 2 hides with the HUD; asking the player to change its setting.",
            _ => "Chat 2's window did not draw, so its HUD setting is unknown; opening as usual.",
        });
        return outcome != ChatTwoHudCheck.Result.HidesWithHud;
    }

    // The first required plugin that is not loaded, with its onboarding step (from 1) and whether it is installed at
    // all; null when all are loaded. Worked out again only when the studio opens and when Dalamud reports a change to
    // its active plugins: reading InstalledPlugins builds a wrapper for every installed plugin, and Update and the draw
    // both ask every frame. While one is missing the onboarding card shows, and it is checked again every second, since
    // installing a plugin without enabling it changes no active plugin.
    private const ulong MissingPluginRecheckFrames = 60;
    private (RequiredPlugin Plugin, int Step, bool Installed)? missingPlugin;
    private volatile bool pluginsChanged = true;
    private ulong missingPluginCheckedFrame;

    // Dalamud may raise it off the framework thread; the next MissingPlugin call reads the plugins again.
    private void OnActivePluginsChanged(IActivePluginsChangedEventArgs args) => pluginsChanged = true;

    private (RequiredPlugin Plugin, int Step, bool Installed)? MissingPlugin()
    {
        var frame = pluginInterface.UiBuilder.FrameCount;
        if (pluginsChanged || (missingPlugin is not null && frame >= missingPluginCheckedFrame + MissingPluginRecheckFrames))
        {
            pluginsChanged = false;
            missingPluginCheckedFrame = frame;
            missingPlugin = FindMissingPlugin();
        }
        return missingPlugin;
    }

    private (RequiredPlugin Plugin, int Step, bool Installed)? FindMissingPlugin()
    {
        var plugins = pluginInterface.InstalledPlugins.ToArray();
        for (var index = 0; index < RequiredPlugins.Length; index++)
        {
            var name = RequiredPlugins[index].InternalName;
            if (!plugins.Any(plugin => plugin.InternalName == name && plugin.IsLoaded))
                return (RequiredPlugins[index], index + 1, plugins.Any(plugin => plugin.InternalName == name));
        }
        return null;
    }

    // Measures each layer's files on screen once the latest change has settled and the model is drawn again (a slow
    // redraw measured early read 0 files for a mod that then showed). Every change restarts the wait, so a burst of
    // clicks costs one measurement; a model never drawn is measured after VisibleFilesDrawnLimitFrames more.
    private void AdvanceVisibleFiles()
    {
        if (!preview.NeedsVisibleFiles || !brio.IsActive)
            return;
        var frame = pluginInterface.UiBuilder.FrameCount;
        if (visibleFilesVersion != preview.AppearanceVersion)
        {
            visibleFilesVersion = preview.AppearanceVersion;
            visibleFilesDueFrame = frame + VisibleFilesSettleFrames;
        }
        else if (frame >= visibleFilesDueFrame && (brio.IsModelDrawn || frame >= visibleFilesDueFrame + VisibleFilesDrawnLimitFrames))
        {
            // Usually 3 to 5 ms, but Penumbra's resource-tree walk has taken up to 44 ms.
            SlowStep.Measure(log, "studio.visible-files", () => preview.MeasureVisibleFiles(brio.Actor));
            MeasureStaleTattoos();
        }
    }

    // Called through Draw (BrowseTest.cs), which times it while the browse test runs.
    private void DrawFrame()
    {
        stageCenterX = null;
        if (!isOpen)
        {
            NoteView(StudioView.Closed);
            // Finish fading the restored scene in instead of cutting straight from black.
            if (ExitFadeOpacity is { } exitOpacity)
                DrawBlackTransition(ImGui.GetMainViewport(), exitOpacity);
            return;
        }

        HandleUndoShortcut();
        // Escape inside a text field only leaves the field; it must not end the session. With a dropdown or picker open
        // it closes that (StudioTheme.CloseOnEscape), and with a card's details open it closes them, like their close
        // icon; only the next Escape closes the studio. With the discard question asked it answers Keep editing
        // (SorchaWindow.LookEditing.cs).
        // The frame keeps drawing so the closing fade starts from the studio without a one-frame gap.
        if (ImGui.IsKeyPressed(ImGuiKey.Escape) && !ImGui.GetIO().WantTextInput
            && !ImGui.IsPopupOpen(string.Empty, ImGuiPopupFlags.AnyPopupId | ImGuiPopupFlags.AnyPopupLevel))
        {
            if (ShownDetails() is not null)
                CloseSelection();
            else if (discardThen is not null)
                discardThen = null;
            else
                RequestExit();
        }

        var viewport = ImGui.GetMainViewport();
        var scale = ImGuiHelpers.GlobalScale;
        var layout = StudioLayout.Calculate(viewport.WorkPos, viewport.WorkSize, scale);
        var missing = MissingPlugin();
        var chatTwoVisible = missing is not null || !brio.IsGPosing || (chatTwo.TryGetVisibility(out var chatVisible) && chatVisible);

        // GPose hides Chat 2 for a few frames before Sorcha brings it back; the black transition covers that, and
        // the card appears only once Chat 2 needs the player: it stays hidden, or it would hide with the studio's HUD
        // (ChatTwoHudCheck). While closing, Chat 2 may already be hidden again as the player had it; that is not an
        // onboarding problem either.
        var chatTwoNeedsPlayer = UsesChatTwo
            && ((!chatTwoVisible && chatTwo.NeedsPlayer) || chatTwoHudCheck.Outcome == ChatTwoHudCheck.Result.HidesWithHud);
        if (!closeRequested && (NeedsUseNotice || missing is not null || chatTwoNeedsPlayer))
        {
            NoteView(StudioView.Onboarding);
            drewBlackOverlay = false;
            PushTheme(scale);
            DrawOnboarding(viewport.WorkPos, viewport.WorkSize, scale, missing);
            PopTheme();
            return;
        }

        if (!brio.IsGPosing || !brio.IsActive)
        {
            NoteView(StudioView.Loading);
            drewBlackOverlay = true;
            DrawBlackTransition(
                viewport,
                ExitFadeOpacity ?? 1f,
                exitFadeEndFrame == 0 && DateTime.UtcNow - transitionStartedAt >= StartupFeedbackDelay);
            return;
        }

        NoteView(StudioView.Studio);
        stageCenterX = StageCenter(layout);
        DrawStage(viewport);
        PushTheme(scale);
        if (UsesChatTwo)
            chatTwo.ApplyStudioLayout(layout.Chat.Position, layout.Chat.Size);
        // Before any panel, since the navigation panel's rows and the inspector's cards both open hover previews.
        cardPanelArea = layout.Details;
        navigationPanelArea = layout.Navigation;
        DrawCategories(layout.Navigation.Position, layout.Navigation.Size, scale);
        DrawInspector(layout.Inspector.Position, layout.Inspector.Size, scale);
        DrawDetailsPanel(layout.Details, scale);
        DrawFooter(layout.Actions.Position, layout.Actions.Size, scale);
        PopTheme();

        var frame = pluginInterface.UiBuilder.FrameCount;
        var opacity = closeRequested
            ? 1f - (closeFadeEndFrame > frame ? closeFadeEndFrame - frame : 0) / (float)CloseFadeFrames
            : (studioSettledFrame > frame ? studioSettledFrame - frame : 0) / (float)StudioTransitionFrames;
        DrawBlackTransition(viewport, opacity);
        // A fully black closing frame lets CompleteClose fade the restored scene back in.
        drewBlackOverlay = opacity >= 1f;
    }

    private bool CanEdit => !RecipeBusy && requestedAction is null && !closeRequested && brio.IsActive && glamourer.IsReady && preview.IsReady;

    private void SetAction(string message, bool success)
    {
        actionStatus = message;
        actionFailed = !success;
        collectionOffer = null;
    }

    // The inspector's status line shows failures only, until the next action. A success needs no line: the
    // character, the card or the layer stack already shows it, and a line appearing above the list would push
    // the whole panel down.
    private string? FailedActionStatus => actionFailed && actionStatus.Length > 0 ? actionStatus : null;

    // Every change the player makes to the actor: rolls back to the state before it on failure, and on success keeps
    // that state as the change's undo step (SorchaWindow.Undo.cs).
    private bool RunPreview(Func<bool> operation, Func<string> status)
    {
        var joinUndo = joinUndoStep;
        joinUndoStep = false;
        if (!CanEdit || !glamourer.TryCaptureState(out var before))
        {
            SetAction("Sorcha is not ready to change your character yet. Try again in a moment.", false);
            return false;
        }
        var previousLayers = preview.ActiveLayers.ToArray();
        var hadNativePreview = glamourer.IsActive;
        var hadLookChanges = glamourer.HasLookChanges;
        var previousButt = butt.Shown;
        try
        {
            if (operation())
            {
                preview.InvalidateVisibleFiles();
                NoteActorChanged();
                RememberUndoStep(new UndoStep(before, hadNativePreview, hadLookChanges, previousLayers, previousButt), joinUndo);
                SetAction(status(), true);
                return true;
            }
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha preview action failed ({ErrorType}).", exception.GetType().Name);
        }
        var failure = status();
        NoteActorChanged();
        var nativeRestored = hadNativePreview ? glamourer.ApplySavedState(before, hadLookChanges) : glamourer.Cancel();
        var modsRestored = preview.ApplyLayers(previousLayers, brio.Actor);
        var buttRestored = brio.Actor is { } actor ? butt.Preview(actor, previousButt) : butt.Cancel();
        SetAction($"{failure} " + (nativeRestored && modsRestored && buttRestored
            ? "Your previous preview was restored."
            : "Restoration is not confirmed. Use Exit and restore before continuing."), false);
        return false;
    }

    // Reverts every temporary change on the connected actor. Both run even when one fails.
    private bool RestorePreview()
    {
        ClearUndo();
        var modsRestored = preview.Cancel();
        var nativeRestored = glamourer.Cancel();
        var buttRestored = butt.Cancel();
        return modsRestored && nativeRestored && buttRestored;
    }

    // The cleanup in one frame, for test failures and unloading, which cannot wait for a redraw; the player's Exit runs
    // the same two halves with the wait between them (CompleteClose). Interactive exits stop at the first failed step so
    // the user can retry; unloading has no later retry, so it runs every step.
    private bool RestoreAndStop(bool unloading = false)
    {
        var appearanceRestored = RestoreAppearance();
        if (!appearanceRestored && !unloading)
            return false;
        return StopSession(unloading) && appearanceRestored;
    }

    // The exit's first half: the look as it was before the studio. Both run even when one fails.
    private bool RestoreAppearance()
    {
        xmaSearch.Stop();
        xma.Stop();
        if (partnerMod is not null || brio.Partner is not null)
        {
            var partnerRemoved = RemovePartner();
            Trace("cleanup.partner", partnerRemoved, partnerRemoved ? "Partner removed." : "The partner or its collection remains.");
        }
        var previewRestored = preview.Cancel();
        Trace("cleanup.penumbra", previewRestored, previewRestored ? "Temporary settings restored." : "Temporary settings remain active.");

        var nativeRestored = glamourer.Cancel();
        Trace("cleanup.glamourer", nativeRestored, nativeRestored ? "Native appearance restored." : "Native preview remains active.");

        var buttRestored = true;
        if (butt.Shown != butt.Worn)
        {
            buttRestored = butt.Cancel();
            Trace("cleanup.customizeplus", buttRestored, buttRestored ? "Butt size restored." : butt.Status);
        }
        return previewRestored && nativeRestored && buttRestored;
    }

    // The exit's second half: the actor, Chat 2 and GPose as they were.
    private bool StopSession(bool unloading = false)
    {
        var actorStopped = brio.Stop();
        Trace("cleanup.brio", actorStopped, brio.Status);
        if (!actorStopped && !unloading)
            return false;

        chatTwo.Restore();
        Trace("cleanup.chat2", chatTwo.IsRestored, chatTwo.IsRestored ? "Chat 2 state restored." : "Chat 2 state remains changed.");
        if (!chatTwo.IsRestored && !unloading)
            return false;

        var gposeExited = brio.ExitGpose();
        Trace("cleanup.gpose", gposeExited, !gposeExited ? "GPose exit failed." : brio.KeepsGpose ? "GPose kept open as before Sorcha." : "GPose exit requested.");
        return actorStopped && chatTwo.IsRestored && gposeExited;
    }

    private void RequestGpose()
    {
        nextConnectionAttemptFrame = pluginInterface.UiBuilder.FrameCount + ConnectionRetryFrames;
        var requested = brio.EnterGpose();
        waitingForGpose = requested;
        gposeRefusal = requested ? string.Empty : "FFXIV cannot open GPose right now. Sorcha opens as soon as it can.";
        Trace("gpose.enter", requested, requested ? "Native GPose entry requested." : brio.Status);
    }

    private void StartActor()
    {
        nextConnectionAttemptFrame = pluginInterface.UiBuilder.FrameCount + ActorRetryFrames;
        var started = SlowStep.Measure(log, "open.brio-start", brio.Start);
        if (!started)
            return;

        Trace("brio.connect", true, "Exactly one local GPose actor connected.");
        // The reload below already covers every library change recorded while no actor was connected.
        preview.TakeLibraryChanges(out _);
        SlowStep.Measure(log, "open.penumbra-refresh", () => preview.Refresh());
        FileLateTryouts();
        // In the background; the part list says it is loading until the files on disk are read.
        online.Reload();
        SlowStep.Measure(log, "open.glamourer-refresh", () => glamourer.Refresh(brio.Actor));
        SlowStep.Measure(log, "open.recipe-health", RefreshRecipeHealth);
        if (!SlowStep.Measure(log, "open.face-camera", () => brio.ResetView() && brio.FaceCamera()))
        {
            Trace("brio.prepare", false, brio.Status);
            brio.Stop();
            return;
        }

        Trace("brio.prepare", true, "Actor reset and faced toward the active camera.");
        brio.HurryIntoIdle();
        // The actor can reconnect while Saved looks is open; it has no category to frame.
        if (selectedSection != LooksSection)
            SelectCategory(levelCamera: true);
        // Opacity is (studioSettledFrame - frame) / StudioTransitionFrames, clamped: black through the hold, then the fade.
        studioSettledFrame = pluginInterface.UiBuilder.FrameCount + ActorSettleFrames + StudioTransitionFrames;
    }

    private bool IsSessionRestored
        => !preview.IsActive &&
           !glamourer.IsActive &&
           !brio.IsActive &&
           !brio.NativeUiHidden &&
           !brio.NativeUiRestorePending &&
           chatTwo.IsRestored;

    private void NoteView(StudioView view)
    {
        if (view == drawnView)
            return;
        drawnView = view;
        Trace("view", true, $"{view} at frame {pluginInterface.UiBuilder.FrameCount}.");
        RecordOpenTestView(view);
    }

    private void Trace(string step, bool passed, string detail)
        => log.Information(
            "[Trace {Sequence:000}] {Step} {Outcome}: {Detail}",
            ++traceSequence,
            step,
            passed ? "PASS" : "FAIL",
            detail);

    private AppearanceCategory CurrentCategory => AppearanceSections[selectedSection].Children[selectedCategory];

    // A Character page: the game's own options, no mods (AppearanceSection.GameOptions).
    private bool ShowsGameOptions => selectedSection >= 0 && AppearanceSections[selectedSection].GameOptions;

    // levelCamera: also bring the camera to the part's height (BrioPreview.LevelElevation), only when the studio opens.
    private void SelectCategory(bool levelCamera = false)
    {
        resetOptionsScroll = true;
        optionsScroll.Forget();
        ResetModSelection();
        brio.Frame(CurrentCategory.CameraFrame, levelCamera);
    }

    // Cleanup redraws a previewed GPose actor: the new model stays hidden about 5 frames, then the game fades it in.
    // Revealing right away shows it as a see-through ghost over the restored scene for about a third of a second,
    // so the screen stays black until the model is shown and RedrawRevealFrames later, at most RevealWaitLimitFrames.
    // Without a redraw (no previews, or Sorcha left GPose) the reveal starts at once.
    private bool IsActorReadyForReveal()
    {
        var frame = pluginInterface.UiBuilder.FrameCount;
        if (revealWaitStart == 0)
        {
            revealWaitStart = frame;
            revealSawRedraw = false;
            revealModelShown = 0;
        }
        var shown = brio.IsLocalActorModelShown();
        if (shown == false)
        {
            revealSawRedraw = true;
            revealModelShown = 0;
        }
        else if (revealSawRedraw && revealModelShown == 0)
        {
            revealModelShown = frame;
        }

        var ready = frame >= revealWaitStart + RevealWaitLimitFrames
            || (shown != false && (!revealSawRedraw || frame >= revealModelShown + RedrawRevealFrames));
        if (!ready)
            return false;
        if (revealSawRedraw)
            log.Information("[Redraw] Exit reveal held {Frames} frame(s) for the redrawn actor.", frame - revealWaitStart);
        revealWaitStart = 0;
        return true;
    }

    private float? ExitFadeOpacity
    {
        get
        {
            if (exitFadeEndFrame == 0)
                return null;
            var frame = pluginInterface.UiBuilder.FrameCount;
            return frame < exitFadeEndFrame ? (exitFadeEndFrame - frame) / (float)StudioTransitionFrames : 0f;
        }
    }

    private void DrawBlackTransition(ImGuiViewportPtr viewport, float opacity, bool showStatus = false)
    {
        if (opacity <= 0f)
            return;

        var drawList = ImGui.GetForegroundDrawList(viewport);
        drawList.AddRectFilled(
            viewport.WorkPos,
            viewport.WorkPos + viewport.WorkSize,
            ImGui.GetColorU32(new Vector4(0f, 0f, 0f, Math.Clamp(opacity, 0f, 1f))));

        if (!showStatus)
            return;

        // A refused GPose (crafting, a duty, a cutscene) would otherwise sit under "Preparing studio..." for good.
        var status = closeRequested ? "Restoring your session..." : gposeRefusal.Length > 0 ? gposeRefusal : "Preparing studio...";
        var hint = !closeRequested ? "Esc to exit" : brio.KeepsGpose ? "Returning to GPose" : "Leaving GPose";
        var center = viewport.WorkPos + viewport.WorkSize / 2f;
        var statusSize = ImGui.CalcTextSize(status);
        var hintSize = ImGui.CalcTextSize(hint);
        drawList.AddText(
            new Vector2(center.X - statusSize.X / 2f, center.Y - statusSize.Y),
            ImGui.GetColorU32(new Vector4(0.91f, 0.90f, 0.88f, 1f)),
            status);
        drawList.AddText(
            new Vector2(center.X - hintSize.X / 2f, center.Y + hintSize.Y),
            ImGui.GetColorU32(new Vector4(0.50f, 0.47f, 0.54f, 1f)),
            hint);
    }
}
