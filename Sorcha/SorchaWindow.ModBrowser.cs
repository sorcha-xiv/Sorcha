using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility;
using Glamourer.Api.Enums;
using static Sorcha.AppearanceNavigation;
using static Sorcha.StudioTheme;

namespace Sorcha;

// Installed-mod cards and the shared card grid, option groups and affected gear. The part list
// (SorchaWindow.PartList.cs) shows these cards on its Installed tab and online ones on its XIV Mod Archive tab;
// Current look (SorchaWindow.CurrentLook.cs) draws the layer stack.
internal sealed partial class SorchaWindow
{
    // The selected mod's affected items, gear and options; changing gear or options previews it again. Installed and
    // online cards both show it in the details panel (SorchaWindow.Selection.cs), with Remove for a tried mod. siblings:
    // the other installed versions of the online bundle shown (DrawEmoteDetail).
    private void DrawModDetail(ModChoice selected, IReadOnlyList<ModChoice> siblings)
    {
        // The Gear rows below name the same items, so the line shows only for mods without gear, such as hair or
        // tattoos, where it is the one place that says what the mod changes. A body mod's items are the invisible pieces
        // it reshapes (LoadModGear), which say nothing to the player.
        if (!ReferenceEquals(gearLayers, preview.ActiveLayers) && preview.Requirements.ContainsKey(selected.Directory))
            LoadModGear(selected);
        if (!DrawEmoteDetail(selected, siblings) && modEquipment.Count == 0 && !IsBodyMod(selected))
            DrawAffectedItems(selected);
        DrawModGameChoice(selected);
        var equipmentChanged = DrawModEquipment(selected);
        DrawWearAlone(selected);
        DrawBodyFit(selected);
        DrawPreviewProblem(selected);
        if (DrawModOptions() || equipmentChanged)
            PreviewMod(selected);
        DrawTryoutRemoval(selected);
    }

    // baseMod: the mod to put under it. Without one, a mod that needs another and has none under it brings it
    // (BaseToBring), so its preview never shows broken while the mod it needs is installed; one not installed is got
    // (GetNeeded).
    private bool PreviewMod(ModChoice mod, ModChoice? baseMod = null)
    {
        var companion = CompanionCatalog.Pick(mod.Companions, CompanionPart, brio.ShownCompanion);
        if (companion is not null && !brio.CanShowCompanion)
        {
            SetAction(brio.CompanionUnavailable, false);
            return false;
        }
        if (companion is not null && companion.Part != CompanionPart)
            OpenModCard(mod);
        SelectMod(mod);
        if (CompanionPart != ModCategory.None && companion is null && brio.ShownCompanion is null)
        {
            SetAction("Penumbra could not identify the companion. Pick the model this mod replaces first.", false);
            return false;
        }
        baseMod ??= BaseToBring(mod);
        if (baseMod is not null)
        {
            // The gear, hairstyle and ears below are read as with the base already under the mod.
            requirement = RequirementOf(mod) with { ShownBase = baseMod };
            LoadModGear(mod);
        }
        // A recolor over a base has the base's gear (SorchaWindow.Requirements.cs).
        if ((mod.Categories & ModCategory.Clothing) != 0 && modEquipment.Count == 0 && !IsBodyMod(mod) && RequirementOf(mod).ShownBase is null)
        {
            SetAction("Penumbra did not identify usable equipment for this mod. Its gear cannot be chosen automatically.", false);
            return false;
        }

        var gear = selectedEquipment.Values.ToArray();
        var slots = modEquipment.Select(item => item.Slot).Distinct().ToArray();
        var kept = slots.Where(slot => !selectedEquipment.ContainsKey(slot)).ToArray();
        var required = RequiredHairstyle(mod);
        var earShape = RequiredEarShape(mod);
        var leftovers = LeftoverGear(mod, gear, slots);
        var captured = CaptureSwitch(mod, [.. slots, .. leftovers.Select(left => left.Slot)], required, earShape);
        var bringsBase = baseMod is not null && !IsLayered(baseMod.Directory);
        var status = string.Empty;
        var previewed = RunPreview(() =>
        {
            // A row switched to Keep your own after an earlier preview gets the look's gear back.
            if (!PutBackKept(mod, kept))
            {
                status = glamourer.Status;
                return false;
            }
            foreach (var item in gear)
            {
                if (glamourer.Preview(item))
                    continue;
                status = glamourer.Status;
                return false;
            }
            foreach (var left in leftovers)
            {
                if (glamourer.PutBack(left))
                    continue;
                status = glamourer.Status;
                return false;
            }
            if (required is { } hairstyle && !glamourer.PreviewHairstyle(hairstyle))
            {
                status = glamourer.Status;
                return false;
            }
            if (earShape is { } ears && !glamourer.PreviewEarShape(ears))
            {
                status = glamourer.Status;
                return false;
            }
            var applied = baseMod is null
                ? preview.Preview(mod, BuildSelectedOptions(), brio.Actor)
                : preview.PreviewOver(mod, BuildSelectedOptions(), baseMod, brio.Actor);
            status = preview.Status;
            if (applied && companion is not null && !ChangeCompanion(companion))
            {
                status = brio.Status;
                return false;
            }
            return applied;
        }, () => status);
        if (previewed)
        {
            RememberSwitch(mod, captured, gear, leftovers);
            if (bringsBase && previewSwitches.TryGetValue(mod.Directory, out var known))
                known.BroughtBase = baseMod!.Directory;
            GetNeeded(mod);
            WantFit(mod);
            QueueModEmote(mod);
        }
        if (baseMod is not null)
        {
            requirement = null;
            LoadModGear(mod);
        }
        return previewed;
    }

