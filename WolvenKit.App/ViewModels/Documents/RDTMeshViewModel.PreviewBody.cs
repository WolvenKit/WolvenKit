using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using HelixToolkit.Wpf.SharpDX;
using WolvenKit.App.Models;
using WolvenKit.RED4.Types;

namespace WolvenKit.App.ViewModels.Documents;

/// <summary>
/// A body under the clothes in mesh and entity previews, to see whether clothes fit it (refits for body mods). The
/// body is drawn as its meshes are stored (their bind pose), as the clothes are, so meshes skinned to the same body
/// line up. "Clipping check" draws it in one bright color, unlit: whatever of that color shows is body poking through.
/// </summary>
public partial class RDTMeshViewModel
{
    public const string PreviewBodyOff = "Off";
    public const string PreviewBodyWoman = "Player woman (pwa)";
    public const string PreviewBodyMan = "Player man (pma)";
    public const string PreviewBodyCustom = "Custom meshes";

    private static readonly string[] s_previewBodyOptions = [PreviewBodyOff, PreviewBodyWoman, PreviewBodyMan, PreviewBodyCustom];

    /// <summary>The body picker's choices (an instance property: WPF bindings don't see static ones).</summary>
    public IReadOnlyList<string> PreviewBodyOptions => s_previewBodyOptions;

    private const string BodyPlayerWoman = @"base\characters\common\player_base_bodies\player_female_average\";
    private const string BodyPlayerMan = @"base\characters\common\player_base_bodies\player_man_average\";

    /// <summary>The player's third person bodies, as the animation preview shows them.</summary>
    private static readonly Dictionary<string, string[]> s_previewBodies = new()
    {
        [PreviewBodyWoman] =
        [
            BodyPlayerWoman + @"t0_000_pwa_base__full.mesh",
            BodyPlayerWoman + @"arms_hq\a0_000_pwa_base_hq__l.mesh",
            BodyPlayerWoman + @"arms_hq\a0_000_pwa_base_hq__r.mesh",
            BodyPlayerWoman + @"l0_000_pwa_base__cs_flat.mesh",
            @"base\characters\head\player_base_heads\player_female_average\h0_000_pwa_c__basehead\h0_000_pwa_c__basehead.mesh",
        ],
        [PreviewBodyMan] =
        [
            BodyPlayerMan + @"t0_000_pma_base__full.mesh",
            BodyPlayerMan + @"arms_hq\a0_000_pma_base_hq__l.mesh",
            BodyPlayerMan + @"arms_hq\a0_000_pma_base_hq__r.mesh",
            @"base\characters\head\player_base_heads\player_man_average\h0_000_pma_c__basehead\h0_000_pma_c__basehead.mesh",
        ],
    };

    /// <summary>Which body is drawn under the clothes.</summary>
    [ObservableProperty] private string _previewBody = PreviewBodyOff;

    /// <summary>Custom meshes: depot or project paths, separated by ";" or new lines (a body mod's torso, arms, legs...).</summary>
    [ObservableProperty] private string _previewBodyPaths = string.Empty;

    /// <summary>The body in one bright color, unlit: whatever of it shows through the clothes pokes through.</summary>
    [ObservableProperty] private bool _previewBodyClippingCheck;

    [ObservableProperty] private bool _isBodySectionExpanded;

    /// <summary>What was drawn and what was not found, under the body picker.</summary>
    [ObservableProperty] private string? _previewBodyStatus;

    /// <summary>Mesh and entity previews have the Body section; sectors and blocks do not.</summary>
    public bool CanPreviewBody => _data is CMesh or entEntityTemplate;

    public bool IsPreviewBodyCustom => PreviewBody == PreviewBodyCustom;

    private MeshComponent? _previewBodyGroup;
    private Appearance? _previewBodyOwner;

    private PBRMaterial? _previewBodySkin;
    private PBRMaterial? _previewBodyClip;

    partial void OnPreviewBodyChanged(string value)
    {
        OnPropertyChanged(nameof(IsPreviewBodyCustom));
        RebuildPreviewBody();
        RefreshPreviewMorphs();
        RebuildDynamicAppearancesForGender();
    }

    partial void OnPreviewBodyPathsChanged(string value)
    {
        if (IsPreviewBodyCustom)
        {
            RebuildPreviewBody();
            RefreshPreviewMorphs();
            RebuildDynamicAppearancesForGender();
        }
    }

    partial void OnPreviewBodyClippingCheckChanged(bool value) => ApplyPreviewBodyMaterial();

