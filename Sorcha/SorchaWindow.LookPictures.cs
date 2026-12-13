using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using static Sorcha.StudioTheme;

namespace Sorcha;

// Saved looks' pictures (LookPicture): the game's frame without Sorcha's panels (Dalamud captures it before ImGui
// draws), cropped around the character, shrunk and written as recipes\<id>.jpg. Three moments take one:
// - Keep this look, once the actor has settled with its outfit shown after the click (AdvanceKeepLook): the studio
//   closes once the look is worn, so the frame is taken before the save and written once it has named the look
//   (keptLookCapture).
// - On Saved looks, for the worn look without a picture (looks kept before pictures existed, too soon after a change
//   or on a part that hid the outfit), once the worn look has been drawn (LookPictureDelayFrames after a Wear there)
//   and only while no studio preview sits on top of it.
// - A partner look (a copied character, never worn on the player) without a picture, once the studio's partner wears it
//   and has played its emote or pose for LookPictureSettleFrames with its outfit shown, cropped around the partner. At
//   its save the character is only somewhere in the GPose scene, too small or hidden for a picture; with a partner the
//   studio's camera frames the pair. The actor may stand in front of it in a close couple pose.
// Every change redraws the actor, which then stays hidden for a few frames and fades back in, so a picture taken right
// after a change would show the scene without the character. A frame is taken only once
// the last change is LookPictureSettleFrames old and the model is shown, and never while the outfit is hidden for
// Skin or Tattoos, since the look keeps its gear (LookFrameSettled); else none is. A picture is framed as the part
// on screen was.
internal sealed partial class SorchaWindow
{
    // About 1.5 s: past a wear's redraw (hidden 10 to 18 frames) and the game's fade back in.
    private const ulong LookPictureDelayFrames = 90;
    // A redraw starts within a few frames of a change, hides the model about 5 frames and fades it in over about 16.
    private const ulong LookPictureSettleFrames = 45;

    private Task<IDalamudTextureWrap>? keptLookCapture;
    private (string Id, ulong Frame)? lookPictureDue;
    // The frame of the last change to the actor (RunPreview, Undo, a wear), for LookFrameSettled.
    private ulong actorChangedFrame;
    // Looks whose picture this session already took, so the worn look is not taken again while its file is written.
    private readonly HashSet<string> lookPicturesTaken = new(StringComparer.Ordinal);

    private void NoteActorChanged() => actorChangedFrame = pluginInterface.UiBuilder.FrameCount;

    private bool LookFrameSettled => ActorSettled && !glamourer.IsBare;

    // The last change is LookPictureSettleFrames old and the model is shown, whatever the actor wears.
    private bool ActorSettled
        => pluginInterface.UiBuilder.FrameCount >= actorChangedFrame + LookPictureSettleFrames && brio.IsLocalActorModelShown() == true;

    private Task<IDalamudTextureWrap>? CaptureLookFrame()
        => LookFrameSettled ? CaptureFrameAround(brio.CharacterScreenX()) : null;

    // screenX: where the character stands, in ImGui's coordinates, or null for the stage's middle.
    private Task<IDalamudTextureWrap>? CaptureFrameAround(float? screenX)
    {
        try
        {
            var viewport = ImGui.GetMainViewport();
            var centerX = (screenX ?? stageCenterX ?? viewport.Pos.X + viewport.Size.X / 2f) - viewport.Pos.X;
            var (uv0, uv1) = LookPicture.Crop(viewport.Size, centerX);
            return textureProvider.CreateFromImGuiViewportAsync(
                new ImGuiViewportTextureArgs { ViewportId = viewport.ID, TakeBeforeImGuiRender = true, Uv0 = uv0, Uv1 = uv1 },
                "Sorcha look picture");
        }
        catch (Exception exception)
        {
            log.Warning("Sorcha could not capture a look picture ({ErrorType}).", exception.GetType().Name);
            return null;
        }
    }