    private bool ToggleMod(ModChoice mod)
    {
        SelectMod(mod);
        return IsPreviewed(mod)
            ? RemoveMod(mod.Directory)
            : PreviewMod(mod);
    }

    // Each slot's item, with its two dye swatches at the right (SorchaWindow.Dyes.cs). True when an item was switched.
    // Keep your own, first in each list, leaves the player's gear in that slot, so a preview can put on only some of the
    // mod's pieces, such as its boots; Penumbra changes only the files of the mod's items, so the other slots show the
    // player's gear unmodded. A kept row has no swatches: the dyes there are the player's.
    private bool DrawModEquipment(ModChoice mod)
    {
        if (modEquipment.Count == 0)
            return false;
        ImGui.Spacing();
        ImGui.TextColored(AccentGold, "GEAR");
        var changed = false;
        var swatch = ImGui.GetFrameHeight();
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        foreach (var group in modEquipment.GroupBy(item => item.Slot))
        {
            // AppearancePlan.ChooseEquipment picks one item for every slot not kept.
            var kept = !selectedEquipment.TryGetValue(group.Key, out var selected);
            ImGui.PushID($"Gear{group.Key}");
            ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X - 2f * (swatch + spacing));
            var shown = !kept ? selected!.Name : glamourer.WornItem(group.Key)?.Name is { Length: > 0 } own ? $"Your own: {own}" : "Your own";
            if (ImGui.BeginCombo("##Item", shown))
            {
                CloseOnEscape();
                BeginChoiceSearch(group.Count());
                if (ImGui.Selectable("Keep your own##Own", kept) && !kept)
                {
                    selectedEquipment.Remove(group.Key);
                    KeepOwnGear(mod, group.Key, true);
                    changed = true;
                }
                NativeItem? picked = null, last = null;
                foreach (var item in group)
                {
                    if (!ChoiceShows(item.Name))
                        continue;
                    last = item;
                    if (ImGui.Selectable($"{item.Name}##{item.Id}", !kept && selected!.Id == item.Id))
                        picked = item;
                }
                if (ChoiceEntered)
                {
                    picked = last;
                    ImGui.CloseCurrentPopup();
                }
                if (picked is not null)
                {
                    selectedEquipment[group.Key] = picked;
                    KeepOwnGear(mod, group.Key, false);
                    changed = true;
                }
                ImGui.EndCombo();
            }
            else if (ImGui.IsItemHovered())
            {
                ImGui.SetTooltip(kept
                    ? "Your own gear stays here"
                    : "Pick Keep your own to keep your gear here");
            }
            if (!kept)
            {
                ImGui.SameLine();
                DrawDyeSwatches(selected!, 2, swatch, ImGuiHelpers.GlobalScale, mod);
            }
            ImGui.PopID();
        }
        return changed;
    }

    private void KeepOwnGear(ModChoice mod, ApiEquipSlot slot, bool keep)
    {
        if (!keptGear.TryGetValue(mod.Directory, out var slots))
            keptGear[mod.Directory] = slots = [];
        if (keep)
            slots.Add(slot);
        else
            slots.Remove(slot);
    }

    // Also puts back the gear and hairstyle the mod's preview switched (SorchaWindow.PreviewSwitches.cs).
    // A fit of the mod leaves with it: it holds only the mod's refitted models, which draw without the mod's materials.
    // So do the mods it leaves without their base, and the base it brought (LeavingWith).
    private bool RemoveMod(string directory)
    {
        var status = string.Empty;
        var layers = preview.ActiveLayers;
        var leaving = LeavingWith(directory);
        var left = layers.Where(layer => !leaving.Contains(layer.ModDirectory, StringComparer.OrdinalIgnoreCase) && !IsFitOfAny(layer, layers, leaving)).ToArray();
        // What a base brought by a preview or a fit switched is on the record of the mod over the base or fitted.
        var switched = layers.Where(layer => leaving.Contains(layer.ModDirectory) && !IsFitOfAny(layer, layers, leaving)
            && !leaving.Any(over => previewSwitches.TryGetValue(over, out var known)
                && known.BroughtBase is { } brought && IsSelectedMod(brought, layer.ModDirectory))).Select(layer => layer.ModDirectory).ToArray();
        foreach (var gone in switched)
            RememberWornSwitch(gone);
        var held = HeldBy(left);
        return RunPreview(() =>
        {
            var removed = preview.ApplyLayers(left, brio.Actor, "Mod removed from this preview.");
            status = preview.Status;
            if (removed && !switched.All(gone => PutBackSwitch(gone, held)))
            {
                status = glamourer.Status;
                return false;
            }
            return removed;
        }, () => status);
    }

    // Cards two to a row (one in a narrow panel), every card the same size whether it has a picture or not, so rows never
    // change height as pictures arrive or pages turn. Pictures are 16:9, the shape of XIV Mod Archive's thumbnails
    // (355x200) and page pictures, so a site picture shows whole. Nothing is drawn between rows: a card's details open in
    // the panel beside the list.
    private static void DrawCardGrid<T>(
        IReadOnlyList<T> items,
        float scale,
        Func<T, float, float, float, bool> drawCard,
        Action<T> clicked)
    {
        var (columns, cardWidth, pictureHeight) = CardGrid(scale);
        for (var index = 0; index < items.Count; index++)
        {
            if (drawCard(items[index], cardWidth, pictureHeight, scale))
                clicked(items[index]);

            if ((index + 1) % columns != 0 && index + 1 < items.Count)
                ImGui.SameLine();
        }
    }

    // The grid's columns, card width and picture height at the cursor. Every grid is drawn in a StableScroll child, whose
    // scrollbar sits in the panel's padding, so the cards take the panel's whole content width.
    private static (int Columns, float CardWidth, float PictureHeight) CardGrid(float scale)
    {
        var room = ImGui.GetContentRegionAvail().X;
        var columns = room < 310f * scale ? 1 : 2;
        var cardWidth = (room - (columns - 1) * ImGui.GetStyle().ItemSpacing.X) / columns;
        return (columns, cardWidth, cardWidth * 9f / 16f);
    }

    // Like an online card: the card's click opens its details, its icon previews it or takes it off.
    private bool DrawModCard(ModChoice mod, float width, float imageHeight, float scale)
    {
        var active = IsPreviewed(mod);
        var progress = UpdateProgress(mod);
        return DrawCard(
            mod.Directory,
            new CardLook(
                mod.Name,
                InstalledPicture(mod),
                mod.Categories,
                active,
                detailsOpen && selectedOnlineKey.Length == 0 && IsSelectedMod(selectedModDirectory, mod.Directory),
                installedSummaries.GetValue(mod.AffectedItems, Summarize),
                progress,
                ActionIcon: progress is not null ? default : active ? FontAwesomeIcon.EyeSlash : FontAwesomeIcon.Eye,
                ActionTooltip: active ? "Take it off your character" : "Preview on your character",
                ActionColor: active ? Success : null,
                PictureComing: InstalledPictureComing(mod)),
            width,
            imageHeight,
            scale,
            () =>
            {
                selectedOnlineKey = string.Empty;
                ToggleInstalled(mod);
            });
    }

    // A card's height for its picture height: the picture, a hairline and one title row. A card has no frame of its own,
    // so the picture takes the card's whole width.
    private static float CardHeight(float imageHeight, float scale)
        => imageHeight + HeightOf(ButtonHeight.Row) + StudioSpacing.Hairline * scale;

    // What one card shows: its picture (or its part's icon), one line of title and, at the title's right, the card's own
    // action (download, preview, take off, versions, open on the site) as an icon whose look is the card's state; there is
    // no badge text. Progress, from 0 to 1, draws a bar along the bottom of the picture. Summary is the hover preview's
    // text under the title (SorchaWindow.CardPreview.cs), and LargePicture, when set, gives the preview a bigger picture
    // than the card's if one is already on disk. Preview false (a card inside the details panel), or any card while a
    // details panel shows, which the preview would cover, shows the title and Summary as a plain tooltip instead. A card
    // has no box: hovering lightens its picture, and an Active (previewed) card's picture gets a green frame, the card
    // whose details are open a gold one.
    // PictureComing: a picture is on its way even though ThumbnailPath is not drawable yet (a site picture still being
    // fetched), so the frame shows the loading spinner rather than the part's icon. ActionChecking: the card's action is
    // not known yet (an XMA mod hosted elsewhere whose page is being read, XmaSearch.IsChecking), so the icon's slot
    // shows a small spinner and the card has no action meanwhile.
    private readonly record struct CardLook(
        string Title,
        string? ThumbnailPath,
        ModCategory Categories,
        bool Active,
        bool Inspecting,
        string Summary,
        float? Progress,
        FontAwesomeIcon ActionIcon = 0,
        string ActionTooltip = "",
        Vector4? ActionColor = null,
        Func<string?>? LargePicture = null,
        bool Preview = true,
        bool PictureComing = false,
        bool ActionChecking = false);

    // Returns true when the card itself was clicked; a click on its action icon runs action instead.
    private bool DrawCard(string id, CardLook look, float width, float imageHeight, float scale, Action? action = null)
    {
        ImGui.PushID(id);
        ImGui.BeginGroup();
        var start = ImGui.GetCursorScreenPos();
        var size = new Vector2(width, CardHeight(imageHeight, scale));
        var rowHeight = HeightOf(ButtonHeight.Row);
        var imageStart = start;
        var imageSize = new Vector2(width, imageHeight);
        var rowTop = imageStart.Y + imageHeight + StudioSpacing.Hairline * scale;
        var hasAction = look.ActionIcon != 0 && action is not null;
        var draw = ImGui.GetWindowDrawList();
        // Read before the card's items, so the hover look comes from the pointer rather than from the surface button.
        var hovering = ImGui.IsWindowHovered() && ImGui.IsMouseHoveringRect(start, start + size);
        DrawCardPicture(draw, look, imageStart, imageSize, scale);
        if (hovering)
            draw.AddRectFilled(imageStart, imageStart + imageSize, ImGui.GetColorU32(CardHoverTint), CardPictureRounding * scale);
        if (look.Active || look.Inspecting)
            draw.AddRect(imageStart, imageStart + imageSize, ImGui.GetColorU32(look.Active ? Success : AccentGold), CardPictureRounding * scale, ImDrawFlags.None, 1.5f * scale);
        // The title starts at the picture's left edge; the action icon's square ends at its right edge.
        var iconLeft = start.X + width - rowHeight;
        var titleLeft = imageStart.X;
        var titleRight = hasAction || look.ActionChecking ? iconLeft - StudioSpacing.Tight * scale : start.X + width;
        var title = FitText(look.Title, titleRight - titleLeft);
        draw.AddText(new Vector2(titleLeft, rowTop + (rowHeight - ImGui.GetTextLineHeight()) / 2f),
            ImGui.GetColorU32(hovering ? AccentGoldBright : ImGui.GetStyle().Colors[(int)ImGuiCol.Text]), title);
        // ImGui 1.88 gives the pointer to the first of two overlapping items, so the icon is submitted before the card's
        // surface: over the icon only the icon reacts, anywhere else on the card the card does. IsItemHovered does not
        // follow that rule, so the card's own hover leaves the icon out by hand.
        var iconHovered = false;
        if (hasAction)
        {
            ImGui.SetCursorScreenPos(new Vector2(iconLeft, rowTop));
            if (IconButton(look.ActionIcon, look.ActionTooltip, look.ActionColor ?? AccentGoldBright))
                action!();
            iconHovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
        }
        else if (look.ActionChecking)
        {
            DrawPictureSpinner(draw, new Vector2(iconLeft, rowTop), new Vector2(rowHeight), scale,
                "##ActionWait", ActionSpinnerRadius);
        }
        ImGui.SetCursorScreenPos(start);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 0f);
        ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, Vector4.Zero);
        var clicked = SurfaceButton("##Card", size);
        var hovered = ImGui.IsItemHovered() && !iconHovered;
        ImGui.PopStyleColor(3);
        ImGui.PopStyleVar();
        ImGui.EndGroup();
        // While a details panel shows, the preview would cover it, so cards show the plain tooltip then.
        if (hovered && look.Preview && ShownDetails() is null)
            HoverCard(id, look, start.Y, scale);
        else if (hovered)
            ImGui.SetTooltip(look.Summary.Length > 0 ? $"{look.Title}\n{look.Summary}" : look.Title);
        ImGui.PopID();
        return clicked;
    }

    // Unscaled. The corner radius of a card's picture, which its hover tint and state frame follow.
    private const float CardPictureRounding = 4f;

    // Laid over a hovered card's picture; a card has no surface of its own to light up.
    private static readonly Vector4 CardHoverTint = new(1f, 1f, 1f, 0.08f);

    // The card's picture cropped to fill the frame (while it loads, a spinner on a surface-colored frame, which stands out
    // from the panel around a boxless card; without one, its part's icon) and, while a download runs, its progress bar along the bottom. The details panel draws its picture the same way.
    private void DrawCardPicture(ImDrawListPtr draw, CardLook look, Vector2 imageStart, Vector2 imageSize, float scale)
    {
        if (GetTexture(look.ThumbnailPath)?.GetWrapOrDefault() is { } wrap)
        {
            var tint = DrawPictureArrival(draw, imageStart, imageSize, scale, CardPictureRounding * scale);
            var (uv0, uv1) = CoverUvs(wrap.Size, imageSize);
            draw.AddImageRounded(wrap.Handle, imageStart, imageStart + imageSize, uv0, uv1, tint, CardPictureRounding * scale);
        }
        else if (look.PictureComing || PictureLoading(look.ThumbnailPath))
        {
            draw.AddRectFilled(imageStart, imageStart + imageSize, ImGui.GetColorU32(Surface), CardPictureRounding * scale);
            DrawPictureSpinner(draw, imageStart, imageSize, scale);
        }
        else
        {
            ClearPictureWait();
            draw.AddRectFilled(imageStart, imageStart + imageSize, ImGui.GetColorU32(Surface), CardPictureRounding * scale);
            // Large and dim: at text size and full gold, most Clothes cards would read as an empty frame with a stray
            // mark. The icon font is drawn at about twice its size, which stays sharp enough this dim.
            var icon = AppearanceSections.FirstOrDefault(section => section.Children.Any(category => (look.Categories & category.Category) != 0))?.Icon ?? FontAwesomeIcon.Cubes;
            DrawIconCentered(draw, icon, imageStart + imageSize / 2f, ImGui.GetColorU32(AccentGold with { W = 0.3f }),
                MathF.Min(ImGui.GetFontSize() * 2.2f, imageSize.Y * 0.4f));
        }
        if (look.Progress is { } progress)
        {
            var barStart = imageStart + new Vector2(0f, imageSize.Y - 5f * scale);
            draw.AddRectFilled(barStart, imageStart + imageSize, ImGui.GetColorU32(PictureBacking));
            draw.AddRectFilled(barStart, barStart + new Vector2(imageSize.X * Math.Clamp(progress, 0f, 1f), 5f * scale), ImGui.GetColorU32(AccentGold));
        }
    }

    private static (Vector2 Uv0, Vector2 Uv1) CoverUvs(Vector2 source, Vector2 destination)
    {
        if (source.X <= 0f || source.Y <= 0f || destination.X <= 0f || destination.Y <= 0f)
            return (Vector2.Zero, Vector2.One);

        var sourceAspect = source.X / source.Y;
        var destinationAspect = destination.X / destination.Y;
        if (sourceAspect > destinationAspect)
        {
            var visibleWidth = destinationAspect / sourceAspect;
            var margin = (1f - visibleWidth) / 2f;
            return (new Vector2(margin, 0f), new Vector2(1f - margin, 1f));
        }

        var visibleHeight = sourceAspect / destinationAspect;
        var verticalMargin = (1f - visibleHeight) / 2f;
        return (new Vector2(0f, verticalMargin), new Vector2(1f, 1f - verticalMargin));
    }

    private static bool IsSelectedMod(string selectedDirectory, string candidateDirectory)
        => string.Equals(selectedDirectory, candidateDirectory, StringComparison.OrdinalIgnoreCase);

    // True when the installed mod is one of the studio's preview layers. A loop, not Any with a lambda: every card asks
    // every frame.
    private bool IsPreviewed(ModChoice? mod)
    {
        if (mod is null)
            return false;
        var layers = preview.ActiveLayers;
        for (var index = 0; index < layers.Count; index++)
        {
            if (IsSelectedMod(layers[index].ModDirectory, mod.Directory))
                return true;
        }
        return false;
    }

