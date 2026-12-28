using System.Globalization;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using static Sorcha.StudioTheme;

namespace Sorcha;

// The Current look page: the studio's mod layers, in the inspector like Saved looks, because they describe the whole
// character whichever part is open. Rows are grouped under their part's icon and name (LayerGroups); inside a part they
// keep the Penumbra priority order, top first, and dragging one changes it (SorchaWindow.LayerRows.cs). The newest preview
// goes on top. The navigation shows the page's mod count, each part's, and a gold dot while the look has unsaved changes.
// While a worn look is edited its mods are these rows (PenumbraPreview.ActiveLayers), and the page's title names the look
// (SorchaWindow.LookEditing.cs). A body fit and its original are one row, the original's: the fit is part of how the
// original shows (SorchaWindow.BodyFitAuto.cs), and its details' switch turns it off. The body mod the character has on in
// its Penumbra collection is a row too, under the look's own Body mods, since clothes are matched to it; it is no part of the
// look, so no count includes it.
internal sealed partial class SorchaWindow
{
    // What the page and the navigation show of the stack, made again only when the layers or Penumbra's mod list are
    // replaced (each is a new list on every change): both draw every frame, and Conflicts compares the layers' files.
    // Names, Choices (null for a mod Penumbra no longer lists), MayHide, FitOf and Fitted (what a fit over the layer fits
    // it onto, else null) are per layer, like Layers; Groups leave out the fits shown with their original. Bodies are the
    // body mods on in the collection (CharacterBody.InCollection), whose part is a group even with no layer in it.
    // SectionCounts has each navigation section's layer row count, null for none, and Count the page's.
    private sealed record CurrentStack(
        IReadOnlyList<RecipeLayer> Active,
        IReadOnlyList<ModChoice> Mods,
        ModChoice[] Bodies,
        RecipeLayer[] Layers,
        LayerConflict[] Conflicts,
        (int Section, int[] Layers)[] Groups,
        string[] Names,
        ModChoice?[] Choices,
        bool[] MayHide,
        int[] FitOf,
        string?[] Fitted,
        string?[] SectionCounts,
        string? Count);

    // Parts whose details work only while the part is open, so a row of theirs opens it: leaving Emotes or Companions ends
    // what they play or show, and a tattoo's fit is read on the bare body Tattoos shows.
    private const ModCategory PartsWithOwnStage = ModCategory.Emotes | ModCategory.Poses | ModCatalog.Companions | ModCategory.Tattoos;

    private static readonly int BodySection = AppearanceNavigation.Locate(ModCategory.Body).Section;
    private static readonly int EmotesSection = AppearanceNavigation.Locate(ModCategory.Emotes).Section;

    private CurrentStack? currentStack;

    // The stack in the order on screen: a drag shows its new order before Penumbra has it.
    private CurrentStack CurrentStackNow()
    {
        var (active, mods, bodies) = (layerDrag?.Order ?? preview.ActiveLayers, preview.Mods, CurrentBody.InCollection);
        if (currentStack is { } known && ReferenceEquals(known.Active, active) && ReferenceEquals(known.Mods, mods) && ReferenceEquals(known.Bodies, bodies))
            return known;
        var layers = active.ToArray();
        var choices = layers
            .Select(layer => SizeBoost.IsAnyLayer(layer) ? null : mods.FirstOrDefault(mod => IsSelectedMod(mod.Directory, layer.ModDirectory)))
            .ToArray();
        var sections = layers.Select((layer, index) => LayerSection(layer, choices[index])).ToArray();
        var fitOf = BodyFit.FitSources([.. layers.Select(layer => layer.ModName)]);
        var fitted = new string?[layers.Length];
        for (var index = 0; index < layers.Length; index++)
        {
            // Only a fit above its original shows; one under it waits to be replaced (ShowFit).
            if (fitOf[index] > index && layers[index].Enabled && BodyFit.FittedTo(layers[index].ModName, layers[fitOf[index]].ModName) is { } onto)
                fitted[fitOf[index]] ??= $"Fitted to {onto}";
        }
        (int Section, int[] Layers)[] groups = [.. LayerGroups.Group(sections)
            .Select(group => (group.Section, Layers: group.Layers.Where(index => fitOf[index] < 0).ToArray()))
            .Where(group => group.Layers.Length > 0)];
        var sectionCounts = new string?[AppearanceNavigation.AppearanceSections.Length];
        foreach (var (section, members) in groups)
            sectionCounts[section] = members.Length.ToString(CultureInfo.InvariantCulture);
        var count = groups.Sum(group => group.Layers.Length);
        if (bodies.Length > 0 && sectionCounts[BodySection] is null)
            groups = [.. groups.Where(group => group.Section < BodySection), (BodySection, []), .. groups.Where(group => group.Section > BodySection)];
        return currentStack = new CurrentStack(
            active,
            mods,
            bodies,
            layers,
            AppearancePlan.Conflicts(layers, mods),
            groups,
            [.. layers.Select(LayerName)],
            choices,
            [.. layers.Select((layer, index) => !SizeBoost.IsAnyLayer(layer) && sections[index] != EmotesSection)],
            fitOf,
            fitted,
            sectionCounts,
            count == 0 ? null : count.ToString(CultureInfo.InvariantCulture));
    }

