using Dalamud.Bindings.ImGui;

namespace Sorcha;

// Undo one step. Every change goes through RunPreview, which captures the actor's Glamourer state, the mod layers and
// the butt size before it runs; a change that succeeds pushes that capture here, and Undo puts the newest one back. A
// slider drag is one step (joinUndoStep), and so is a preview with the body fit shown over it (ShowFit). The history covers one studio start state: it is cleared when the session
// opens, by Undo every change, and when a look is worn or taken off (ChangeWorn), since an older step would bring the old look back
// over the worn one. Penumbra mods deleted since a step are left out of its layers rather than failing the whole undo.
internal sealed partial class SorchaWindow
{
    private const int MaxUndoSteps = 50;

    private sealed record UndoStep(string NativeState, bool HadNativePreview, bool HadLookChanges, RecipeLayer[] Layers, int Butt,
        ModCategory CompanionPart, CompanionChoice? Companion);

    private readonly List<UndoStep> undoSteps = [];
    // Set for the next RunPreview by a slider whose drag already pushed its step, so the drag's later values join it, and
    // by a body fit, which joins the preview it fits.
    private bool joinUndoStep;

    private bool CanUndo => undoSteps.Count > 0 && CanEdit;

    private void RememberUndoStep(UndoStep step, bool join)
    {
        if (join && undoSteps.Count > 0)
            return;
        if (undoSteps.Count == MaxUndoSteps)
            undoSteps.RemoveAt(0);
        undoSteps.Add(step);
    }

    private void ClearUndo()
    {
        undoSteps.Clear();
        joinUndoStep = false;
        previewSwitches.Clear();
    }

    // Ctrl+Z anywhere in the studio except a text field, where it edits the text. It comes from the game's key buffer
    // (StudioKeys), since ImGui sees the key only inside a text field.
    private void HandleUndoShortcut()
    {
        if (keys.UndoPressed && !ImGui.GetIO().WantTextInput && CanUndo)
            UndoLastStep();
    }

    private bool UndoLastStep()
    {
        if (!CanUndo)
            return false;
        var step = undoSteps[^1];
        undoSteps.RemoveAt(undoSteps.Count - 1);

        var layers = step.Layers.Where(layer => FindInstalled(layer.ModDirectory) is not null).ToArray();
        var nativeRestored = step.HadNativePreview ? glamourer.ApplySavedState(step.NativeState, step.HadLookChanges) : glamourer.Cancel();
        // ApplyLayers cancels and redraws every time, so a step that changed only Glamourer leaves the mods alone.
        var modsRestored = SameLayers(layers, preview.ActiveLayers) || preview.ApplyLayers(layers, brio.Actor);
        // A companion belongs to its page. Undoing a layer elsewhere must not remount the actor.
        var companionRestored = step.CompanionPart == ModCategory.None || step.CompanionPart != CompanionPart || ChangeCompanion(step.Companion);
        var buttRestored = brio.Actor is { } actor && butt.Preview(actor, step.Butt);
        preview.InvalidateVisibleFiles();
        NoteActorChanged();

        // The details panel reads a mod's options and gear when it is selected; read them again from the restored layer.
        var selected = selectedModDirectory;
        ClearSelectedMod();
        if (selected.Length > 0 && FindInstalled(selected) is { } mod)
            SelectMod(mod);

        var restored = nativeRestored && modsRestored && companionRestored && buttRestored;
        if (!restored)
            SetAction("The last change could not be fully undone. Use Reset or Exit to go back to the start.", false);
        else
            SetAction(string.Empty, true);
        Trace("studio.undo", restored, restored ? $"Undid one step; {undoSteps.Count} left." : "Undo failed.");
        return restored;
    }

    private static bool SameLayers(IReadOnlyList<RecipeLayer> left, IReadOnlyList<RecipeLayer> right)
        => left.Count == right.Count && left.Zip(right).All(pair => SameLayer(pair.First, pair.Second));

    private static bool SameLayer(RecipeLayer left, RecipeLayer right)
        => IsSelectedMod(left.ModDirectory, right.ModDirectory)
            && left.Enabled == right.Enabled
            && left.Options.Count == right.Options.Count
            && left.Options.All(option => right.Options.TryGetValue(option.Key, out var values) && values.SequenceEqual(option.Value));
}
