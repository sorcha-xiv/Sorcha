using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using static Sorcha.StudioTheme;

namespace Sorcha;

// Current appearance: the studio's mod layers in the navigation panel under the sections, because it describes the
// whole character whichever part is open. Rows are grouped under their part's icon and name (LayerGroups); inside a
// part they keep the Penumbra priority order, top first, so the top layer wins wherever two mods replace the same
// file. The bust size mod is a "Bust size N%" row under Body that opens its slider. The newest preview goes on top of
// its part; there are no move buttons, so taking a mod off and previewing it again puts it back on top. A layer's
// "Wins over" and hidden notes are its tooltip; "Hidden" is file-level: the last measurement found none of that
// layer's files on the actor. Emote mods and the bust size mod never get it: an emote's animation files load only
// while it plays, and the bust mod has no files, only shape edits. A built tattoo laid over another skin than the one
// shown has a warning icon instead of the eye (SorchaWindow.StaleTattoos.cs). A hidden recolor's tooltip says it needs
// the mod it recolors (SorchaWindow.Requirements.cs). Resting the pointer on a row shows its mod's card preview
// (HoverLayer), and its remove icon shows only then, so names keep the row's width in long looks. Parts are folded
// headers until the player opens one with a click, so a look of many mods reads simply at first glance; a folded part shows how many mods it holds. A part opens on
// its own when the stack gains a mod in it, so a new preview never lands out of sight. Every part folds again when a
// session opens and when a look is worn or taken off in the studio (FoldAllParts). Headers and rows share the sections'
// grid (StudioTheme.IconColumns): a part's icon and a row's warning icon in the same column, part and mod names
// left-aligned in the next. Clicking
// a name opens that mod's part with its settings (OpenModCard, SorchaWindow.Selection.cs). While a worn look is edited
// its mods are these rows (PenumbraPreview.ActiveLayers), and the heading names the look, with a gold dot while it has
// unsaved changes (SorchaWindow.LookEditing.cs). A body fit and its original are one row, the original's: the fit is
// part of how the original shows (SorchaWindow.BodyFitAuto.cs), its card's switch turns it off, and the row's tooltip
// says what it was fitted to.
internal sealed partial class SorchaWindow
{
    // What the panel shows of the stack, made again only when the studio's layers or Penumbra's mod list are replaced
    // (each is a new list on every change): the panel draws every frame, and Conflicts compares the layers' files.
    // Names, MayHide and Fitted (what a fit over the layer fits it onto, else null) are per layer, like Layers; Groups
    // leave out the fits shown with their original.
    private sealed record CurrentStack(
        IReadOnlyList<RecipeLayer> Active,
        IReadOnlyList<ModChoice> Mods,
        RecipeLayer[] Layers,
        LayerConflict[] Conflicts,
        (int Section, int[] Layers)[] Groups,
        string[] GroupCounts,
        string[] Names,
        bool[] MayHide,
        string?[] Fitted);

    private static readonly int BodySection = AppearanceNavigation.Locate(ModCategory.Body).Section;
    private static readonly int EmotesSection = AppearanceNavigation.Locate(ModCategory.Emotes).Section;

    private CurrentStack? currentStack;
    // The sections whose part shows its rows; every other part is folded.
    private readonly HashSet<int> openParts = [];

    private CurrentStack CurrentStackNow()
    {
        var (active, mods) = (preview.ActiveLayers, preview.Mods);
        if (currentStack is { } known && ReferenceEquals(known.Active, active) && ReferenceEquals(known.Mods, mods))
            return known;
        var layers = active.ToArray();
        var sections = layers.Select(layer => LayerSection(layer, mods)).ToArray();
        OpenPartsGaining(layers, sections);
        var fitOf = BodyFit.FitSources([.. layers.Select(layer => layer.ModName)]);
        var fitted = new string?[layers.Length];
        for (var index = 0; index < layers.Length; index++)
        {
            // Only a fit above its original shows; one under it waits to be replaced (ShowFit).
            if (fitOf[index] > index && layers[index].Enabled)
                fitted[fitOf[index]] ??= BodyFit.FittedTo(layers[index].ModName, layers[fitOf[index]].ModName);
        }
        (int Section, int[] Layers)[] groups = [.. LayerGroups.Group(sections)
            .Select(group => (group.Section, Layers: group.Layers.Where(index => fitOf[index] < 0).ToArray()))
            .Where(group => group.Layers.Length > 0)];
        return currentStack = new CurrentStack(
            active,
            mods,
            layers,
            AppearancePlan.Conflicts(layers, mods),
            groups,
            [.. groups.Select(group => group.Layers.Length.ToString(System.Globalization.CultureInfo.InvariantCulture))],
            [.. layers.Select(LayerName)],
            [.. layers.Select((layer, index) => !SizeBoost.IsAnyLayer(layer) && sections[index] != EmotesSection)],
            fitted);
    }