    /// <summary>The body for the picker's choice, built anew and shown with the selected appearance.</summary>
    private void RebuildPreviewBody()
    {
        DetachPreviewBody();
        _previewBodyGroup = null;
        PreviewBodyStatus = null;

        var paths = PreviewBody switch
        {
            PreviewBodyCustom => PreviewBodyPaths
                .Split([';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToArray(),
            _ when s_previewBodies.TryGetValue(PreviewBody, out var preset) => preset,
            _ => [],
        };

        if (paths.Length == 0)
        {
            return;
        }

        var group = new MeshComponent() { Name = "preview_body", Text = "Preview body" };
        var missing = new List<string>();
        var fromProject = new List<string>();
        var modDirectory = Parent?.GetActiveProject()?.ModDirectory;
        foreach (var path in paths)
        {
            if (GetProjectOrDepotFile((ResourcePath)path)?.RootChunk is not CMesh mesh)
            {
                missing.Add(path);
                continue;
            }

            var submeshes = MakeMeshShared(mesh, ulong.MaxValue, 0, path);
            if (submeshes.Count == 0)
            {
                continue;
            }

            // the best LOD only: the body's submeshes are not in the appearance's LOD switch
            var lod = submeshes.Min(s => s.LOD);
            var part = new MeshComponent()
            {
                Name = System.IO.Path.GetFileNameWithoutExtension(path),
                Text = System.IO.Path.GetFileNameWithoutExtension(path),
                DepotPath = (ResourcePath)path,
            };

            foreach (var submesh in submeshes.Where(s => s.LOD == lod))
            {
                submesh.IsRendering = true;
                part.Children.Add(submesh);
            }

            group.Children.Add(part);

            // a body of the project's own, maybe under a vanilla path: easy to forget, so it is named
            if (modDirectory is { Length: > 0 } && System.IO.File.Exists(System.IO.Path.Combine(modDirectory, path)))
            {
                fromProject.Add(System.IO.Path.GetFileNameWithoutExtension(path));
            }
        }

        var shown = group.Children.Count;
        var status = $"{shown} mesh(es) shown";
        if (fromProject.Count > 0)
        {
            status += $", from the project: {string.Join(", ", fromProject)}";
        }

        if (missing.Count > 0)
        {
            status += $", not found: {string.Join(", ", missing.Select(System.IO.Path.GetFileName))}";
        }

        PreviewBodyStatus = status;
        foreach (var path in missing)
        {
            _loggerService.Warning($"Preview body: {path} not found in the project or the game");
        }

        if (shown == 0)
        {
            return;
        }

        _previewBodyGroup = group;
        ApplyPreviewBodyMaterial();
        AttachPreviewBody(SelectedAppearance);
    }

    /// <summary>The body with this appearance (one appearance at a time holds it).</summary>
    private void AttachPreviewBody(Appearance? appearance)
    {
        if (_previewBodyGroup is null || appearance is null)
        {
            return;
        }

        if (ReferenceEquals(_previewBodyOwner, appearance) && appearance.ModelGroup.Contains(_previewBodyGroup))
        {
            return;
        }

        DetachPreviewBody();
        appearance.ModelGroup.Add(_previewBodyGroup);
        _previewBodyOwner = appearance;
        if (ReferenceEquals(appearance, SelectedAppearance))
        {
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(SelectedModelGroup)));
        }
    }

    private void DetachPreviewBody()
    {
        if (_previewBodyGroup is null || _previewBodyOwner is null)
        {
            _previewBodyOwner = null;
            return;
        }

        _previewBodyOwner.ModelGroup.Remove(_previewBodyGroup);
        var wasSelected = ReferenceEquals(_previewBodyOwner, SelectedAppearance);
        _previewBodyOwner = null;
        if (wasSelected)
        {
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(SelectedModelGroup)));
        }
    }

    /// <summary>Gray skin, or the clipping check's bright unlit color.</summary>
    private void ApplyPreviewBodyMaterial()
    {
        if (_previewBodyGroup is null)
        {
            return;
        }

        _previewBodySkin ??= new PBRMaterial()
        {
            Name = "preview_body_skin",
            AlbedoColor = new SharpDX.Color4(0.78f, 0.66f, 0.6f, 1f),
            RoughnessFactor = 0.8f,
            MetallicFactor = 0f,
        };
        _previewBodyClip ??= new PBRMaterial()
        {
            Name = "preview_body_clipping",
            AlbedoColor = new SharpDX.Color4(0f, 0f, 0f, 1f),
            EmissiveColor = new SharpDX.Color4(1f, 0.05f, 0.35f, 1f),
            RoughnessFactor = 1f,
            MetallicFactor = 0f,
        };

        var material = PreviewBodyClippingCheck ? _previewBodyClip : _previewBodySkin;
        foreach (var submesh in _previewBodyGroup.Children.OfType<MeshComponent>().SelectMany(p => p.Children.OfType<SubmeshComponent>()))
        {
            submesh.Material = material;
            submesh.IsTransparent = false;
        }
    }
}