#if DEBUG
    internal static void SelfCheck()
    {
        FitLeftSelfCheck();
        var wide = CoverUvs(new Vector2(200f, 100f), new Vector2(100f));
        var tall = CoverUvs(new Vector2(100f, 200f), new Vector2(100f));
        var invalid = CoverUvs(Vector2.Zero, new Vector2(100f));
        if (!NearlyEqual(wide.Uv0, new Vector2(0.25f, 0f)) ||
            !NearlyEqual(wide.Uv1, new Vector2(0.75f, 1f)) ||
            !NearlyEqual(tall.Uv0, new Vector2(0f, 0.25f)) ||
            !NearlyEqual(tall.Uv1, new Vector2(1f, 0.75f)) ||
            invalid != (Vector2.Zero, Vector2.One) ||
            Summarize(["A", "B"]) != "A, B" ||
            Summarize(["A", "B", "C", "D", "E"]) != "A, B, C +2" ||
            PageCount(0) != 1 ||
            PageCount(CardsPerPage) != 1 ||
            PageCount(CardsPerPage + 1) != 2 ||
            LookName([]) != string.Empty ||
            LookName([new("a", " Hair ", true, []), new("b", "Off", false, [])]) != "Hair" ||
            LookName([new("a", "Hair", true, []), new("b", "Tattoo", true, [])]) != "Hair + Tattoo" ||
            LookName([new("a", "Hair", true, []), new("b", "Sorcha bust size", true, []), new("c", SizeBoost.Height.ModName, true, [])]) != "Hair" ||
            LookName([new("a", "Hair", true, []), new("b", "Tattoo", true, []), new("c", "Ears", true, [])]) != "Hair + 2 more" ||
            CopyName("Hair + 2 more") != "Hair + 2 more copy" ||
            CopyName(new string('a', RecipeStore.MaxNameLength)) != new string('a', RecipeStore.MaxNameLength - 5) + " copy" ||
            !IsSelectedMod("Hair/Example", "hair/example") ||
            IsSelectedMod("Hair/Example", "Hair/Other"))
        {
            throw new InvalidOperationException("Sorcha's UI helper self-check failed.");
        }

        RecipeLayer[] layers = [new("top", "Top", true, []), new("low", "Low", true, []), new("other", "Other", true, [])];
        LayerConflict[] conflicts = [new(0, 1, ["Body"])];
        var files = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["TOP"] = 4, ["low"] = 0, ["other"] = 0 };
        if (HiddenLayerNote(0, layers, conflicts, files) is not null ||
            HiddenLayerNote(1, layers, conflicts, files) != "Hidden by Top" ||
            HiddenLayerNote(2, layers, conflicts, files) != "Not on screen right now" ||
            HiddenLayerNote(1, layers, conflicts, null) is not null ||
            HiddenLayerNote(1, layers, conflicts, new Dictionary<string, int>()) is not null)
        {
            throw new InvalidOperationException("Sorcha's hidden-layer note self-check failed.");
        }

        // A fit in the original's place shows the original; with both hidden, only the other mod is named.
        RecipeLayer[] fitted = [new("top", "Top", true, []), new("fit", BodyFit.ModName("Dress", "Rue+ M", "RueXB+", ["Small"]), true, []), new("dress", "Dress", true, [])];
        LayerConflict[] overDress = [new(1, 2, ["Body"]), new(0, 2, ["Body"])];
        if (HiddenLayerNote(2, fitted, overDress, new Dictionary<string, int> { ["top"] = 0, ["fit"] = 2, ["dress"] = 0 }) is not null ||
            HiddenLayerNote(2, fitted, overDress, new Dictionary<string, int> { ["top"] = 4, ["fit"] = 0, ["dress"] = 0 }) != "Hidden by Top")
        {
            throw new InvalidOperationException("A fit was taken for a mod that hides its original.");
        }
    }

    private static bool NearlyEqual(Vector2 left, Vector2 right)
        => Vector2.DistanceSquared(left, right) < 0.000001f;
