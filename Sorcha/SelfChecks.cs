namespace Sorcha;

#if DEBUG
// The one list of deterministic offline checks. Debug builds run it when the plugin loads, and
// tools\Invoke-SorchaOfflineChecks.ps1 runs it without the game. Each check throws on failure.
// Add a new module's SelfCheck here; nothing else needs to know about it.
internal static class SelfChecks
{
    public static void RunAll()
    {
        RecipeStore.SelfCheck();
        LookOrder.SelfCheck();
        LookByName.SelfCheck();
        EmoteAudio.SelfCheck();
        SizeBoost.SelfCheck();
        ButtSize.SelfCheck();
        LookPicture.SelfCheck();
        ModelTransformGap.SelfCheck();
        FrameAudit.SelfCheck();
        StudioLayout.SelfCheck();
        StableScroll.SelfCheck();
        StudioTheme.WorkingSelfCheck();
        StageInput.SelfCheck();
        CameraFit.SelfCheck();
        AppearancePlan.SelfCheck();
        LayerGroups.SelfCheck();
        ModCatalog.SelfCheck();
        PickerFilter.SelfCheck();
        CompanionCatalog.SelfCheck();
        GlamourerPreview.SelfCheck();
        NativePalette.SelfCheck();
        PenumbraPreview.SelfCheck();
        BrioPoseJson.SelfCheck();
        PosePack.SelfCheck();
        CmToolPose.SelfCheck();
        PosePlacements.SelfCheck();
        PoseNames.SelfCheck();
        CoupleTestOptions.SelfCheck();
        ModPackage.SelfCheck();
        TattooBuilder.SelfCheck();
        PenumbraTextureCodec.SelfCheck();
        DawntrailHair.SelfCheck();
        TryoutLedger.SelfCheck();
        HeliosphereLink.SelfCheck();
        LinkHosts.SelfCheck();
        HeliosphereBuild.SelfCheck();
        TrelloCard.SelfCheck();
        MegaLink.SelfCheck();
        MegaCrypto.SelfCheck();
        MegaClient.SelfCheck();
        LinkedFiles.SelfCheck();
        DriveLink.SelfCheck();
        DriveClient.SelfCheck();
        PatreonLink.SelfCheck();
        PatreonClient.SelfCheck();
        ModSources.SelfCheck();
        OnlineCatalog.SelfCheck();
        GlamourDresserIndex.SelfCheck();
        BodyMods.SelfCheck();
        BodyFit.SelfCheck();
        BareBodyFiles.SelfCheck();
        XmaSearch.SelfCheck();
        XmaAccount.SelfCheck();
        XmaSignInRules.SelfCheck();
        GearSlots.SelfCheck();
        ReshapedModels.SelfCheck();
        GearCover.SelfCheck();
        PreviewCheck.SelfCheck();
        AnimationLayout.SelfCheck();
        PartnerLook.SelfCheck();
        SharedLook.SelfCheck();
        SharedLookPlan.SelfCheck();
        SharedModMatch.SelfCheck();
        SharedPageChecks.SelfCheck();
        SharedTarget.SelfCheck();
        SharedDownload.SelfCheck();
        CharacterHeight.SelfCheck();
        ModRequirements.SelfCheck();
        SiteText.SelfCheck();
        PictureSize.SelfCheck();
        OnlineCache.SelfCheck();
        OnlineLibrary.SelfCheck();
        NativeColors.SelfCheck();
        SorchaWindow.SelfCheck();
        SorchaWindow.TransitionSelfCheck();
    }
}
#endif