    // A folded part opens when the stack gains a mod in it, so the mod the player just previewed shows. The first stack
    // after FoldAllParts has nothing to compare with, so a session's or a newly worn look's mods leave every part folded.
    private void OpenPartsGaining(RecipeLayer[] layers, int[] sections)
    {
        if (currentStack is not { } before)
            return;
        for (var index = 0; index < layers.Length; index++)
        {
            if (!openParts.Contains(sections[index]) && !before.Layers.Any(layer => IsSelectedMod(layer.ModDirectory, layers[index].ModDirectory)))
                openParts.Add(sections[index]);
        }
    }

    // Every part folded, with no stack to compare the next one with (OpenPartsGaining).
    private void FoldAllParts()
    {
        openParts.Clear();
        currentStack = null;
    }

    // The part whose card the layer's mod has (OpenModCard), Body for the bust size and height mods, which have no card,
    // and Other for a mod Penumbra no longer lists.
    private static int LayerSection(RecipeLayer layer, IReadOnlyList<ModChoice> mods)
        => SizeBoost.IsAnyLayer(layer)
            ? BodySection
            : AppearanceNavigation.Locate(mods.FirstOrDefault(mod => IsSelectedMod(mod.Directory, layer.ModDirectory))?.Categories ?? ModCategory.None).Section;

    private static string LayerName(RecipeLayer layer)
        => SizeBoost.LayerName(layer) ?? layer.ModName;

    // Draws the stack and returns the window-local bottom its content needs, so the panel can fit it. The rows scroll
    // when they would pass maxBottom.
    private float DrawCurrentMods(float scale, float maxBottom)
    {
        var spacing = ImGui.GetStyle().ItemSpacing.Y;
        var stack = CurrentStackNow();
        var layers = stack.Layers;
        var edited = EditedLook;
        if (layers.Length == 0 && edited is null)
            return ImGui.GetCursorPosY() - spacing;

        PanelDivider();
        DrawCurrentHeading(edited);
        if (layers.Length == 0)
            return ImGui.GetCursorPosY() - spacing;

        // Headers and rows are both exactly one Row high, so the list's height is known before drawing it.
        var rowHeight = HeightOf(ButtonHeight.Row);
        var rowGap = RowGap;
        var lines = stack.Groups.Length;
        foreach (var (section, members) in stack.Groups)
        {
            if (openParts.Contains(section))
                lines += members.Length;
        }
        var wanted = lines * rowHeight + (lines - 1) * rowGap;
        var top = ImGui.GetCursorPosY();
        var least = MathF.Min(wanted, 2f * rowHeight + rowGap);
        if (ImGui.BeginChild("SorchaLayers", new Vector2(0f, MathF.Max(MathF.Min(wanted, maxBottom - top), least)), false))
            DrawLayerRows(stack, rowGap, scale);
        ImGui.EndChild();
        return top + wanted;
    }

    // "Current appearance", or the edited look's name and, while it has unsaved changes, a gold dot after it.
    private void DrawCurrentHeading(AppearanceRecipe? edited)
    {
        if (edited is null)
        {
            ImGui.TextDisabled("Current appearance");
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Top mods win conflicts");
            return;
        }
        var changed = HasLookToKeep;
        var dot = ImGui.GetTextLineHeight() * 0.5f;
        var start = ImGui.GetCursorScreenPos();
        var text = FitText($"Editing {edited.Name}", ImGui.GetContentRegionAvail().X - (changed ? 2f * dot : 0f));
        ImGui.TextDisabled(text);
        if (changed)
        {
            var center = new Vector2(start.X + ImGui.CalcTextSize(text).X + dot, start.Y + ImGui.GetTextLineHeight() / 2f);
            ImGui.GetWindowDrawList().AddCircleFilled(center, dot / 2f, ImGui.GetColorU32(AccentGold));
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(changed ? $"{edited.Name}, unsaved changes" : edited.Name);
    }

    // Each part's header, then one row per layer, on IconColumns; a row's remove icon takes a square of the row's height
    // at its right end.
    private void DrawLayerRows(CurrentStack stack, float rowGap, float scale)
    {
        var visibleFiles = preview.VisibleFiles;
        var columns = IconColumns.Current();
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(ImGui.GetStyle().ItemSpacing.X, rowGap));
        ImGui.BeginDisabled(!CanEdit);
        for (var group = 0; group < stack.Groups.Length; group++)
        {
            var (section, members) = stack.Groups[group];
            var collapsed = !openParts.Contains(section);
            if (DrawGroupHeader(AppearanceNavigation.AppearanceSections[section], stack.GroupCounts[group], collapsed, columns, scale)
                && !openParts.Add(section))
                openParts.Remove(section);
            if (collapsed)
                continue;
            foreach (var index in members)
                DrawLayerRow(stack, index, visibleFiles, columns, scale);
        }
        ImGui.EndDisabled();
        ImGui.PopStyleVar();
    }