#endif

    // The only way a picture file reaches the texture loader: its pixel size is checked first (DrawablePictures).
#pragma warning disable RS0030 // The one call to GetFromFile (BannedSymbols.txt).
    private ISharedImmediateTexture? GetTexture(string? path)
        => string.IsNullOrEmpty(path) || drawablePictures.State(path) != PictureCheck.Allowed ? null : textureProvider.GetFromFile(path);
#pragma warning restore RS0030

    private bool MatchesSearch(ModChoice mod)
    {
        var search = partSearch.Trim();
        return search.Length == 0
            || mod.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
            || mod.Directory.Contains(search, StringComparison.OrdinalIgnoreCase);
    }

    private bool MatchesCategory(ModChoice mod)
        => OnPart && (mod.Categories & CurrentCategory.Category) != 0;

    private void SelectMod(ModChoice mod)
    {
        if (IsSelectedMod(selectedModDirectory, mod.Directory))
            return;

        selectedModDirectory = mod.Directory;
        removeArmedDirectory = string.Empty;
        removeRefused = null;
        selectedOptions.Clear();
        modOptionGroups = preview.GetOptions(mod);
        modOptionDefaults = preview.OptionDefaults(mod);
        // A mod in the stack (the worn look's too) opens with its options there, so a dye or gear change keeps them.
        var layer = preview.ActiveLayers.FirstOrDefault(layer => IsSelectedMod(layer.ModDirectory, mod.Directory));
        if (layer is not null)
            foreach (var option in layer.Options)
                selectedOptions[option.Key] = new HashSet<string>(option.Value, StringComparer.Ordinal);
        else
        {
            if ((mod.Categories & ModCategory.Emotes) != 0)
            {
                if (mod.EmoteIds.Length > 0)
                    foreach (var (group, options) in EmoteAudio.TurnOn(modOptionGroups.Select(group => new EmoteAudio.Group(group.Name,
                        group.Type == Penumbra.Api.Enums.GroupType.Single, group.Options, modOptionDefaults.GetValueOrDefault(group.Name) ?? []))))
                        selectedOptions[group] = new HashSet<string>(options, StringComparer.Ordinal);
                // An emote mod whose defaults turn on none of its animations would preview the game's own emote.
                foreach (var (group, options) in preview.FirstAnimationsOf(mod))
                    selectedOptions.TryAdd(group, new HashSet<string>(options, StringComparer.Ordinal));
            }
            // Likewise a gear mod whose defaults turn on none of its models (each body's model an option of a group that
            // starts on None) would preview the game's own gear.
            foreach (var (group, options) in preview.FirstModelsOf(mod))
                selectedOptions.TryAdd(group, new HashSet<string>(options, StringComparer.Ordinal));
            StartOnCharacterBody(mod);
        }
        LoadModGear(mod);
    }

    // A modpack holding every body's model as options of one group starts on one body's, which on another body mod shows
    // the wrong model: each single-choice group starting on another body's option, or on a plain option beside its
    // variant for the character's body, starts on the character's instead (BodyMods.FittingOption). One with a group per body
    // starts with only the character's on (BodyMods.GroupStarts), and one whose default files show some body's model with the
    // character's version off in a group turns it on (BodyMods.OverDefaultStart). The character's gender decides, not the online gender filter
    // the player may change.
    private void StartOnCharacterBody(ModChoice mod)
    {
        string? Start(string name) => selectedOptions.TryGetValue(name, out var chosen) ? chosen.FirstOrDefault() : modOptionDefaults.GetValueOrDefault(name)?.FirstOrDefault();
        var models = preview.ModelOptionsOf(mod);
        bool HasModel(string name, string option) => models?.Groups.Any(known => known.Group == name && known.Options.Contains(option, StringComparer.Ordinal)) == true;
        FirstOptions.Group[] groups = [.. modOptionGroups.Select(group => new FirstOptions.Group(group.Name, group.Type == Penumbra.Api.Enums.GroupType.Single,
            [.. group.Options.Select(option => (option, HasModel(group.Name, option)))]))];
        foreach (var (name, option) in BodyMods.GroupStarts(groups, Start, CharacterBodyMod))
            selectedOptions[name] = new HashSet<string>([option], StringComparer.Ordinal);
        if (BodyMods.OverDefaultStart([.. groups.Where(group => models?.OverDefault.Contains(group.Name, StringComparer.Ordinal) == true)], Start, CharacterBodyMod) is { } version)
            selectedOptions[version.Group] = new HashSet<string>([version.Option], StringComparer.Ordinal);
        foreach (var group in modOptionGroups)
        {
            if (group.Type != Penumbra.Api.Enums.GroupType.Single)
                continue;
            var start = Start(group.Name);
            if (start is not null && BodyMods.FittingOption(group.Options, start, CharacterBodyMod, option => HasModel(group.Name, option)) is { } fitting)
                selectedOptions[group.Name] = new HashSet<string>([fitting], StringComparer.Ordinal);
        }
    }

    // The hairstyle a hair mod's preview switches to: the one hairstyle it reshapes, else the one Penumbra's changed
    // items name (ReshapedModels: a hair mod can also list hairstyles it only borrows textures from). A recolor takes its
    // base's, since its own items are Penumbra's guess from its texture paths (SorchaWindow.Requirements.cs).
    private int? RequiredHairstyle(ModChoice mod)
    {
        if ((mod.Categories & ModCategory.Hair) == 0)
            return mod.RequiredHairstyle;
        var hair = RequirementOf(mod).ShownBase ?? mod;
        return ReshapedModels.Hairstyle(preview.ReshapedBy(hair)) ?? hair.RequiredHairstyle;
    }

    // The ear shape an ear mod's preview switches to: the character's own when the mod reshapes it, else the lowest it
    // reshapes for the character's race and gender, since an ear mod changes nothing on other ears. Null when it
    // reshapes none of theirs. A recolor takes its base's, as for a hairstyle.
    private int? RequiredEarShape(ModChoice mod)
    {
        if ((mod.Categories & ModCategory.Ears) == 0 || brio.ActorRaceSexId() is not { } raceSex)
            return null;
        var shapes = ReshapedModels.EarShapes(preview.ReshapedBy(RequirementOf(mod).ShownBase ?? mod), raceSex);
        return shapes.Length == 0 ? null : glamourer.EarShape is { } now && shapes.Contains(now) ? now : shapes[0];
    }

    private void ResetModSelection()
    {
        ClearSelectedMod();
        partSearch = siteSearch = string.Empty;
        companionFilter = null;
        companionSearch = string.Empty;
        companionPage = 0;
        companionRows = null;
        partQueryInputs = null;
        ResetPartPages();
        gameItemSearch = string.Empty;
        gameItemPage = 0;
        partCardsView = null;
        selectedOnlineKey = string.Empty;
        detailsOpen = false;
    }

    private void ClearSelectedMod()
    {
        selectedModDirectory = string.Empty;
        removeArmedDirectory = string.Empty;
        removeRefused = null;
        modOptionGroups = [];
        modOptionDefaults = ModFiles.None.Defaults;
        selectedOptions.Clear();
        modEquipment = [];
        selectedEquipment.Clear();
    }

    private bool DrawModOptions()
    {
        if (modOptionGroups.Count == 0)
            return false;

        var changed = false;
        ImGui.Spacing();
        ImGui.TextColored(AccentGold, "OPTIONS");

        foreach (var group in modOptionGroups)
        {
            ImGui.PushID(group.Name);
            // A group without a choice shows the options Penumbra turns on for it, so a dropdown names the real option and
            // the checkboxes that are on show checked. Picking the default option of a single-choice group is the same as
            // its default, so only checkbox groups get the back-to-defaults icon.
            var defaults = modOptionDefaults.GetValueOrDefault(group.Name) ?? [];
            if (DrawOptionGroupTitle(group.Name, group.Type != Penumbra.Api.Enums.GroupType.Single && selectedOptions.ContainsKey(group.Name)))
            {
                selectedOptions.Remove(group.Name);
                changed = true;
            }
            if (group.Type == Penumbra.Api.Enums.GroupType.Single)
            {
                var selection = selectedOptions.GetValueOrDefault(group.Name)?.FirstOrDefault() ?? defaults.FirstOrDefault();
                ImGui.SetNextItemWidth(-1);
                if (ImGui.BeginCombo($"##SorchaOption{group.Name}", selection ?? "Default"))
                {
                    CloseOnEscape();
                    BeginChoiceSearch(group.Options.Length);
                    string? picked = null, last = null;
                    foreach (var option in group.Options)
                    {
                        if (!ChoiceShows(option))
                            continue;
                        last = option;
                        if (ImGui.Selectable(option, selection == option))
                            picked = option;
                    }
                    if (ChoiceEntered)
                    {
                        picked = last;
                        ImGui.CloseCurrentPopup();
                    }
                    if (picked is not null)
                    {
                        selectedOptions[group.Name] = new HashSet<string>([picked], StringComparer.Ordinal);
                        changed = true;
                    }

                    ImGui.EndCombo();
                }
            }
            else
            {
                foreach (var option in group.Options)
                {
                    var selected = selectedOptions.TryGetValue(group.Name, out var chosen) ? chosen.Contains(option) : defaults.Contains(option);
                    if (!ImGui.Checkbox($"{option}##{group.Name}", ref selected))
                        continue;

                    changed = true;
                    // The first choice starts from the defaults, so the options that were on stay on.
                    if (!selectedOptions.TryGetValue(group.Name, out var selections))
                    {
                        selections = new HashSet<string>(defaults.Intersect(group.Options), StringComparer.Ordinal);
                        selectedOptions[group.Name] = selections;
                    }

                    if (selected)
                        selections.Add(option);
                    else
                        selections.Remove(option);
                }
            }

            ImGui.PopID();
            ImGui.Spacing();
        }

        return changed;
    }

    // The group's name cut to fit beside the row's icon column, and, once the player picked options of their own, an
    // icon that gives the group Penumbra's defaults back. The title is one frame high either way, so picking an option
    // does not move the list. A group named like the OPTIONS heading above it (many mods call their one group
    // "Options") has no title, only the icon's row when it has one. True when the icon was clicked.
    private static bool DrawOptionGroupTitle(string name, bool resettable)
    {
        var repeatsHeading = name.Trim().TrimEnd('s', 'S').Equals("Option", StringComparison.OrdinalIgnoreCase);
        if (repeatsHeading && !resettable)
            return false;
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var rowStart = ImGui.GetCursorPosX();
        var titleWidth = ImGui.GetContentRegionAvail().X - HeightOf(ButtonHeight.Row) - spacing;
        var title = repeatsHeading ? string.Empty : FitText(name, titleWidth);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(title);
        if (title != name && !repeatsHeading && ImGui.IsItemHovered())
            ImGui.SetTooltip(name);
        if (!resettable)
            return false;
        ImGui.SameLine(rowStart + titleWidth + spacing);
        return IconButton(FontAwesomeIcon.Undo, "Use Penumbra's defaults");
    }

    private IReadOnlyDictionary<string, IReadOnlyList<string>> BuildSelectedOptions()
        => selectedOptions.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<string>)pair.Value.ToArray(),
            StringComparer.Ordinal);

    private static void DrawAffectedItems(ModChoice mod)
    {
        if (mod.AffectedItems.Length == 0)
            return;
        WrappedText(Muted, Summarize(mod.AffectedItems));
    }

    // Null unless the last measurement found none of this layer's files on the actor.
    private static string? HiddenLayerNote(
        int index,
        IReadOnlyList<RecipeLayer> layers,
        IReadOnlyList<LayerConflict> conflicts,
        IReadOnlyDictionary<string, int>? visibleFiles)
    {
        if (visibleFiles is null || !visibleFiles.TryGetValue(layers[index].ModDirectory, out var files) || files > 0)
            return null;
        var (fitFiles, coveredBy) = LayersOver(index, layers, conflicts, visibleFiles);
        return fitFiles > 0 ? null
            : coveredBy.Length > 0 ? $"Hidden by {Summarize(coveredBy)}"
            : "Not on screen right now";
    }

    // What lies over a layer: the files on the actor from its own fits, and the names of the other mods that win over it.
    // A fit draws its original's models in the original's place, so a fit on screen is its original showing.
    private static (int FitFiles, string[] CoveredBy) LayersOver(
        int index,
        IReadOnlyList<RecipeLayer> layers,
        IReadOnlyList<LayerConflict> conflicts,
        IReadOnlyDictionary<string, int> visibleFiles)
    {
        var fitFiles = 0;
        List<string> coveredBy = [];
        foreach (var conflict in conflicts.Where(conflict => conflict.Loser == index))
        {
            var winner = layers[conflict.Winner];
            if (BodyFit.FittedTo(winner.ModName, layers[index].ModName) is null)
                coveredBy.Add(winner.ModName);
            else
                fitFiles += visibleFiles.GetValueOrDefault(winner.ModDirectory);
        }
        return (fitFiles, [.. coveredBy]);
    }

    // An installed card's hover text, made once per item list: cards are drawn every frame, the text shows on hover only.
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<IReadOnlyList<string>, string> installedSummaries = [];

    private static string Summarize(IReadOnlyList<string> items)
        => items.Count > 3 ? $"{string.Join(", ", items.Take(3))} +{items.Count - 3}" : string.Join(", ", items);
}
