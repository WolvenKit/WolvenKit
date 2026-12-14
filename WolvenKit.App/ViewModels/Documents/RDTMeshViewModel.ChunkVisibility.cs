using System.Collections.Generic;
using WolvenKit.App.Models;

namespace WolvenKit.App.ViewModels.Documents;

/// <summary>
/// Chunks hidden or shown by hand stay so when another appearance is selected: each appearance has
/// its own copies of the meshes, so a switch showed every chunk of the new one again.
/// </summary>
public partial class RDTMeshViewModel
{
    private Appearance? _chunkStateAppearance;

    /// <summary>
    /// The chunks the preview itself hid when their appearance was first shown (an invisible decal, a rule's), apart
    /// from the mask and the LOD: their own state, not a choice to carry to another appearance.
    /// </summary>
    private readonly HashSet<SubmeshComponent> _chunksHiddenByPreview = new(ReferenceEqualityComparer.Instance);

    private readonly HashSet<Appearance> _chunkStateRecorded = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Copies what was changed by hand in the last shown appearance's chunks to the same chunks (same component,
    /// same submesh) of <paramref name="app"/>. Only chunks of the shown LOD that the chunk mask lets through on
    /// both sides, and only where the choice differs from how the preview showed them: what the preview hid by
    /// itself (or the mask, or the LOD) stays as each appearance has it.
    /// </summary>
    private void CarryChunkVisibility(Appearance app)
    {
        var previous = _chunkStateAppearance;
        _chunkStateAppearance = app;

        // how the preview shows this appearance by itself, before anything is carried into it
        if (_chunkStateRecorded.Add(app))
        {
            foreach (var model in app.Models)
            {
                foreach (var sm in model.Meshes)
                {
                    if (sm.EnabledWithMask && sm.LOD == app.SelectedLOD && !sm.IsRendering)
                    {
                        _chunksHiddenByPreview.Add(sm);
                    }
                }
            }
        }

        if (previous is null || ReferenceEquals(previous, app))
        {
            return;
        }

        // A .mesh file's appearances have one model each, named after the appearance: its chunks match
        // by submesh alone. An entity's components match by name.
        var single = previous.Models.Count == 1 && app.Models.Count == 1;
        string Key(LoadableModel model, SubmeshComponent sm) => single ? $"|{sm.Name}" : $"{model.Name}|{sm.Name}";

        var shown = new Dictionary<string, bool>();
        foreach (var model in previous.Models)
        {
            foreach (var sm in model.Meshes)
            {
                // changed by hand: not as the preview showed it
                if (sm.EnabledWithMask && sm.LOD == previous.SelectedLOD &&
                    sm.IsRendering == _chunksHiddenByPreview.Contains(sm))
                {
                    shown.TryAdd(Key(model, sm), sm.IsRendering);
                }
            }
        }

        if (shown.Count == 0)
        {
            return;
        }

        foreach (var model in app.Models)
        {
            foreach (var sm in model.Meshes)
            {
                if (sm.EnabledWithMask && sm.LOD == app.SelectedLOD && app.SelectedLOD == previous.SelectedLOD &&
                    shown.TryGetValue(Key(model, sm), out var isRendering) && sm.IsRendering != isRendering)
                {
                    sm.IsRendering = isRendering;
                }
            }
        }
    }
}