    // The navigation's icon and name for the part, dim so it reads as a label rather than a mod, and a chevron centered
    // in the rows' remove column: down while the part shows its rows, right once folded, when the mod count follows the
    // name. The whole header is the button, one Row high with the rows' highlight, so a hovered header and a hovered row
    // look alike. Returns whether it was clicked.
    private static bool DrawGroupHeader(AppearanceSection section, string count, bool collapsed, IconColumns columns, float scale)
    {
        var start = ImGui.GetCursorScreenPos();
        var height = HeightOf(ButtonHeight.Row);
        var size = new Vector2(MathF.Max(1f, ImGui.GetContentRegionAvail().X), height);
        ImGui.PushID(section.Name);
        var clicked = ImGui.InvisibleButton("##Part", size);
        ImGui.PopID();
        var hovered = ImGui.IsItemHovered();
        var draw = ImGui.GetWindowDrawList();
        if (hovered)
        {
            draw.AddRectFilled(start, start + size, ImGui.GetColorU32(SelectionHovered), ThemeRounding * scale);
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        }
        var y = start.Y + (height - ImGui.GetTextLineHeight()) / 2f;
        var textColor = ImGui.GetColorU32(hovered ? ImGuiCol.Text : ImGuiCol.TextDisabled);
        DrawIconCentered(draw, section.Icon, new Vector2(start.X + columns.IconCenter, start.Y + height / 2f), ImGui.GetColorU32(AccentGold with { W = 0.6f }));
        DrawIconCentered(draw, collapsed ? FontAwesomeIcon.ChevronRight : FontAwesomeIcon.ChevronDown,
            new Vector2(start.X + size.X - height / 2f, start.Y + height / 2f), textColor);
        draw.AddText(new Vector2(start.X + columns.Name, y), textColor, section.Name);
        if (collapsed)
            draw.AddText(new Vector2(start.X + columns.Name + ImGui.CalcTextSize(section.Name).X + columns.Inset, y), ImGui.GetColorU32(Muted), count);
        return clicked;
    }

    // One highlight spans the whole row. The name and the remove square are two buttons laid out the same way whether or
    // not the row is hovered, so nothing moves; the square's X is drawn only on the hovered row, and the name, cut to the
    // row's whole width otherwise, then stops before it.
    private void DrawLayerRow(CurrentStack stack, int index, IReadOnlyDictionary<string, int>? visibleFiles, IconColumns columns, float scale)
    {
        var (layers, conflicts, names) = (stack.Layers, stack.Conflicts, stack.Names);
        var layer = layers[index];
        var rowHeight = HeightOf(ButtonHeight.Row);
        ImGui.PushID(layer.ModDirectory);
        var hidden = stack.MayHide[index] ? HiddenLayerNote(index, layers, conflicts, visibleFiles) : null;
        var stale = staleTattoos.Contains(layer.ModDirectory) ? StaleTattooNote : null;
        var start = ImGui.GetCursorScreenPos();
        // ImGui asserts on a zero-size button.
        var rowSize = new Vector2(MathF.Max(rowHeight + 1f, ImGui.GetContentRegionAvail().X), rowHeight);
        var square = new Vector2(rowHeight);
        // A held button blocks IsWindowHovered, so without the flag the row stops counting as hovered on the very frame
        // its remove square is released, and DrawRemoveSquare would drop the click.
        var rowHovered = ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem) && ImGui.IsMouseHoveringRect(start, start + rowSize);
        var draw = ImGui.GetWindowDrawList();
        if (rowHovered || IsSelectedMod(selectedModDirectory, layer.ModDirectory))
            draw.AddRectFilled(start, start + rowSize, ImGui.GetColorU32(rowHovered ? SelectionHovered : SelectionBackground), ThemeRounding * scale);