    // The part whose card the layer's mod has (OpenModCard), Body for the bust size and height mods, which have no card,
    // and Unsorted mods for a mod Penumbra no longer lists.
    private static int LayerSection(RecipeLayer layer, ModChoice? choice)
        => SizeBoost.IsAnyLayer(layer) ? BodySection : AppearanceNavigation.Locate(choice?.Categories ?? ModCategory.None).Section;

    private static string LayerName(RecipeLayer layer)
        => SizeBoost.LayerName(layer) ?? layer.ModName;

    private void OpenCurrentLook()
    {
        LeaveCompanion();
        CloseSelection();
        layerDrag = null;
        selectedSection = CurrentLookSection;
        resetOptionsScroll = true;
        optionsScroll.Forget();
    }

    private void DrawCurrentLook(float scale)
    {
        // The stack changed under the drag (an undo, a finished fit): its order no longer applies.
        if (layerDrag is { } drag && !ReferenceEquals(drag.From, preview.ActiveLayers))
            layerDrag = null;
        var stack = CurrentStackNow();
        if (stack.Groups.Length == 0)
        {
            ImGui.TextDisabled("No mods in this look yet.");
            return;
        }
        var held = false;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(ImGui.GetStyle().ItemSpacing.X, RowGap));
        for (var group = 0; group < stack.Groups.Length; group++)
        {
            if (group > 0)
                ImGui.Dummy(new Vector2(1f, StudioSpacing.Tight * scale));
            var (section, members) = stack.Groups[group];
            DrawPartLabel(AppearanceNavigation.AppearanceSections[section]);
            held |= DrawPartLayers(stack, members, scale);
            if (section != BodySection)
                continue;
            foreach (var body in stack.Bodies)
                DrawCollectionBody(body, scale);
        }
        ImGui.PopStyleVar();
        if (!held && layerDrag is not null)
            DropLayer();
    }

    // The navigation's icon and name for the part, dim so it reads as a label rather than a mod.
    private static void DrawPartLabel(AppearanceSection section)
    {
        var start = ImGui.GetCursorScreenPos();
        var height = HeightOf(ButtonHeight.Row);
        var columns = IconColumns.Current();
        var draw = ImGui.GetWindowDrawList();
        DrawIconCentered(draw, section.Icon, new Vector2(start.X + columns.IconCenter, start.Y + height / 2f), ImGui.GetColorU32(AccentGold with { W = 0.6f }));
        draw.AddText(new Vector2(start.X + columns.Name, start.Y + (height - ImGui.GetTextLineHeight()) / 2f), ImGui.GetColorU32(ImGuiCol.TextDisabled), section.Name);
        ImGui.Dummy(new Vector2(1f, height));
    }

    // The page's title within room: "Current look", or the edited look's name, and a gold dot while it has unsaved changes.
    private void DrawCurrentTitle(float room)
    {
        var name = EditedLook?.Name;
        var changed = HasLookToKeep;
        var title = name is null ? "Current look" : $"Editing {name}";
        var shown = FitText(title, room - (changed ? UnsavedDotWidth : 0f));
        ImGui.TextUnformatted(shown);
        var hovered = ImGui.IsItemHovered();
        if (changed)
            DrawUnsavedDot(new Vector2(ImGui.GetItemRectMax().X, (ImGui.GetItemRectMin().Y + ImGui.GetItemRectMax().Y) / 2f));
        if (hovered && (changed || shown != title))
            ImGui.SetTooltip(changed ? $"{name ?? title}, unsaved changes" : name ?? title);
    }

    // A dot half a line wide, half a line after the text it follows.
    private static float UnsavedDotWidth => ImGui.GetTextLineHeight();

    // textEnd: the right end of the text the dot follows, at the text's middle height.
    private static void DrawUnsavedDot(Vector2 textEnd)
    {
        var dot = ImGui.GetTextLineHeight() * 0.5f;
        ImGui.GetWindowDrawList().AddCircleFilled(textEnd + new Vector2(dot, 0f), dot / 2f, ImGui.GetColorU32(AccentGold));
    }

    // A layer row's click: the sliders for a size layer, else the mod's details (OpenRowMod). Deferred to Update, like every
    // action that can change the page being drawn.
    private void OpenLayer(RecipeLayer layer)
    {
        if (SizeBoost.IsAnyLayer(layer))
        {
            requestedAction = OpenBodyPage;
            return;
        }
        OpenRowMod(layer.ModDirectory, layer.ModName);
    }

    // The mod's details beside the page, which stays open, or its part for one of PartsWithOwnStage.
    private void OpenRowMod(string directory, string name)
    {
        requestedAction = () =>
        {
            if (FindInstalled(directory) is not { } mod)
            {
                SetAction($"{name} is no longer installed.", false);
                return;
            }
            var (section, category) = AppearanceNavigation.Locate(mod.Categories);
            if ((AppearanceNavigation.AppearanceSections[section].Children[category].Category & PartsWithOwnStage) != 0)
            {
                OpenModCard(mod);
                return;
            }
            ToggleDetails(mod.Directory, () =>
            {
                // A linked mod's card opened from the details before.
                if (selectedOnlineKey.Length > 0)
                    ClearSelectedMod();
                selectedOnlineKey = string.Empty;
                SelectMod(mod);
            });
        };
    }
}