    // Shrinks and writes the captured frame in the background, then lets the frame go. A failure only costs the picture.
    private void SaveLookPicture(Task<IDalamudTextureWrap>? capture, string id)
    {
        if (capture is null)
            return;
        lookPicturesTaken.Add(id);
        var path = recipeStore.PicturePath(id);
        _ = Task.Run(async () =>
        {
            try
            {
                using var frame = await capture.ConfigureAwait(false);
                using var picture = await textureProvider.CreateFromExistingTextureAsync(frame,
                    new TextureModificationArgs { NewWidth = LookPicture.Width, NewHeight = LookPicture.Height }, leaveWrapOpen: true).ConfigureAwait(false);
                var jpeg = textureReadback.GetSupportedImageEncoderInfos().FirstOrDefault(codec => codec.MimeTypes.Contains("image/jpeg"))
                    ?? throw new NotSupportedException("No JPEG encoder.");
                await textureReadback.SaveToFileAsync(picture, jpeg.ContainerGuid, path,
                    new Dictionary<string, object> { ["ImageQuality"] = 0.9f }, leaveWrapOpen: true).ConfigureAwait(false);
                drawablePictures.Forget(path);
            }
            catch (Exception exception)
            {
                log.Warning("Sorcha could not save a look picture ({ErrorType}).", exception.GetType().Name);
            }
        });
    }

    private static void DropCapture(Task<IDalamudTextureWrap>? capture)
        => capture?.ContinueWith(done => done.Result.Dispose(), TaskContinuationOptions.OnlyOnRanToCompletion);

    // After a wear from Saved looks: the worn look's picture waits until it is drawn (AdvanceLookPicture).
    private void NoteWornLookPicture(AppearanceRecipe recipe)
    {
        if (isOpen && wear.WornRecipeId == recipe.Id)
            lookPictureDue = (recipe.Id, pluginInterface.UiBuilder.FrameCount + LookPictureDelayFrames);
    }

    // Runs every studio frame: on Saved looks, takes the worn look's missing picture.
    private void AdvanceLookPicture()
    {
        if (!isOpen || closeRequested || !brio.IsActive || selectedSection != LooksSection || wear.WornRecipeId is not { } id)
            return;
        if (lookPictureDue is { } due && (due.Id != id || pluginInterface.UiBuilder.FrameCount < due.Frame))
            return;
        // A preview on top of the worn look would end up in its picture.
        if (HasLookToKeep || lookPicturesTaken.Contains(id) || drawablePictures.State(recipeStore.PicturePath(id)) != PictureCheck.Refused)
            return;
        if (CaptureLookFrame() is not { } capture)
            return;
        lookPictureDue = null;
        lookPicturesTaken.Add(id);
        SaveLookPicture(capture, id);
    }

    // Runs every studio frame: takes the missing picture of a partner look a partner wears, once it has settled; one a frame.
    private void AdvancePartnerLookPicture()
    {
        if (!isOpen || closeRequested)
            return;
        foreach (var partner in cast)
        {
            if (partner.Stage != PartnerStage.Dancing || partner.Bare || partner.PictureLookId is not { } id
                || pluginInterface.UiBuilder.FrameCount < partner.StageFrame + LookPictureSettleFrames
                || lookPicturesTaken.Contains(id) || drawablePictures.State(recipeStore.PicturePath(id)) != PictureCheck.Refused)
                continue;
            if (!brio.IsPartnerDrawn(partner.Character) || brio.PartnerScreenX(partner.Character) is not { } screenX || CaptureFrameAround(screenX) is not { } capture)
                continue;
            lookPicturesTaken.Add(id);
            SaveLookPicture(capture, id);
            Trace("partner.look.picture", true, "The partner look's picture was taken from the studio's partner.");
            return;
        }
    }

    // The picture at the start of a look's row, or the look icon on a plain frame while it has none.
    private void DrawLookPicture(string id, Vector2 start, Vector2 size)
    {
        var scale = ImGuiHelpers.GlobalScale;
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(start, start + size, ImGui.GetColorU32(Surface), ThemeRounding * scale);
        if (GetTexture(recipeStore.PicturePath(id))?.GetWrapOrDefault() is { } picture)
        {
            draw.AddImageRounded(picture.Handle, start, start + size, Vector2.Zero, Vector2.One, 0xFFFFFFFF, ThemeRounding * scale);
            return;
        }
        // Large and dim, like a card without a picture (SorchaWindow.ModBrowser.cs, DrawCardPicture).
        DrawIconCentered(draw, FontAwesomeIcon.User, start + size / 2f, ImGui.GetColorU32(Muted with { W = 0.4f }),
            MathF.Min(ImGui.GetFontSize() * 2f, size.X * 0.5f));
    }
}