        if (ImGui.InvisibleButton("##Open", rowSize with { X = rowSize.X - square.X }))
            OpenLayer(layer);
        var hovered = ImGui.IsItemHovered();
        var textY = start.Y + (rowHeight - ImGui.GetFontSize()) / 2f;
        if (hidden is not null || stale is not null)
        {
            DrawIconCentered(draw, stale is not null ? FontAwesomeIcon.ExclamationTriangle : FontAwesomeIcon.EyeSlash,
                new Vector2(start.X + columns.IconCenter, start.Y + rowHeight / 2f), ImGui.GetColorU32(Warning));
        }
        var nameEnd = rowSize.X - (rowHovered ? square.X : columns.Inset);
        var shownName = FitText(names[index], nameEnd - columns.Name);
        draw.AddText(new Vector2(start.X + columns.Name, textY), hidden is null && stale is null ? ImGui.GetColorU32(ImGuiCol.Text) : ImGui.GetColorU32(Warning), shownName);
        if (hovered)
        {
            var notes = string.Join("\n", conflicts.Where(conflict => conflict.Winner == index)
                .Select(conflict => $"Wins over {names[conflict.Loser]} on {Summarize(conflict.SharedItems)}.")
                .Append(hidden)
                .Append(hidden is null ? null : NeedHint(layer.ModDirectory))
                .Append(stack.Fitted[index] is { } onto ? $"Fitted to {onto}." : null)
                .Append(stale)
                .OfType<string>());
            HoverLayer(stack, index, notes, shownName != names[index], start.Y, scale);
        }

        ImGui.SameLine(0, 0);
        if (DrawRemoveSquare(start + new Vector2(rowSize.X - square.X, 0f), square, rowHovered, scale))
            RemoveMod(layer.ModDirectory);
        ImGui.PopID();
    }

    // The row's remove square: the X centered in it, drawn only on the hovered row, brighter with a backing of its own
    // while the pointer is on the square itself.
    private static bool DrawRemoveSquare(Vector2 start, Vector2 size, bool rowHovered, float scale)
    {
        var clicked = ImGui.InvisibleButton("##Remove", size);
        if (!rowHovered)
            return false;
        var hovered = ImGui.IsItemHovered();
        var draw = ImGui.GetWindowDrawList();
        if (hovered)
        {
            var pad = StudioSpacing.Tight * scale;
            draw.AddRectFilled(start + new Vector2(pad), start + size - new Vector2(pad), ImGui.GetColorU32(ImGuiCol.ButtonHovered), ThemeRounding * scale);
            ImGui.SetTooltip("Remove from the preview");
        }
        DrawIconCentered(draw, FontAwesomeIcon.Times, start + size / 2f, ImGui.GetColorU32(hovered ? ImGuiCol.Text : ImGuiCol.TextDisabled));
        return clicked;
    }

    // Like a card in the list, a row previews its mod's picture, name and what it changes, then the row's notes,
    // once the pointer rests on it; the preview opens right of the navigation panel, level with the row. A bust size or
    // height layer and a mod Penumbra no longer lists have no card, so they keep a text tooltip, shown only when it says more
    // than the row: the name the row cut, or the notes.
    private void HoverLayer(CurrentStack stack, int index, string notes, bool nameCut, float rowTop, float scale)
    {
        var layer = stack.Layers[index];
        var name = stack.Names[index];
        var mod = SizeBoost.IsAnyLayer(layer) ? null : stack.Mods.FirstOrDefault(candidate => IsSelectedMod(candidate.Directory, layer.ModDirectory));
        if (mod is null)
        {
            var text = string.Join("\n", new[] { nameCut ? name : null, notes.Length > 0 ? notes : null }.OfType<string>());
            if (text.Length > 0)
                ImGui.SetTooltip(text);
            return;
        }
        var items = installedSummaries.GetValue(mod.AffectedItems, Summarize);
        var summary = string.Join("\n", new[] { items, notes }.Where(part => part.Length > 0));
        HoverCard(
            $"layer:{mod.Directory}",
            new CardLook(name, InstalledPicture(mod), mod.Categories, false, false, summary, null),
            rowTop,
            scale,
            navigationPanelArea.End.X + StudioLayout.Gap * scale);
    }

    // Deferred to Update, like every action that changes the part being drawn.
    private void OpenLayer(RecipeLayer layer)
    {
        if (SizeBoost.IsAnyLayer(layer))
        {
            requestedAction = OpenBodyPage;
            return;
        }
        var directory = layer.ModDirectory;
        var name = layer.ModName;
        requestedAction = () =>
        {
            if (FindInstalled(directory) is { } mod)
                OpenModCard(mod);
            else
                SetAction($"{name} is no longer installed.", false);
        };
    }
}
