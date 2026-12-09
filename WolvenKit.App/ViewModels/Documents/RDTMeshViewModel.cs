using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DynamicData.Kernel;
using HelixToolkit.SharpDX.Core;
using HelixToolkit.Wpf.SharpDX;
using Microsoft.Win32;
using WolvenKit.App.Controllers;
using WolvenKit.App.Extensions;
using WolvenKit.App.Helpers;
using WolvenKit.App.Models;
using WolvenKit.App.Services;
using WolvenKit.App.ViewModels.Documents.Multilayer;
using WolvenKit.Common;
using WolvenKit.Common.Interfaces;
using WolvenKit.Common.PhysX;
using WolvenKit.Common.Services;
using WolvenKit.Core.Extensions;
using WolvenKit.Core.Interfaces;
using WolvenKit.Core.Services;
using WolvenKit.Modkit.RED4;
using WolvenKit.Modkit.RED4.Tools;
using WolvenKit.RED4.Archive.Buffer;
using WolvenKit.RED4.Archive.CR2W;
using WolvenKit.RED4.Archive.IO;
using WolvenKit.RED4.CR2W;
using WolvenKit.RED4.Types;
using Color = System.Drawing.Color;
using IMaterial = WolvenKit.RED4.Types.IMaterial;
using Material = WolvenKit.App.Models.Material;

namespace WolvenKit.App.ViewModels.Documents;

public partial class RDTMeshViewModel : RedDocumentTabViewModel, IDisposable
{
    private readonly ISettingsManager _settingsManager;
    private readonly IGameControllerFactory _gameController;
    private readonly ILoggerService _loggerService;
    private readonly IModTools _modTools;
    private readonly GeometryCacheService _geometryCacheService;
    private readonly IModifierViewStateService _modifierSvc;
    private readonly IArchiveManager? _archiveManager;

    // Short-lived cache for GetProjectOrDepotFile (cleared on material reload)
    private readonly System.Collections.Concurrent.ConcurrentDictionary<ResourcePath, CR2WFile?> _fileCache = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, TextureModel> _textureCache = new();

    protected readonly RedBaseClass? _data;

    private readonly Dictionary<string, LoadableModel> _modelList = new();
    private readonly Dictionary<string, SlotSet> _slotSets = new();

    private const int s_distanceCameraUnits = 145;
    private const double s_cameraUpDirectionFactor = 0.7;
    private const int s_cameraAnimationTime = 400;


    #region ctor

    public RDTMeshViewModel(RedDocumentViewModel parent, string header,
        ISettingsManager settingsManager,
        IGameControllerFactory gameController,
        ILoggerService loggerService,
        IModTools modTools,
        GeometryCacheService geometryCacheService,
        IModifierViewStateService modifierSvc,
        IArchiveManager? archiveManager = null
    ) : base(parent, header)
    {
        _loggerService = loggerService;
        _settingsManager = settingsManager;
        // the Materials section's "Generate on Appearance Switch", as it was left
        s_generateOnAppearanceSwitch = settingsManager.PreviewGenerateOnAppearanceSwitch;
        _gameController = gameController;
        _modTools = modTools;
        _geometryCacheService = geometryCacheService;
        _modifierSvc = modifierSvc;
        _archiveManager = archiveManager;

        _modifierSvc.ModifierStateChanged += ModifierStateChanged;

        Parent = parent;

        // The preview's shaders are needed as soon as the tab is shown: compile (or read from
        // the disk cache) in the background while the document opens.
        MultilayerShader.WarmUp();
    }

    private void ModifierStateChanged() => IsCtrlKeyPressed = _modifierSvc.IsCtrlKeyPressed;

    // TODO refactor this into inherited viewmodels

    public RDTMeshViewModel(CMesh data, RedDocumentViewModel file,
        ISettingsManager settingsManager,
        IGameControllerFactory gameController,
        ILoggerService loggerService,
        IModTools modTools,
        GeometryCacheService geometryCacheService,
        IModifierViewStateService modifierSvc,
        IArchiveManager? archiveManager = null)
        : this(file, MeshViewHeaders.MeshPreview, settingsManager, gameController, loggerService, modTools,
            geometryCacheService, modifierSvc, archiveManager)
    {
        _data = data;
    }

    public RDTMeshViewModel(worldStreamingSector data, RedDocumentViewModel file,
        ISettingsManager settingsManager,
        IGameControllerFactory gameController,
        ILoggerService loggerService,
        IModTools modTools,
        GeometryCacheService geometryCacheService,
        IModifierViewStateService modifierSvc,
        IArchiveManager? archiveManager = null)
        : this(file, MeshViewHeaders.SectorPreview, settingsManager, gameController, loggerService, modTools,
            geometryCacheService, modifierSvc, archiveManager)
    {
        _data = data;
        // collision geometry of all of Night City, read on first use: start while the file opens
        geometryCacheService.Preload();
    }

    public RDTMeshViewModel(worldStreamingBlock data, RedDocumentViewModel file,
        ISettingsManager settingsManager,
        IGameControllerFactory gameController,
        ILoggerService loggerService,
        IModTools modTools,
        GeometryCacheService geometryCacheService,
        IModifierViewStateService modifierSvc,
        IArchiveManager? archiveManager = null)
        : this(file, MeshViewHeaders.AllSectorPreview, settingsManager, gameController, loggerService, modTools,
            geometryCacheService, modifierSvc, archiveManager)
    {
        _data = data;
        // collision geometry of all of Night City, read on first use: start while the file opens
        geometryCacheService.Preload();
    }

    public RDTMeshViewModel(entEntityTemplate ent, RedDocumentViewModel file,
        ISettingsManager settingsManager,
        IGameControllerFactory gameController,
        ILoggerService loggerService,
        IModTools modTools,
        GeometryCacheService geometryCacheService,
        IModifierViewStateService modifierSvc,
        IArchiveManager? archiveManager = null)
        : this(file, MeshViewHeaders.EntityPreview, settingsManager, gameController, loggerService, modTools,
            geometryCacheService, modifierSvc, archiveManager)
    {
        _data = ent;
    }

    public string? SelectedNodeIndex;

    /// <summary>The nodeData entry to select within the node (a cooked node has a row per inner node); null for any.</summary>
    public int? SelectedNodeDataIndex;

    /// <summary>nodeData entries of the sector node last picked in the viewport ("12, 13").</summary>
    public string? LastSelectedNodeDataIndices { get; private set; }



    public override void Load()
    {
        if (IsLoaded)
        {
            RebuildMeshIfChanged();
            ResumeLiveMaterialUpdate();
            return;
        }

        appearanceWasAutoGenerated = false;

        materialWasAutoGenerated = false;

        try
        {
            foreach (var res in Parent.Cr2wFile.EmbeddedFiles)
            {
                if (!Parent.Files.ContainsKey(res.FileName))
                {
                    Parent.Files.Add(res.FileName, new CR2WFile()
                    {
                        RootChunk = res.Content
                    });
                }
            }

            EnsureEffectsManager();

            //EnvironmentMap = GetOrCreateTexture(Path.Combine(ISettingsManager.GetTemp_OBJPath(), "Cubemap_Grandcanyon.dds"));
            // Depth precision depends on the near/far ratio. The old 1e8 far plane with the
            // default tiny near plane left ~mm..cm depth resolution at character distance,
            // so a body under clothes (or a leg under ripped pants) z-fought through them.
            // Characters and props need fine depth; sectors and blocks need range.
            var (near, far) = _data switch
            {
                worldStreamingBlock => (1.0, 1E+6),
                worldStreamingSector => (0.1, 1E+5),
                _ => (0.01, 1E+4),
            };
            Camera = new HelixToolkit.Wpf.SharpDX.PerspectiveCamera()
            {
                NearPlaneDistance = near,
                FarPlaneDistance = far,
                LookDirection = new Vector3D(1f, -1f, -1f)
            };

            switch (_data)
            {
                case CMesh:
                    RenderMesh();
                    break;
                case worldStreamingSector:
                {
                    PanelVisibility.ShowSelectionPanel = true;
                    PanelVisibility.ShowToggleCollision = true;
                    PanelVisibility.ShowSearchPanel = true;
                    var app = new Appearance(Path.GetFileNameWithoutExtension(Parent.ContentId).Replace("-", "_"));

                    Appearances.Add(app);
                    SelectedAppearance = app;

                    RenderSectorSolo();
                    break;
                }
                case worldStreamingBlock:
                    PanelVisibility.ShowSearchPanel = true;
                    PanelVisibility.ShowToggleCollision = true;
                    PanelVisibility.ShowAddSectors = true;

                    RenderBlockSolo();
                    break;
                case entEntityTemplate:
                    PanelVisibility.ShowExportEntity = true;

                    try
                    {
                        RenderEntitySolo();
                    }
                    catch (Exception e)
                    {
                        _loggerService.Error(
                            $"Failed to render entity. Please ensure that all your component names are unique. If they are, open a ticket: \n${e}");
                    }

                    break;
                default:
                    break;
            }

        }
        catch (Exception ex)
        {
            Parent?.GetLoggerService().Error(ex);
        }

        // Mark loaded even on failure so a retry does not duplicate appearances
        // and leak another EffectsManager. The error is already logged.
        IsLoaded = true;
    }

    public override void Unload()
    {
        // Subscription stays: Load() after Unload would not re-subscribe.
        RollbackGeneratedData();

        // Live material update only while the preview is shown (Load resumes it).
        PauseLiveMaterialUpdate();
    }

    private bool _disposed;

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _modifierSvc.ModifierStateChanged -= ModifierStateChanged;
        StopLiveMaterialUpdate();
        RollbackGeneratedData();
        _textureCache.Clear();
        ReleaseTexturePins();
        ClearMultilayerShaderCache();
        _fileCache.Clear();

        var em = EffectsManager;
        EffectsManager = null;
        em?.Dispose();
    }

    private CMeshMaterialEntry? _generatedEntry;
    private CHandle<CMaterialInstance>? _generatedInstanceHandle;
    private CHandle<meshMeshAppearance>? _generatedAppearance;

    private static bool s_multilayerDiagnosticsLogged;

    public void EnsureEffectsManager()
    {
        if (EffectsManager is null || EffectsManager.IsDisposed)
        {
            // Default Helix effects + the multilayer pass. The shader is compiled once per
            // process; if that fails the pass is missing and multilayer materials are baked.
            var sw = System.Diagnostics.Stopwatch.StartNew();
            EffectsManager = new MultilayerEffectsManager();
            _effectsHaveMultilayerPass = MultilayerShader.IsEnabled;
            OnPropertyChanged(nameof(UseMultilayerShader));
            if (!MultilayerShader.IsEnabled && MultilayerShader.DisabledReason is { } reason && !s_multilayerDisabledLogged)
            {
                s_multilayerDisabledLogged = true;
                _loggerService.Info(reason);
            }

            if (!MultilayerShader.IsAvailable)
            {
                _loggerService.Warning($"[ML shader] not available, multilayer materials will be baked: {MultilayerShader.LastError}");
            }
            else if (sw.ElapsedMilliseconds > 200)
            {
                PreviewTrace($"[ML shader] effects ready in {sw.ElapsedMilliseconds} ms");
            }

            // The full report (vertex output / pixel input layouts, constant buffer check) only
            // when something is off, once per session.
            if (MultilayerShader.HasWarnings && !string.IsNullOrEmpty(MultilayerShader.Diagnostics) &&
                !s_multilayerDiagnosticsLogged)
            {
                s_multilayerDiagnosticsLogged = true;
                _loggerService.Warning("[ML shader] " + MultilayerShader.Diagnostics.TrimEnd());
            }
        }
    }

    private void RollbackGeneratedData()
    {
        if (_data is not CMesh data)
            return;

        if (materialWasAutoGenerated)
        {
            materialWasAutoGenerated = false;
            if (_generatedEntry != null)
                data.MaterialEntries.Remove(_generatedEntry);
            if (_generatedInstanceHandle != null)
                data.PreloadLocalMaterialInstances.Remove(_generatedInstanceHandle);
            _generatedEntry = null;
            _generatedInstanceHandle = null;
        }

        if (appearanceWasAutoGenerated)
        {
            appearanceWasAutoGenerated = false;
            if (_generatedAppearance != null)
                data.Appearances.Remove(_generatedAppearance);
            _generatedAppearance = null;
        }
    }


    #endregion

    #region properties

    private EffectsManager? _effectsManager;
    private HelixToolkit.Wpf.SharpDX.Camera? _camera;

    public EffectsManager? EffectsManager
    {
        get => _effectsManager;
        set => SetProperty(ref _effectsManager, value);
    }

    public HelixToolkit.Wpf.SharpDX.Camera? Camera
    {
        get => _camera;
        private set => SetProperty(ref _camera, value);
    }

    public SceneNodeGroupModel3D GroupModel { get; set; } = new SceneNodeGroupModel3D();

    //public List<Element3D> ModelGroup { get; set; } = new();
    public SmartElement3DCollection ModelGroup { get; set; } = new();

    public TextureModel? EnvironmentMap { get; set; }

    public bool IsRendered;

    public PanelVisibility PanelVisibility { get; set; } = new();

    [ObservableProperty] private ImageSource? _image;

    [ObservableProperty] private object? _selectedItem;

    [ObservableProperty] private string? _loadedModelPath;

    [ObservableProperty] private List<LoadableModel> _models = new();

    [ObservableProperty] private Dictionary<string, Rig> _rigs = new();

    [ObservableProperty] private List<Appearance> _appearances = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LodLevels))]
    [NotifyPropertyChangedFor(nameof(SelectedLod))]
    private Appearance? _selectedAppearance;

    /// <summary>
    /// LOD levels of the selected appearance, for the Level of Detail picker. A sector fills its
    /// appearance after the view is bound, so the picker reads this list (raised again then)
    /// rather than the appearance's dictionary.
    /// </summary>
    public IReadOnlyList<uint> LodLevels => SelectedAppearance?.LODLUT.Keys.OrderBy(k => k).ToList() ?? [];

    public uint SelectedLod
    {
        get => SelectedAppearance?.SelectedLOD ?? 1;
        set
        {
            if (SelectedAppearance is null || SelectedAppearance.SelectedLOD == value)
            {
                return;
            }

            SelectedAppearance.SelectedLOD = value;
            OnPropertyChanged();
        }
    }

    [ObservableProperty] private bool _isCtrlKeyPressed;

    [ObservableProperty] private bool _isLoaded;

    public bool CtrlKeyPressed { get; set; }

    public bool ShiftKeyPressed { get; set; }

    // We need to hold a copy of the property to avoid exceptions while filtering
    public List<Element3D> SelectedModelGroup
    {
        get => SelectedAppearance?.ModelGroup.ToList() ?? [];
        set
        {
            if (SelectedAppearance is null)
            {
                return;
            }

            var newElems = new SmartElement3DCollection();
            value.ForEach(v => newElems.Add(v));
            SelectedAppearance.ModelGroup = newElems;
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(SelectedModelGroup)));
        }
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        // An appearance picked after the mesh was edited (an appearance deleted, Un-Dynamify): the
        // appearances are built anew first and the same-named one is selected in the new set.
        if (e.PropertyName == nameof(SelectedAppearance) && SelectedAppearance is not null && RebuildMeshIfChanged())
        {
            base.OnPropertyChanged(e);
            return;
        }

        if (e.PropertyName == nameof(SelectedAppearance) && SelectedAppearance is not null)
        {
            // before the node tree is filled, so its check boxes read the carried state
            CarryChunkVisibility(SelectedAppearance);
            // the body under the clothes moves along to the appearance shown
            AttachPreviewBody(SelectedAppearance);
            if (SelectedAppearance.ModelGroup is not null)
            {
                SelectedModelGroup = SelectedAppearance.ModelGroup.ToList();
            }

            ApplyAppearancePreviewMaterials(SelectedAppearance);

            // Once materials were generated in this tab, other appearances get theirs on
            // selection: no gray models until Generate is pressed again.
            if (_materialsGenerated)
            {
                _ = AutoGenerateMaterialsAsync();
            }
        }

        // Meshes of a newly shown appearance / sector scene get the tab's wireframe mode.
        if (EffectiveWireframeMode != WireframeOff &&
            e.PropertyName is nameof(SelectedAppearance) or nameof(SelectedModelGroup))
        {
            ApplyWireframe();
        }

        base.OnPropertyChanged(e);
    }

    private bool _materialsGenerated;

    private static bool s_generateOnAppearanceSwitch = true;

    /// <summary>
    /// After Generate Materials, generate the materials of each appearance selected later (on),
    /// or leave a newly selected appearance as it is until Generate is pressed (off; appearances
    /// already generated keep their materials). Shared by all preview tabs, kept in the settings.
    /// </summary>
    public bool GenerateOnAppearanceSwitch
    {
        get => s_generateOnAppearanceSwitch;
        set
        {
            if (!SetProperty(ref s_generateOnAppearanceSwitch, value))
            {
                return;
            }

            _settingsManager.PreviewGenerateOnAppearanceSwitch = value;
            if (value && _materialsGenerated)
            {
                _ = AutoGenerateMaterialsAsync();
            }
        }
    }
    private bool _autoGenerating;

    /// <summary>
    /// Generates the materials of the selected appearance after a switch (cached materials are
    /// reused, so this is quick). If the selection changes again meanwhile, the newest one
    /// is generated next.
    /// </summary>
    private async Task AutoGenerateMaterialsAsync()
    {
        if (_autoGenerating || !s_generateOnAppearanceSwitch)
        {
            return;
        }

        _autoGenerating = true;
        try
        {
            while (IsLoadingMaterials)
            {
                await Task.Delay(50);
            }

            Appearance? done = null;
            while (SelectedAppearance is { } current && !ReferenceEquals(done, current))
            {
                done = current;
                // Files were read when Generate was pressed: no re-read from disk on every
                // switch (that re-parsed all meshes and materials on the UI thread).
                await GenerateMaterials(clearCache: false, refreshFromDisk: false);
            }
        }
        catch (Exception ex)
        {
            Parent?.GetLoggerService()?.Warning($"[Preview] materials for the selected appearance: {ex.Message}");
        }
        finally
        {
            _autoGenerating = false;
        }
    }

    private void ApplyAppearancePreviewMaterials(Appearance app)
    {
        if (app == null || IsLoadingMaterials)
        {
            return;
        }

        var names = app.Models.SelectMany(m => m.Materials.Select(x => x.Name)).ToHashSet();
        if (names.Count == 0)
        {
            names = app.RawMaterials.Keys.ToHashSet();
        }

        foreach (var name in names)
        {
            // Multilayer materials are shown by the shader and have no baked PNG.
            var (albedoPng, _, _) = GetMaterialFilePathsFromCache(name);
            if (_multilayerGpuData.ContainsKey(name) || File.Exists(albedoPng))
            {
                SetupPBRMaterial(name, force: true);
            }
        }

        // Sector / block previews keep their submeshes in the LOD table, not in Models.
        var submeshes = app.Models.Count > 0
            ? app.Models.SelectMany(m => m.Meshes)
            : app.LODLUT.Values.SelectMany(x => x);
        foreach (var sm in submeshes)
        {
            if (string.IsNullOrEmpty(sm.MaterialName))
            {
                continue;
            }

            sm.Material = SetupPBRMaterial(sm.MaterialName, force: true);
            // The albedo PNG may only exist now: re-decide transparency for it.
            ApplyRenderFlags(sm);
        }

        ApplyDecalsToSurfaces(app);
        ApplySkinNormalsUnderMakeup(app);
        RefreshMultilayerDebugMaterials();
        PinAppearanceTextures(app);
    }

    #endregion

    #region commands

    [RelayCommand]
    private void ExportEntity()
    {
        if (SelectedAppearance is null)
        {
            return;
        }
        if (SelectedAppearance.AppearanceName is null)
        {
            return;
        }

        var dlg = new SaveFileDialog
        {
            FileName = Path.GetFileNameWithoutExtension(Parent.RelativePath) + ".glb",
            Filter = "GLB files (*.glb)|*.glb|All files (*.*)|*.*"
        };

        if (!dlg.ShowDialog().GetValueOrDefault())
        {
            return;
        }

        var outFile = new FileInfo(dlg.FileName);
        // will only use archive files (for now)
        var appearanceName = SelectedAppearance.AppearanceName.NotNull();
        if (_modTools.ExportEntity(Parent.Cr2wFile, appearanceName, outFile))
        {
            Parent?.GetLoggerService().Success($"Entity with appearance '{appearanceName}'exported: {dlg.FileName}");
        }
        else
        {
            Parent?.GetLoggerService().Error($"Error exporting entity with appearance '{appearanceName}'");
        }
    }

    [RelayCommand]
    private void ExtractShaders()
    {
        if (_settingsManager.CP77ExecutablePath is null)
        {
            return;
        }

        ShaderCacheReader.ExtractShaders(new FileInfo(_settingsManager.CP77ExecutablePath), ISettingsManager.GetTemp_OBJPath());
    }

    private bool _isCollisionRendered = true;

    /// <summary>Collision nodes shown (the Sector section's "Show collision" box).</summary>
    public bool ShowCollision
    {
        get => _isCollisionRendered;
        set
        {
            if (_isCollisionRendered != value)
            {
                ToggleCollision();
            }
        }
    }

    [RelayCommand]
    public void ToggleCollision()
    {
        if (SelectedAppearance is null)
        {
            return;
        }

        _isCollisionRendered = !_isCollisionRendered;
        OnPropertyChanged(nameof(ShowCollision));

        foreach (var element in SelectedAppearance.ModelGroup)
        {
            SetRenderingState(element);
        }
    }

    private void SetRenderingState(Element3D element)
    {
        if (element is GroupModel3DExt groupModel)
        {
            if (groupModel.Name != null && groupModel.Name.StartsWith("collisionNode_"))
            {
                groupModel.IsRendering = _isCollisionRendered;
                return;
            }

            foreach (var child in groupModel.Children)
            {
                SetRenderingState(child);
            }
        }

        if (element is not SubmeshComponent submesh || submesh.Name == null || !submesh.Name.StartsWith("collisionNode_"))
        {
            return;
        }

        submesh.IsRendering = _isCollisionRendered;
    }

    #endregion

    #region methods

    private bool appearanceWasAutoGenerated = false;

    private bool materialWasAutoGenerated = false;

    public void RenderMesh()
    {
        // TODO [mana] does IsLoadingMaterials check work as expected here?
        if (IsRendered && !IsLoadingMaterials)
        {
            return;
        }
        IsRendered = true;
        if (_data is not CMesh data)
        {
            return;
        }
        RememberMeshStructure();
        var materials = new Dictionary<string, Material>();

        // If there are no local materials defined that we can use to render the mesh, generate one
        if (data.MaterialEntries.Count == 0 || data.MaterialEntries.All((entry) => !entry.IsLocalInstance))
        {
            materialWasAutoGenerated = true;
            _generatedEntry = new CMeshMaterialEntry() { Name = (CName)"default (generated)", Index = 0, IsLocalInstance = true };
            data.MaterialEntries.Add(_generatedEntry);
            var generatedInstance = new CMaterialInstance()
            {
                BaseMaterial = new CResourceReference<RED4.Types.IMaterial>(@"engine\materials\metal_base.remt")
            };
            generatedInstance.Values.Add(new CKeyValuePair("BaseColor", (ResourcePath)@"base\surfaces\materials\default\debug_d.xbm"));
            _generatedInstanceHandle = new CHandle<CMaterialInstance>(generatedInstance);
            data.PreloadLocalMaterialInstances.Add(_generatedInstanceHandle);
        }

        if (data.Appearances.Count == 0)
        {
            appearanceWasAutoGenerated = true;
            var app = new meshMeshAppearance();

            for (var i = 0; i < 21; i++)
            {
                app.ChunkMaterials.Add((CName)"default (generated)");
            }

            _generatedAppearance = new CHandle<meshMeshAppearance>(app);
            data.Appearances.Add(_generatedAppearance);
        }

        foreach (var me in data.MaterialEntries)
        {
            var name = GetUniqueMaterialName(me.Name.ToString().NotNull(), data);
            if (!me.IsLocalInstance)
            {
                var extMaterial = new Material(name);
                FillFromExternal(extMaterial, data, me);
                materials[name] = extMaterial;
                continue;
            }
            var inst = GetLocalMaterialInstance(data, me.Index);
            if (inst == null)
            {
                Parent?.GetLoggerService().Warning($"No local material with index {me.Index} found.");
                continue;
            }

            var material = new Material(name)
            {
                Instance = inst,
            };

            foreach (var pair in inst.Values)
            {
                var k = pair.Key.ToString().NotNull();
                material.Values[k] = pair.Value;
            }

            materials[name] = material;
        }

        // with the project's resource patches merged, once Generate Materials turned them on
        var appearanceSource = AppearanceSource(data, null);
        var patchMaterials = new Dictionary<CMesh, Dictionary<string, Material>>();
        var appIndex = 0;
        foreach (var handle in appearanceSource.Appearances)
        {
            if (handle.GetValue() is not meshMeshAppearance mmapp)
            {
                appIndex++;
                continue;
            }

            var appMaterials = new List<Material>();

            foreach (var materialName in ChunkMaterialNames(appearanceSource, appIndex))
            {
                appMaterials.Add(AppearanceChunkMaterial(materials, materialName, data, null, appearanceSource, mmapp, patchMaterials));
            }

            var appearance = new Appearance(mmapp.Name.ToString().NotNull());

            var model = new LoadableModel(Path.GetFileNameWithoutExtension(Parent?.ContentId ?? "").Replace("-", "_").Replace(".", "_"))
            {
                MeshFile = Parent?.Cr2wFile,
                AppearanceIndex = appIndex,
                AppearanceName = mmapp.Name,
                Materials = appMaterials,
                IsEnabled = true
            };
            appearance.Models.Add(model);
            appearance.BindableModels.Add(model);
            foreach (var material in materials.Values)
            {
                _buildingAppearance = appearance;
                appearance.RawMaterials[material.Name] = material;
            }

            // a patched appearance's materials, from its patch mesh, over the mesh's of the same name
            foreach (var material in appMaterials.Where(m => patchMaterials.Values.Any(p => p.ContainsValue(m))))
            {
                _buildingAppearance = appearance;
                appearance.RawMaterials[material.Name] = material;
            }

            model.Meshes = MakeMesh(data, ulong.MaxValue, model.AppearanceIndex);

            var materialIndex = 0;
            foreach (var m in model.Meshes)
            {
                if (!appearance.LODLUT.TryGetValue(m.LOD, out var value))
                {
                    value = [];
                    appearance.LODLUT[m.LOD] = value;
                }

                // Ensure materialIndex is within the bounds of a.RawMaterials.Keys
                if (materialIndex >= appearance.RawMaterials.Keys.Count)
                {
                    materialIndex = 0; // Or handle this scenario as appropriate for your application
                }

                if (appearance.RawMaterials.Keys.Count > 0)
                {
                    var materialKey = appearance.RawMaterials.Keys.ElementAt(materialIndex);
                    m.MaterialName ??= materialKey;

                    value.Add(m);
                }
            }

            appearance.ModelGroup.AddRange(AddMeshesToRiggedGroups(appearance));

            Appearances.Add(appearance);
            appIndex++;
        }

        SelectedAppearance = Appearances.FirstOrDefault();
    }


    public GroupModel3D GroupFromRigBone(Rig rig, RigBone bone, Dictionary<string, GroupModel3D> groups)
    {
        var group = new GroupModel3DExt()
        {
            Name = bone.Name,
            Text = bone.Name,
            Transform = new MatrixTransform3D(bone.Matrix.ToMatrix3D())
        };
        foreach (var child in bone.Children)
        {
            group.Children.Add(GroupFromRigBone(rig, child, groups));
        }
        groups.Add(rig.Name + ":" + bone.Name, group);
        return group;
    }


    public GroupModel3D GroupFromModel(LoadableModel model)
    {
        var group = new MeshComponent();
        try
        {
            group.Name = !string.IsNullOrEmpty(model.Name) && char.IsDigit(model.Name[0]) ? $"_{model.Name}" : $"{model.Name}";
            group.Text = model.Name;
            group.AppearanceName = model.AppearanceName;
            group.Transform = model.Transform;
            group.IsRendering = model.IsEnabled;
            group.DepotPath = model.DepotPath;
        }
        catch (Exception ex)
        {
            Console.Write(ex);
        }

        foreach (var mesh in model.Meshes)
        {
            group.Children.Add(mesh);
        }

        foreach (var child in model.Models)
        {
            group.Children.Add(GroupFromModel(child));
        }
        return group;
    }

    /// <summary>
    /// The entity's mesh components, flat, as the Blender add-on lists them. Rigs are not tree
    /// nodes (their bone chains drew nothing and hid nothing useful): a component bound to a
    /// bone or slot is placed from the bone's pose and the rig's transform, and its binding is
    /// written next to its name unless it is the base rig (root / deformations).
    /// </summary>
    private List<Element3D> AddMeshesToRiggedGroups(Appearance app)
    {
        var modelGroups = new List<Element3D>();
        foreach (var model in app.BindableModels)
        {
            var group = GroupFromModel(model);
            if (EntityPlacementMatrix(model) is { } placement)
            {
                AppendTransform(group, placement);
            }

            if (BindingLabel(model) is { } label && group is GroupModel3DExt named)
            {
                named.Text = $"{model.Name}  ({label})";
            }

            modelGroups.Add(group);
        }

        return modelGroups;
    }

    /// <summary>Rigs every entity has; bindings to them are not worth a label.</summary>
    private static bool IsBaseRig(string? name) => name is null or "" or "root" or "deformations";

    /// <summary>Where a component bound to a rig, a bone or a slot goes, or null when nowhere special.</summary>
    private Matrix3D? EntityPlacementMatrix(LoadableModel model)
    {
        if (model.BindName is not { } bind)
        {
            return null;
        }

        // The rigs that used to be drawn as tree groups placed their bones with their transform.
        Matrix3D RigMatrix(string? rigName) =>
            !IsBaseRig(rigName) && rigName != null && Rigs.TryGetValue(rigName, out var rig)
                ? rig.Matrix.ToMatrix3D()
                : Matrix3D.Identity;

        if (model.SlotName is null or "None")
        {
            return null;
        }

        if (_slotSets.TryGetValue(bind, out var slotSet))
        {
            return BindingMatrix(bind, model.SlotName) is { } slotMatrix
                ? slotMatrix * (slotSet.Slots.ContainsKey(model.SlotName) ? RigMatrix(slotSet.BindName) : Matrix3D.Identity)
                : null;
        }

        if (BoneBindMatrix(bind, model.SlotName) is { } bone)
        {
            return bone * RigMatrix(bind);
        }

        return Rigs.ContainsKey(bind) && !IsBaseRig(bind) ? RigMatrix(bind) : null;
    }

    /// <summary>"skin: face_rig", "bind: weapon_slots · Hand_R"... or null for the base rig.</summary>
    private static string? BindingLabel(LoadableModel model)
    {
        var parts = new List<string>();
        if (!IsBaseRig(model.SkinName))
        {
            parts.Add($"skin: {model.SkinName}");
        }

        if (!IsBaseRig(model.BindName) && model.BindName != model.SkinName)
        {
            parts.Add(model.SlotName is null or "None" ? $"bind: {model.BindName}" : $"bind: {model.BindName} · {model.SlotName}");
        }
        else if (!IsBaseRig(model.BindName) && model.SlotName is not (null or "None"))
        {
            parts.Add($"bone: {model.SlotName}");
        }

        return parts.Count > 0 ? string.Join(", ", parts) : null;
    }

    private IEnumerable<LoadableModel> LoadPartsValues(appearanceAppearanceDefinition appDef)
    {
        if (appDef.PartsValues.Count is 0)
        {
            return [];
        }

        List<LoadableModel> ret = [];
        var appModels = new Dictionary<string, LoadableModel>();

        foreach (var appDefPartsValue in appDef.PartsValues)
        {
            if (appDefPartsValue is not appearanceAppearancePart partValue ||
                partValue.Resource.DepotPath.GetResolvedText() is not string path || path == "")
            {
                continue;
            }

            List<entIComponent> components = [];
            try
            {
                var meshEntityFile = GetProjectOrDepotFile(path);
                if (meshEntityFile?.RootChunk is not entEntityTemplate entityTemplate)
                {
                    continue;
                }

                components.AddRange(entityTemplate.Components);
            }
            catch

            {
                Parent?.GetLoggerService().Warning($"Failed to read partsValue from {path}");
                continue;
            }

            foreach (var entityTemplateComponent in components)
            {
                if (entityTemplateComponent is not (IRedMeshComponent or entPhysicalDestructionComponent or entClothComponent) ||
                    entityTemplateComponent is not entIComponent { Name: var componentCName } ||
                    componentCName.GetResolvedText() is not string s || s == "")
                {
                    continue;
                }

                ProcessComponents(entityTemplateComponent, appModels);
                if (appModels.TryGetValue(s, out var model))
                {
                    ret.Add(model);
                }
            }
        }

        return ret;
    }


    private void LoadPartsOverrides(appearanceAppearanceDefinition appDef, List<LoadableModel> aModels)
    {
        if (appDef.PartsOverrides.Count == 0)
        {
            return;
        }

        foreach (var partOverride in appDef.PartsOverrides)
        {
            if (partOverride.ComponentsOverrides.Count == 0)
            {
                continue;
            }

            var hasComponentOverride = partOverride.PartResource.DepotPath.GetResolvedText() is string and not "";

            foreach (var compOverride in partOverride.ComponentsOverrides)
            {
                if (compOverride.ComponentName == CName.Empty)
                {
                    continue;
                }

                // Set ChunkMasks and appearance name from PartsOverride
                foreach (var loadableModel in aModels.Where((m) => m.ComponentName == compOverride.ComponentName).ToList())
                {
                    loadableModel.ChunkMask = compOverride.ChunkMask;
                    if (hasComponentOverride && compOverride.MeshAppearance != CName.Empty)
                    {
                        loadableModel.AppearanceName = compOverride.MeshAppearance;
                    }
                }
            }
        }
    }


    private List<LoadableModel> LoadMeshes(IList<RedBaseClass>? chunks, string? appearanceName = null)
    {
        if (chunks == null || chunks.Count == 0)
        {
            return [];
        }

        CollectLightZones(chunks);

        var appModels = new Dictionary<string, LoadableModel>();

        foreach (var component in chunks)
        {
            ProcessComponents(component, appModels, appearanceName);
        }

        var list = new List<LoadableModel>();

        foreach (var model in appModels.Values)
        {
            var matrix = new SeparateMatrix();
            //GetResolvedMatrix(model, ref matrix, appModels);
            model.Transform = new MatrixTransform3D(model.Matrix.ToMatrix3D());
            if (model.Name.Contains("shadow") || model.Name.Contains("AppearanceProxyMesh") || model.Name.Contains("cutout") ||
                model.Name == "" || IsShadowMesh(model.DepotPath))
            {
                model.IsEnabled = false;
            }

            list.Add(model);
        }

        if (list.Count != 0)
        {
            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.Ordinal));
        }


        return list;
    }

    /// <summary>
    /// Shadow-only meshes (weapons: w_..._shadow.mesh) only cast the shadow in game. Their component
    /// names don't always say so, so they are recognized by the mesh file name too.
    /// </summary>
    private static bool IsShadowMesh(ResourcePath depotPath) =>
        depotPath.GetResolvedText() is string path &&
        Path.GetFileNameWithoutExtension(path).EndsWith("_shadow", StringComparison.OrdinalIgnoreCase);

    private static Material CreateDefaultMaterial() => new("default")
    {
        Instance = new CMaterialInstance()
        {
            BaseMaterial = new CResourceReference<IMaterial>(@"engine\materials\metal_base.remt")
        }
    };


    /// <summary>
    /// Resolves the appearance index. Exact (case-insensitive) match, otherwise first in list.
    /// Kept separate to minimize merge conflicts with upstream appearance-selection changes.
    /// </summary>
    private int ResolveAppearanceIndex(List<string> apps, string? meshApp)
    {
        ArgumentNullException.ThrowIfNull(meshApp);

        if (meshApp == "default" || apps.Count == 0)
            return 0;

        var index = apps.FindIndex(a => a.Equals(meshApp, StringComparison.OrdinalIgnoreCase));
        return index != -1 ? index : 0;
    }

    private void ProcessComponents(RedBaseClass component, Dictionary<string, LoadableModel> appModels, string? appearanceName = null)
    {
        var scale = new Vector3() { X = 1, Y = 1, Z = 1 };
        var depotPath = ResourcePath.Empty;
        var componentName = "";
        var enabled = true;
        var meshApp = "default";
        var chunkMask = 18446744073709551615;
        var chunkList = new List<bool>(new bool[64]);

        if (component is entMeshComponent emc)
        {
            scale = emc.VisualScale;
            enabled = emc.IsEnabled;
        }

        //adds more clothing if present
        if (component is entSkinnedClothComponent cloth)
        {
            depotPath = cloth.GraphicsMesh.DepotPath;
            meshApp = cloth.MeshAppearance;
            chunkMask = cloth.ChunkMask;
            componentName = cloth.Name;
            enabled = cloth.IsEnabled;
        }
        else if (component is IRedMeshComponent mc)
        {
            depotPath = mc.Mesh.DepotPath;
            meshApp = mc.MeshAppearance;
            chunkMask = mc.ChunkMask;
            componentName = mc.Name;
        }
        // Destructible parts (fan blades, glass, signs...) and simulated cloth (flags, curtains)
        // have a mesh too, but are not IRedMeshComponent: they were left out of entities.
        else if (component is entPhysicalDestructionComponent destruction)
        {
            depotPath = destruction.Mesh.DepotPath;
            meshApp = destruction.MeshAppearance;
            componentName = destruction.Name;
            enabled = destruction.IsEnabled;
        }
        else if (component is entClothComponent clothMesh)
        {
            depotPath = clothMesh.Mesh.DepotPath;
            componentName = clothMesh.Name;
            enabled = clothMesh.IsEnabled;
        }

        var enabledChunks = new ObservableCollection<int>();

        for (var i = 0; i < 64; i++)
        {
            chunkList[i] = (chunkMask & 1UL << i) > 0;
            if (chunkList[i])
            {
                enabledChunks.Add(i);
            }
        }

        if (component is not entIPlacedComponent epc || depotPath == ResourcePath.Empty || depotPath.GetRedHash() == 0)
        {
            return;
        }

        var meshFile = GetProjectOrDepotFile(depotPath);

        if (meshFile is not { RootChunk: CMesh mesh })
        {
            Parent?.GetLoggerService().Warning($"Couldn't find mesh file: {depotPath} / {depotPath.GetRedHash()}");
            return;
        }

        var meshPath = depotPath.GetResolvedText() ?? string.Empty;

        var matrix = ToSeparateMatrix(epc.LocalTransform);

        string? bindName = null, slotName = null;
        if ((epc.ParentTransform?.GetValue() ?? null) is entHardTransformBinding ehtb)
        {
            bindName = ehtb.BindName;
            slotName = ehtb.SlotName;
        }

        var skinName = epc is entISkinTargetComponent { Skinning: var skinning } &&
                       skinning?.GetValue() is entSkinningBinding skin
            ? skin.BindName.GetResolvedText()
            : null;

        matrix.Scale(ToScaleVector3D(scale));

        var materials = new Dictionary<string, Material>();


        foreach (var me in mesh.MaterialEntries)
        {
            var name = GetUniqueMaterialName(me.Name.ToString().NotNull(), mesh, meshPath);
            if (!me.IsLocalInstance)
            {
                var extMaterial = new Material(name);
                FillFromExternal(extMaterial, mesh, me);
                materials[name] = extMaterial;
                continue;
            }

            var inst = GetLocalMaterialInstance(mesh, me.Index);

            //CMaterialInstance bm = null;
            //if (File.GetFileFromDepotPathOrCache(inst.BaseMaterial.DepotPath) is var file)
            //{
            //    bm = (CMaterialInstance)file.RootChunk;
            //}
            if (inst is null)
            {
                _loggerService.Error($"Failed to load material {name}! Check your mesh materials!");
                materials[name] = CreateDefaultMaterial();
                continue;
            }

            var material = new Material(name) { Instance = inst, };

            foreach (var pair in inst.Values)
            {
                var k = pair.Key.ToString().NotNull();
                material.Values[k] = pair.Value;
            }

            materials[name] = material;
        }

        if (materials.Count == 0)
        {
            materials.Add("default", CreateDefaultMaterial());
        }
        // with the project's resource patches merged, once Generate Materials turned them on
        var appearanceSource = AppearanceSource(mesh, meshPath);
        var apps = new List<string>();
        foreach (var handle in appearanceSource.Appearances)
        {
            var app = handle.GetValue();
            if (app is meshMeshAppearance mmapp)
            {
                apps.Add(mmapp.Name.ToString().NotNull());
            }
        }

        if (apps.Count == 0)
        {
            apps.Add("default");
        }

        // Override with explicitly requested appearance if it exists
        if (appearanceName is not null && apps.Contains(appearanceName, StringComparer.OrdinalIgnoreCase))
        {
            meshApp = appearanceName;
        }

        var appIndex = ResolveAppearanceIndex(apps, meshApp);

        var appMaterials = new List<Material>();
        var chunkMaterialNames = new List<string>();

        if (appIndex >= 0 && appIndex < appearanceSource.Appearances.Count)
        {
            var handle = appearanceSource.Appearances[appIndex];
            if (handle.GetValue() is meshMeshAppearance mmApp)
            {
                var patchMaterials = new Dictionary<CMesh, Dictionary<string, Material>>();
                foreach (var m in ChunkMaterialNames(appearanceSource, appIndex))
                {
                    chunkMaterialNames.Add(m.ToString() ?? string.Empty);
                    appMaterials.Add(AppearanceChunkMaterial(materials, m.ToString().NotNull(), mesh, meshPath,
                        appearanceSource, mmApp, patchMaterials));
                }
            }
        }

        if (appMaterials.Count == 0)
        {
            appMaterials.Add(CreateDefaultMaterial());
        }

        var modelName = (epc.Name.ToString() ?? "").Replace(".", "");
        var counter = 0;
        while (appModels.ContainsKey(modelName))
        {
            counter += 1;
            modelName = $"{(epc.Name.ToString() ?? "").Replace(".", "")}_DUPLICATE_{counter}";
        }

        var model = new LoadableModel(modelName)
        {
            ComponentName = (CName)(componentName ?? ""),
            MeshFile = meshFile,
            AppearanceIndex = appIndex,
            AppearanceName = meshApp,
            Matrix = matrix,
            Materials = appMaterials,
            IsEnabled = enabled && component is not entAppearanceProxyMeshComponent && !IsProxyMesh(depotPath, chunkMaterialNames),
            BindName = bindName,
            SlotName = slotName,
            SkinName = skinName,
            ChunkMask = chunkMask,
            ChunkList = chunkList,
            EnabledChunks = enabledChunks,
            DepotPath = depotPath
        };

        appModels.Add(modelName, model);
    }

    private static readonly HashSet<string> s_proxyMaterialNames = new(StringComparer.OrdinalIgnoreCase) { "Body", "Hair", "Glass", "Lights" };

    /// <summary>
    /// A simplified stand-in of the whole character or vehicle (distance / appearance proxy):
    /// a "proxy" mesh file or one in a proxy folder (base\vehicles\appearances\standard\proxy\...), or a mesh
    /// whose materials are only the proxy's generic Body, Hair, Glass, Lights. Hidden like AppearanceProxyMesh
    /// components (whatever their mesh is called): drawn, it doubles the real meshes.
    /// </summary>
    private static bool IsProxyMesh(ResourcePath depotPath, List<string> chunkMaterialNames)
    {
        var path = depotPath.GetResolvedText() ?? string.Empty;
        if (Path.GetFileNameWithoutExtension(path).Contains("proxy", StringComparison.OrdinalIgnoreCase) ||
            path.Contains(@"\proxy\", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return chunkMaterialNames.Count > 0 &&
               chunkMaterialNames.Contains("Body", StringComparer.OrdinalIgnoreCase) &&
               chunkMaterialNames.All(s_proxyMaterialNames.Contains);
    }

    public void GetResolvedMatrix(IBindable bindable, ref SeparateMatrix matrix, Dictionary<string, LoadableModel> models)
    {
        matrix.Append(bindable.Matrix);

        if (bindable.BindName == null)
        {
            return;
        }

        if (bindable is not LoadableModel)
        {
            if (Rigs.TryGetValue(bindable.BindName, out var value))
            {
                GetResolvedMatrix(value, ref matrix, models);
            }

            return;
        }

        if (models.TryGetValue(bindable.BindName, out var boundModel))
        {
            GetResolvedMatrix(boundModel, ref matrix, models);
        }
        else if (_slotSets.TryGetValue(bindable.BindName, out var value))
        {
            if (bindable.SlotName != null && value.Slots.TryGetValue(bindable.SlotName, out var slot))
            {
                var bindname = value.BindName;
                if (bindname is not null && Rigs.ContainsKey(bindname))
                {
                    var rigBone = Rigs[bindname].Bones.Where(x => x.Name == slot).FirstOrDefault(defaultValue: null);

                    while (rigBone != null)
                    {
                        matrix.AppendPost(rigBone.Matrix);
                        rigBone = rigBone.Parent as RigBone;
                    }
                }
            }

            // not sure this does anything anywhere
            GetResolvedMatrix(value, ref matrix, models);
        }
    }



    public override ERedDocumentItemType DocumentItemType => ERedDocumentItemType.W2rcBuffer;



    public static Matrix3D ToMatrix3D(QsTransform qs)
    {
        var matrix = new Matrix3D();
        matrix.Rotate(ToQuaternion(qs.Rotation));
        matrix.Translate(ToVector3D(qs.Translation));
        matrix.Scale(ToScaleVector3D(qs.Scale));
        return matrix;
    }

    public static Matrix3D ToMatrix3D(WorldTransform wt)
    {
        var matrix = new Matrix3D();
        matrix.Rotate(ToQuaternion(wt.Orientation));
        matrix.Translate(ToVector3D(wt.Position));
        return matrix;
    }

    public static SeparateMatrix ToSeparateMatrix(QsTransform qs)
    {
        var matrix = new SeparateMatrix();
        matrix.Rotate(ToQuaternion(qs.Rotation));
        matrix.Translate(ToVector3D(qs.Translation));
        matrix.Scale(ToScaleVector3D(qs.Scale));
        return matrix;
    }

    public static SeparateMatrix ToSeparateMatrix(WorldTransform wt)
    {
        var matrix = new SeparateMatrix();
        matrix.Rotate(ToQuaternion(wt.Orientation));
        matrix.Translate(ToVector3D(wt.Position));
        return matrix;
    }

    //public static System.Windows.Media.Media3D.Quaternion ToQuaternion(RED4.Types.Quaternion q) => new System.Windows.Media.Media3D.Quaternion(q.I, q.J, q.K, q.R);

    public static System.Windows.Media.Media3D.Quaternion ToQuaternion(RED4.Types.Quaternion q) => new(q.I, q.K, -q.J, q.R);
    public static System.Windows.Media.Media3D.Quaternion ToQuaternionOG(RED4.Types.Quaternion q) => new(q.I, q.J, q.K, q.R);

    //public static Vector3D ToVector3D(WorldPosition v) => new Vector3D(v.X, v.Y, v.Z);

    //public static Vector3D ToVector3D(Vector4 v) => new Vector3D(v.X, v.Y, v.Z);

    //public static Vector3D ToVector3D(Vector3 v) => new Vector3D(v.X, v.Y, v.Z);

    public static Vector3D ToVector3D(WorldPosition v) => new((float)v.X, (float)v.Z, -(float)v.Y);

    public static Vector3D ToVector3D(Vector4 v) => new(v.X, v.Z, -v.Y);

    public static Vector3D ToVector3D(Vector3 v) => new(v.X, v.Z, -v.Y);

    public static Vector3D ToScaleVector3D(Vector4 v) => new(v.X, v.Z, v.Y);

    public static Vector3D ToScaleVector3D(Vector3 v) => new(v.X, v.Z, v.Y);

    public static Matrix3D ToMatrix3D(CMatrix matrix) => new(matrix.X.X, matrix.Y.X, matrix.Z.X, matrix.W.X,
                                                                      matrix.X.Y, matrix.Y.Y, matrix.Z.Y, matrix.W.Y,
                                                                      matrix.X.Z, matrix.Y.Z, matrix.Z.Z, matrix.W.Z,
                                                                      matrix.X.W, matrix.Y.W, matrix.Z.W, matrix.W.W);
    //public static Matrix3D ToMatrix3D(CMatrix matrix) => new Matrix3D(matrix.X.X, matrix.Z.X, -matrix.Y.X, matrix.W.X,
    //                                                                  matrix.X.Z, matrix.Z.Z, -matrix.Y.Z, matrix.W.Z,
    //                                                                  -matrix.X.Y, -matrix.Z.Y, matrix.Y.Y, -matrix.W.Y,
    //                                                                  matrix.X.W, matrix.Z.W, -matrix.Y.W, matrix.W.W);
    //public static Matrix3D ToMatrix3D(CMatrix matrix) => new Matrix3D(matrix.W.W, matrix.X.W, matrix.Y.W, matrix.Z.W,
    //                                                                  matrix.W.X, matrix.X.X, matrix.Y.X, matrix.Z.X,
    //                                                                  matrix.W.Y, matrix.X.Y, matrix.Y.Y, matrix.Z.Y,
    //                                                                  matrix.W.Z, matrix.X.Z, matrix.Y.Z, matrix.Z.Z);
    //public static Matrix3D ToMatrix3D(CMatrix matrix) => new Matrix3D(matrix.X.X, matrix.X.Y, matrix.X.Z, matrix.X.W,
    //                                                                  matrix.Y.X, matrix.Y.Y, matrix.Y.Z, matrix.Y.W,
    //                                                                  matrix.Z.X, matrix.Z.Y, matrix.Z.Z, matrix.Z.W,
    //                                                                  matrix.W.X, matrix.W.Y, matrix.W.Z, matrix.W.W);

    public void CenterCameraToCoord(Vector3 coord)
    {
        Camera?.AnimateTo(
                new System.Windows.Media.Media3D.Point3D(coord.X, coord.Z + s_distanceCameraUnits, -coord.Y + s_distanceCameraUnits),
                new Vector3D(0, -s_distanceCameraUnits, -s_distanceCameraUnits),
                new Vector3D(0, s_cameraUpDirectionFactor, -s_cameraUpDirectionFactor),
                s_cameraAnimationTime);
    }

    // Left press on empty space: a click (not a camera drag) there clears the selection.
    private System.Windows.Point? _emptyPressAt;

    public void MouseDown3D(object sender, RoutedEventArgs e)
    {
        _emptyPressAt = null;
        if (e is MouseDown3DEventArgs { HitTestResult: null } empty &&
            empty.OriginalInputEventArgs is MouseButtonEventArgs { ChangedButton: MouseButton.Left })
        {
            _emptyPressAt = empty.Position;
            return;
        }

        if (e is not MouseDown3DEventArgs args || args.HitTestResult == null)
        {
            return;
        }

        var mouseButtonEventArgs = (MouseButtonEventArgs)args.OriginalInputEventArgs;
        MouseDown3DSector(sender, args, mouseButtonEventArgs);
        MouseDown3DBlock(sender, args, mouseButtonEventArgs);

        CommonMouseDownEvents(args.HitTestResult.ModelHit, mouseButtonEventArgs);
    }

    public event EventHandler<string?>? OnSectorNodeSelected;

    /// <summary>Released where an empty-space press began (moved under 4 px): clears the selection.</summary>
    public void MouseUp3D(object sender, RoutedEventArgs e)
    {
        if (_emptyPressAt is not { } down || e is not MouseUp3DEventArgs args ||
            args.OriginalInputEventArgs is not MouseButtonEventArgs { ChangedButton: MouseButton.Left })
        {
            return;
        }

        _emptyPressAt = null;
        if ((args.Position - down).Length < 4)
        {
            ClearSelection();
            ClearSectorPick();
        }
    }

    /// <summary>Removes the selection highlight and the tree selection.</summary>
    public void ClearSelection()
    {
        RetoreSelectedMeshMaterial();
        CurrentSelection.Unselect();
        SelectedItem = null;
    }

    /// <summary>
    /// Nothing picked in the sector any more: the data tab and the Sector Objects tab drop the object too.
    /// </summary>
    private void ClearSectorPick()
    {
        if (LastSelectedNodeDataIndices is null && SelectedNodeIndex is null)
        {
            return;
        }

        SelectedNodeIndex = null;
        SelectedNodeDataIndex = null;
        LastSelectedNodeDataIndices = null;
        OnSectorNodeSelected?.Invoke(this, null);
    }


    private void CommonMouseDownEvents(object modelHit, MouseButtonEventArgs mouseButtonEventArgs)
    {
        if (mouseButtonEventArgs.LeftButton != MouseButtonState.Pressed || modelHit is not SubmeshComponent
            {
                Parent: MeshComponent { Parent: MeshComponent mesh }
            })
        {
            return;
        }

        List<string> loggerArgs = [];
        if (!string.IsNullOrEmpty(mesh.WorldNodeIndex))
        {
            loggerArgs.Add($"nodes[{mesh.WorldNodeIndex}] (Type: \"{mesh.WorldNodeType}\", nodeDataIndices: [{mesh.WorldNodeDataIndices}]");
        }

        if (mesh.CollisionActorId != null)
        {
            loggerArgs.Add($"Collision Actor: [{mesh.CollisionActorId}]");
        }

        if (modelHit is SubmeshComponent submesh)
        {
            if (submesh.CollisionActorId != null)
            {
                loggerArgs.Add($"Collision Actor: [{submesh.CollisionActorId}]");
            }

            if (CtrlKeyPressed)
            {
                //
                var v = submesh.BoundsSphereWithTransform.Center;
                // centre the view on the selected submesh2
                Camera?.LookAt(new System.Windows.Media.Media3D.Point3D(v.X, v.Y, v.Z), 100);
                loggerArgs.Add($"Mesh Bounds Centre: {v.X}, {v.Y}, {v.Z}");
            }

            if (ShiftKeyPressed)
            {
                // Zoom to the selected submesh
                ZoomToBounds(submesh.BoundsWithTransform);
            }
        }

        if (loggerArgs.Count == 0)
        {
            loggerArgs.Add("Mesh Name :");
        }




        Parent?.GetLoggerService().Info(string.Join(", ", loggerArgs) + ") " + mesh.Text);

        LastSelectedNodeDataIndices = mesh.WorldNodeDataIndices;
        OnSectorNodeSelected?.Invoke(this, mesh.WorldNodeIndex);
    }

    #endregion

    //TODO sort this

    #region meshhelper

    public Dictionary<string, PBRMaterial> Materials { get; set; } = new();

    public List<SubmeshComponent> MakeMesh(CMesh cMesh, ulong chunkMask = ulong.MaxValue, int appearanceIndex = 0, string? meshPath = null,
        System.Numerics.Matrix4x4[]? skinCorrections = null)
    {
        if (cMesh.RenderResourceBlob == null || cMesh.RenderResourceBlob.Chunk is not rendRenderMeshBlob rendblob)
        {
            return [];
        }

        using var ms = new MemoryStream(rendblob.RenderBuffer.Buffer.GetBytes());

        var meshesinfo = MeshTools.GetMeshesinfo(rendblob, cMesh);

        var expMeshes = MeshTools.ContainRawMesh(ms, meshesinfo, false, ulong.MaxValue);

        // a skinned mesh bound in another pose than its rig's rest: where the game shows it
        if (skinCorrections is not null)
        {
            foreach (var raw in expMeshes)
            {
                ApplySkinBindCorrections(raw, skinCorrections);
            }
        }

        var list = new List<SubmeshComponent>();

        // the appearances the chunk materials come from (with resource patches merged once they're on)
        var appearanceSource = AppearanceSource(cMesh, meshPath);

        var index = 0;
        foreach (var mesh in expMeshes)
        {
            ArgumentNullException.ThrowIfNull(mesh.positions);
            ArgumentNullException.ThrowIfNull(mesh.indices);
            ArgumentNullException.ThrowIfNull(mesh.normals);
            ArgumentNullException.ThrowIfNull(mesh.texCoords0);
            ArgumentNullException.ThrowIfNull(mesh.tangents);
            ArgumentNullException.ThrowIfNull(mesh.materialNames);

            var positions = new Vector3Collection(mesh.positions.Length);
            for (var i = 0; i < mesh.positions.Length; i++)
            {
                positions.Add(mesh.positions[i].ToVector3());
            }

            var indices = new IntCollection(mesh.indices.Length);
            for (var i = 0; i < mesh.indices.Length; i++)
            {
                indices.Add((int)mesh.indices[i]);
            }

            Vector3Collection normals;
            if (mesh.normals.Length > 0)
            {
                normals = new Vector3Collection(mesh.normals.Length);
                for (var i = 0; i < mesh.normals.Length; i++)
                {
                    normals.Add(mesh.normals[i].ToVector3());
                }
            }
            else
            {
                normals = new Vector3Collection(mesh.positions.Length);
                for (var i = 0; i < mesh.positions.Length; i++)
                {
                    normals.Add(new SharpDX.Vector3(0f, 1f, 0f));
                }
                //ComputeNormals(positions, indices, out normals);
            }

            Vector2Collection textureCoordinates;
            if (mesh.texCoords0.Length > 0)
            {
                textureCoordinates = new Vector2Collection(mesh.texCoords0.Length);
                for (var i = 0; i < mesh.texCoords0.Length; i++)
                {
                    textureCoordinates.Add(mesh.texCoords0[i].ToVector2Flip());
                }
            }
            else
            {
                textureCoordinates = new Vector2Collection(mesh.positions.Length);

                // Mesh material preview in WolvenKit fix for vehicles/entity preview (e.g. Villefort Columbus)
                // Prevents crash on cMesh.Parameters[0] when the mesh has no Parameters (most non-terrain meshes)
                if (cMesh.Parameters.Count > 0 &&
                    cMesh.Parameters[0]?.Chunk is meshMeshParamTerrain &&
                    TryGetTerrainUvGen(cMesh, out var uvGen))
                {
                    // Terrain vertices carry positions only: the game makes the UVs from them,
                    // uv = position.xy * UVGenScaleOffset.xy + UVGenScaleOffset.zw (the cell's
                    // textures cover it with a border, e.g. 1/130 for a 128 m cell). Preview
                    // positions are Y up (game Y = -Z); the textures have north at the top,
                    // so V grows southwards (with Z).
                    for (var i = 0; i < mesh.positions.Length; i++)
                    {
                        textureCoordinates.Add(new SharpDX.Vector2(
                            mesh.positions[i].X * uvGen.X + uvGen.Z,
                            mesh.positions[i].Z * uvGen.Y + uvGen.W));
                    }
                }
                else if (cMesh.Parameters.Count > 0 &&
                    cMesh.Parameters[0]?.Chunk is meshMeshParamTerrain &&
                    mesh.positions.Length > 0)
                {
                    // No UVGenScaleOffset: the textures span the submesh's own bounds, as the
                    // Blender add-on does (uv 0..1 over its X and game Y, north at the top).
                    float xMin = float.MaxValue, xMax = float.MinValue, yMin = float.MaxValue, yMax = float.MinValue;
                    foreach (var vp in mesh.positions)
                    {
                        var gy = -vp.Z;
                        xMin = Math.Min(xMin, vp.X);
                        xMax = Math.Max(xMax, vp.X);
                        yMin = Math.Min(yMin, gy);
                        yMax = Math.Max(yMax, gy);
                    }

                    var ex = xMax - xMin;
                    var ey = yMax - yMin;
                    for (var i = 0; i < mesh.positions.Length; i++)
                    {
                        var u = ex > 1e-6f ? (mesh.positions[i].X - xMin) / ex : 0f;
                        var v = ey > 1e-6f ? (-mesh.positions[i].Z - yMin) / ey : 0f;
                        textureCoordinates.Add(new SharpDX.Vector2(u, 1f - v));
                    }
                }
            }

            // Smooth per-vertex tangent frame from the preview UVs (see ComputeSmoothTangentFrame).
            // The shaders use it instead of the per-triangle screen-space frame, which showed
            // the triangles of smooth normal-mapped surfaces.
            // xyz only: ToVector3() divides by w, which is the handedness sign here (±1).
            List<SharpDX.Vector3>? sourceTangents = null;
            if (mesh.tangents.Length == positions.Count)
            {
                sourceTangents = new List<SharpDX.Vector3>(mesh.tangents.Length);
                foreach (var mt in mesh.tangents)
                {
                    sourceTangents.Add(new SharpDX.Vector3(mt.X, mt.Y, mt.Z));
                }
            }

            Vector3Collection tangents;
            Vector3Collection? bitangents;
            try
            {
                ComputeSmoothTangentFrame(positions, normals, textureCoordinates, indices, out tangents, out var smoothB, sourceTangents);
                bitangents = smoothB;
            }
            catch (Exception ex)
            {
                // Never let the tangent frame stop the preview: fall back to Helix's own.
                _loggerService.Warning($"[Tangents] submesh {index}: {ex.Message}");
                MeshBuilder.ComputeTangents(positions, normals, textureCoordinates, indices, out tangents, out var helixB);
                bitangents = helixB;
            }

            var sm = new SubmeshComponent()
            {
                Name = $"submesh_{index:D2}_LOD_{meshesinfo.LODLvl[index]:D2}",
                Text = $"submesh_{index:D2}_LOD_{meshesinfo.LODLvl[index]:D2}",
                LOD = meshesinfo.LODLvl[index],
                IsRendering = (chunkMask & 1UL << index) > 0 && meshesinfo.LODLvl[index] == (SelectedAppearance?.SelectedLOD ?? 1),
                EnabledWithMask = (chunkMask & 1UL << index) > 0,
                //CullMode = SharpDX.Direct3D11.CullMode.Front,
                Geometry = new HelixToolkit.SharpDX.Core.MeshGeometry3D()
                {
                    Positions = positions,
                    Indices = indices,
                    Normals = normals,
                    TextureCoordinates = textureCoordinates,
                    Tangents = tangents,
                    BiTangents = bitangents
                },
                // No per-submesh bias: a body submesh with a high index used to be pulled
                // in front of the clothes over it. Only coplanar overlay layers get a bias below.
                DepthBias = 0
                //IsTransparent = true
            };

            // Mesh material preview in WolvenKit - safe material selection
            var chosenMatName = "default";
            if (ChunkMaterialNames(appearanceSource, appearanceIndex) is { } chunkNames && index < chunkNames.Count)
            {
                chosenMatName = chunkNames[index];
            }
            else if (mesh.materialNames is { Length: > 0 } matNames)
            {
                var safeIndex = appearanceIndex >= 0 && appearanceIndex < matNames.Length ? appearanceIndex : 0;
                chosenMatName = matNames[safeIndex];
            }

            sm.MaterialName = GetUniqueMaterialName(chosenMatName, cMesh, meshPath);
            // the light components bound to the mesh color its light zones
            KeepLightZones(sm.MaterialName, meshPath);
            sm.Material = SetupPBRMaterial(sm.MaterialName);

            // Glass tinted by vertex paint (TintFromVertexPaint) and light zones (the red picks the zone) read the
            // vertex colors; loaded only for them. Without colors a tint stays white, a light is zone 0.
            var lightZones = IsLightZoneMaterial(sm.MaterialName);
            if ((lightZones || sm.Material is MultilayerPBRMaterial { Extras.VertexTint: > 0f }) &&
                sm.Geometry is HelixToolkit.SharpDX.Core.MeshGeometry3D tintGeometry)
            {
                var missing = lightZones ? new SharpDX.Color4(0f, 0f, 0f, 1f) : new SharpDX.Color4(1f, 1f, 1f, 1f);
                var colors = new HelixToolkit.SharpDX.Core.Color4Collection(positions.Count);
                for (var vi = 0; vi < positions.Count; vi++)
                {
                    colors.Add(mesh.colors0 is { } vertexColors && vertexColors.Length == positions.Count
                        ? new SharpDX.Color4(vertexColors[vi].X, vertexColors[vi].Y, vertexColors[vi].Z, vertexColors[vi].W)
                        : missing);
                }

                tintGeometry.Colors = colors;
            }

            // Skip invisible decals (logos_invisible etc.) — empty mesh_decal with no params.
            if (sm.MaterialName.Contains("invisible", StringComparison.OrdinalIgnoreCase))
            {
                sm.IsRendering = false;
            }

            ApplyRenderFlags(sm);

            list.Add(sm);
            index++;
        }

        return list;

    }

    /// <summary>
    /// Transparency, depth bias and culling for a submesh, from its material kind, mask
    /// settings and (once baked) the albedo PNG's alpha. Called when the mesh is built and
    /// again after materials are generated, since the PNG may not exist on first build.
    /// </summary>
    private void ApplyRenderFlags(SubmeshComponent sm)
    {
        if (string.IsNullOrEmpty(sm.MaterialName))
            return;

        sm.IsTransparent = false;
        sm.DepthBias = 0;
        SetAlphaClip(sm.MaterialName, 0f);

        // Multilayer in the shader is always opaque (the shader has no alpha). Transparent
        // draws go through Helix's OIT passes, which would show it without its layers.
        if (_multilayerGpuData.ContainsKey(sm.MaterialName))
        {
            return;
        }

        if (TryGetRawMaterial(sm.MaterialName, out var invisibleMat) && IsInvisibleMaterial(invisibleMat))
        {
            sm.IsTransparent = true;
            return;
        }

        if (TryGetRawMaterial(sm.MaterialName, out var holoMat) && IsHologram(holoMat))
        {
            // a glow seen through: blended, from both sides
            sm.IsTransparent = true;
            MakeTwoSided(sm);
            return;
        }

        var kind = ClassifyMaterialFor(sm.MaterialName);

        if (Has(kind, MaterialKind.Makeup) || Has(kind, MaterialKind.Eyebrow))
        {
            // Coplanar with the face/skin: just enough bias to win the depth test.
            sm.DepthBias = -2;
            sm.IsTransparent = true;
        }
        else if (Has(kind, MaterialKind.Eye))
        {
            TryGetRawMaterial(sm.MaterialName, out var eyeMat);
            switch (GetEyePart(eyeMat, sm.MaterialName))
            {
                case EyePart.Eyeball:
                    // Solid: sorting it as transparent let the shadow/wet shells flicker through.
                    break;
                case EyePart.Lashes:
                    sm.IsTransparent = true;
                    sm.DepthBias = -1;
                    MakeTwoSided(sm);   // strands seen from both sides, lit correctly on each
                    break;
                default:
                    // Shadow / wetness shells sit just over the eyeball.
                    sm.IsTransparent = true;
                    sm.DepthBias = -1;
                    break;
            }
        }
        else if (Has(kind, MaterialKind.Glass))
        {
            // glass_deferred is drawn opaque in the game (glass-like metal, no transmission).
            if (!IsDeferredGlass(sm.MaterialName))
            {
                sm.IsTransparent = true;
                sm.DepthBias = -1;

                // One-sided glass shows only its front in the game (drawn from both sides, a
                // closed piece looked twice as dark). glass.mt keeps its back faces: the shader
                // draws them as glass backs (BackFacesReflectionPower / OpacityBackFace), so it
                // needs to know which winding is the front.
                if (TryGetRawMaterial(sm.MaterialName, out var glassFaceMat))
                {
                    var glassTemplate = GetTemplateFileName(glassFaceMat);
                    if (glassTemplate.Contains("onesided", StringComparison.OrdinalIgnoreCase))
                    {
                        SetFrontWinding(sm, SharpDX.Direct3D11.CullMode.Back);
                    }
                    else if (glassTemplate.Equals("glass", StringComparison.OrdinalIgnoreCase))
                    {
                        SetFrontWinding(sm, SharpDX.Direct3D11.CullMode.None);
                    }
                }
            }
        }
        else if (Has(kind, MaterialKind.Decal))
        {
            // Lies on the base mesh: tiny bias only. Decals on the face overlay meshes (cyberware on
            // the freckles and lips meshes) are copies of the head surface, not floating above it:
            // the makeup bias, as before they were decals.
            sm.DepthBias = ContainsAny(sm.MaterialName, "hx_", "freckle", "frecle", "makeup", "_lips") ? -2 : -1;
            sm.IsTransparent = true;

            // DiffuseAlpha 0: the decal adds no color, only normals (and roughness / metalness) to the
            // surface under it (vehicle stitches and panel lines). Drawn as a mesh of its own it showed
            // its white placeholder texture; what it adds comes from the bake into the surface, if any.
            // "Set" counts in the material or in a .mi it is based on (face cyberware keeps its
            // parameters in a .mi; the mesh's own instance has none), not the template's default.
            if (TryGetRawMaterial(sm.MaterialName, out var decalMat) && decalMat != null &&
                IsPlainMeshDecalTemplate(GetTemplateFileName(decalMat)) &&
                (FindMaterialValue(decalMat, "DiffuseAlpha", templateDefault: false) is { } diffuseAlpha
                    // set to 0
                    ? ReadFloat(diffuseAlpha) <= 0f
                    // left out: hidden only with no DiffuseTexture either (normal-only decals such as
                    // the seams along cyberware); decals with a texture of their own keep being drawn
                    : FindMaterialValue(decalMat, "DiffuseTexture", templateDefault: false) == null))
            {
                sm.IsRendering = false;
            }
        }
        else if (Has(kind, MaterialKind.Hair))
        {
            // Transparent so Viewport OIT can sort cards; hard alpha clip is baked into the texture.
            sm.IsTransparent = true;
            // Double-sided: hair cards must render from both sides (matches typical hair / EEVEE)
            MakeTwoSided(sm);
        }

        if (sm.IsTransparent || !TryGetRawMaterial(sm.MaterialName, out var alphaMat) || alphaMat.Values == null)
            return;

        // Vegetation: leaves and fronds are cut-out cards seen from both sides; bark (one-sided trunks, seams)
        // stays culled, opaque or cut out by its enableMask.
        if (IsSpeedTreeMaterial(alphaMat))
        {
            if (IsOpaqueSpeedTree(alphaMat))
            {
                return; // trunks / bark: opaque whatever the diffuse alpha holds
            }

            if (!IsBarkSpeedTree(alphaMat))
            {
                MakeTwoSided(sm);
            }
        }

        // Cutout / masked materials (chains, fences, foliage). The bake makes their alpha binary;
        // they're drawn opaque with an alpha test, as in the game: blended, they needed the
        // depth-peeling passes to be sorted (slow in sectors), and without them the holes of
        // near cards hid what is behind.
        var isCutout = IsSpeedTreeMaterial(alphaMat) ||
                       alphaMat.Name.Contains("chain", StringComparison.OrdinalIgnoreCase);
        var clipThreshold = 0.5f;
        if (!isCutout && alphaMat.Instance is CMaterialInstance alphaInst && alphaInst.EnableMask)
            isCutout = true;
        if (!isCutout && alphaMat.Values.TryGetValue("AlphaThreshold", out var atObj))
        {
            var at = ReadFloat(atObj);
            isCutout = at > 0.001f && at < 0.99f;
            if (isCutout)
            {
                clipThreshold = at;
            }
        }

        if (isCutout || alphaMat.Values.ContainsKey("MaskTexture"))
        {
            // the shader's alpha test needs the plain PBR material; others stay blended
            if (!SetAlphaClip(sm.MaterialName, clipThreshold))
            {
                sm.IsTransparent = true;
            }

            return;
        }

        var png = Path.Combine(ISettingsManager.GetTemp_OBJPath(), sm.MaterialName + "_d.png");
        if (PngHasAlphaVariationCached(png))
            sm.IsTransparent = true;
    }

    /// <summary>
    /// Alpha test of a material in the plain PBR pass (0 = off). Materials are shared by name, so this is per
    /// material, like the cut-out decision. False if the material isn't one the pass draws.
    /// </summary>
    private bool SetAlphaClip(string materialName, float threshold)
    {
        if (!Materials.TryGetValue(materialName, out var material) || material is not MultilayerPBRMaterial plain)
        {
            return false;
        }

        var extras = plain.Extras ?? new SurfaceExtras();
        if (extras.AlphaClip != threshold)
        {
            plain.Extras = extras with { AlphaClip = threshold };
        }

        return true;
    }

    // original geometry -> its two-sided version; and the set of two-sided results
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<HelixToolkit.SharpDX.Core.Geometry3D, TwoSidedGeometry> _twoSidedByOriginal = new();
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<HelixToolkit.SharpDX.Core.Geometry3D, TwoSidedGeometry> _twoSidedResults = new();

    // Winding convention fallback for MakeTwoSided; see the note in BuildTwoSided.
    private const bool TwoSidedInvertFront = false;

    private sealed record TwoSidedGeometry(HelixToolkit.SharpDX.Core.MeshGeometry3D Geometry, bool FrontCounterClockwise);

    /// <summary>
    /// Proper double-sided rendering for strands (hair cards, lashes).
    /// With CullMode.None the back of a card is drawn with the front's normal, so the side
    /// facing the camera was lit as if facing away and the hidden side caught the highlight.
    /// Instead the triangles are duplicated with reversed winding and flipped normals, and
    /// back faces are culled: each side is drawn by its own copy, with its own normal.
    /// Built once per geometry; clones and repeated calls reuse it.
    /// </summary>
    private void MakeTwoSided(SubmeshComponent sm)
    {
        if (sm.Geometry is not HelixToolkit.SharpDX.Core.MeshGeometry3D geometry ||
            geometry.Positions == null || geometry.Indices == null || geometry.Indices.Count < 3)
        {
            sm.CullMode = SharpDX.Direct3D11.CullMode.None;
            return;
        }

        if (!_twoSidedResults.TryGetValue(geometry, out var twoSided))
        {
            twoSided = _twoSidedByOriginal.GetValue(geometry, BuildTwoSided);
            _twoSidedResults.GetValue(twoSided.Geometry, _ => twoSided);
            sm.Geometry = twoSided.Geometry;
        }

        sm.FrontCounterClockwise = twoSided.FrontCounterClockwise;
        sm.CullMode = SharpDX.Direct3D11.CullMode.Back;
    }

    /// <summary>TintFromVertexPaint of a glass material (0..1), 0 when not set.</summary>
    private float GlassVertexTint(Material material) =>
        Math.Clamp(FindMaterialFloat(material, "TintFromVertexPaint") ?? 0f, 0f, 1f);

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<HelixToolkit.SharpDX.Core.Geometry3D, object> _frontCounterClockwise = new();

    /// <summary>
    /// Sets which winding is a submesh's front, read from the mesh itself (most triangles turn
    /// the same way as their vertex normals), and its cull mode.
    /// </summary>
    private void SetFrontWinding(SubmeshComponent sm, SharpDX.Direct3D11.CullMode cullMode)
    {
        if (sm.Geometry is not HelixToolkit.SharpDX.Core.MeshGeometry3D geometry ||
            geometry.Positions is not { } positions || geometry.Indices is not { } indices ||
            geometry.Normals is not { } normals || normals.Count != positions.Count || indices.Count < 3)
        {
            return;
        }

        var ccw = (bool)_frontCounterClockwise.GetValue(geometry, _ =>
        {
            var agree = 0;
            for (var i = 0; i + 2 < indices.Count; i += 3)
            {
                int a = indices[i], b = indices[i + 1], c = indices[i + 2];
                var face = SharpDX.Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
                var normal = normals[a] + normals[b] + normals[c];
                agree += SharpDX.Vector3.Dot(face, normal) >= 0 ? 1 : -1;
            }

            return agree >= 0;
        });

        sm.FrontCounterClockwise = ccw;
        sm.CullMode = cullMode;
    }

    private static TwoSidedGeometry BuildTwoSided(HelixToolkit.SharpDX.Core.Geometry3D source)
    {
        var src = (HelixToolkit.SharpDX.Core.MeshGeometry3D)source;
        var positions = src.Positions!;
        var indices = src.Indices!;
        var n = positions.Count;
        var normals = src.Normals != null && src.Normals.Count == n ? src.Normals : null;
        var uvs = src.TextureCoordinates != null && src.TextureCoordinates.Count == n ? src.TextureCoordinates : null;
        var tangents = src.Tangents != null && src.Tangents.Count == n ? src.Tangents : null;
        var triCount = indices.Count / 3;

        // Emulates the game's two-sided hair shading for preview lighting.
        //
        // Hair cards have (1) triangles with mixed winding inside one flat strand and
        // (2) "shell" normals that point away from the head, nearly in the card plane.
        // Per-triangle decisions made either seams (lit/dark triangles) or facets.
        //
        // 1. Weld vertices by position and orient every connected strand consistently
        //    (like "recalculate normals"), then face each strand toward its vertex normals.
        // 2. Per vertex, average the oriented face normals: a smooth "card side" direction.
        // 3. Copy 1 = oriented winding, normals mirrored through the card onto that side;
        //    copy 2 = reversed winding, normals mirrored onto the other side.
        //    Mirroring keeps the in-plane (shell) part, so shading stays smooth along the
        //    strand and the side facing the camera always has a normal toward the camera.

        // --- 1a. weld by position
        var weld = new int[n];
        var weldIds = new Dictionary<(long, long, long), int>();
        for (var v = 0; v < n; v++)
        {
            var p = positions[v];
            var key = ((long)Math.Round(p.X * 1e5), (long)Math.Round(p.Y * 1e5), (long)Math.Round(p.Z * 1e5));
            if (!weldIds.TryGetValue(key, out var id))
            {
                id = weldIds.Count;
                weldIds[key] = id;
            }
            weld[v] = id;
        }

        var tris = new int[triCount * 3];
        for (var k = 0; k < tris.Length; k++)
            tris[k] = indices[k];

        // --- 1b. edge adjacency on welded ids
        var edges = new Dictionary<(int, int), List<int>>();
        for (var t = 0; t < triCount; t++)
        {
            for (var e = 0; e < 3; e++)
            {
                var a = weld[tris[t * 3 + e]];
                var b = weld[tris[t * 3 + (e + 1) % 3]];
                if (a == b)
                    continue;
                var key = a < b ? (a, b) : (b, a);
                if (!edges.TryGetValue(key, out var list))
                {
                    list = new List<int>(2);
                    edges[key] = list;
                }
                list.Add(t);
            }
        }

        bool HasDirectedEdge(int t, int a, int b)
        {
            for (var e = 0; e < 3; e++)
            {
                if (weld[tris[t * 3 + e]] == a && weld[tris[t * 3 + (e + 1) % 3]] == b)
                    return true;
            }
            return false;
        }

        void FlipTriangle(int t) => (tris[t * 3 + 1], tris[t * 3 + 2]) = (tris[t * 3 + 2], tris[t * 3 + 1]);

        SharpDX.Vector3 FaceNormal(int t)
        {
            var p0 = positions[tris[t * 3]];
            return SharpDX.Vector3.Cross(positions[tris[t * 3 + 1]] - p0, positions[tris[t * 3 + 2]] - p0);
        }

        // --- 1c. orient each connected strand consistently, then toward its normals
        var visited = new bool[triCount];
        var queue = new Queue<int>();
        var component = new List<int>();
        for (var start = 0; start < triCount; start++)
        {
            if (visited[start])
                continue;

            component.Clear();
            visited[start] = true;
            queue.Enqueue(start);
            while (queue.Count > 0)
            {
                var t = queue.Dequeue();
                component.Add(t);
                for (var e = 0; e < 3; e++)
                {
                    var a = weld[tris[t * 3 + e]];
                    var b = weld[tris[t * 3 + (e + 1) % 3]];
                    if (a == b || !edges.TryGetValue(a < b ? (a, b) : (b, a), out var neighbours))
                        continue;
                    foreach (var u in neighbours)
                    {
                        if (visited[u])
                            continue;
                        // consistent neighbors traverse a shared edge in opposite directions
                        if (HasDirectedEdge(u, a, b))
                            FlipTriangle(u);
                        visited[u] = true;
                        queue.Enqueue(u);
                    }
                }
            }

            if (normals == null)
                continue;

            var agreement = 0f;
            foreach (var t in component)
            {
                var vn = normals[tris[t * 3]] + normals[tris[t * 3 + 1]] + normals[tris[t * 3 + 2]];
                agreement += SharpDX.Vector3.Dot(FaceNormal(t), vn);
            }
            if (agreement < 0)
            {
                foreach (var t in component)
                    FlipTriangle(t);
            }
        }

        // --- 2. smooth card-side direction per welded vertex (area weighted)
        var side = new SharpDX.Vector3[weldIds.Count];
        for (var t = 0; t < triCount; t++)
        {
            var f = FaceNormal(t);
            side[weld[tris[t * 3]]] += f;
            side[weld[tris[t * 3 + 1]]] += f;
            side[weld[tris[t * 3 + 2]]] += f;
        }
        for (var k = 0; k < side.Length; k++)
        {
            if (side[k].LengthSquared() > 1e-20f)
                side[k].Normalize();
        }

        // --- 3. two copies
        var outPositions = new Vector3Collection(n * 2);
        var outNormals = new Vector3Collection(n * 2);
        var outUv = uvs != null ? new Vector2Collection(n * 2) : null;
        var outTangents = tangents != null ? new Vector3Collection(n * 2) : null;

        for (var pass = 0; pass < 2; pass++)
        {
            for (var v = 0; v < n; v++)
            {
                var s = pass == 0 ? side[weld[v]] : -side[weld[v]];
                var nv = normals != null ? normals[v] : s;
                if (nv == SharpDX.Vector3.Zero)
                    nv = s;
                if (s != SharpDX.Vector3.Zero)
                {
                    var d = SharpDX.Vector3.Dot(nv, s);
                    if (d < 0)
                        nv -= 2f * d * s;   // mirror through the card plane
                }
                if (nv.LengthSquared() > 1e-20f)
                    nv.Normalize();

                outPositions.Add(positions[v]);
                outNormals.Add(nv);
                outUv?.Add(uvs![v]);
                outTangents?.Add(tangents![v]);
            }
        }

        var outIndices = new IntCollection(triCount * 6);
        for (var t = 0; t < triCount; t++)
        {
            outIndices.Add(tris[t * 3]);
            outIndices.Add(tris[t * 3 + 1]);
            outIndices.Add(tris[t * 3 + 2]);
        }
        for (var t = 0; t < triCount; t++)
        {
            outIndices.Add(tris[t * 3] + n);
            outIndices.Add(tris[t * 3 + 2] + n);
            outIndices.Add(tris[t * 3 + 1] + n);
        }

        Vector3Collection? outBiTangents = null;
        if (outUv != null)
        {
            // Frame of the doubled geometry (mirrored normals), with matching bitangents.
            try
            {
                ComputeSmoothTangentFrame(outPositions, outNormals, outUv, outIndices, out var frameT, out var frameB);
                outTangents = frameT;
                outBiTangents = frameB;
            }
            catch
            {
                // keep the copied tangents; Helix falls back without bitangents
            }
        }

        var doubled = new HelixToolkit.SharpDX.Core.MeshGeometry3D()
        {
            Positions = outPositions,
            Indices = outIndices,
            Normals = outNormals,
            TextureCoordinates = outUv,
            Tangents = outTangents,
            BiTangents = outBiTangents,
        };

        // Copy 1 triangles agree with the side direction (right-hand rule): counter-clockwise
        // on screen when facing the camera in a right-handed view.
        // If both sides ever look inverted (lit from behind again), flip TwoSidedInvertFront.
        return new TwoSidedGeometry(doubled, FrontCounterClockwise: !TwoSidedInvertFront);
    }

    /// <summary>
    /// Material lookup by cache name. SelectedAppearance is not set yet while a mesh or
    /// entity is being built, so also look in the appearance under construction and in
    /// every loaded appearance.
    /// </summary>
    private bool TryGetRawMaterial(string name, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out Material material)
    {
        var selected = SelectedAppearance;
        if (selected != null && selected.RawMaterials.TryGetValue(name, out material))
            return true;

        var building = _buildingAppearance;
        if (building != null && building.RawMaterials.TryGetValue(name, out material))
            return true;

        foreach (var app in Appearances)
        {
            if (app.RawMaterials.TryGetValue(name, out material))
                return true;
        }

        material = null!;
        return false;
    }

    private Appearance? _buildingAppearance;

    /// <summary>
    /// Quick check: does the PNG contain meaningful alpha variation
    /// (not all opaque, not all transparent)? Samples a grid to stay fast.
    /// </summary>
    // path|ticks -> result; decoding the PNG per submesh was a large part of sector load time
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> s_alphaVariationCache = new();

    private static bool PngHasAlphaVariationCached(string path)
    {
        long ticks;
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length == 0)
                return false;
            ticks = fi.LastWriteTimeUtc.Ticks;
        }
        catch
        {
            return false;
        }

        return s_alphaVariationCache.GetOrAdd(path + "|" + ticks, _ => PngHasAlphaVariation(path));
    }

    private static bool PngHasAlphaVariation(string path)
    {
        try
        {
            using var bmp = new Bitmap(path);
            if (bmp.PixelFormat != System.Drawing.Imaging.PixelFormat.Format32bppArgb &&
                bmp.PixelFormat != System.Drawing.Imaging.PixelFormat.Format32bppPArgb)
                return false;

            var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
            var data = bmp.LockBits(rect, ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                unsafe
                {
                    byte* ptr = (byte*)data.Scan0;
                    int stride = data.Stride;
                    int stepX = Math.Max(1, bmp.Width / 16);
                    int stepY = Math.Max(1, bmp.Height / 16);
                    int minA = 255, maxA = 0;

                    for (int y = 0; y < bmp.Height; y += stepY)
                    {
                        for (int x = 0; x < bmp.Width; x += stepX)
                        {
                            int a = ptr[y * stride + x * 4 + 3];
                            if (a < minA)
                                minA = a;
                            if (a > maxA)
                                maxA = a;
                            if (maxA - minA > 16)
                                return true;
                        }
                    }

                    return maxA - minA > 16;
                }
            }
            finally { bmp.UnlockBits(data); }
        }
        catch
        {
            return false;
        }
    }

    public static void ComputeNormals(Vector3Collection positions, IntCollection triangleIndices, out Vector3Collection normals)
    {
        normals = new Vector3Collection(positions.Count);
        for (var i = 0; i < positions.Count; i++)
        {
            normals.Add(new SharpDX.Vector3(0f, 0f, 0f));
        }

        for (var j = 0; j < triangleIndices.Count; j += 3)
        {
            var index = triangleIndices[j + 2];
            var index2 = triangleIndices[j + 1];
            var index3 = triangleIndices[j];
            var right = positions[index];
            var left = positions[index2];
            var left2 = positions[index3];
            var first = left - right;
            var second = left2 - right;
            var value = CrossProduct(ref first, ref second);
            first.Normalize();
            second.Normalize();
            var scale = (float)Math.Acos(DotProduct(ref first, ref second));
            value.Normalize();
            normals[index] += scale * value;
            normals[index2] += scale * value;
            normals[index3] += scale * value;
        }

        for (var k = 0; k < normals.Count; k++)
        {
            var value2 = normals[k];
            value2.Normalize();
            normals[k] = value2;
        }
    }

    public static SharpDX.Vector3 CrossProduct(ref SharpDX.Vector3 first, ref SharpDX.Vector3 second) => SharpDX.Vector3.Cross(first, second);

    public static float DotProduct(ref SharpDX.Vector3 first, ref SharpDX.Vector3 second) => first.X * second.X + first.Y * second.Y + first.Z * second.Z;


    public PBRMaterial SetupPBRMaterial(string name, bool force = false)
    {

        if (Materials.ContainsKey(name) && !force)
        {
            return Materials[name];
        }

        if (UseMultilayerShader && _multilayerGpuData.TryGetValue(name, out var multilayerData))
        {
            return SetupMultilayerShaderMaterial(name, multilayerData);
        }

        PBRMaterial material;
        if (Materials.TryGetValue(name, out var cachedMaterial) && cachedMaterial is MultilayerPBRMaterial shaderMaterial)
        {
            material = cachedMaterial;
            // Was shown by the multilayer shader before: back to plain PBR maps.
            shaderMaterial.MultilayerData = null;
            // Force-refresh: drop maps loaded before the bake finished
            if (force)
            {
                material.AlbedoMap = null;
                material.NormalMap = null;
                material.RoughnessMetallicMap = null;
                material.EmissiveMap = null;
                material.RenderAlbedoMap = false;
                material.RenderNormalMap = false;
                material.RenderRoughnessMetallicMap = false;
                material.RenderEmissiveMap = false;
            }
        }
        else
        {
            // MultilayerPBRMaterial also for plain maps: it renders them with the smooth
            // tangent frame (Helix's own PBR shows the triangles of normal-mapped surfaces).
            material = new MultilayerPBRMaterial
            {
                // The clay view is for mesh / entity previews, not sectors.
                ClayExempt = !IsObjectPreview,
                // Vertex tangent frame (smooth); geometry always carries tangents + bitangents.
                EnableAutoTangent = false,
                RenderShadowMap = true,
                RenderEnvironmentMap = true
            };
            Materials[name] = material;
        }

        material.AlbedoColor = new SharpDX.Color4(0.5f, 0.5f, 0.5f, 1f);
        material.EnableAutoTangent = false; // vertex tangent frame, see ComputeSmoothTangentFrame

        var (filename_bd, filename_bn, filename_rm) = GetMaterialFilePathsFromCache(name);

        // Root template of the instance chain (like the Blender addon registry) decides the kind.
        // basePath keeps both the template and the direct base for the substring checks below.
        TryGetRawMaterial(name, out var classMat);
        var kind = ClassifyMaterialFor(name, classMat);
        var basePath = GetClassificationPath(classMat);
        var isLightZones = IsLightZoneMaterial(classMat);

        // metal_base.remt repeats all its maps LayerTile times over the UVs (a chain-link fence
        // is one small tile repeated); the value may sit on any instance of the chain.
        var layerTile = GetTemplateFileName(classMat).StartsWith("metal_base", StringComparison.OrdinalIgnoreCase)
            ? FindMaterialFloat(classMat, "LayerTile")
            : null;
        material.UVTransform = layerTile is float t && t > 0f && Math.Abs(t - 1f) > 1e-4f
            ? new UVTransform(0f, t, t)
            : UVTransform.Identity;

        // invisible.mt draws nothing, not even a shadow (blended at zero alpha, see ApplyRenderFlags)
        if (IsInvisibleMaterial(classMat))
        {
            material.AlbedoMap = null;
            material.NormalMap = null;
            material.RoughnessMetallicMap = null;
            material.EmissiveMap = null;
            material.RenderAlbedoMap = false;
            material.RenderNormalMap = false;
            material.RenderRoughnessMetallicMap = false;
            material.RenderEmissiveMap = false;
            material.RenderEnvironmentMap = false;
            material.RenderShadowMap = false;
            material.AlbedoColor = new SharpDX.Color4(0f, 0f, 0f, 0f);
            material.EmissiveColor = new SharpDX.Color4(0f, 0f, 0f, 0f);
            return material;
        }

        if (IsHologram(classMat))
        {
            SetupHologramMaterial(material, classMat!);
            return material;
        }

        bool isSkin = Has(kind, MaterialKind.Skin);
        bool isHair = Has(kind, MaterialKind.Hair);
        bool isEye = Has(kind, MaterialKind.Eye);
        bool isOverlay = Has(kind, MaterialKind.Makeup) || Has(kind, MaterialKind.Eyebrow);
        bool isNail = Has(kind, MaterialKind.Nail);
        bool isDecal = Has(kind, MaterialKind.Decal);

        if (isDecal)
        {
            // Wet character decal: glossy droplets, transparent
            bool isWetDecal = basePath?.Contains("mesh_decal_wet_character") == true;
            if (isWetDecal)
            {
                material.RoughnessFactor = 0.15f;
                material.MetallicFactor = 0f;
                material.RenderEnvironmentMap = true;
                if (File.Exists(filename_bd))
                {
                    material.AlbedoMap = GetOrCreateTexture(filename_bd);
                    material.RenderAlbedoMap = true;
                    material.AlbedoColor = new SharpDX.Color4(0.9f, 0.95f, 1f, 0.6f);
                }
                if (File.Exists(filename_bn))
                {
                    material.NormalMap = GetOrCreateTexture(filename_bn);
                    material.RenderNormalMap = true;
                }
                return material;
            }

            // Emissive on a decal only when EV > 0 or the name explicitly says emissive.
            // Presence of an Emissive key alone is not enough (common on metal_base).
            bool decalHasEmissive = false;
            if (name.Contains("emissive", StringComparison.OrdinalIgnoreCase))
            {
                decalHasEmissive = true;
            }
            else if (TryGetRawMaterial(name, out var dMat) && dMat?.Values != null)
            {
                if (dMat.Values.TryGetValue("EmissiveEV", out var evObj) && ReadFloat(evObj) > 0.01f)
                    decalHasEmissive = true;
            }

            if (!decalHasEmissive)
            {
                // placeholder (0/1) * scale + bias
                var (rough, metal) = GetDecalRoughMetal(name);
                material.RoughnessFactor = rough;
                material.MetallicFactor = metal;
                material.RenderEnvironmentMap = false;

                if (File.Exists(filename_bd))
                {
                    material.AlbedoMap = GetOrCreateTexture(filename_bd);
                    material.RenderAlbedoMap = true;
                    material.AlbedoColor = new SharpDX.Color4(0.8f, 0.8f, 0.8f, 1f);
                }
                // NormalAlpha 0 (stickers_yaiba on stickers.mi): the decal keeps the surface's normal, as the
                // Blender add-on blends it; the base .mi's sticker normals would emboss shapes the picture lacks.
                if (File.Exists(filename_bn) && DecalNormalAlpha(name) > 0.01f)
                {
                    material.NormalMap = GetOrCreateTexture(filename_bn);
                    material.RenderNormalMap = true;
                }

                // Real roughness/metalness maps (cyberware etc.) override placeholder scale/bias
                if (File.Exists(filename_rm))
                {
                    material.RoughnessMetallicMap = GetOrCreateTexture(filename_rm);
                    material.RenderRoughnessMetallicMap = true;
                    material.RoughnessFactor = 1f;
                    material.MetallicFactor = 1f;
                }

                return material;
            }
        }

        if (isSkin)
        {
            material.MetallicFactor = 0f;
            material.RenderRoughnessMetallicMap = true;
            material.RenderEnvironmentMap = false;
            material.RoughnessFactor = 0.8f;

            // Glowing tattoos: masked skin color baked to _emissive.png, strength 2^EV - 1.
            var skinEmissivePng = Path.Combine(ISettingsManager.GetTemp_OBJPath(), name + "_emissive.png");
            var skinEv = 0f;
            if (TryGetRawMaterial(name, out var skinEm) && skinEm?.Values != null &&
                skinEm.Values.TryGetValue("EmissiveEV", out var skinEvObj))
            {
                skinEv = ReadFloat(skinEvObj);
            }
            if (File.Exists(skinEmissivePng) && skinEv > 0.01f)
            {
                var strength = Math.Clamp(MathF.Pow(2f, skinEv) - 1f, 0f, 4f);
                material.EmissiveMap = GetOrCreateTexture(skinEmissivePng);
                material.RenderEmissiveMap = true;
                material.EmissiveColor = new SharpDX.Color4(strength, strength, strength, 1f);
            }

            if (File.Exists(filename_bd))
            {
                material.AlbedoMap = GetOrCreateTexture(filename_bd);
                material.RenderAlbedoMap = true;
            }

            if (File.Exists(filename_bn))
            {
                material.NormalMap = GetOrCreateTexture(filename_bn);
                material.RenderNormalMap = true;
            }
            if (File.Exists(filename_rm))
                material.RoughnessMetallicMap = GetOrCreateTexture(filename_rm);
        }

        if (isHair && File.Exists(filename_bd))
        {
            material.AlbedoMap = GetOrCreateTexture(filename_bd);
            material.MetallicFactor = 0f;
            material.RoughnessFactor = 0.75f;
            material.RenderEnvironmentMap = false;
            // Preview-only darkening (on top of the baked ×0.6): the preview has plain PBR
            // lighting, without the game's hair shading, so the base color is toned down.
            material.AlbedoColor = new SharpDX.Color4(HairPreviewAlbedo, HairPreviewAlbedo, HairPreviewAlbedo, 1f);
            material.EnableFlatShading = false;
            material.RenderAlbedoMap = true;
            // Hair/cap use texture alpha; geometry IsTransparent is set separately
            return material;
        }

        if (isNail && File.Exists(filename_bd))
        {
            material.AlbedoMap = GetOrCreateTexture(filename_bd);
            material.RenderAlbedoMap = true;
            material.MetallicFactor = 0.75f;
            material.RoughnessFactor = 0.55f;

            if (File.Exists(filename_bn))
            {
                material.NormalMap = GetOrCreateTexture(filename_bn);
                material.RenderNormalMap = true;
            }
            if (File.Exists(filename_rm))
            {
                material.RoughnessMetallicMap = GetOrCreateTexture(filename_rm);
                material.RenderRoughnessMetallicMap = true;
            }
            return material;
        }

        if (isEye)
        {
            material.RenderEnvironmentMap = false;
            material.MetallicFactor = 0f;
            // Constant roughness per part: the baked eye RM is grayscale in every channel,
            // so as a map it would also drive metalness.
            material.RenderRoughnessMetallicMap = false;

            var part = GetEyePart(classMat, name);
            switch (part)
            {
                case EyePart.Lashes:
                    material.RoughnessFactor = EyeLashRoughness;     // matte strands
                    break;
                case EyePart.Shadow:
                    material.RoughnessFactor = 1f;                   // pure darkening, no highlight
                    break;
                case EyePart.Wet:
                    material.RoughnessFactor = EyeWetRoughness;      // thin glossy film
                    break;
                default:
                    material.RoughnessFactor = EyeballRoughness;     // wet, glossy eyeball
                    break;
            }

            if (File.Exists(filename_bd))
            {
                material.AlbedoMap = GetOrCreateTexture(filename_bd);
                material.RenderAlbedoMap = true;
            }
            else if (part == EyePart.Wet)
            {
                // Wetness film without its own color: almost invisible, only the highlight shows.
                material.AlbedoColor = new SharpDX.Color4(1f, 1f, 1f, 0.15f);
            }

            if (File.Exists(filename_bn) && part != EyePart.Shadow)
            {
                material.NormalMap = GetOrCreateTexture(filename_bn);
                material.RenderNormalMap = true;
            }
            return material;
        }

        if (isOverlay && File.Exists(filename_bd))
        {
            material.AlbedoMap = GetOrCreateTexture(filename_bd);
            material.AlbedoColor = new SharpDX.Color4(0.55f, 0.55f, 0.55f, 1f);
            material.RenderAlbedoMap = true;

            // Makeup with its own roughness / metalness (RoughnessMetalnessAlpha > 0): glossy or
            // metallic lipstick, eyeshadow with glitter. Placeholders give the values (white = 1).
            if (TryGetRawMaterial(name, out var ovMat) && ovMat?.Values != null &&
                ovMat.Values.TryGetValue("RoughnessMetalnessAlpha", out var rmaObj) &&
                ReadFloat(rmaObj) is var rma && rma > 0.001f)
            {
                rma = Math.Clamp(rma, 0f, 1f);
                if (File.Exists(filename_rm))
                {
                    // Baked from RoughnessTexture / MetalnessTexture.
                    material.RoughnessMetallicMap = GetOrCreateTexture(filename_rm);
                    material.RenderRoughnessMetallicMap = true;
                    material.RoughnessFactor = 1f;
                    material.MetallicFactor = rma;
                }
                else
                {
                    var (ovRough, ovMetal) = GetDecalRoughMetal(name, makeupKeys: true);
                    material.RoughnessFactor = 0.6f + (ovRough - 0.6f) * rma;
                    material.MetallicFactor = ovMetal * rma;
                }
                material.RenderEnvironmentMap = material.MetallicFactor > 0.05f || material.RoughnessFactor < 0.4f;
                // Metals get their color from the albedo: don't darken it as much.
                var shade = (float)(0.55 + 0.45 * material.MetallicFactor);
                material.AlbedoColor = new SharpDX.Color4(shade, shade, shade, 1f);
            }

            if (File.Exists(filename_bn))
            {
                material.NormalMap = GetOrCreateTexture(filename_bn);
                material.RenderNormalMap = true;
            }

            return material;
        }

        // glass (base\materials\glass.mt)
        // Baked PNG already mixes TintColor glass with MaskTexture label.
        if (Has(kind, MaterialKind.Glass) && IsDeferredGlass(name))
        {
            // glass_deferred: opaque; color, roughness and metalness come from the bake
            // (glass lobe and MaskTexture surface lobe mixed per pixel).
            material.RenderEnvironmentMap = true;
            material.AlbedoColor = new SharpDX.Color4(1f, 1f, 1f, 1f);
            if (File.Exists(filename_bd))
            {
                material.AlbedoMap = GetOrCreateTexture(filename_bd);
                material.RenderAlbedoMap = true;
            }
            if (File.Exists(filename_rm))
            {
                material.RoughnessMetallicMap = GetOrCreateTexture(filename_rm);
                material.RenderRoughnessMetallicMap = true;
                material.RoughnessFactor = 1f;
                material.MetallicFactor = 1f;
            }
            else
            {
                material.RoughnessFactor = DeferredGlassRoughness;
                material.MetallicFactor = DeferredGlassMetalness;
            }
            if (File.Exists(filename_bn))
            {
                material.NormalMap = GetOrCreateTexture(filename_bn);
                material.RenderNormalMap = true;
            }
            return material;
        }

        if (Has(kind, MaterialKind.Glass))
        {
            material.RenderEnvironmentMap = true;
            material.MetallicFactor = 0.1f;
            material.RenderAlbedoMap = false;

            float opacity = GlassDefaultOpacity;
            float tr = 1f, tg = 1f, tb = 1f;
            TryGetRawMaterial(name, out var glassMat);

            // Glass lobe as in the Blender add-on (glass.py): roughness = Roughness texture
            // + GlassRoughnessBias (template default -1: smooth); reflection strength from
            // FresnelBias (F0 0.25 / 0.08 / 0.04 at 0 / 1 / 2) times FrontFacesReflectionPower.
            // GlassSpecularColor tints the reflections in the game; the preview has no tinted
            // specular, so only its brightness scales them. IOR and BlurRadius need a refraction
            // pass and are not used.
            // (CResourceReference is a struct: a pattern, not "as".)
            var roughnessPath = glassMat != null && FindMaterialValue(glassMat, "Roughness") is CResourceReference<ITexture> roughnessTex
                ? roughnessTex.DepotPath.GetResolvedText()
                : null;
            var sampledRoughness = PlaceholderTextureValue(roughnessPath)
                ?? (_glassRoughnessMean.TryGetValue(name, out var mean) ? mean : 0.5f);
            var roughnessBias = Math.Clamp(FindMaterialFloat(glassMat, "GlassRoughnessBias") ?? -1f, -1f, 1f);
            material.RoughnessFactor = Math.Clamp(sampledRoughness + roughnessBias, 0.02f, 1f);

            var fresnelBias = Math.Clamp(FindMaterialFloat(glassMat, "FresnelBias") ?? 1f, 0f, 2f);
            var f0 = fresnelBias <= 1f ? 0.25f + (0.08f - 0.25f) * fresnelBias : 0.08f + (0.04f - 0.08f) * (fresnelBias - 1f);
            f0 *= Math.Max(0f, FindMaterialFloat(glassMat, "FrontFacesReflectionPower") ?? 1f);
            // The shader's dielectric F0 is 0.16 * reflectance².
            material.ReflectanceFactor = Math.Clamp(MathF.Sqrt(Math.Max(f0, 0f) / 0.16f), 0f, 1f);

            // Shader extras (plain PBR pass): GlassSpecularColor tints the reflections; the tint
            // deepens towards the edges with the exponent FresnelBias picks (0.5 / 1.5 / 4);
            // TintFromVertexPaint multiplies it by the vertex color (loaded in MakeMesh);
            // glass.mt draws its back faces with BackFacesReflectionPower / OpacityBackFace.
            if (material is MultilayerPBRMaterial glassShaderMaterial && glassMat != null)
            {
                var spec = FindMaterialValue(glassMat, "GlassSpecularColor") is { } specObj ? ReadColor(specObj) : null;
                var edgeExponent = fresnelBias <= 1f ? 0.5f + (1.5f - 0.5f) * fresnelBias : 1.5f + (4f - 1.5f) * (fresnelBias - 1f);
                var twoSidedGlass = GetTemplateFileName(glassMat).Equals("glass", StringComparison.OrdinalIgnoreCase);
                glassShaderMaterial.Extras = new SurfaceExtras(
                    SpecularTint: spec,
                    EdgeTintExponent: edgeExponent,
                    VertexTint: GlassVertexTint(glassMat),
                    GlassBackFaces: twoSidedGlass,
                    BackReflectionPower: Math.Max(0f, FindMaterialFloat(glassMat, "BackFacesReflectionPower") ?? 1f),
                    BackOpacity: Math.Clamp(FindMaterialFloat(glassMat, "OpacityBackFace") ?? 0f, 0f, 1f));
            }

            if (glassMat != null)
            {
                if (FindMaterialFloat(glassMat, "Opacity") is { } glassOpacity)
                    opacity = Math.Clamp(glassOpacity, 0f, 1f);
                if (FindMaterialValue(glassMat, "TintColor") is { } tintObj)
                {
                    if (tintObj is CColor cc)
                    {
                        tr = cc.Red / 255f;
                        tg = cc.Green / 255f;
                        tb = cc.Blue / 255f;
                    }
                    else if (tintObj is Vector4 tv)
                    {
                        tr = tv.X;
                        tg = tv.Y;
                        tb = tv.Z;
                    }
                }
            }

            if (File.Exists(filename_bd))
            {
                material.AlbedoMap = GetOrCreateTexture(filename_bd);
                material.RenderAlbedoMap = true;
                // Alpha already baked (glass Opacity + label coverage).
                material.AlbedoColor = new SharpDX.Color4(1f, 1f, 1f, 1f);
            }
            else
            {
                material.AlbedoColor = new SharpDX.Color4(tr, tg, tb, opacity * GlassPreviewAlpha);
            }
            if (File.Exists(filename_bn))
            {
                material.NormalMap = GetOrCreateTexture(filename_bn);
                material.RenderNormalMap = true;
            }
            return material;
        }

        // Emissive: explicit markers or EmissiveEV > 0.
        // Do not treat mere presence of an Emissive key as emissive
        // (common on metal_base; EV <= 0 means off).
        // Light zones glow by their zones (below), not as a screen: "neon_rims" would be one, dark without EmissiveEV.
        bool isEmissive = !isLightZones && (
            ContainsAny(basePath ?? "",
                "television_ad", "billboard", "neon_tubes", "neon_parallax",
                "parallaxscreen", "simple_emissive") ||
            ContainsAny(name,
                "billboard", "neon", "television", "emissive"));
        // Skin with EmissiveEV (glowing tattoos: EmissiveMask) stays skin: the emissive path
        // below made the whole body glossy (roughness 0.2) and glowing, i.e. pale.
        if (!isEmissive && !isLightZones && !isSkin && TryGetRawMaterial(name, out var emMat) &&
            emMat?.Values != null)
        {
            if (emMat.Values.TryGetValue("EmissiveEV", out var evCheck) && ReadFloat(evCheck) > 0.01f)
                isEmissive = true;
            else if (emMat.Values.ContainsKey("AdTexture") &&
                     (name.Contains("billboard", StringComparison.OrdinalIgnoreCase) ||
                      name.Contains("screen", StringComparison.OrdinalIgnoreCase)))
                isEmissive = true;
        }

        if (isEmissive)
        {
            material.RenderEnvironmentMap = false;

            // Scalar metalness / roughness from the instance (billboards store them as floats)
            float metal = 0.1f, rough = 0.2f;
            if (TryGetRawMaterial(name, out var emVals) && emVals?.Values != null)
            {
                if (emVals.Values.TryGetValue("Metalness", out var mObj))
                {
                    if (mObj is CFloat mcf)
                        metal = (float)mcf;
                    else if (mObj is float mf)
                        metal = mf;
                }
                if (emVals.Values.TryGetValue("Roughness", out var rObj))
                {
                    if (rObj is CFloat rcf)
                        rough = (float)rcf;
                    else if (rObj is float rf)
                        rough = rf;
                }
            }
            material.MetallicFactor = metal;
            material.RoughnessFactor = rough;

            if (File.Exists(filename_bd))
            {
                var tex = GetOrCreateTexture(filename_bd);
                material.AlbedoMap = tex;
                material.RenderAlbedoMap = true;
                material.AlbedoColor = new SharpDX.Color4(1f, 1f, 1f, 1f);
            }

            // EmissiveEV → linear intensity (addon uses 2^EV).
            // EV <= 0 means the screen/panel is off: no glow.
            float ev = 0f;
            if (TryGetRawMaterial(name, out var evMat) &&
                evMat?.Values?.TryGetValue("EmissiveEV", out var evObj) == true)
            {
                ev = ReadFloat(evObj);
            }

            // Optional EmissiveColor (Color or Vector4)
            float cr = 1f, cg = 1f, cb = 1f;
            if (TryGetRawMaterial(name, out var colMat) &&
                colMat?.Values?.TryGetValue("EmissiveColor", out var colObj) == true)
            {
                if (colObj is Vector4 evCol)
                {
                    cr = evCol.X;
                    cg = evCol.Y;
                    cb = evCol.Z;
                }
                else if (colObj is CColor ccol)
                {
                    cr = ccol.Red / 255f;
                    cg = ccol.Green / 255f;
                    cb = ccol.Blue / 255f;
                }
            }

            if (ev > 0.01f)
            {
                float intensity = Math.Clamp(MathF.Pow(2f, ev) * 0.04f, 0.2f, 4f);

                // Emissive map is baked in LoadMaterial; here we only consume it.
                var emissivePng = Path.Combine(ISettingsManager.GetTemp_OBJPath(), name + "_emissive.png");

                // The glow follows the emissive map. While a material that has an emissive texture
                // has no baked map yet, the color alone lit the whole mesh (pale, shading washed
                // out): no glow until the map is there. Without an emissive texture the color is
                // the glow itself (panels lit by EmissiveColor / EV only) and stays.
                if (File.Exists(emissivePng) || !HasEmissiveTexture(name))
                {
                    material.EmissiveColor = new SharpDX.Color4(intensity * cr, intensity * cg, intensity * cb, 1f);
                }
                else
                {
                    material.EmissiveColor = new SharpDX.Color4(0f, 0f, 0f, 1f);
                    material.RenderEmissiveMap = false;
                }

                var scaleBlack = TryGetBaseColorScale(name, out var sc) && sc.X < 0.05f && sc.Y < 0.05f && sc.Z < 0.05f;

                if (File.Exists(emissivePng))
                {
                    material.EmissiveMap = GetOrCreateTexture(emissivePng);
                    material.RenderEmissiveMap = true;
                }

                if (scaleBlack)
                {
                    material.AlbedoColor = new SharpDX.Color4(0.02f, 0.02f, 0.02f, 1f);
                    material.RenderAlbedoMap = false;
                }
            }
            else
            {
                // Off: no emission and near-black screen (EmissiveColor value ≈ 0, like Blender Value near 0)
                material.EmissiveColor = new SharpDX.Color4(0f, 0f, 0f, 1f);
                material.RenderEmissiveMap = false;
                material.AlbedoColor = new SharpDX.Color4(0.02f, 0.02f, 0.02f, 1f);
                material.RenderAlbedoMap = false;
            }

            return material;
        }

        if (!isSkin && !isHair && !isNail && !isOverlay && !isEye)
        {
            material.RenderEnvironmentMap = false;

            // Albedo (baked PNG only)
            if (File.Exists(filename_bd))
            {
                material.AlbedoMap = GetOrCreateTexture(filename_bd);
                material.RenderAlbedoMap = true;

                // BaseColorScale: when the albedo was baked from a BaseColor texture, the
                // scale is already multiplied into the PNG (see the BaseColor bake), so do not
                // apply it a second time here. Otherwise use it as the tint.
                var albedoColor = new SharpDX.Color4(0.5f, 0.5f, 0.5f, 1f);
                if (TryGetRawMaterial(name, out var matScale) && TryGetBaseColorScale(matScale?.Values, out var v4))
                {
                    var scaleBakedIn = matScale!.Values.TryGetValue("BaseColor", out var bcObj) &&
                                       bcObj is CResourceReference<ITexture>;
                    albedoColor = scaleBakedIn
                        ? new SharpDX.Color4(1f, 1f, 1f, v4.W)
                        : new SharpDX.Color4(v4.X, v4.Y, v4.Z, v4.W);
                }
                material.AlbedoColor = albedoColor;
            }
            else
            {
                material.AlbedoColor = new SharpDX.Color4(0.5f, 0.5f, 0.5f, 1f);
            }

            // metal_base.remt: use scale/bias like decals (placeholders)
            bool isMetalBase = name.Contains("chain", StringComparison.OrdinalIgnoreCase) ||
                               name.Contains("metal_base", StringComparison.OrdinalIgnoreCase);
            if (isMetalBase)
            {
                var (rough, metal) = GetDecalRoughMetal(name);
                material.RoughnessFactor = rough;
                material.MetallicFactor = metal;
            }
            else if (File.Exists(filename_rm))
            {
                material.RoughnessMetallicMap = GetOrCreateTexture(filename_rm);
                material.RenderRoughnessMetallicMap = true;
                // 1f so shader uses texture values at 100%
                material.RoughnessFactor = 1f;
                material.MetallicFactor = 0.8f;
            }

            // Normal (baked PNG only)
            if (File.Exists(filename_bn))
            {
                material.NormalMap = GetOrCreateTexture(filename_bn);
                material.RenderNormalMap = true;
            }
        }

        if (isLightZones && classMat != null && material is MultilayerPBRMaterial zoneMaterial)
        {
            // the zones' glow in the shader, masked by the Emissive map's red (baked to _emissive.png)
            zoneMaterial.Extras = (zoneMaterial.Extras ?? new SurfaceExtras()) with { LightZones = LightZoneGlow(name, classMat) };
            var zonePng = Path.Combine(ISettingsManager.GetTemp_OBJPath(), name + "_emissive.png");
            if (File.Exists(zonePng))
            {
                material.EmissiveMap = GetOrCreateTexture(zonePng);
                material.RenderEmissiveMap = true;
            }
        }

        return material;
    }

    private async Task TryBakeEmissiveMap(string name, string outPath, Dictionary<string, object> values)
    {
        try
        {
            ResourcePath emPath = ResourcePath.Empty;
            if (values.TryGetValue("Emissive", out var emObj) && emObj is CResourceReference<ITexture> er)
                emPath = er.DepotPath;
            else if (values.TryGetValue("AdTexture", out var adObj) && adObj is CResourceReference<ITexture> ar)
                emPath = ar.DepotPath;

            if (emPath == ResourcePath.Empty)
                return;

            using var bmp = await LoadTextureAsBitmap(emPath);
            if (bmp == null)
                return;

            float cr = 1f, cg = 1f, cb = 1f;
            if (values.TryGetValue("EmissiveColor", out var colObj))
            {
                if (colObj is CColor ccol)
                {
                    cr = ccol.Red / 255f;
                    cg = ccol.Green / 255f;
                    cb = ccol.Blue / 255f;
                }
                else if (colObj is Vector4 v4)
                {
                    cr = v4.X;
                    cg = v4.Y;
                    cb = v4.Z;
                }
            }
            TintBitmap(bmp, cr, cg, cb);

            using var clone = new Bitmap(bmp.Width, bmp.Height);
            using (var g = Graphics.FromImage(clone))
                g.DrawImage(bmp, 0, 0, bmp.Width, bmp.Height);

            Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
            SavePngAtomic(clone, outPath);
        }
        catch (Exception ex)
        {
            Parent?.GetLoggerService()?.Warning($"[Emissive] bake failed for {name}: {ex.Message}");
        }
    }

    /// <summary>The material has an emissive texture (Emissive, or AdTexture on screens / billboards).</summary>
    private bool HasEmissiveTexture(string name)
    {
        if (!TryGetRawMaterial(name, out var raw) || raw?.Values == null)
        {
            return false;
        }

        foreach (var key in new[] { "Emissive", "AdTexture" })
        {
            if (raw.Values.TryGetValue(key, out var value) &&
                value is CResourceReference<ITexture> texture &&
                texture.DepotPath != ResourcePath.Empty)
            {
                return true;
            }
        }

        return false;
    }

    private static void SavePngAtomic(Bitmap bmp, string path)
    {
        var tmp = path + ".tmp";
        try
        {
            bmp.Save(tmp, ImageFormat.Png);
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try
            { File.Delete(tmp); }
            catch { /* ignore */ }
            throw;
        }
    }

    private static void TintBitmap(Bitmap bmp, float r, float g, float b)
    {
        var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
        var data = bmp.LockBits(rect, ImageLockMode.ReadWrite, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            unsafe
            {
                byte* ptr = (byte*)data.Scan0;
                int stride = data.Stride;
                for (int y = 0; y < bmp.Height; y++)
                    for (int x = 0; x < bmp.Width; x++)
                    {
                        int off = y * stride + x * 4;
                        ptr[off + 0] = (byte)(ptr[off + 0] * b);
                        ptr[off + 1] = (byte)(ptr[off + 1] * g);
                        ptr[off + 2] = (byte)(ptr[off + 2] * r);
                    }
            }
        }
        finally { bmp.UnlockBits(data); }
    }

    /// <summary>
    /// For mesh decals (stitches, zipper, etc.): multiply MaskTexture.r into the bitmap alpha.
    /// Matches Blender addon (DiffuseTexture.a × MaskTexture.r). Best-effort; ignores failures.
    /// </summary>
    private async Task ApplyMaskCoverageToAlpha(Bitmap bmp, Dictionary<string, object> dictionary)
    {
        if (!dictionary.TryGetValue("MaskTexture", out var maskObj) ||
            maskObj is not CResourceReference<ITexture> maskRef ||
            maskRef.DepotPath == ResourcePath.Empty)
            return;

        // DiffuseTextureAsMaskTexture: the diffuse alpha is the mask; MaskTexture is not applied.
        if (dictionary.TryGetValue("DiffuseTextureAsMaskTexture", out var asMask) && ReadFloat(asMask) >= 0.5f)
            return;

        var maskXbm = GetProjectOrDepotFile(maskRef.DepotPath);
        if (maskXbm?.RootChunk is not ITexture maskIt)
            return;

        try
        {
            using var maskStream = new MemoryStream();
            ModTools.ConvertRedClassToDdsStream(maskIt, maskStream, out _, out var maskFmt, true);
            maskStream.Position = 0;

            var maskSrc = await ImageDecoder.RenderToBitmapImageDds(maskStream, maskFmt);
            if (maskSrc == null)
                return;

            if (maskSrc.CanFreeze && !maskSrc.IsFrozen)
                maskSrc.Freeze();

            using var maskBmp = BitmapSourceToBitmap(maskSrc);
            MultiplyAlphaByMaskRed(bmp, maskBmp);
        }
        catch
        {
            // best-effort
        }
    }

    // BGRA byte offsets
    private const int ChannelR = 2;
    private const int ChannelA = 3;

    /// <summary>
    /// Picks the channel that actually carries coverage in a mask / alpha texture.
    /// Templates expect a fixed channel (decal mask = R, glass mask = A, …), but modded
    /// or unusual textures may store it elsewhere:
    ///  - the preferred channel varies → use it (normal case, matches the Blender addon);
    ///  - preferred A is flat (no alpha, e.g. BC1/BC4) but the image is grayscale and R
    ///    varies → the mask is single-channel, use R;
    ///  - preferred R is flat but A varies → the mask is in alpha, use A;
    ///  - nothing varies → keep the preferred channel (flat coverage).
    /// A color texture without alpha is never read as R: color is not coverage.
    /// </summary>
    private static int PickCoverageChannel(Bitmap bmp, int preferred)
    {
        var w = bmp.Width;
        var h = bmp.Height;
        if (w < 1 || h < 1)
            return preferred;

        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly,
            System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        int minA = 255, maxA = 0, minR = 255, maxR = 0;
        var grayscale = true;
        try
        {
            unsafe
            {
                byte* ptr = (byte*)data.Scan0;
                var stride = data.Stride;
                var stepX = Math.Max(1, w / 64);
                var stepY = Math.Max(1, h / 64);
                for (int y = 0; y < h; y += stepY)
                {
                    for (int x = 0; x < w; x += stepX)
                    {
                        byte* p = ptr + y * stride + x * 4;
                        int b = p[0], g = p[1], r = p[2], a = p[3];
                        if (a < minA)
                            minA = a;
                        if (a > maxA)
                            maxA = a;
                        if (r < minR)
                            minR = r;
                        if (r > maxR)
                            maxR = r;
                        if (Math.Abs(r - g) > 8 || Math.Abs(r - b) > 8)
                            grayscale = false;
                    }
                }
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }

        const int minRange = 16;
        var aVaries = maxA - minA > minRange;
        var rVaries = maxR - minR > minRange;

        if (preferred == ChannelA)
            return aVaries ? ChannelA : (rVaries && grayscale ? ChannelR : ChannelA);

        return rVaries ? ChannelR : (aVaries ? ChannelA : ChannelR);
    }

    private static void MultiplyAlphaByMaskRed(Bitmap dest, Bitmap mask)
    {
        // Template convention is MaskTexture.r; fall back to A for masks stored in alpha.
        var maskChannel = PickCoverageChannel(mask, ChannelR);

        var destRect = new Rectangle(0, 0, dest.Width, dest.Height);
        var maskRect = new Rectangle(0, 0, mask.Width, mask.Height);
        var destData = dest.LockBits(destRect, ImageLockMode.ReadWrite, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var maskData = mask.LockBits(maskRect, ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            unsafe
            {
                byte* destPtr = (byte*)destData.Scan0;
                byte* maskPtr = (byte*)maskData.Scan0;
                int destStride = destData.Stride;
                int maskStride = maskData.Stride;
                int maskW = mask.Width;
                int maskH = mask.Height;

                for (int y = 0; y < dest.Height; y++)
                {
                    int maskY = y * maskH / dest.Height;
                    for (int x = 0; x < dest.Width; x++)
                    {
                        int maskX = x * maskW / dest.Width;
                        int destOff = y * destStride + x * 4;
                        int maskOff = maskY * maskStride + maskX * 4;

                        // BGRA: red channel is at +2
                        float coverage = maskPtr[maskOff + maskChannel] / 255f;
                        destPtr[destOff + 3] = (byte)(destPtr[destOff + 3] * coverage);
                    }
                }
            }
        }
        finally
        {
            dest.UnlockBits(destData);
            mask.UnlockBits(maskData);
        }
    }

    /// <summary>
    /// Resolve a depot path via IArchiveManager.GetCR2WFile, which prefers the
    /// open project over mods and the base archive (includeProject = true).
    /// Results are cached for the duration of a material load pass.
    /// </summary>
    private CR2WFile? GetProjectOrDepotFile(ResourcePath depotPath) => GetProjectOrDepotFile(depotPath, true);

    /// <summary>
    /// A file a reference points to: the copy embedded in the referencing file (a .mi often
    /// carries its mlsetup) only when the reference is flagged Embedded, as in the game; with
    /// the Default flag the file itself (project, mods, archive) is read.
    /// </summary>
    private CR2WFile? GetReferencedFile(ResourcePath depotPath, InternalEnums.EImportFlags flags) =>
        GetProjectOrDepotFile(depotPath, (flags & InternalEnums.EImportFlags.Embedded) != 0);

    private CR2WFile? GetProjectOrDepotFile(ResourcePath depotPath, bool readEmbedded)
    {
        TrackDependency(depotPath);

        // Files embedded in the sector being drawn (foliage, meshes...) come first, as in the game.
        // Not put in _fileCache: another sector may embed other content under the same path.
        if (_sectorEmbeddedFiles != null && _sectorEmbeddedFiles.TryGetValue(depotPath, out var sectorEmbedded))
            return sectorEmbedded;

        // Materials find what the shown sectors and the read files embed, also after building
        // (a terrain mesh's mlmask, base color and global normal are its inplace resources).
        if (KeptEmbeddedFile(depotPath, readEmbedded) is { } keptEmbedded)
            return keptEmbedded;

        if (_fileCache.TryGetValue(depotPath, out var cached))
        {
            KeepEmbeddedFiles(cached); // again, after a project file changed and they were dropped
            return cached;
        }

        CR2WFile? result = null;

        // Files embedded in the open document come first, as in the game: they override
        // the project, mods and the archive for the same path.
        if (FindEmbeddedContent(depotPath) is { } embedded)
        {
            result = new CR2WFile { RootChunk = embedded };
            _fileCache[depotPath] = result;
            return result;
        }

        var am = ResolveArchiveManager();
        if (am != null)
        {
            // project file if present, otherwise mods/archive
            result = ReadDepotFile(am, depotPath);
        }

        result ??= Parent?.GetFileFromDepotPathOrCache(depotPath) as CR2WFile;

        KeepEmbeddedFiles(result);
        _fileCache[depotPath] = result;
        return result;
    }

    private TextureModel GetOrCreateTexture(string path)
    {
        // Key includes write time so a rebaked PNG is not served stale.
        long ticks = 0;
        try
        { ticks = File.GetLastWriteTimeUtc(path).Ticks; }
        catch { /* missing */ }
        var key = path + "|" + ticks;
        if (_textureCache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        // A rebaked PNG: forget the entries of its older versions.
        var prefix = path + "|";
        foreach (var old in _textureCache.Keys)
        {
            if (old.StartsWith(prefix, StringComparison.Ordinal))
            {
                _textureCache.TryRemove(old, out _);
            }
        }

        return _textureCache.GetOrAdd(key, _ => TextureModel.Create(path));
    }

    private void ClearFileCache()
    {
        _fileCache.Clear();
        _readEmbeddedFiles.Clear();
        _templateCache.Clear();
        _textureCache.Clear();
        ReleaseTexturePins();
    }

    private IArchiveManager? ResolveArchiveManager()
    {
        if (_archiveManager != null)
            return _archiveManager;

        // Lazy: try to pull it from the game controller (some WK builds expose it)
        try
        {
            var ctrl = _gameController?.GetController();
            if (ctrl != null)
            {
                var prop = ctrl.GetType().GetProperty("ArchiveManager")
                           ?? ctrl.GetType().GetProperty("GameArchiveManager");
                if (prop?.GetValue(ctrl) is IArchiveManager found)
                {
                    return found;
                }
            }
        }
        catch { /* ignore */ }

        return null;
    }

    #region bake dependency tracking

    // .deps format (one entry per line):
    //   v2                       format marker
    //   V|<hash>                 hash of the material instance's own values
    //   R|<size>                 multilayer bake resolution (2048 / 4096); only for multilayer
    //   O|<file>                 output that existed after the bake (must still exist)
    //   D|P|<path>|<len>|<ticks> dependency found in the project (size + write time)
    //   D|A|<path>               dependency from the game archive / mods (never changes)
    // Bump when a bake changes its output for the same inputs (v3: skin tattoos, glass_deferred;
    // v4: see-through glass, makeup roughness / metalness, glowing tattoos;
    // v5: mesh_decal UV transform, flipbook frame, coverage; v6: mesh_decal_parallax too;
    // v7: mesh_decal_gradientmap_recolor color from its gradient map).
    private const string DepsFormat = "v7";

    private readonly object _depLock = new();
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Material, Dictionary<string, object>> _originalValues = new();
    private HashSet<string>? _currentDeps;

    private void BeginDependencyTracking()
    {
        lock (_depLock)
        {
            _currentDeps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private void EndDependencyTracking()
    {
        lock (_depLock)
        {
            _currentDeps = null;
        }
    }

    private void TrackDependency(ResourcePath path)
    {
        if (path == ResourcePath.Empty)
            return;

        var text = path.GetResolvedText() ?? path.ToString() ?? string.Empty;
        if (text.Length == 0)
            return;

        lock (_depLock)
        {
            _currentDeps?.Add(text);
        }
    }

    /// <summary>
    /// Project files are stamped by size and write time; anything else comes from
    /// the game archive or installed mods and is identified by its path alone.
    /// A file copied into the project changes from "A|" to "P|" and invalidates the bake.
    /// </summary>
    private string DepStamp(string relPath)
    {
        // Embedded in the open document: no file to stamp; the content object identifies the
        // version (replacing the embedded file gives a new one).
        if (FindEmbeddedContent(relPath) is { } embedded)
        {
            return $"E|{relPath}|{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(embedded)}";
        }

        try
        {
            var modDir = Parent?.GetActiveProject()?.ModDirectory;
            if (!string.IsNullOrEmpty(modDir))
            {
                var fi = new FileInfo(Path.Combine(modDir, relPath));
                if (fi.Exists)
                    return $"P|{relPath}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
            }
        }
        catch { /* treat as archive */ }

        return $"A|{relPath}";
    }

    private bool IsBakeUpToDate(string depsPath, string valuesStamp, int? resolution)
    {
        string[] lines;
        try
        {
            if (!File.Exists(depsPath))
                return false;
            lines = File.ReadAllLines(depsPath);
        }
        catch
        {
            return false;
        }

        // Old-format stamps (single hash line) fail here and trigger one rebake.
        if (lines.Length < 2 || lines[0] != DepsFormat || lines[1] != "V|" + valuesStamp)
            return false;

        var resolutionSeen = false;
        for (var i = 2; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.StartsWith("R|", StringComparison.Ordinal))
            {
                if (resolution == null || line != "R|" + resolution.Value)
                    return false;
                resolutionSeen = true;
            }
            else if (line.StartsWith("O|", StringComparison.Ordinal))
            {
                if (!File.Exists(line[2..]))
                    return false;
            }
            else if (line.StartsWith("D|", StringComparison.Ordinal))
            {
                var stamp = line[2..];
                var parts = stamp.Split('|');
                if (parts.Length < 2 || DepStamp(parts[1]) != stamp)
                    return false;
            }
        }

        // Multilayer bake made before the resolution was recorded: bake once more.
        return resolution == null || resolutionSeen;
    }

    private void WriteBakeDependencies(string depsPath, string valuesStamp, int? resolution, params string[] outputs)
    {
        try
        {
            List<string> deps;
            lock (_depLock)
            {
                deps = _currentDeps?.ToList() ?? new List<string>();
            }

            var lines = new List<string> { DepsFormat, "V|" + valuesStamp };
            if (resolution != null)
                lines.Add("R|" + resolution.Value);
            foreach (var output in outputs)
            {
                if (File.Exists(output))
                    lines.Add("O|" + output);
            }
            foreach (var dep in deps.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                lines.Add("D|" + DepStamp(dep));
            }

            File.WriteAllLines(depsPath, lines);
        }
        catch (Exception ex)
        {
            Parent?.GetLoggerService()?.Debug($"[Cache] failed to write {depsPath}: {ex.Message}");
        }
    }

    /// <summary>
    /// Hash of the instance's own values. Covers local materials, which live in the
    /// mesh (in memory) rather than in a file of their own.
    /// </summary>
    private static string ComputeValuesStamp(Material material)
    {
        var sb = new System.Text.StringBuilder();

        if (material.Instance is CMaterialInstance inst)
        {
            sb.Append("base=").Append(inst.BaseMaterial.DepotPath.GetResolvedText()).Append(';');
            sb.Append("mask=").Append(inst.EnableMask ? '1' : '0').Append(';');
            foreach (var pair in inst.Values.OrderBy(p => p.Key.ToString(), StringComparer.Ordinal))
            {
                sb.Append(pair.Key.ToString()).Append('=').Append(FormatValue(pair.Value)).Append(';');
            }
        }
        else if (material.Values != null)
        {
            foreach (var (key, value) in material.Values.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                sb.Append(key).Append('=').Append(FormatValue(value)).Append(';');
            }
        }

        var bytes = System.Text.Encoding.UTF8.GetBytes(sb.ToString());
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
    }

    private static string FormatValue(object? value, int depth = 0)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        switch (value)
        {
            case null:
                return "";
            case CColor c:
                return FormattableString.Invariant($"{c.Red / 255f},{c.Green / 255f},{c.Blue / 255f}");
            case Vector4 v:
                return FormattableString.Invariant($"{(float)v.X},{(float)v.Y},{(float)v.Z},{(float)v.W}");
            case CFloat f:
                return ((float)f).ToString("R", inv);
            case IRedRef r:
                return r.DepotPath.GetResolvedText() ?? r.DepotPath.ToString() ?? "";
            case string s:
                return s;
            case IConvertible ic:
                return Convert.ToString(ic, inv) ?? "";
            case System.Collections.IEnumerable list when depth < 4:
                var sb = new System.Text.StringBuilder("[");
                foreach (var item in list)
                {
                    sb.Append(FormatValue(item, depth + 1)).Append(',');
                }
                return sb.Append(']').ToString();
            default:
                return value.ToString() ?? "";
        }
    }

    #endregion

    /// <summary>
    /// Hash of the mlsetup layer data that affects the bake (color scale, opacity,
    /// offsets, material refs). Used to detect project edits vs the cached bake.
    /// </summary>
    private static string ComputeMlsetupHash(Multilayer_Setup mls)
    {
        var sb = new System.Text.StringBuilder();
        if (mls.Layers != null)
        {
            foreach (var layer in mls.Layers)
            {
                sb.Append(layer.Material.DepotPath.GetResolvedText()).Append('|');
                sb.Append(layer.Opacity).Append('|');
                sb.Append(layer.OffsetU).Append('|').Append(layer.OffsetV).Append('|');
                sb.Append(layer.MatTile).Append('|');
                sb.Append(layer.MbTile).Append('|');
                sb.Append(layer.MicroblendOffsetU).Append('|').Append(layer.MicroblendOffsetV).Append('|');
                sb.Append(layer.MicroblendContrast).Append('|');
                sb.Append(layer.MicroblendNormalStrength).Append('|');
                sb.Append(layer.ColorScale.ToString()).Append('|');
                sb.Append(layer.RoughLevelsIn.ToString()).Append('|');
                sb.Append(layer.MetalLevelsIn.ToString()).Append('|');
            }
        }
        using var sha = System.Security.Cryptography.SHA256.Create();
        var bytes = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(bytes);
    }

    /// <summary>
    /// Gets PNG file paths from the material cache directory
    /// (_d.png / _n.png / _rm.png).
    /// </summary>
    /// <param name="name">name of material</param>
    /// <returns></returns>
    private (string filename_bd, string filename_bn, string filename_rm) GetMaterialFilePathsFromCache(
        string name, bool deleteAll = false)
    {
        var filename_bd = Path.Combine(ISettingsManager.GetTemp_OBJPath(), name + "_d.png");
        CheckFile(filename_bd);
        var filename_bn = Path.Combine(ISettingsManager.GetTemp_OBJPath(), name + "_n.png");
        CheckFile(filename_bn);
        var filename_rm = Path.Combine(ISettingsManager.GetTemp_OBJPath(), name + "_rm.png");
        CheckFile(filename_rm);

        return (filename_bd, filename_bn, filename_rm);

        void CheckFile(string filePath)
        {
            var fileInfo = new FileInfo(filePath);
            if (fileInfo.Exists && (deleteAll || fileInfo.Length == 0))
            {
                try
                {
                    File.Delete(filePath);
                }
                catch
                {
                    _loggerService.Error($"Failed to delete {filePath}. To clear the material cache, try deleting it by hand.");
                }
            }
        }
    }

    public List<Material> GetMaterialsForAppearance(CMesh mesh, CName appearance, string? meshPath = null)
    {
        var materials = GetMaterialsFromMesh(mesh, meshPath);

        var appMaterials = new List<Material>();

        // with the project's resource patches merged, once Generate Materials turned them on
        var appearanceSource = AppearanceSource(mesh, meshPath);

        // Mesh without appearances: nothing to map (previously threw on Appearances[0]).
        var meshApp = appearanceSource.Appearances
                          .Select(x => x?.Chunk)
                          .FirstOrDefault(x => x is not null && x.Name == appearance)
                      ?? appearanceSource.Appearances.Select(x => x?.Chunk).FirstOrDefault(x => x is not null);
        if (meshApp == null)
        {
            return materials.Values.ToList();
        }

        var meshAppIndex = appearanceSource.Appearances.Select(x => x?.Chunk).ToList().IndexOf(meshApp);
        var patchMaterials = new Dictionary<CMesh, Dictionary<string, Material>>();
        foreach (var materialName in ChunkMaterialNames(appearanceSource, meshAppIndex))
        {
            appMaterials.Add(AppearanceChunkMaterial(materials, materialName, mesh, meshPath, appearanceSource, meshApp, patchMaterials));
        }

        return appMaterials;
    }

    private static readonly char[] s_invalidFileNameChars = Path.GetInvalidFileNameChars();
    private const float GlassDefaultOpacity = 1f;

    // Transparent glass (glass.mt, glass_onesided.mt …): Opacity 1 (the default) means "full
    // glass", which is still see-through in the game. Until glass gets its own pass
    // (transmission + reflections), the preview draws it at this alpha.
    private const float GlassPreviewAlpha = 0.25f;

    // glass_deferred.mt (Blender add-on glassdeferred.py): the glass lobe has a fixed
    // roughness; GlassMetalness defaults to 0.8 in the template.
    private const float DeferredGlassRoughness = 0.1f;
    private const float DeferredGlassMetalness = 0.8f;

    // Haircard albedo multiplier in the preview, tuned by eye against the game.
    private const float HairPreviewAlbedo = 0.4f;

    // Eye parts (preview roughness)
    private const float EyeLashRoughness = 0.8f;
    private const float EyeballRoughness = 0.08f;
    private const float EyeWetRoughness = 0.05f;

    private enum EyePart { None, Eyeball, Shadow, Wet, Lashes }

    /// <summary>
    /// Which part of the eye a material is. Template / base path first (names are unreliable:
    /// eyeballs named "lashes" exist), the name only when the path says nothing.
    /// </summary>
    private EyePart GetEyePart(Material? material, string? name)
    {
        var path = GetClassificationPath(material) ?? string.Empty;
        var n = (name ?? string.Empty).ToLowerInvariant();

        if (path.Contains("eyelash") || path.Contains("\\eyes\\eyelashes") ||
            path.Contains("hair.mt") || path.Contains("hair_blendable"))
            return EyePart.Lashes;
        if (path.Contains("eye_wet"))
            return EyePart.Wet;
        if (path.Contains("eye_shadow") || path.Contains("eyeshadow"))
            return EyePart.Shadow;
        if (path.Contains("eye_gradient") || path.Contains("eye_base") || path.Contains("eyeball") ||
            path.Contains("eye.mt") || path.Contains("eye_blendable"))
            return EyePart.Eyeball;

        if (n.Contains("wetness") || n.Contains("eye_wet"))
            return EyePart.Wet;
        if (n.Contains("eyeshadow") || n.Contains("eye_shadow"))
            return EyePart.Shadow;
        if (n.Contains("eyeball") || n.Contains("eye_mat") || n.Contains("eyemat"))
            return EyePart.Eyeball;
        if (n.Contains("lash"))
            return EyePart.Lashes;

        return EyePart.None;
    }

    private static string SanitizeFileName(string name) =>
        string.Concat(name.Select(c => s_invalidFileNameChars.Contains(c) ? '_' : c));

    private string GetUniqueMaterialName(string name, CMesh mesh, string? meshPathOverride = null)
    {
        _ = mesh;

        // Use the depot-relative path for the open document too, so a mesh opened on its
        // own gets the same cache names as when it is a component of an entity / sector
        // (those pass the component's depot path), and reuses those bakes.
        var identity = !string.IsNullOrEmpty(meshPathOverride)
            ? meshPathOverride
            : GetDocumentDepotPath();

        var meshFile = Path.GetFileNameWithoutExtension(identity);
        if (string.IsNullOrEmpty(meshFile) ||
            meshFile.Equals(name, StringComparison.OrdinalIgnoreCase))
        {
            return SanitizeFileName(name);
        }

        var prefix = s_meshNamePrefixCache.GetOrAdd(identity, id =>
        {
            var norm = id.Replace('/', '\\').ToLowerInvariant();
            var hash = BitConverter.ToUInt32(
                System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes(norm)), 0);
            return $"{Path.GetFileNameWithoutExtension(id)}_{hash:X8}__";
        });

        return prefix + SanitizeFileName(name);
    }

    // identity (mesh path) -> "meshFile_HASH__" ; hashing per call adds up in large sectors
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> s_meshNamePrefixCache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Local material instance for a material entry. Prefers localMaterialBuffer.materials,
    /// which is what the editor shows and edits, so unsaved edits in the open mesh reach
    /// the preview; then the raw buffer and the preload list (older files).
    /// </summary>
    private static CMaterialInstance? GetLocalMaterialInstance(CMesh mesh, int index) =>
        MeshMaterialLists.GetLocalMaterial(mesh, index) as CMaterialInstance;

    /// <summary>
    /// Depot-relative path of the open document (e.g. base\...\x.mesh): project files are
    /// made relative to the project's archive folder, archive files already are.
    /// Falls back to the absolute path if that is not available.
    /// </summary>
    private string GetDocumentDepotPath()
    {
        try
        {
            var relative = Parent?.RelativePath;
            if (!string.IsNullOrEmpty(relative))
                return relative;
        }
        catch
        {
            // RelativePath needs an active project for files on disk
        }

        return Parent?.FilePath ?? Parent?.ContentId ?? string.Empty;
    }

    private void FillFromExternal(Material material, CMesh mesh, CMeshMaterialEntry me)
    {
        var path = MeshMaterialLists.GetExternalMaterialPath(mesh, me.Index);
        var root = path != ResourcePath.Empty ? GetProjectOrDepotFile(path)?.RootChunk : null;
        if (root is CMaterialInstance instance)
        {
            material.Instance = instance;
            foreach (var pair in instance.Values)
            {
                var k = pair.Key.ToString().NotNull();
                material.Values[k] = pair.Value;
            }
            return;
        }

        // A mesh may point straight at a material template (.mt / .remt) instead of an instance:
        // that is valid, the template's defaults apply. Treat it as an instance without values
        // whose base is the template, so the base-material chain reads the defaults.
        if (root is CMaterialTemplate)
        {
            material.Instance = new CMaterialInstance
            {
                BaseMaterial = new CResourceReference<IMaterial>(path)
            };
            return;
        }

        // An entry no chunk uses (a "----- merged from …" separator, a leftover) shows nothing.
        if (!IsUsedByChunks(mesh, me.Name.GetResolvedText() ?? string.Empty))
        {
            return;
        }

        var label = SubmeshComponent.StripMeshPrefix(material.Name) ?? material.Name;
        if (path != ResourcePath.Empty)
        {
            WarnMissingFile("material", path, label);
        }
        else
        {
            var lists = MeshMaterialLists.HasPreloadMaterials(mesh) ? "preloadExternalMaterials" : "externalMaterials";
            Parent?.GetLoggerService()?.Warning(
                $"[Preview] {label}: external material index {me.Index} is outside {lists} ({MeshMaterialLists.GetExternalMaterials(mesh).Count})");
        }
    }

    /// <summary>
    /// Whether an appearance of the mesh draws a chunk with this material entry: by name, or a
    /// dynamic entry "@neon" through its "red@neon" chunks.
    /// </summary>
    private static bool IsUsedByChunks(CMesh mesh, string entryName) =>
        mesh.Appearances.Select(a => a?.Chunk).OfType<meshMeshAppearance>()
            .SelectMany(a => a.ChunkMaterials)
            .Select(c => c.GetResolvedText() ?? string.Empty)
            .Any(c => c == entryName || (entryName.StartsWith('@') && c.EndsWith(entryName, StringComparison.Ordinal)));

    private Dictionary<string, Material> GetMaterialsFromMesh(CMesh mesh, string? meshPath = null)
    {
        var materials = new Dictionary<string, Material>();

        WarnMixedMaterialLists(mesh, meshPath);

        foreach (var me in mesh.MaterialEntries)
        {
            var name = GetUniqueMaterialName(me.Name.ToString().NotNull(), mesh, meshPath);
            if (!me.IsLocalInstance)
            {
                if (!materials.ContainsKey(name))
                {
                    var extMaterial = new Material(name);
                    FillFromExternal(extMaterial, mesh, me);
                    materials.Add(name, extMaterial);
                }
                continue;
            }

            var inst = GetLocalMaterialInstance(mesh, me.Index);

            if (inst == null)
            {

                Parent?.GetLoggerService().Warning(
                    $"[Preview] {me.Name}: local material index {me.Index} not found in localMaterialBuffer or preloadLocalMaterialInstances");
                continue;
            }

            var material = new Material(name)
            {
                Name = name,
                // Keep the instance so the bake can resolve its base material chain.
                Instance = inst
            };

            foreach (var pair in inst.Values)
            {
                var k = pair.Key.ToString().NotNull();

                if (!material.Values.ContainsKey(k))
                {
                    material.Values.Add(k, pair.Value);
                }
            }

            if (!materials.ContainsKey(name))
            {
                materials.Add(name, material);
            }
        }

        return materials;
    }

    [RelayCommand]
    public void CopyAppearanceName()
    {
        if (SelectedAppearance?.Name is not null)
        {
            Clipboard.SetText(SelectedAppearance.Name);
        }
    }

    public bool IsAppearanceSelected => null != SelectedAppearance;

    public bool IsLoadingMaterials { get; set; }

    /// <summary>Shown over the preview while materials are generated ("Generating materials 3 / 12: name").</summary>
    [ObservableProperty] private string? _materialsProgressText;

    [ObservableProperty] private bool _isMaterialsProgressVisible;

    private void DeleteMaterialCache()
    {
        var dir = ISettingsManager.GetTemp_OBJPath();
        if (!Directory.Exists(dir))
            return;

        // Only remove preview bake artifacts. Do not wipe the whole temp folder
        // (ExtractShaders and other tools share it).
        string[] suffixes = { "_d.png", "_n.png", "_rm.png", "_emissive.png", ".deps", ".hash", ".png.tmp" };
        foreach (var file in Directory.GetFiles(dir))
        {
            var name = Path.GetFileName(file);
            if (!suffixes.Any(s => name.EndsWith(s, StringComparison.OrdinalIgnoreCase)))
                continue;
            try
            { File.Delete(file); }
            catch { /* skip locked files */ }
        }
    }

    /// <summary>Generate Materials button: Ctrl held = clear the cache first.</summary>
    [RelayCommand]
    public Task LoadMaterials() =>
        GenerateMaterials(CtrlKeyPressed || IsCtrlKeyPressed || Keyboard.Modifiers.HasFlag(ModifierKeys.Control));

    /// <summary>Menu entry "Clear Cache and Regenerate" (same as Ctrl + Generate Materials).</summary>
    [RelayCommand]
    private Task RegenerateMaterials() => GenerateMaterials(clearCache: true);

    /// <param name="refreshFromDisk">
    /// Re-read meshes and materials from the project / archive first (Generate button).
    /// Off for the automatic generation on appearance switch and for icon batches: nothing
    /// was edited in between, and the re-read is the slow part.
    /// </param>
    /// <param name="rebuildMaterials">
    /// Without a refresh from disk: still rebuild the materials from the open (possibly unsaved)
    /// mesh, keeping the file cache (live update after an edit).
    /// </param>
    private async Task GenerateMaterials(bool clearCache, bool refreshFromDisk = true, bool rebuildMaterials = false)
    {
        if (!IsLoadingMaterials)
        {
            // the mesh may have changed in the editor while the preview was shown (toolbar actions)
            RebuildMeshIfChanged();
            // the project's resource patches of the meshes shown (RDTMeshViewModel.ResourcePatches.cs)
            ApplyResourcePatchesIfAny();
        }

        if (IsLoadingMaterials || SelectedAppearance == null)
        {
            if (SelectedAppearance == null)
                Parent?.GetLoggerService()?.Warning("No material selected!");
            return;
        }

        IsLoadingMaterials = true;
        lock (_missingFilesWarned)
        {
            _missingFilesWarned.Clear(); // report missing files once per Generate
        }

        try
        {
            if (refreshFromDisk || clearCache)
            {
                RefreshMaterialsFromDisk();
            }
            else if (rebuildMaterials)
            {
                RefreshMaterialsFromDisk(clearFiles: false);
            }

            var ctrl = clearCache;
            // Multilayer is shown by the shader; 2048 is only the fallback bake (shader not
            // available / too many textures). Exports pick their size in Bake Multilayer.
            // Ctrl forces a full re-bake.
            const int bakeMax = 2048;
            var forceBake = ctrl;

            if (ctrl)
            {
                DeleteMaterialCache();
                _textureCache.Clear();
                ClearMultilayerShaderCache();
                Parent?.GetLoggerService()?.Info("Clearing material cache...");

                foreach (var (_, material) in SelectedAppearance.RawMaterials)
                    ClearMaterial(material);
            }

            IEnumerable<KeyValuePair<string, Material>> batch = SelectedAppearance.RawMaterials;
            if (SelectedAppearance.Models is { Count: > 0 } models)
            {
                var names = models.SelectMany(m => m.Materials.Select(x => x.Name)).ToHashSet();
                if (names.Count > 0)
                    batch = batch.Where(x => names.Contains(x.Key));
            }

            var ordered = batch.OrderBy(x => x.Key).ToList();
            var logger = Parent?.GetLoggerService();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            if (refreshFromDisk || clearCache)
            {
                logger?.Info($"Generating materials of '{SelectedAppearance.Name}' ({ordered.Count})...");
            }

            IsMaterialsProgressVisible = ordered.Count > 0;
            await Task.Run(async () =>
            {
                for (var i = 0; i < ordered.Count; i++)
                {
                    var (name, m) = ordered[i];
                    MaterialsProgressText = $"Generating materials {i + 1} / {ordered.Count}: {MaterialDisplayName(name)}";
                    var materialWatch = System.Diagnostics.Stopwatch.StartNew();
                    await LoadMaterial(m, bakeMax, forceBake);
                    logger?.Debug($"[Preview] material {i + 1} / {ordered.Count} '{name}': {materialWatch.ElapsedMilliseconds} ms");
                }
            });

            if (refreshFromDisk || clearCache)
                Parent?.GetLoggerService()?.Info($"All materials loaded in {watch.Elapsed.TotalSeconds:0.0} s.");
            else
                PreviewTrace("Materials updated");
            _materialsGenerated = true;
            ShowSectorDecalTextures();
            EnsureLiveMaterialUpdate();
        }
        catch (Exception ex)
        {
            Parent?.GetLoggerService()?.Error($"Material loading had errors: {ex.Message}");
        }
        finally
        {
            IsLoadingMaterials = false;
            IsMaterialsProgressVisible = false;
            MaterialsProgressText = null;
        }

        // No cache clear here: texture keys include the PNG write time, so a rebaked PNG gets
        // a new entry and the unchanged ones are reused (clearing re-decoded and re-uploaded
        // every texture of the appearance on each switch).

        if (SelectedAppearance != null)
            ApplyAppearancePreviewMaterials(SelectedAppearance);
    }

    private void RefreshMaterialsFromDisk(bool clearFiles = true)
    {
        if (clearFiles)
        {
            ClearFileCache();
        }

        if (SelectedAppearance?.RawMaterials == null)
            return;

        // Meshes whose materials can change between passes:
        //  - the mesh open in this document (in memory, may be unsaved);
        //  - component meshes of an entity, re-read from project/archive.
        var sources = new List<(CMesh Mesh, string? MeshPath)>();
        if (_data is CMesh openMesh)
        {
            sources.Add((openMesh, null));
        }

        if (SelectedAppearance.Models != null)
        {
            foreach (var model in SelectedAppearance.Models)
            {
                if (model.DepotPath == ResourcePath.Empty)
                    continue;

                if (GetProjectOrDepotFile(model.DepotPath)?.RootChunk is CMesh mesh)
                    sources.Add((mesh, model.DepotPath.GetResolvedText() ?? string.Empty));
            }
        }

        foreach (var (mesh, meshPath) in sources)
        {

            foreach (var me in mesh.MaterialEntries)
            {
                var name = GetUniqueMaterialName(me.Name.ToString().NotNull(), mesh, meshPath);
                if (!SelectedAppearance.RawMaterials.TryGetValue(name, out var mat))
                    continue;

                if (me.IsLocalInstance)
                {
                    var inst = GetLocalMaterialInstance(mesh, me.Index);

                    if (inst == null)
                        continue;

                    mat.Instance = inst;
                    mat.Values = new Dictionary<string, object>();
                    foreach (var pair in inst.Values)
                    {
                        mat.Values[pair.Key.ToString().NotNull()] = pair.Value;
                    }
                }
                else
                {
                    // External material: re-resolve from project first, then archive.
                    // Reset first so a .mi removed from the project (and not found
                    // elsewhere) does not keep serving the old in-memory copy.
                    mat.Instance = null;
                    mat.Values = new Dictionary<string, object>();
                    FillFromExternal(mat, mesh, me);
                }
            }

            RefreshDynamicMaterials(mesh, meshPath);
        }
    }

    private void ClearMaterial(Material? material)
    {
        if (material == null)
        {
            return;
        }

        GetMaterialFilePathsFromCache(material.Name, true);
    }

    public async ValueTask LoadMaterial(Material? material, int bakeMax = 2048, bool forceBake = false)
    {
        if (material == null)
        {
            return;
        }

        try
        {
            // Rebuild values from the instance on every pass so edits made in the open
            // document (local materials) are picked up, and keys merged from the base
            // chain on a previous pass do not linger.
            if (material.Instance is CMaterialInstance freshInst)
            {
                var fresh = new Dictionary<string, object>();
                foreach (var pair in freshInst.Values)
                {
                    fresh[pair.Key.ToString().NotNull()] = pair.Value;
                }
                material.Values = fresh;
            }
            else if (material.Values != null)
            {
                // No instance (e.g. sector materials): restore the values as first seen,
                // so keys added by a previous bake do not change the stamp.
                var original = _originalValues.GetValue(material, m => new Dictionary<string, object>(m.Values!));
                material.Values = new Dictionary<string, object>(original);
            }

            // A hologram only needs its scanline texture (SetupHologramMaterial draws the rest).
            if (IsHologram(material))
            {
                await BakeHologramScanlines(material, forceBake);
                return;
            }

            var (filename_bd, filename_bn, filename_rm) = GetMaterialFilePathsFromCache(material.Name);
            var emissivePng = Path.Combine(ISettingsManager.GetTemp_OBJPath(), material.Name + "_emissive.png");
            var depsPath = filename_bd + ".deps";
            var valuesStamp = ComputeValuesStamp(material);

            // Every file read from here on (base chain, mlsetup, templates, microblends,
            // profiles, gradients, textures) is recorded as a dependency of this bake.
            BeginDependencyTracking();

            var dictionary = material.Values ??= new Dictionary<string, object>();
            var mat = material.Instance;

            // Resolve base material chain (inheritance).
            // Track visited paths so a cycle or unexpected chunk type cannot loop forever.
            var visited = new HashSet<ResourcePath>();
            while (mat != null && mat.BaseMaterial.DepotPath != ResourcePath.Empty
                   && visited.Add(mat.BaseMaterial.DepotPath))
            {
                var basePathText = mat.BaseMaterial.DepotPath.GetResolvedText() ?? "";
                if (basePathText.EndsWith("skin.mt", StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }

                CR2WFile? baseMaterialFile = null;

                try
                {
                    baseMaterialFile = GetProjectOrDepotFile(mat.BaseMaterial.DepotPath);
                }
                catch (Exception ex)
                {
                    Parent?.GetLoggerService().Warning(
                        $"[BaseMat] failed {mat.BaseMaterial.DepotPath}: {ex.Message}");
                    break;
                }

                if (baseMaterialFile == null)
                {
                    WarnMissingFile("base material", mat.BaseMaterial.DepotPath,
                        SubmeshComponent.StripMeshPrefix(material.Name) ?? material.Name);
                    mat = null;
                    continue;
                }

                switch (baseMaterialFile.RootChunk)
                {
                    case CMaterialInstance cmi:
                        foreach (var pair in cmi.Values)
                        {
                            var k = pair.Key.ToString().NotNull();
                            if (!dictionary.ContainsKey(k))
                            {
                                dictionary.Add(k, pair.Value);
                            }
                        }

                        mat = cmi;
                        break;

                    case CMaterialTemplate cmt:
                        material.TemplateName = cmt.Name;
                        // Parameters is CArray<CArray<CHandle<CMaterialParameter>>>
                        if (cmt.Parameters != null)
                        {
                            foreach (var inner in cmt.Parameters)
                            {
                                if (inner == null)
                                    continue;
                                foreach (var handle in inner)
                                {
                                    if (handle.GetValue() is CMaterialParameterTexture texParam &&
                                        texParam.Texture.DepotPath != ResourcePath.Empty)
                                    {
                                        var key = texParam.ParameterName.ToString() ?? "";
                                        if (!string.IsNullOrEmpty(key) && !dictionary.ContainsKey(key))
                                            dictionary[key] = texParam.Texture;
                                    }
                                }
                            }
                        }
                        mat = null;
                        break;

                    default:
                        mat = null;
                        break;
                }
            }

            // Vegetation (SpeedTree) names its maps DiffuseMap / NormalMap / TransGlossMap:
            // read as base color and normal, alpha-clipped at 0.5 like the game's foliage.
            AddSpeedTreeAliases(material, dictionary);

            // Set numeric roughness / metalness values from material parameters
            adjustRoughness(dictionary, material);

            // Nothing this material depends on has changed since the last bake: reuse it.
            // Resolution only affects the multilayer canvas; other material types bake
            // at their source texture size, so 2K/4K switching must not re-bake them.
            int? bakeResolution = dictionary.ContainsKey("MultilayerSetup")
                ? Math.Clamp(bakeMax, 256, 4096)
                : null;

            if (_exportBake)
            {
                // Export Materials: every material is baked (or taken from the cache) and
                // recorded for copying; multilayer is always re-baked at exactly the chosen size,
                // the other kinds keep the size of their source textures.
                lock (_exportBakedNames)
                {
                    _exportBakedNames.Add(material.Name);
                }

                if (dictionary.ContainsKey("MultilayerSetup"))
                {
                    forceBake = true;
                }
            }
            else if (dictionary.ContainsKey("MultilayerSetup"))
            {
                // Multilayer in the shader: textures and parameters go to the GPU, nothing is baked.
                // Falls through to the bake when the shader is off or cannot show this material.
                if (await TryBuildMultilayerGpuData(material, dictionary))
                {
                    return;
                }
            }
            else
            {
                _multilayerGpuData.TryRemove(material.Name, out _);
            }

            // Deferred glass bakes an RM map too; older bakes of it (as transparent glass) have none.
            // Vegetation was cached without textures before it was read: bake it once.
            if (!forceBake && IsBakeUpToDate(depsPath, valuesStamp, bakeResolution) &&
                (File.Exists(filename_rm) || !IsDeferredGlass(material.Name, material)) &&
                (File.Exists(filename_bd) || !IsSpeedTreeMaterial(material)) &&
                (!IsOpaqueSpeedTree(material) || File.Exists(filename_bd + ".opaque")) &&
                // bark with enableMask was baked opaque before (black where its alpha cuts it out): bake it again
                (IsOpaqueSpeedTree(material) || !File.Exists(filename_bd + ".opaque")) &&
                (!HasFoliageProfile(material, dictionary) || File.Exists(filename_bd + ".foliage")))
            {
                PreviewTrace($"[Cache] '{material.Name}' up to date");
                return;
            }

            PreviewTrace($"Baking material: {material.Name}");

            // Something changed (or no cache yet): drop old outputs so every branch bakes again.
            foreach (var f in new[] { filename_bd, filename_bn, filename_rm, emissivePng, filename_bd + ".foliage", filename_bd + ".opaque" })
            {
                try
                { if (File.Exists(f)) File.Delete(f); }
                catch { /* ignore */ }
            }

            // Emissive map bake — only when EmissiveEV > 0 (EV <= 0 means off, no glow).
            // Skip entirely so we don't create unused _emissive.png files.
            if (dictionary.ContainsKey("Emissive") || dictionary.ContainsKey("AdTexture"))
            {
                float ev = 0f;
                if (dictionary.TryGetValue("EmissiveEV", out var evObj))
                    ev = ReadFloat(evObj);

                // Bake only when emission is actually on
                if (ev > 0.01f)
                {
                    await TryBakeEmissiveMap(material.Name, emissivePng, dictionary);
                }
            }

            // Light zones: the Emissive map (often inherited from the base .mi) masks where the zones glow
            if (IsLightZoneMaterial(material) && FindMaterialValue(material, "Emissive") is CResourceReference<ITexture> zoneMask &&
                zoneMask.DepotPath != ResourcePath.Empty)
            {
                await TryBakeEmissiveMap(material.Name, emissivePng, new Dictionary<string, object> { ["Emissive"] = zoneMask });
            }

            // === MULTILAYER SETUP ===            
            if (dictionary.TryGetValue("MultilayerSetup", out var mlsetup))
            {
                // A material without a MultilayerMask (e.g. the gilded doll skins) shows layer 0 only.
                dictionary.TryGetValue("MultilayerMask", out var mlmask);

                var albedoExists = File.Exists(filename_bd);
                var roughMetallicExists = File.Exists(filename_rm);
                var normalExists = File.Exists(filename_bn);

                if (mlsetup is not CResourceReference<Multilayer_Setup> mlsRef)
                {
                    goto DiffuseMaps;
                }

                CResourceReference<Multilayer_Mask>? maskRef =
                    mlmask is CResourceReference<Multilayer_Mask> givenMask && givenMask.DepotPath != ResourcePath.Empty ? givenMask : null;

                // Project files must override the archive. Try the project first.
                var setupFile = GetReferencedFile(mlsRef.DepotPath, mlsRef.Flags);
                if (setupFile is not { RootChunk: Multilayer_Setup mls })
                {
                    goto DiffuseMaps;
                }

                // Invalidate cache if mlsetup content changed (color scale, opacity, etc.).
                // Compares a hash of the layer data against a sidecar saved at bake time,
                // so project overrides are picked up even when the archive copy is older.
                bool stale = false;
                if (!forceBake && albedoExists)
                {
                    var hash = ComputeMlsetupHash(mls);
                    var stampPath = filename_bd + ".hash";
                    var prev = File.Exists(stampPath) ? File.ReadAllText(stampPath) : "";
                    if (prev != hash)
                    {
                        stale = true;
                        foreach (var f in new[] { filename_bd, filename_bn, filename_rm })
                        {
                            try
                            { if (File.Exists(f)) File.Delete(f); }
                            catch { /* ignore */ }
                        }
                    }
                }

                if (!forceBake && !stale && albedoExists && normalExists && roughMetallicExists)
                {
                    goto DiffuseMaps;
                }

                var streams = new List<Stream>();
                if (maskRef is { } mlmRef)
                {
                    var maskFile = GetReferencedFile(mlmRef.DepotPath, mlmRef.Flags);
                    if (maskFile is not { RootChunk: Multilayer_Mask mlm })
                    {
                        goto DiffuseMaps;
                    }

                    ModTools.ConvertMultilayerMaskToDdsStreams(mlm, out var maskStreams);
                    if (maskStreams == null || maskStreams.Count == 0)
                    {
                        goto DiffuseMaps;
                    }

                    streams = maskStreams;
                }

                // ----------------------------------------------------------
                // Local sampling helpers (offset-then-tile, same as CP77 mlsetup)
                //   uv' = (uv + offset) * tile
                // MB V keeps the historical minus: (v - mbOffV) * mbTile
                // ----------------------------------------------------------
                const float Inv255 = 1f / 255f;

                static int WrapIndex(int i, int n)
                {
                    if (n <= 0)
                    {
                        return 0;
                    }

                    var r = i % n;
                    return r < 0 ? r + n : r;
                }

                static int NextPow2Clamped(int value, int max)
                {
                    var v = Math.Max(1, value);
                    var p = 1;
                    while (p < v)
                    {
                        p <<= 1;
                        if (p >= max)
                        {
                            return max;
                        }
                    }

                    return Math.Min(p, max);
                }

                static unsafe float SampleChannel(byte* ptr, int stride, int tw, int th, float uu, float vv, int channel)
                {
                    const float inv = 1f / 255f;
                    var px = (uu * tw) - 0.5f;
                    var py = (vv * th) - 0.5f;
                    var fx0 = MathF.Floor(px);
                    var fy0 = MathF.Floor(py);
                    var x0 = WrapIndex((int)fx0, tw);
                    var y0 = WrapIndex((int)fy0, th);
                    var x1 = WrapIndex(x0 + 1, tw);
                    var y1 = WrapIndex(y0 + 1, th);
                    var fu = px - fx0;
                    var fv = py - fy0;

                    // BGRA: 0=B, 1=G, 2=R
                    var c00 = ptr[(y0 * stride) + (x0 * 4) + channel] * inv;
                    var c10 = ptr[(y0 * stride) + (x1 * 4) + channel] * inv;
                    var c01 = ptr[(y1 * stride) + (x0 * 4) + channel] * inv;
                    var c11 = ptr[(y1 * stride) + (x1 * 4) + channel] * inv;
                    return ((c00 * (1f - fu)) + (c10 * fu)) * (1f - fv)
                         + ((c01 * (1f - fu)) + (c11 * fu)) * fv;
                }

                static unsafe float SampleChannelR(byte* ptr, int stride, int tw, int th, float uu, float vv)
                    => SampleChannel(ptr, stride, tw, th, uu, vv, 2);

                static unsafe float SampleChannelG(byte* ptr, int stride, int tw, int th, float uu, float vv)
                    => SampleChannel(ptr, stride, tw, th, uu, vv, 1);

                static unsafe float SampleChannelB(byte* ptr, int stride, int tw, int th, float uu, float vv)
                    => SampleChannel(ptr, stride, tw, th, uu, vv, 0);

                static unsafe void SampleBgra(
                    byte* ptr, int stride, int tw, int th, float uu, float vv,
                    out float r, out float g, out float b, out float a)
                {
                    const float inv = 1f / 255f;
                    var px = (uu * tw) - 0.5f;
                    var py = (vv * th) - 0.5f;
                    var fx0 = MathF.Floor(px);
                    var fy0 = MathF.Floor(py);
                    var x0 = WrapIndex((int)fx0, tw);
                    var y0 = WrapIndex((int)fy0, th);
                    var x1 = WrapIndex(x0 + 1, tw);
                    var y1 = WrapIndex(y0 + 1, th);
                    var fu = px - fx0;
                    var fv = py - fy0;

                    byte* p00 = ptr + (y0 * stride) + (x0 * 4);
                    byte* p10 = ptr + (y0 * stride) + (x1 * 4);
                    byte* p01 = ptr + (y1 * stride) + (x0 * 4);
                    byte* p11 = ptr + (y1 * stride) + (x1 * 4);

                    b = (((p00[0] * (1f - fu)) + (p10[0] * fu)) * (1f - fv) + ((p01[0] * (1f - fu)) + (p11[0] * fu)) * fv) * inv;
                    g = (((p00[1] * (1f - fu)) + (p10[1] * fu)) * (1f - fv) + ((p01[1] * (1f - fu)) + (p11[1] * fu)) * fv) * inv;
                    r = (((p00[2] * (1f - fu)) + (p10[2] * fu)) * (1f - fv) + ((p01[2] * (1f - fu)) + (p11[2] * fu)) * fv) * inv;
                    a = (((p00[3] * (1f - fu)) + (p10[3] * fu)) * (1f - fv) + ((p01[3] * (1f - fu)) + (p11[3] * fu)) * fv) * inv;
                }

                // Microblend mask source: the texture's alpha, as in the Blender addon
                // (mask_mixer uses Sample.Alpha). Source 2 below is only the "no texture" case.

                static unsafe float SampleMicroblendWeight(
                    byte* ptr, int stride, int tw, int th, float uu, float vv, int source)
                {
                    if (ptr == null || tw < 1 || th < 1)
                    {
                        return 1f;
                    }

                    if (source == 2)
                    {
                        // default.xbm: flat normal RGB, mask lives in A (~104/255)
                        return ptr[3] * (1f / 255f);
                    }

                    const float inv = 1f / 255f;
                    const float invRgb = 1f / (3f * 255f);
                    var px = (uu * tw) - 0.5f;
                    var py = (vv * th) - 0.5f;
                    var fx0 = MathF.Floor(px);
                    var fy0 = MathF.Floor(py);
                    var x0 = WrapIndex((int)fx0, tw);
                    var y0 = WrapIndex((int)fy0, th);
                    var x1 = WrapIndex(x0 + 1, tw);
                    var y1 = WrapIndex(y0 + 1, th);
                    var fu = px - fx0;
                    var fv = py - fy0;

                    byte* p00 = ptr + (y0 * stride) + (x0 * 4);
                    byte* p10 = ptr + (y0 * stride) + (x1 * 4);
                    byte* p01 = ptr + (y1 * stride) + (x0 * 4);
                    byte* p11 = ptr + (y1 * stride) + (x1 * 4);

                    float Weight(byte* p)
                    {
                        if (source == 1)
                        {
                            return (p[2] + p[1] + p[0]) * invRgb;
                        }

                        if (source == 3)
                        {
                            var dx = (p[2] * inv) - 0.5f;
                            var dy = (p[1] * inv) - 0.5f;
                            return Math.Clamp(1f - (MathF.Sqrt((dx * dx) + (dy * dy)) * 2f), 0f, 1f);
                        }

                        return p[3] * inv;
                    }

                    var c00 = Weight(p00);
                    var c10 = Weight(p10);
                    var c01 = Weight(p01);
                    var c11 = Weight(p11);
                    return ((c00 * (1f - fu)) + (c10 * fu)) * (1f - fv)
                         + ((c01 * (1f - fu)) + (c11 * fu)) * fv;
                }


                // Two regimes, same contrast:
                //   mid/low mask (Layer 003 gray + zebra01, c=0.1):
                //     amplify burn so the pattern thresholds into stripes
                //   high/white mask (Layer 004/005 bezel + damp_stains/spots, c=0.25):
                //     crossfade only — stains stay a tint, color stays mostly solid
                static float LinearToSrgb(float x)
                {
                    x = Math.Clamp(x, 0f, 1f);
                    return x <= 0.0031308f
                        ? 12.92f * x
                        : (1.055f * MathF.Pow(x, 1f / 2.4f)) - 0.055f;
                }

                static float SrgbToLinear(float x)
                {
                    x = Math.Clamp(x, 0f, 1f);
                    return x <= 0.04045f
                        ? x / 12.92f
                        : MathF.Pow((x + 0.055f) / 1.055f, 2.4f);
                }

                static void FractOffsetTile(float u, float v, float tile, float offU, float offV, bool flipV,
                    out float uu, out float vv)
                {
                    var tu = u * tile + offU;
                    var baseV = flipV ? (1f - v) : v;
                    var tv = baseV * tile + offV;
                    uu = tu - MathF.Floor(tu);
                    vv = tv - MathF.Floor(tv);
                }

                static float ApplyLevels(float input, float scale, float offset)
                {
                    // CP77 multilayer levels: sequential multiply-add (matches Blender addon)
                    // result = input * scale + offset
                    // Extreme values (e.g. foil metalLevelsIn = [-12.74, 5.496]) create high contrast
                    return input * scale + offset;
                }

                // === 1. Native mask layers (do NOT pre-scale to microblend size) ===
                var layerBitmaps = new List<Bitmap>();
                var nativeMaskW = 1;
                var nativeMaskH = 1;

                foreach (var stream in streams)
                {
                    var img = await ImageDecoder.RenderToBitmapImageDds(
                        stream, Enums.ETextureRawFormat.TRF_Grayscale);

                    if (img == null)
                    {
                        layerBitmaps.Add(new Bitmap(1, 1));
                        continue;
                    }

                    var bmp = BitmapSourceToBitmap(img);
                    layerBitmaps.Add(bmp);
                    nativeMaskW = Math.Max(nativeMaskW, bmp.Width);
                    nativeMaskH = Math.Max(nativeMaskH, bmp.Height);
                }

                if (maskRef == null)
                {
                    // One entry: the layer loop stops after the base layer, which never reads a mask.
                    layerBitmaps.Add(new Bitmap(1, 1));
                }

                if (layerBitmaps.Count == 0)
                {
                    goto DiffuseMaps;
                }

                // === 2. Canvas size: mask detail at low tile + enough pixels per repeat at high tile ===
                const int PxPerTile = 32;
                const int SoftMin = 256;
                var hardMax = Math.Clamp(bakeMax, 256, 4096);

                var maxMatTile = 1f;
                var maxMbTile = 1f;
                var maxSourceDetail = 0;

                foreach (var layer in mls.Layers)
                {
                    var mt = (float)layer.MatTile;
                    var mbt = (float)layer.MbTile;
                    if (mt > maxMatTile)
                    {
                        maxMatTile = mt;
                    }

                    if (mbt > maxMbTile)
                    {
                        maxMbTile = mbt;
                    }

                    if (layer.Microblend.DepotPath == ResourcePath.Empty)
                    {
                        continue;
                    }

                    try
                    {
                        var mbFile = GetProjectOrDepotFile(layer.Microblend.DepotPath);
                        if (mbFile?.RootChunk is ITexture mbTex)
                        {
                            var redImage = RedImage.FromRedClass(mbTex);
                            if (redImage != null)
                            {
                                var w = (int)redImage.Metadata.Width;
                                var h = (int)redImage.Metadata.Height;
                                if (w >= 64 && h >= 64)
                                {
                                    // At low mbTile the bake must keep source texels.
                                    // At high mbTile Nyquist is dominated by PxPerTile * tile, not source size.
                                    var keep = mbt <= 2f ? Math.Max(w, h) : (int)(Math.Max(w, h) * Math.Min(mbt, 1.5f) / Math.Max(mbt, 1f));
                                    maxSourceDetail = Math.Max(maxSourceDetail, keep);
                                }
                            }
                        }
                    }
                    catch
                    {
                        // ignore
                    }
                }

                var fromTile = (int)Math.Ceiling(PxPerTile * Math.Max(maxMatTile, maxMbTile));
                var fromMask = Math.Max(nativeMaskW, nativeMaskH);

                var fromMb = maxSourceDetail;
                foreach (var layer in mls.Layers)
                {
                    if (layer.Microblend.DepotPath == ResourcePath.Empty)
                    {
                        continue;
                    }

                    var mbt = Math.Max((float)layer.MbTile, 1f);
                    try
                    {
                        var mbFile = GetProjectOrDepotFile(layer.Microblend.DepotPath);
                        if (mbFile?.RootChunk is ITexture mbTex)
                        {
                            var redImage = RedImage.FromRedClass(mbTex);
                            if (redImage != null)
                            {
                                var src = Math.Max((int)redImage.Metadata.Width, (int)redImage.Metadata.Height);
                                if (src >= 64)
                                {
                                    fromMb = Math.Max(fromMb, (int)Math.Ceiling(src * mbt));
                                }
                            }
                        }
                    }
                    catch
                    {
                        // ignore
                    }
                }

                fromMb = Math.Min(fromMb, hardMax);

                var target = Math.Max(SoftMin, Math.Max(fromMask, Math.Max(fromTile, fromMb)));
                target = NextPow2Clamped(target, hardMax);
                if (_exportBake)
                {
                    target = hardMax; // export: exactly the requested 1K/2K/4K
                }

                var maxWidth = target;
                var maxHeight = target;


                // === 3. Working buffers ===
                var destBitmap = new Bitmap(maxWidth, maxHeight, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                var rmBitmap = new Bitmap(maxWidth, maxHeight, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                var normalBitmap = new Bitmap(maxWidth, maxHeight, System.Drawing.Imaging.PixelFormat.Format32bppArgb);

                using (var g = Graphics.FromImage(normalBitmap))
                using (var brush = new SolidBrush(Color.FromArgb(255, 128, 128, 255)))
                {
                    g.FillRectangle(brush, 0, 0, maxWidth, maxHeight);
                }

                using (var g = Graphics.FromImage(rmBitmap))
                using (var brush = new SolidBrush(Color.FromArgb(255, 0, 128, 0)))
                {
                    // B=metal 0, G=rough 0.5, R=0
                    g.FillRectangle(brush, 0, 0, maxWidth, maxHeight);
                }

                // Float accumulators, as in the addon's node graph:
                //  - roughness / metalness are mixed between layers unclamped (Blender Mix
                //    nodes don't clamp the result), clamped once when written;
                //  - normal XY = template normal + microblend, both mixed by the layer mask
                //    (the addon mixes them separately then adds; both use the same factor,
                //    so mixing the sum is identical). Z is rebuilt at the end.
                var pixelCount = maxWidth * maxHeight;
                var accRough = new float[pixelCount];
                var accMetal = new float[pixelCount];
                var accNormalX = new float[pixelCount];
                var accNormalY = new float[pixelCount];
                Array.Fill(accRough, 0.5f);

                var texCache = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);

                // tile: how many times the texture repeats across the bake.
                // One repeat covers only maxWidth / tile bake pixels; a texture larger than that,
                // sampled once per bake pixel, skips texels with a different phase in every
                // repeat → each tile looks different and the surface turns into a patchwork
                // of blocks. Like GPU mipmaps, the texture is box-halved until one repeat
                // matches the footprint, so every bake pixel sees the average of its texels.
                async Task<Bitmap?> GetTex(ResourcePath path, bool flipY = false, float tile = 1f)
                {
                    if (path == ResourcePath.Empty)
                        return null;

                    var key = (path.GetResolvedText() ?? path.ToString() ?? "") + (flipY ? "|flipY" : "");
                    if (!texCache.TryGetValue(key, out var hit))
                    {
                        var bmp = await LoadTextureAsBitmap(path);
                        if (bmp == null)
                            return null;
                        if (flipY)
                        {
                            try
                            { bmp.RotateFlip(RotateFlipType.RotateNoneFlipY); }
                            catch { bmp.Dispose(); throw; }
                        }
                        texCache[key] = hit = bmp;
                    }

                    var footprint = Math.Max(maxWidth, maxHeight) / Math.Max(tile, 0.0001f);
                    var levels = 0;
                    for (var size = Math.Max(hit.Width, hit.Height); size / 2 >= footprint && size / 2 >= 1; size /= 2)
                    {
                        levels++;
                    }

                    if (levels > 0)
                    {
                        var mipKey = key + "|mip" + levels;
                        if (!texCache.TryGetValue(mipKey, out var mip))
                        {
                            mip = hit;
                            for (var i = 0; i < levels; i++)
                            {
                                var next = HalveBox(mip);
                                if (!ReferenceEquals(mip, hit))
                                {
                                    mip.Dispose();
                                }

                                mip = next;
                            }

                            texCache[mipKey] = mip;
                        }

                        hit = mip;
                    }

                    return (Bitmap)hit.Clone();
                }

                // One mip step: 2×2 box average (odd edges clamp). Works for color,
                // packed roughness/metalness, normals (RG average) and the microblend alpha.
                static unsafe Bitmap HalveBox(Bitmap src)
                {
                    var sw = src.Width;
                    var sh = src.Height;
                    var dw = Math.Max(1, sw / 2);
                    var dh = Math.Max(1, sh / 2);
                    var dst = new Bitmap(dw, dh, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    var sd = src.LockBits(new Rectangle(0, 0, sw, sh), ImageLockMode.ReadOnly,
                        System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    var dd = dst.LockBits(new Rectangle(0, 0, dw, dh), ImageLockMode.WriteOnly,
                        System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    try
                    {
                        byte* sp = (byte*)sd.Scan0;
                        byte* dp = (byte*)dd.Scan0;
                        var ss = sd.Stride;
                        var ds = dd.Stride;
                        Parallel.For(0, dh, y =>
                        {
                            var y0 = Math.Min(y * 2, sh - 1);
                            var y1 = Math.Min(y0 + 1, sh - 1);
                            for (var x = 0; x < dw; x++)
                            {
                                var x0 = Math.Min(x * 2, sw - 1);
                                var x1 = Math.Min(x0 + 1, sw - 1);
                                byte* a = sp + (y0 * ss) + (x0 * 4);
                                byte* b = sp + (y0 * ss) + (x1 * 4);
                                byte* c = sp + (y1 * ss) + (x0 * 4);
                                byte* d = sp + (y1 * ss) + (x1 * 4);
                                byte* o = dp + (y * ds) + (x * 4);
                                for (var ch = 0; ch < 4; ch++)
                                {
                                    o[ch] = (byte)((a[ch] + b[ch] + c[ch] + d[ch] + 2) >> 2);
                                }
                            }
                        });
                    }
                    finally
                    {
                        src.UnlockBits(sd);
                        dst.UnlockBits(dd);
                    }

                    return dst;
                }

                var layerIndex = 0;

                try
                {
                    foreach (var layer in mls.Layers)
                    {
                        if (layerIndex >= layerBitmaps.Count)
                        {
                            break;
                        }

                        if (layer.Material.DepotPath == ResourcePath.Empty)
                        {
                            layerIndex++;
                            continue;
                        }

                        var templateFile = GetProjectOrDepotFile(layer.Material.DepotPath);
                        if (templateFile?.RootChunk is not Multilayer_LayerTemplate mllt)
                        {
                            layerIndex++;
                            continue;
                        }

                        var isBaseLayer = layerIndex == 0;
                        var opacity = (float)layer.Opacity;
                        if (!isBaseLayer && opacity < 0.0001f)
                        {
                            layerIndex++;
                            continue;
                        }

                        var sourceMask = layerBitmaps[layerIndex];
                        if (sourceMask.Width < 1 || sourceMask.Height < 1)
                        {
                            layerIndex++;
                            continue;
                        }

                        float tilingMul = 1f;
                        try
                        {
                            tilingMul = (float)mllt.TilingMultiplier;
                            if (tilingMul < 0.0001f)
                            {
                                tilingMul = 1f;
                            }
                        }
                        catch
                        {
                            tilingMul = 1f;
                        }

                        var effectiveMatTile = (float)layer.MatTile * tilingMul;
                        if (effectiveMatTile < 0.0001f)
                        {
                            effectiveMatTile = 1f;
                        }

                        var offU = (float)layer.OffsetU;
                        var offV = (float)layer.OffsetV;
                        var mbContrast = (float)layer.MicroblendContrast;
                        var mbNormalStr = (float)layer.MicroblendNormalStrength;
                        var mbTile = (float)layer.MbTile;
                        if (mbTile < 0.0001f)
                        {
                            mbTile = 1f;
                        }

                        var mbOffU = (float)layer.MicroblendOffsetU;
                        var mbOffV = (float)layer.MicroblendOffsetV;

                        Bitmap? microblendBmp = null;
                        var mbPath = MicroblendOrDefault(layer.Microblend.DepotPath, $"{SubmeshComponent.StripMeshPrefix(material.Name) ?? material.Name}, layer {mls.Layers.IndexOf(layer)}");
                        var useMbMask = mbPath != ResourcePath.Empty;
                        var useMbNormal = Math.Abs(mbNormalStr) > 0.001f;
                        if (useMbMask)
                        {
                            microblendBmp = await GetTex(mbPath, flipY: true, tile: mbTile);
                        }

                        Bitmap? colorTexBmp = null;
                        var useColorTexture = mllt.ColorTexture.DepotPath != ResourcePath.Empty && opacity > 0;
                        if (useColorTexture)
                        {
                            colorTexBmp = await GetTex(mllt.ColorTexture.DepotPath, flipY: true, tile: effectiveMatTile);
                            if (colorTexBmp == null)
                            {
                                useColorTexture = false;
                            }
                        }

                        float cr = 1f, cg = 1f, cb = 1f;
                        var colorOv = FindOverride(mllt.Overrides.ColorScale, layer.ColorScale, mllt.DefaultOverrides?.ColorScale, x => x.N);
                        var colorVec = colorOv?.V;
                        if (colorVec != null && colorVec.Count >= 3)
                        {
                            cr = colorVec[0];
                            cg = colorVec[1];
                            cb = colorVec[2];
                        }

                        var skipColor = opacity == 0
                                        || layer.Material.DepotPath == ResourcePath.Empty
                                        || (!useColorTexture && colorVec == null);

                        // Levels from template/overrides (multiply-add, identity by default)
                        TryGetLevels(mllt.Overrides.RoughLevelsIn, layer.RoughLevelsIn, mllt.DefaultOverrides?.RoughLevelsIn, x => x.N, x => x.V,
                                     out float roughInScale, out float roughInOffset);
                        TryGetLevels(mllt.Overrides.RoughLevelsOut, layer.RoughLevelsOut, mllt.DefaultOverrides?.RoughLevelsOut, x => x.N, x => x.V,
                                     out float roughOutScale, out float roughOutOffset);
                        TryGetLevels(mllt.Overrides.MetalLevelsIn, layer.MetalLevelsIn, mllt.DefaultOverrides?.MetalLevelsIn, x => x.N, x => x.V,
                                     out float metalInScale, out float metalInOffset);
                        TryGetLevels(mllt.Overrides.MetalLevelsOut, layer.MetalLevelsOut, mllt.DefaultOverrides?.MetalLevelsOut, x => x.N, x => x.V,
                                     out float metalOutScale, out float metalOutOffset);


                        Bitmap? roughTexBmp = null;
                        Bitmap? metalTexBmp = null;
                        Bitmap? normalTexBmp = null;

                        if (mllt.RoughnessTexture.DepotPath != ResourcePath.Empty)
                        {
                            roughTexBmp = await GetTex(mllt.RoughnessTexture.DepotPath, flipY: true, tile: effectiveMatTile);
                            if (roughTexBmp == null)
                            {
                            }
                        }

                        if (mllt.MetalnessTexture.DepotPath != ResourcePath.Empty)
                        {
                            metalTexBmp = await GetTex(mllt.MetalnessTexture.DepotPath, flipY: true, tile: effectiveMatTile);
                            if (metalTexBmp == null)
                            {
                            }
                        }

                        var nsOv = FindOverride(mllt.Overrides.NormalStrength, layer.NormalStrength, mllt.DefaultOverrides?.NormalStrength, x => x.N);
                        var normalStrengthVal = nsOv != null ? (float)nsOv.V : 1f;

                        if (mllt.NormalTexture.DepotPath != ResourcePath.Empty)
                        {
                            normalTexBmp = await GetTex(mllt.NormalTexture.DepotPath, flipY: true, tile: effectiveMatTile);
                        }

                        var destRect = new Rectangle(0, 0, maxWidth, maxHeight);
                        var destData = destBitmap.LockBits(destRect, ImageLockMode.ReadWrite,
                            System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                        var rmData = rmBitmap.LockBits(destRect, ImageLockMode.ReadWrite,
                            System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                        var nrmData = normalBitmap.LockBits(destRect, ImageLockMode.ReadWrite,
                            System.Drawing.Imaging.PixelFormat.Format32bppArgb);

                        var srcMaskData = sourceMask.LockBits(
                            new Rectangle(0, 0, sourceMask.Width, sourceMask.Height),
                            ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);

                        BitmapData? mbData = null;
                        BitmapData? colorData = null;
                        BitmapData? roughData = null;
                        BitmapData? metalData = null;
                        BitmapData? ntexData = null;

                        try
                        {
                            if (microblendBmp != null)
                            {
                                mbData = microblendBmp.LockBits(
                                    new Rectangle(0, 0, microblendBmp.Width, microblendBmp.Height),
                                    ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                            }

                            if (colorTexBmp != null)
                            {
                                colorData = colorTexBmp.LockBits(
                                    new Rectangle(0, 0, colorTexBmp.Width, colorTexBmp.Height),
                                    ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                            }

                            if (roughTexBmp != null)
                            {
                                roughData = roughTexBmp.LockBits(
                                    new Rectangle(0, 0, roughTexBmp.Width, roughTexBmp.Height),
                                    ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                            }

                            if (metalTexBmp != null)
                            {
                                metalData = metalTexBmp.LockBits(
                                    new Rectangle(0, 0, metalTexBmp.Width, metalTexBmp.Height),
                                    ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                            }

                            if (normalTexBmp != null)
                            {
                                ntexData = normalTexBmp.LockBits(
                                    new Rectangle(0, 0, normalTexBmp.Width, normalTexBmp.Height),
                                    ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                            }

                            unsafe
                            {
                                byte* destPtr = (byte*)destData.Scan0;
                                byte* rmPtr = (byte*)rmData.Scan0;
                                byte* nrmPtr = (byte*)nrmData.Scan0;
                                byte* maskPtr = (byte*)srcMaskData.Scan0;
                                var destStride = destData.Stride;
                                var rmStride = rmData.Stride;
                                var nrmStride = nrmData.Stride;
                                var maskStride = srcMaskData.Stride;
                                var smW = sourceMask.Width;
                                var smH = sourceMask.Height;

                                byte* mbPtr = mbData != null ? (byte*)mbData.Scan0 : null;
                                var mbStride = mbData?.Stride ?? 0;
                                var mbW = microblendBmp?.Width ?? 1;
                                var mbH = microblendBmp?.Height ?? 1;

                                byte* colPtr = colorData != null ? (byte*)colorData.Scan0 : null;
                                var colStride = colorData?.Stride ?? 0;
                                var colW = colorTexBmp?.Width ?? 1;
                                var colH = colorTexBmp?.Height ?? 1;

                                byte* roughPtr = roughData != null ? (byte*)roughData.Scan0 : null;
                                var roughStride = roughData?.Stride ?? 0;
                                var roughW = roughTexBmp?.Width ?? 1;
                                var roughH = roughTexBmp?.Height ?? 1;

                                byte* metalPtr = metalData != null ? (byte*)metalData.Scan0 : null;
                                var metalStride = metalData?.Stride ?? 0;
                                var metalW = metalTexBmp?.Width ?? 1;
                                var metalH = metalTexBmp?.Height ?? 1;

                                byte* ntexPtr = ntexData != null ? (byte*)ntexData.Scan0 : null;
                                var ntexStride = ntexData?.Stride ?? 0;
                                var ntexW = normalTexBmp?.Width ?? 1;
                                var ntexH = normalTexBmp?.Height ?? 1;

                                var mbMaskSource = 0; // alpha (Blender addon)
                                var applyMbMask = mbPtr != null && useMbMask;

                                // Hoist path comparison and flags outside the pixel loop (performance)
                                bool sameRmPath = false;
                                if (roughTexBmp != null && metalTexBmp != null)
                                {
                                    sameRmPath = ReferenceEquals(roughTexBmp, metalTexBmp);
                                }
                                if (!sameRmPath &&
                                    mllt.RoughnessTexture.DepotPath != ResourcePath.Empty &&
                                    mllt.MetalnessTexture.DepotPath == mllt.RoughnessTexture.DepotPath)
                                {
                                    sameRmPath = true;
                                }

                                var hasRoughPtr = roughPtr != null;
                                var hasMetalPtr = metalPtr != null;


                                Parallel.For(0, maxHeight, y =>
                                {
                                    for (var x = 0; x < maxWidth; x++)
                                    {
                                        var u = (x + 0.5f) / maxWidth;
                                        var v = (y + 0.5f) / maxHeight;

                                        // Mask: native resolution, bilinear. Opacity applied AFTER mb mix.
                                        var mu = u - MathF.Floor(u);
                                        var mv = v - MathF.Floor(v);
                                        // Layer 0 has no mask in the addon (Mask = 1) and is never blended
                                        // over anything: it always covers 100 %.
                                        var mask = isBaseLayer ? 1f : SampleChannelR(maskPtr, maskStride, smW, smH, mu, mv);

                                        {
                                            // Blender Mapping: UV * Scale + Location.
                                            // Image V is top-down; Blender UV V is bottom-up.
                                            FractOffsetTile(u, v, mbTile, mbOffU, mbOffV,
                                                flipV: true,
                                                out var mbu, out var mbv);
                                            var mbA = SampleMicroblendWeight(
                                                mbPtr, mbStride, mbW, mbH, mbu, mbv, mbMaskSource);
                                            mask = ApplyMicroblendContrast(mask, mbA, mbContrast);
                                        }

                                        // mask is now the remapped value (Map Range, clamped 0..1).
                                        // Layer factor = remap × opacity; the base layer always 1.
                                        var remap = mask;
                                        var maskVal = isBaseLayer ? 1f : Math.Clamp(remap * opacity, 0f, 1f);
                                        if (maskVal < 0.001f)
                                        {
                                            continue;
                                        }

                                        FractOffsetTile(u, v, effectiveMatTile, offU, offV, flipV: true,
                                            out var su, out var sv);

                                        // ---- albedo ----
                                        if (!skipColor)
                                        {
                                            float srcR;
                                            float srcG;
                                            float srcB;
                                            if (colPtr != null)
                                            {
                                                // Bilinear on the mip matching the tile footprint (see GetTex).
                                                SampleBgra(colPtr, colStride, colW, colH, su, sv,
                                                    out srcR, out srcG, out srcB, out _);

                                                // colorTexture is sRGB (Blender converts it to linear)
                                                srcR = SrgbToLinear(srcR);
                                                srcG = SrgbToLinear(srcG);
                                                srcB = SrgbToLinear(srcB);
                                            }
                                            else
                                            {
                                                srcR = srcG = srcB = 1f;
                                            }

                                            srcR *= cr;
                                            srcG *= cg;
                                            srcB *= cb;

                                            var dOff = (y * destStride) + (x * 4);
                                            var a = maskVal;
                                            var er = SrgbToLinear(destPtr[dOff + 2] * Inv255);
                                            var eg = SrgbToLinear(destPtr[dOff + 1] * Inv255);
                                            var eb = SrgbToLinear(destPtr[dOff + 0] * Inv255);
                                            var outR = LinearToSrgb((er * (1f - a)) + (srcR * a));
                                            var outG = LinearToSrgb((eg * (1f - a)) + (srcG * a));
                                            var outB = LinearToSrgb((eb * (1f - a)) + (srcB * a));
                                            destPtr[dOff + 0] = (byte)Math.Clamp((int)(outB * 255f), 0, 255);
                                            destPtr[dOff + 1] = (byte)Math.Clamp((int)(outG * 255f), 0, 255);
                                            destPtr[dOff + 2] = (byte)Math.Clamp((int)(outR * 255f), 0, 255);
                                            destPtr[dOff + 3] = 255;
                                        }

                                        // ---- roughness / metalness ----
                                        {
                                            // Sample roughness (default 0.5 when missing).
                                            // Placeholders (black/white/gray solid textures) are sampled as constants
                                            // and then remapped by levels — same as Blender.
                                            // Always bilinear for roughness (unified with normal, avoids square artifacts)
                                            var roughValue = 0.5f;
                                            if (hasRoughPtr)
                                            {
                                                roughValue = SampleChannelG(roughPtr, roughStride, roughW, roughH, su, sv);
                                            }

                                            // Levels In then Out (Multiply Add), unclamped like the addon
                                            var roughAfterIn = ApplyLevels(roughValue, roughInScale, roughInOffset);
                                            var roughness = ApplyLevels(roughAfterIn, roughOutScale, roughOutOffset);

                                            // Metalness
                                            // - same path as roughness (foil / packed _r.xbm) → share sample
                                            // - separate _m or placeholder → sample it (black=0, gray≈0.5, white=1)
                                            // - missing → 0
                                            var metalValue = 0f;
                                            if (sameRmPath)
                                            {
                                                metalValue = roughValue;
                                            }
                                            else if (hasMetalPtr)
                                            {
                                                // Always bilinear for metalness (unified with normal)
                                                metalValue = SampleChannelB(metalPtr, metalStride, metalW, metalH, su, sv);
                                            }
                                            // else metalValue stays 0

                                            // Always apply levels (even for solid placeholders and missing textures)
                                            var metalAfterIn = ApplyLevels(metalValue, metalInScale, metalInOffset);
                                            var metallic = ApplyLevels(metalAfterIn, metalOutScale, metalOutOffset);

                                            // Mix by layer factor, result unclamped (clamped once on write)
                                            var pi = (y * maxWidth) + x;
                                            accRough[pi] += (roughness - accRough[pi]) * maskVal;
                                            accMetal[pi] += (metallic - accMetal[pi]) * maskVal;
                                        }

                                        // ---- normal: template + microblend (addon: Layer Blend + Multilayer Surface) ----
                                        {
                                            // Template normal: (xy * 2 - 1) * NormalStrength
                                            float layerX = 0f, layerY = 0f;
                                            if (ntexPtr != null)
                                            {
                                                SampleBgra(ntexPtr, ntexStride, ntexW, ntexH, su, sv,
                                                    out var nR, out var nG, out _, out _);
                                                layerX = ((nR * 2f) - 1f) * normalStrengthVal;
                                                layerY = ((nG * 2f) - 1f) * normalStrengthVal;
                                            }

                                            // Microblend: (xy * 2 - 1) * MicroblendNormalStrength, only where the
                                            // remapped mask is below 1 (addon: "Microblend Below Full Mask").
                                            if (mbPtr != null && Math.Abs(mbNormalStr) > 1e-6f && remap < 1f)
                                            {
                                                FractOffsetTile(u, v, mbTile, mbOffU, mbOffV,
                                                    flipV: true,
                                                    out var mbu, out var mbv);
                                                SampleBgra(mbPtr, mbStride, mbW, mbH, mbu, mbv,
                                                    out var mR, out var mG, out _, out _);

                                                layerX += ((mR * 2f) - 1f) * mbNormalStr;
                                                layerY += ((mG * 2f) - 1f) * mbNormalStr;
                                            }

                                            var pn = (y * maxWidth) + x;
                                            accNormalX[pn] += (layerX - accNormalX[pn]) * maskVal;
                                            accNormalY[pn] += (layerY - accNormalY[pn]) * maskVal;
                                        }
                                    }
                                });
                            }
                        }
                        catch (Exception ex)
                        {
                            Parent?.GetLoggerService()?.Warning(
                                $"Failed to process layer {layerIndex} in material '{material?.Name}': {ex.Message}");
                        }
                        finally
                        {
                            destBitmap.UnlockBits(destData);
                            rmBitmap.UnlockBits(rmData);
                            normalBitmap.UnlockBits(nrmData);
                            sourceMask.UnlockBits(srcMaskData);

                            if (microblendBmp != null && mbData != null)
                            {
                                microblendBmp.UnlockBits(mbData);
                            }

                            if (colorTexBmp != null && colorData != null)
                            {
                                colorTexBmp.UnlockBits(colorData);
                            }

                            if (roughTexBmp != null && roughData != null)
                            {
                                roughTexBmp.UnlockBits(roughData);
                            }

                            if (metalTexBmp != null && metalData != null)
                            {
                                metalTexBmp.UnlockBits(metalData);
                            }

                            if (normalTexBmp != null && ntexData != null)
                            {
                                normalTexBmp.UnlockBits(ntexData);
                            }

                            microblendBmp?.Dispose();
                            colorTexBmp?.Dispose();
                            roughTexBmp?.Dispose();
                            metalTexBmp?.Dispose();
                            normalTexBmp?.Dispose();
                        }

                        layerIndex++;
                    }
                }
                finally
                {
                    foreach (var bmp in texCache.Values)
                    {
                        bmp.Dispose();
                    }

                    foreach (var bmp in layerBitmaps)
                    {
                        bmp.Dispose();
                    }
                }


                // GlobalNormal, as in the addon ("CP77 Multilayer Global Normal Decode"):
                //   UV' = UV * GlobalNormalUVScale + GlobalNormalUVBias (Blender UV, V up), repeat;
                //   x, y = rg * 2 - 1, z = sqrt(max(0, 1 - x² - y²));
                //   n = normalize(x * I, y * I, (z - 1) * I + 1), I = GlobalNormalIntensity;
                //   n.xy is added to the layer normal before Z is rebuilt.
                if (GlobalNormalOf(material, dictionary) is { } gNormRef)
                {
                    Bitmap? gBmp = null;
                    try
                    {
                        gBmp = await LoadTextureAsBitmap(gNormRef.DepotPath);
                        if (gBmp != null)
                        {
                            var gRect = new Rectangle(0, 0, gBmp.Width, gBmp.Height);
                            var gData = gBmp.LockBits(gRect, ImageLockMode.ReadOnly,
                                System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                            try
                            {
                                unsafe
                                {
                                    byte* gPtr = (byte*)gData.Scan0;
                                    var gStride = gData.Stride;
                                    var gw = gBmp.Width;
                                    var gh = gBmp.Height;

                                    var gIntensity = 1f;
                                    if (dictionary.TryGetValue("GlobalNormalIntensity", out var gInt) && gInt != null)
                                    {
                                        gIntensity = ReadFloat(gInt);
                                    }

                                    float gScaleU = 1f, gScaleV = 1f, gBiasU = 0f, gBiasV = 0f;
                                    if (dictionary.TryGetValue("GlobalNormalUVScale", out var gSc) && gSc is Vector4 gScV)
                                    {
                                        gScaleU = (float)gScV.X;
                                        gScaleV = (float)gScV.Y;
                                    }

                                    if (dictionary.TryGetValue("GlobalNormalUVBias", out var gBi) && gBi is Vector4 gBiV)
                                    {
                                        gBiasU = (float)gBiV.X;
                                        gBiasV = (float)gBiV.Y;
                                    }

                                    // Bilinear with repeat (Blender Image Texture default).
                                    // Nearest sampling made every texel of a lower-res GlobalNormal
                                    // a visible square in the bake.
                                    Parallel.For(0, maxHeight, y =>
                                    {
                                        // Image rows go down, Blender V goes up: transform in Blender space.
                                        var vBl = 1f - ((y + 0.5f) / maxHeight);
                                        var vImg = 1f - ((vBl * gScaleV) + gBiasV);
                                        vImg -= MathF.Floor(vImg);
                                        var py = (vImg * gh) - 0.5f;
                                        var fy = MathF.Floor(py);
                                        var ty = py - fy;
                                        var y0 = WrapIndex((int)fy, gh);
                                        var y1 = WrapIndex(y0 + 1, gh);
                                        byte* row0 = gPtr + (y0 * gStride);
                                        byte* row1 = gPtr + (y1 * gStride);

                                        for (var x = 0; x < maxWidth; x++)
                                        {
                                            var uImg = (((x + 0.5f) / maxWidth) * gScaleU) + gBiasU;
                                            uImg -= MathF.Floor(uImg);
                                            var px = (uImg * gw) - 0.5f;
                                            var fx = MathF.Floor(px);
                                            var tx = px - fx;
                                            var x0i = WrapIndex((int)fx, gw);
                                            var x0 = x0i * 4;
                                            var x1 = WrapIndex(x0i + 1, gw) * 4;

                                            var r = ((row0[x0 + 2] * (1f - tx)) + (row0[x1 + 2] * tx)) * (1f - ty)
                                                  + ((row1[x0 + 2] * (1f - tx)) + (row1[x1 + 2] * tx)) * ty;
                                            var g = ((row0[x0 + 1] * (1f - tx)) + (row0[x1 + 1] * tx)) * (1f - ty)
                                                  + ((row1[x0 + 1] * (1f - tx)) + (row1[x1 + 1] * tx)) * ty;

                                            var gx = (r * Inv255 * 2f) - 1f;
                                            var gy = (g * Inv255 * 2f) - 1f;
                                            var gz = MathF.Sqrt(MathF.Max(0f, 1f - (gx * gx) - (gy * gy)));

                                            // Intensity: scale XY, lerp Z towards flat, renormalize.
                                            var nx = gx * gIntensity;
                                            var ny = gy * gIntensity;
                                            var nz = ((gz - 1f) * gIntensity) + 1f;
                                            var len = MathF.Sqrt((nx * nx) + (ny * ny) + (nz * nz));
                                            if (len > 1e-6f)
                                            {
                                                nx /= len;
                                                ny /= len;
                                            }

                                            var pi = (y * maxWidth) + x;
                                            accNormalX[pi] += nx;
                                            accNormalY[pi] += ny;
                                        }
                                    });
                                }
                            }
                            finally
                            {
                                gBmp.UnlockBits(gData);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Parent?.GetLoggerService()?.Warning($"GlobalNormal blend failed: {ex.Message}");
                    }
                    finally
                    {
                        gBmp?.Dispose();
                    }
                }

                // Write roughness/metalness and normal from the accumulators.
                {
                    var accWriteRect = new Rectangle(0, 0, maxWidth, maxHeight);
                    var rmOut = rmBitmap.LockBits(accWriteRect, ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    var nOut = normalBitmap.LockBits(accWriteRect, ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                    try
                    {
                        unsafe
                        {
                            byte* rmP = (byte*)rmOut.Scan0;
                            byte* nP = (byte*)nOut.Scan0;
                            var rmS = rmOut.Stride;
                            var nS = nOut.Stride;
                            for (var y = 0; y < maxHeight; y++)
                            {
                                for (var x = 0; x < maxWidth; x++)
                                {
                                    var pi = (y * maxWidth) + x;

                                    var ro = (y * rmS) + (x * 4);
                                    rmP[ro + 0] = (byte)Math.Clamp((int)MathF.Round(Math.Clamp(accMetal[pi], 0f, 1f) * 255f), 0, 255); // B metal
                                    rmP[ro + 1] = (byte)Math.Clamp((int)MathF.Round(Math.Clamp(accRough[pi], 0f, 1f) * 255f), 0, 255); // G rough
                                    rmP[ro + 2] = 0;
                                    rmP[ro + 3] = 255;

                                    // Calculate Vectorized Normal Z: z = sqrt(max(0, 1 - x² - y²)),
                                    // Y flipped (DirectX → Blender/OpenGL), like the other bakes here.
                                    var nx = accNormalX[pi];
                                    var ny = accNormalY[pi];
                                    var nz = MathF.Sqrt(MathF.Max(0f, 1f - (nx * nx) - (ny * ny)));
                                    ny = -ny;

                                    var no = (y * nS) + (x * 4);
                                    nP[no + 2] = (byte)Math.Clamp((int)MathF.Round(((nx * 0.5f) + 0.5f) * 255f), 0, 255);
                                    nP[no + 1] = (byte)Math.Clamp((int)MathF.Round(((ny * 0.5f) + 0.5f) * 255f), 0, 255);
                                    nP[no + 0] = (byte)Math.Clamp((int)MathF.Round(((nz * 0.5f) + 0.5f) * 255f), 0, 255);
                                    nP[no + 3] = 255;
                                }
                            }
                        }
                    }
                    finally
                    {
                        rmBitmap.UnlockBits(rmOut);
                        normalBitmap.UnlockBits(nOut);
                    }
                }


                try
                {
                    SavePngAtomic(destBitmap, filename_bd);
                }
                catch (Exception e)
                {
                    Parent?.GetLoggerService()?.Error(e.Message);
                }
                finally
                {
                    destBitmap.Dispose();
                }

                try
                {
                    SavePngAtomic(rmBitmap, filename_rm);
                }
                catch (Exception e)
                {
                    Parent?.GetLoggerService()?.Error(e.Message);
                }
                finally
                {
                    rmBitmap.Dispose();
                }

                try
                {
                    SavePngAtomic(normalBitmap, filename_bn);
                }
                catch (Exception e)
                {
                    Parent?.GetLoggerService()?.Error(e.Message);
                }
                finally
                {
                    normalBitmap.Dispose();
                }

                // Stamp the mlsetup hash so the next load can detect edits
                try
                {
                    File.WriteAllText(filename_bd + ".hash", ComputeMlsetupHash(mls));
                }
                catch { /* ignore */ }

            }

    #endregion

            #region Skin Shader / Hair / Makeup

            var kind = ClassifyMaterialFor(material?.Name, material);

            // === SKIN SHADER ===
            bool isSkin = Has(kind, MaterialKind.Skin);

            if (!isSkin && material?.Instance is CMaterialInstance skinInst)
            {
                var current = skinInst;
                for (int d = 0; d < 4 && current != null; d++)
                {
                    var basePath = current.BaseMaterial.DepotPath.GetResolvedText() ?? "";
                    if (basePath.Contains("skin.mt", StringComparison.OrdinalIgnoreCase) ||
                        basePath.Contains("character_mat_instance", StringComparison.OrdinalIgnoreCase))
                    {
                        isSkin = true;
                        break;
                    }
                    if (current.BaseMaterial.DepotPath == ResourcePath.Empty)
                        break;
                    if (basePath.EndsWith("skin.mt", StringComparison.OrdinalIgnoreCase))
                        break;
                    try
                    {
                        var baseFile = GetProjectOrDepotFile(current.BaseMaterial.DepotPath);
                        current = baseFile?.RootChunk as CMaterialInstance;
                    }
                    catch { break; }
                }
            }

            // Plastic / chrome skins of some NPCs are multilayered (their .mi still lives with the skins):
            // the multilayer bake above is their look, the skin bake would replace it.
            if (isSkin && dictionary.ContainsKey("MultilayerSetup"))
            {
                isSkin = false;
            }

            if (isSkin && !Has(kind, MaterialKind.Makeup) && !Has(kind, MaterialKind.Eye))
            {


                if (!dictionary.ContainsKey("Albedo") && material?.Instance is CMaterialInstance startInst)
                {
                    CMaterialInstance? current = startInst;
                    int depth = 0;
                    while (current != null && depth < 8)
                    {
                        var baseRef = current.BaseMaterial;
                        if (baseRef.DepotPath == ResourcePath.Empty)
                            break;

                        var basePath = baseRef.DepotPath.GetResolvedText() ?? "";
                        if (basePath.Contains("metal_base.remt", StringComparison.OrdinalIgnoreCase) ||
                            basePath.Contains("skin.mt", StringComparison.OrdinalIgnoreCase))
                            break;

                        try
                        {
                            var baseFile = GetProjectOrDepotFile(baseRef.DepotPath);
                            if (baseFile?.RootChunk is not CMaterialInstance next)
                                break;

                            foreach (var pair in next.Values)
                            {
                                var k = pair.Key.ToString().NotNull();
                                if (!dictionary.ContainsKey(k))
                                    dictionary[k] = pair.Value;
                            }

                            if (dictionary.ContainsKey("Albedo"))
                                break;

                            current = next;
                        }
                        catch
                        {
                            break;
                        }
                        depth++;
                    }
                }

                // BaseColor is alias for Albedo in metal_base.remt
                if (!dictionary.ContainsKey("Albedo") && dictionary.ContainsKey("BaseColor"))
                    dictionary["Albedo"] = dictionary["BaseColor"];



                if (dictionary.ContainsKey("Albedo"))
                {
                    try
                    {
                        Bitmap? albedoBmp = null;

                        // Albedo
                        if (dictionary.TryGetValue("Albedo", out var albObj) &&
                            albObj is CResourceReference<ITexture> albRef &&
                            albRef.DepotPath != ResourcePath.Empty)
                        {
                            try
                            {
                                var xbm = GetProjectOrDepotFile(albRef.DepotPath);
                                if (xbm?.RootChunk is ITexture it)
                                {
                                    using var stream = new MemoryStream();
                                    ModTools.ConvertRedClassToDdsStream(it, stream, out _, out var format, true);
                                    stream.Position = 0;
                                    var bmpSource = await ImageDecoder.RenderToBitmapImageDds(stream, format);
                                    if (bmpSource != null)
                                    {
                                        if (bmpSource.CanFreeze && !bmpSource.IsFrozen)
                                            bmpSource.Freeze();
                                        albedoBmp = BitmapSourceToBitmap(bmpSource);
                                    }
                                }
                            }
                            catch (Exception ex)
                            {
                                Parent?.GetLoggerService()?.Warning($"[Skin] Albedo load warning: {ex.Message}");
                            }
                        }

                        if (albedoBmp == null)
                        {
                            Parent?.GetLoggerService()?.Warning($"[Skin] Failed to load albedo bitmap for {material?.Name}");
                            return;
                        }

                        // Tint and SecondaryAlbedo (tattoos), as skin.mt / the Blender add-on:
                        //   tf      = |TintScale| * TintColorMask.r
                        //   tinted  = lerp(albedo, albedo * TintColor, tf)
                        //   second  = lerp(Secondary, Secondary * tinted, tf * SecondaryAlbedoTintColorInfluence)
                        //   result  = lerp(tinted, second, Secondary.a * SecondaryAlbedoInfluence)
                        // so ink takes the skin tone under it instead of being laid over it.
                        {
                            float tr = 1f, tg = 1f, tb = 1f, tintScale = 0f;
                            if (dictionary.TryGetValue("TintColor", out var tintObj) && tintObj is CColor tintCol)
                            {
                                tr = tintCol.Red / 255f;
                                tg = tintCol.Green / 255f;
                                tb = tintCol.Blue / 255f;
                                tintScale = 0.3f;
                                if (dictionary.TryGetValue("TintScale", out var scaleObj))
                                    tintScale = Math.Clamp(Math.Abs(ReadFloat(scaleObj)), 0f, 1f);
                            }

                            float secInfluence = 0.4f, secTintInfluence = 0f;
                            if (dictionary.TryGetValue("SecondaryAlbedoInfluence", out var infObj))
                                secInfluence = Math.Clamp(ReadFloat(infObj), 0f, 1f);
                            if (dictionary.TryGetValue("SecondaryAlbedoTintColorInfluence", out var stiObj))
                                secTintInfluence = Math.Clamp(ReadFloat(stiObj), 0f, 1f);

                            Bitmap? tintMaskBmp = null;
                            Bitmap? secBmp = null;
                            try
                            {
                                if (tintScale > 0f &&
                                    dictionary.TryGetValue("TintColorMask", out var tmObj) &&
                                    tmObj is CResourceReference<ITexture> tmRef &&
                                    tmRef.DepotPath != ResourcePath.Empty)
                                {
                                    tintMaskBmp = await LoadTextureAsBitmap(tmRef.DepotPath);
                                }

                                if (secInfluence > 0f &&
                                    dictionary.TryGetValue("SecondaryAlbedo", out var secObj) &&
                                    secObj is CResourceReference<ITexture> secRef &&
                                    secRef.DepotPath != ResourcePath.Empty)
                                {
                                    secBmp = await LoadTextureAsBitmap(secRef.DepotPath);
                                }

                                if (tintScale > 0f || secBmp != null)
                                {
                                    int aw = albedoBmp.Width, ah = albedoBmp.Height;
                                    var data = albedoBmp.LockBits(new Rectangle(0, 0, aw, ah), ImageLockMode.ReadWrite, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                                    System.Drawing.Imaging.BitmapData? tmData = null, secData = null;
                                    try
                                    {
                                        if (tintMaskBmp != null)
                                            tmData = tintMaskBmp.LockBits(new Rectangle(0, 0, tintMaskBmp.Width, tintMaskBmp.Height), ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                                        if (secBmp != null)
                                            secData = secBmp.LockBits(new Rectangle(0, 0, secBmp.Width, secBmp.Height), ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                                        unsafe
                                        {
                                            byte* dst = (byte*)data.Scan0;
                                            byte* tm = tmData == null ? null : (byte*)tmData.Scan0;
                                            byte* sec = secData == null ? null : (byte*)secData.Scan0;
                                            int tmw = tintMaskBmp?.Width ?? 1, tmh = tintMaskBmp?.Height ?? 1;
                                            int sw = secBmp?.Width ?? 1, sh = secBmp?.Height ?? 1;
                                            for (int y = 0; y < ah; y++)
                                            {
                                                byte* drow = dst + y * data.Stride;
                                                for (int x = 0; x < aw; x++)
                                                {
                                                    byte* px = drow + x * 4;
                                                    float tf = tintScale;
                                                    if (tm != null)
                                                        tf *= tm[(y * tmh / ah) * tmData!.Stride + (x * tmw / aw) * 4 + 2] / 255f;

                                                    float b = px[0] / 255f, g = px[1] / 255f, r = px[2] / 255f;
                                                    b *= 1f - tf + tf * tb;
                                                    g *= 1f - tf + tf * tg;
                                                    r *= 1f - tf + tf * tr;

                                                    if (sec != null)
                                                    {
                                                        byte* spx = sec + (y * sh / ah) * secData!.Stride + (x * sw / aw) * 4;
                                                        float a = spx[3] / 255f * secInfluence;
                                                        if (a > 0f)
                                                        {
                                                            float st = tf * secTintInfluence;
                                                            float sb = spx[0] / 255f, sg = spx[1] / 255f, sr = spx[2] / 255f;
                                                            sb *= 1f - st + st * b;
                                                            sg *= 1f - st + st * g;
                                                            sr *= 1f - st + st * r;
                                                            b += (sb - b) * a;
                                                            g += (sg - g) * a;
                                                            r += (sr - r) * a;
                                                        }
                                                    }

                                                    px[0] = (byte)(Math.Clamp(b, 0f, 1f) * 255f);
                                                    px[1] = (byte)(Math.Clamp(g, 0f, 1f) * 255f);
                                                    px[2] = (byte)(Math.Clamp(r, 0f, 1f) * 255f);
                                                }
                                            }
                                        }
                                    }
                                    finally
                                    {
                                        albedoBmp.UnlockBits(data);
                                        if (tmData != null)
                                            tintMaskBmp!.UnlockBits(tmData);
                                        if (secData != null)
                                            secBmp!.UnlockBits(secData);
                                    }
                                }
                            }
                            catch (Exception ex)
                            {
                                Parent?.GetLoggerService()?.Warning($"[Skin] tint / SecondaryAlbedo warning: {ex.Message}");
                            }
                            finally
                            {
                                tintMaskBmp?.Dispose();
                                secBmp?.Dispose();
                            }
                        }

                        // Save albedo
                        SavePngAtomic(albedoBmp, filename_bd);

                        // Glowing tattoos: the final skin color (tattoo included) glows where
                        // EmissiveMask.r is set, with strength 2^EmissiveEV - 1 (Blender add-on).
                        if (dictionary.TryGetValue("EmissiveEV", out var skinEvObj) && ReadFloat(skinEvObj) > 0.01f &&
                            dictionary.TryGetValue("EmissiveMask", out var emMaskObj) &&
                            emMaskObj is CResourceReference<ITexture> emMaskRef &&
                            emMaskRef.DepotPath != ResourcePath.Empty)
                        {
                            try
                            {
                                using var emMask = await LoadTextureAsBitmap(emMaskRef.DepotPath);
                                if (emMask != null)
                                {
                                    int ew = albedoBmp.Width, eh = albedoBmp.Height;
                                    using var emBmp = new Bitmap(ew, eh, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                                    var eRect = new Rectangle(0, 0, ew, eh);
                                    var aData = albedoBmp.LockBits(eRect, ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                                    var eData = emBmp.LockBits(eRect, ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                                    var mData = emMask.LockBits(new Rectangle(0, 0, emMask.Width, emMask.Height), ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                                    try
                                    {
                                        unsafe
                                        {
                                            byte* ap = (byte*)aData.Scan0;
                                            byte* ep = (byte*)eData.Scan0;
                                            byte* mp = (byte*)mData.Scan0;
                                            int mw = emMask.Width, mh = emMask.Height;
                                            for (int y = 0; y < eh; y++)
                                            {
                                                byte* arow = ap + y * aData.Stride;
                                                byte* erow = ep + y * eData.Stride;
                                                byte* mrow = mp + (y * mh / eh) * mData.Stride;
                                                for (int x = 0; x < ew; x++)
                                                {
                                                    float m = mrow[(x * mw / ew) * 4 + 2] / 255f;
                                                    erow[x * 4 + 0] = (byte)(arow[x * 4 + 0] * m);
                                                    erow[x * 4 + 1] = (byte)(arow[x * 4 + 1] * m);
                                                    erow[x * 4 + 2] = (byte)(arow[x * 4 + 2] * m);
                                                    erow[x * 4 + 3] = 255;
                                                }
                                            }
                                        }
                                    }
                                    finally
                                    {
                                        albedoBmp.UnlockBits(aData);
                                        emBmp.UnlockBits(eData);
                                        emMask.UnlockBits(mData);
                                    }
                                    SavePngAtomic(emBmp, emissivePng);
                                }
                            }
                            catch (Exception ex)
                            {
                                Parent?.GetLoggerService()?.Warning($"[Skin] EmissiveMask warning: {ex.Message}");
                            }
                        }


                        // No Roughness
                        if (!dictionary.ContainsKey("Roughness") && material?.Instance is CMaterialInstance startInst2)
                        {
                            CMaterialInstance? current = startInst2;
                            int depth = 0;
                            while (current != null && depth < 8)
                            {
                                var baseRef = current.BaseMaterial;
                                if (baseRef.DepotPath == ResourcePath.Empty)
                                    break;
                                try
                                {
                                    var baseFile = GetProjectOrDepotFile(baseRef.DepotPath);
                                    if (baseFile?.RootChunk is not CMaterialInstance next)
                                        break;
                                    foreach (var pair in next.Values)
                                    {
                                        var k = pair.Key.ToString().NotNull();
                                        if (!dictionary.ContainsKey(k))
                                            dictionary[k] = pair.Value;
                                    }
                                    if (dictionary.ContainsKey("Roughness"))
                                        break;
                                    current = next;
                                }
                                catch { break; }
                                depth++;
                            }
                        }

                        // RoughnessMetalness
                        Bitmap? rmSource = null;
                        if (dictionary.TryGetValue("Roughness", out var roughObj) &&
                            roughObj is CResourceReference<ITexture> roughRef &&
                            roughRef.DepotPath != ResourcePath.Empty)
                        {
                            var pathText = roughRef.DepotPath.GetResolvedText() ?? "";
                            if (!pathText.Contains("placeholder"))
                            {
                                try
                                {
                                    var xbm = GetProjectOrDepotFile(roughRef.DepotPath);
                                    if (xbm?.RootChunk is ITexture it)
                                    {
                                        using var stream = new MemoryStream();
                                        ModTools.ConvertRedClassToDdsStream(it, stream, out _, out var format, true);
                                        stream.Position = 0;
                                        var bmpSource = await ImageDecoder.RenderToBitmapImageDds(stream, format);
                                        if (bmpSource != null)
                                        {
                                            if (bmpSource.CanFreeze && !bmpSource.IsFrozen)
                                                bmpSource.Freeze();
                                            rmSource = BitmapSourceToBitmap(bmpSource);
                                        }
                                    }
                                }
                                catch (Exception ex)
                                {
                                    Parent?.GetLoggerService()?.Warning($"[Skin] RM load warning: {ex.Message}");
                                }
                            }
                        }

                        using var rmBmp = new Bitmap(albedoBmp.Width, albedoBmp.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                        var rmRect = new Rectangle(0, 0, rmBmp.Width, rmBmp.Height);
                        var rmData = rmBmp.LockBits(rmRect, ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                        try
                        {
                            unsafe
                            {
                                byte* ptr = (byte*)rmData.Scan0;
                                int stride = rmData.Stride;

                                if (rmSource != null)
                                {
                                    var srcRect = new Rectangle(0, 0, rmSource.Width, rmSource.Height);
                                    var srcData = rmSource.LockBits(srcRect, ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                                    try
                                    {
                                        byte* src = (byte*)srcData.Scan0;
                                        int srcStride = srcData.Stride;
                                        float scaleX = (float)rmSource.Width / rmBmp.Width;
                                        float scaleY = (float)rmSource.Height / rmBmp.Height;

                                        for (int y = 0; y < rmBmp.Height; y++)
                                        {
                                            for (int x = 0; x < rmBmp.Width; x++)
                                            {
                                                int sx = Math.Min((int)(x * scaleX), rmSource.Width - 1);
                                                int sy = Math.Min((int)(y * scaleY), rmSource.Height - 1);
                                                int srcOff = sy * srcStride + sx * 4;
                                                int off = y * stride + x * 4;

                                                byte roughness = src[srcOff + 2];
                                                byte metalness = src[srcOff + 1];

                                                ptr[off + 0] = 0;
                                                ptr[off + 1] = roughness;
                                                ptr[off + 2] = metalness;
                                                ptr[off + 3] = 255;
                                            }
                                        }
                                    }
                                    finally { rmSource.UnlockBits(srcData); }
                                    rmSource.Dispose();
                                }
                                else
                                {
                                    for (int y = 0; y < rmBmp.Height; y++)
                                        for (int x = 0; x < rmBmp.Width; x++)
                                        {
                                            int off = y * stride + x * 4;
                                            ptr[off + 0] = 0;
                                            ptr[off + 1] = 170;
                                            ptr[off + 2] = 0;
                                            ptr[off + 3] = 255;
                                        }
                                }
                            }
                        }
                        finally { rmBmp.UnlockBits(rmData); }

                        //RoughnessScale
                        float roughnessScale = 1f;
                        if (dictionary.TryGetValue("RoughnessScale", out var roughScaleObj))
                        {
                            if (roughScaleObj is CFloat cf)
                                roughnessScale = Math.Clamp((float)cf, 0f, 2f);
                            else if (roughScaleObj is float f)
                                roughnessScale = Math.Clamp(f, 0f, 2f);
                        }

                        if (roughnessScale != 1f)
                        {
                            var rmRect2 = new Rectangle(0, 0, rmBmp.Width, rmBmp.Height);
                            var rmData2 = rmBmp.LockBits(rmRect2, ImageLockMode.ReadWrite, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                            try
                            {
                                unsafe
                                {
                                    byte* ptr = (byte*)rmData2.Scan0;
                                    int stride = rmData2.Stride;
                                    for (int y = 0; y < rmBmp.Height; y++)
                                        for (int x = 0; x < rmBmp.Width; x++)
                                        {
                                            int off = y * stride + x * 4;
                                            ptr[off + 1] = (byte)Math.Clamp(ptr[off + 1] * roughnessScale, 0, 255);
                                        }
                                }
                            }
                            finally { rmBmp.UnlockBits(rmData2); }
                        }
                        SavePngAtomic(rmBmp, filename_rm);

                        albedoBmp.Dispose();

                        // Normal
                        if (dictionary.TryGetValue("Normal", out var normalObj) &&
                            normalObj is CResourceReference<ITexture> normalRef &&
                            normalRef.DepotPath != ResourcePath.Empty)
                        {
                            try
                            {
                                var xbm = GetProjectOrDepotFile(normalRef.DepotPath);
                                if (xbm?.RootChunk is ITexture it)
                                {
                                    using var stream = new MemoryStream();
                                    ModTools.ConvertRedClassToDdsStream(it, stream, out _, out var format, true);
                                    stream.Position = 0;
                                    var bmpSource = await ImageDecoder.RenderToBitmapImageDds(stream, format);
                                    if (bmpSource != null)
                                    {
                                        if (bmpSource.CanFreeze && !bmpSource.IsFrozen)
                                            bmpSource.Freeze();
                                        using var bmp = BitmapSourceToBitmap(bmpSource);

                                        // Normal with DetailNormal and MicroDetail, as skin.mt (SkinNormals)
                                        await BakeSkinNormal(material, dictionary, bmp, filename_bn);
                                    }
                                }
                            }
                            catch (Exception ex)
                            {
                                Parent?.GetLoggerService()?.Warning($"[Skin] Normal load warning: {ex.Message}");
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Parent?.GetLoggerService()?.Warning($"Skin material failed for '{material?.Name}': {ex.Message}");
                    }
                }
            }
            // === END SKIN SHADER ===

            // === FRECKLES / MAKEUP / BROWS ===

            if (Has(kind, MaterialKind.Makeup) || Has(kind, MaterialKind.Eyebrow))
            {

                try
                {
                    Bitmap? albedoBmp = null;

                    if (dictionary.TryGetValue("DiffuseTexture", out var diffObj) &&
                        diffObj is CResourceReference<ITexture> diffRef &&
                        diffRef.DepotPath != ResourcePath.Empty)
                    {
                        var xbm = GetProjectOrDepotFile(diffRef.DepotPath);
                        if (xbm?.RootChunk is ITexture it)
                        {
                            using var stream = new MemoryStream();
                            ModTools.ConvertRedClassToDdsStream(it, stream, out _, out var format, true);
                            stream.Position = 0;

                            var bmpSource = await ImageDecoder.RenderToBitmapImageDds(stream, format);
                            if (bmpSource != null)
                            {
                                if (bmpSource.CanFreeze && !bmpSource.IsFrozen)
                                    bmpSource.Freeze();
                                albedoBmp = BitmapSourceToBitmap(bmpSource);
                            }
                        }
                    }

                    if (albedoBmp != null)
                    {
                        float tintR = 1f, tintG = 1f, tintB = 1f;
                        if (dictionary.TryGetValue("DiffuseColor", out var colObj) && colObj is CColor ccol)
                        {
                            tintR = ccol.Red / 255f;
                            tintG = ccol.Green / 255f;
                            tintB = ccol.Blue / 255f;
                        }

                        float diffuseAlpha = 0.6f;
                        if (dictionary.TryGetValue("DiffuseAlpha", out var alphaObj))
                        {
                            if (alphaObj is CFloat cf)
                                diffuseAlpha = (float)cf;
                            else if (alphaObj is float f)
                                diffuseAlpha = f;
                        }
                        diffuseAlpha = Math.Clamp(diffuseAlpha, 0f, 1f);

                        // mesh_decal_double_diffuse / _morph: a second color (SecondaryDiffuseColor)
                        // under the first, where SecondaryDiffuseAlpha * SecondaryDiffuseAlphaIntensity
                        // covers it (lip stripes and the like). As in the Blender add-on:
                        //   color = base*a + SecondaryColor * s * (1 - a),  alpha = a + (1 - a) * s
                        Bitmap? secAlphaBmp = null;
                        float secR = 0f, secG = 0f, secB = 0f, secIntensity = 0f;
                        int secChannel = ChannelA;
                        if (dictionary.TryGetValue("SecondaryDiffuseAlpha", out var sdaObj) &&
                            sdaObj is CResourceReference<ITexture> sdaRef &&
                            sdaRef.DepotPath != ResourcePath.Empty)
                        {
                            var sdaPath = sdaRef.DepotPath.GetResolvedText() ?? "";
                            secIntensity = 1f;
                            if (dictionary.TryGetValue("SecondaryDiffuseAlphaIntensity", out var sdiObj))
                                secIntensity = Math.Max(0f, ReadFloat(sdiObj));
                            if (dictionary.TryGetValue("SecondaryDiffuseColor", out var sdcObj) && sdcObj is CColor sdc)
                            {
                                secR = sdc.Red / 255f;
                                secG = sdc.Green / 255f;
                                secB = sdc.Blue / 255f;
                            }

                            // The template default (editor gray) means "no secondary color".
                            var isDefault = sdaPath.EndsWith("editor\\grey.xbm", StringComparison.OrdinalIgnoreCase);
                            if (!isDefault && secIntensity > 0f)
                            {
                                secAlphaBmp = await LoadTextureAsBitmap(sdaRef.DepotPath);
                                if (secAlphaBmp != null)
                                    secChannel = PickCoverageChannel(secAlphaBmp, ChannelA);
                            }
                        }

                        // AlphaMaskContrast (-1..1): alpha' = (alpha - 0.5) * tan((c + 1) * pi/4) + 0.5,
                        // on both masks (Blender add-on); 0 leaves the alpha as it is.
                        var alphaContrast = dictionary.TryGetValue("AlphaMaskContrast", out var amcObj)
                            ? Math.Clamp(ReadFloat(amcObj), -1f, 0.99f)
                            : 0f;
                        var contrastSlope = MathF.Tan((alphaContrast + 1f) * MathF.PI / 4f);
                        float Contrast(float a) =>
                            alphaContrast == 0f ? a : Math.Clamp((a - 0.5f) * contrastSlope + 0.5f, 0f, 1f);

                        var rect = new Rectangle(0, 0, albedoBmp.Width, albedoBmp.Height);
                        var data = albedoBmp.LockBits(rect, ImageLockMode.ReadWrite, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                        System.Drawing.Imaging.BitmapData? secData = null;
                        try
                        {
                            if (secAlphaBmp != null)
                                secData = secAlphaBmp.LockBits(new Rectangle(0, 0, secAlphaBmp.Width, secAlphaBmp.Height), ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                            unsafe
                            {
                                byte* ptr = (byte*)data.Scan0;
                                int stride = data.Stride;
                                byte* sp = secData == null ? null : (byte*)secData.Scan0;
                                int sw = secAlphaBmp?.Width ?? 1, sh = secAlphaBmp?.Height ?? 1;
                                int aw = albedoBmp.Width, ah = albedoBmp.Height;
                                for (int y = 0; y < albedoBmp.Height; y++)
                                {
                                    for (int x = 0; x < albedoBmp.Width; x++)
                                    {
                                        int off = y * stride + x * 4;
                                        float primA = Contrast(ptr[off + 3] / 255f);
                                        float cb = Math.Min(1f, ptr[off + 0] / 255f * tintB);
                                        float cg = Math.Min(1f, ptr[off + 1] / 255f * tintG);
                                        float cr = Math.Min(1f, ptr[off + 2] / 255f * tintR);

                                        if (sp != null)
                                        {
                                            float sCov = Math.Clamp(Contrast(sp[(y * sh / ah) * secData!.Stride + (x * sw / aw) * 4 + secChannel] / 255f) * secIntensity, 0f, 1f);
                                            float under = sCov * (1f - primA);
                                            float mergedA = primA + under;
                                            if (mergedA > 0.0001f)
                                            {
                                                // Straight (non-premultiplied) color of the merged layers.
                                                cb = (cb * primA + secB * under) / mergedA;
                                                cg = (cg * primA + secG * under) / mergedA;
                                                cr = (cr * primA + secR * under) / mergedA;
                                            }
                                            primA = mergedA;
                                        }

                                        ptr[off + 0] = (byte)(cb * 255f);
                                        ptr[off + 1] = (byte)(cg * 255f);
                                        ptr[off + 2] = (byte)(cr * 255f);
                                        ptr[off + 3] = (byte)(Math.Clamp(primA * diffuseAlpha, 0f, 1f) * 255f);
                                    }
                                }
                            }
                        }
                        finally
                        {
                            albedoBmp.UnlockBits(data);
                            if (secData != null)
                                secAlphaBmp!.UnlockBits(secData);
                            secAlphaBmp?.Dispose();
                        }

                        SavePngAtomic(albedoBmp, filename_bd);

                        // Makeup with its own roughness / metalness (RoughnessMetalnessAlpha > 0):
                        // bake RoughnessTexture.r / MetalnessTexture.r (x scale + bias) to _rm.
                        if (dictionary.TryGetValue("RoughnessMetalnessAlpha", out var rmaObj) && ReadFloat(rmaObj) > 0.001f)
                        {
                            await BakeMakeupRoughMetal(dictionary, albedoBmp.Width, albedoBmp.Height, filename_rm);
                        }

                        albedoBmp.Dispose();
                    }
                }
                catch (Exception ex)
                {
                    Parent?.GetLoggerService()?.Warning($"Freckles material failed for '{material?.Name}': {ex.Message}");
                }
            }
            // === END FRECKLES / MAKEUP / BROWS ===

            // === EYES / EYELASHES / EYESHADOW ===
            if (Has(kind, MaterialKind.Eye) && material?.Name != null)
            {

                if (material.Instance == null && _data is CMesh meshData)
                {
                    var rawName = material.Name;
                    var lastSep = rawName.LastIndexOf("__", StringComparison.Ordinal);
                    if (lastSep >= 0)
                        rawName = rawName.Substring(lastSep + 2);

                    var matIndex = -1;
                    for (int i = 0; i < meshData.MaterialEntries.Count; i++)
                    {
                        var entryName = meshData.MaterialEntries[i].Name.ToString() ?? "";
                        if (entryName.Contains(rawName, StringComparison.OrdinalIgnoreCase) ||
                            rawName.Contains(entryName, StringComparison.OrdinalIgnoreCase))
                        {
                            matIndex = i;
                            break;
                        }
                    }

                    if (GetLocalMaterialInstance(meshData, matIndex) is { } localMi)
                    {
                        material.Instance = localMi;
                    }
                }

                if (material.Instance is CMaterialInstance eyeChain)
                {
                    var current = eyeChain;
                    for (int d = 0; d < 4 && current != null; d++)
                    {
                        foreach (var kvp in current.Values)
                        {
                            var key = kvp.Key.GetResolvedText();
                            if (!string.IsNullOrEmpty(key) && !dictionary.ContainsKey(key))
                                dictionary[key] = kvp.Value;
                        }
                        if (current.BaseMaterial.DepotPath == ResourcePath.Empty)
                            break;
                        try
                        {
                            var bf = GetProjectOrDepotFile(current.BaseMaterial.DepotPath);
                            current = bf?.RootChunk as CMaterialInstance;
                        }
                        catch { break; }
                    }
                }

                var eyePart = GetEyePart(material, material.Name);

                // Path takes priority over name (pasted_eyeMat2 can be lashes).
                bool isRealLashes = eyePart == EyePart.Lashes;
                bool isEyeShadow = eyePart is EyePart.Shadow or EyePart.Wet;
                bool isEyeball = eyePart == EyePart.Eyeball;

                if (isRealLashes || isEyeShadow || isEyeball)
                {
                    try
                    {
                        Bitmap? albedoBmp = null;

                        if (isRealLashes)
                        {
                            if (dictionary.TryGetValue("Strand_Alpha", out var texObj) &&
                                texObj is CResourceReference<ITexture> texRef &&
                                texRef.DepotPath != ResourcePath.Empty)
                            {
                                var xbm = GetProjectOrDepotFile(texRef.DepotPath);
                                if (xbm?.RootChunk is ITexture it)
                                {
                                    using var stream = new MemoryStream();
                                    ModTools.ConvertRedClassToDdsStream(it, stream, out _, out var format, true);
                                    stream.Position = 0;
                                    var bmpSource = await ImageDecoder.RenderToBitmapImageDds(stream, format);
                                    if (bmpSource != null)
                                    {
                                        if (bmpSource.CanFreeze && !bmpSource.IsFrozen)
                                            bmpSource.Freeze();
                                        albedoBmp = BitmapSourceToBitmap(bmpSource);
                                    }
                                }
                            }
                            if (albedoBmp != null)
                            {
                                var rect = new Rectangle(0, 0, albedoBmp.Width, albedoBmp.Height);
                                var data = albedoBmp.LockBits(rect, ImageLockMode.ReadWrite, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                                try
                                {
                                    unsafe
                                    {
                                        byte* ptr = (byte*)data.Scan0;
                                        int stride = data.Stride;
                                        for (int y = 0; y < albedoBmp.Height; y++)
                                            for (int x = 0; x < albedoBmp.Width; x++)
                                            {
                                                int off = y * stride + x * 4;
                                                byte lum = (byte)((ptr[off] + ptr[off + 1] + ptr[off + 2]) / 3);
                                                float alpha = lum / 255f;
                                                ptr[off + 0] = (byte)(18 * alpha);
                                                ptr[off + 1] = (byte)(14 * alpha);
                                                ptr[off + 2] = (byte)(10 * alpha);
                                                ptr[off + 3] = lum;
                                            }
                                    }
                                }
                                finally { albedoBmp.UnlockBits(data); }
                            }
                        }
                        else
                        {
                            string[] textureKeys = { "Albedo", "DiffuseTexture", "Mask" };
                            foreach (var key in textureKeys)
                            {
                                if (dictionary.TryGetValue(key, out var texObj) &&
                                    texObj is CResourceReference<ITexture> texRef &&
                                    texRef.DepotPath != ResourcePath.Empty)
                                {
                                    var xbm = GetProjectOrDepotFile(texRef.DepotPath);
                                    if (xbm?.RootChunk is ITexture it)
                                    {
                                        using var stream = new MemoryStream();
                                        ModTools.ConvertRedClassToDdsStream(it, stream, out _, out var format, true);
                                        stream.Position = 0;
                                        var bmpSource = await ImageDecoder.RenderToBitmapImageDds(stream, format);
                                        if (bmpSource != null)
                                        {
                                            if (bmpSource.CanFreeze && !bmpSource.IsFrozen)
                                                bmpSource.Freeze();
                                            albedoBmp = BitmapSourceToBitmap(bmpSource);
                                            break;
                                        }
                                    }
                                }
                            }

                            if (albedoBmp != null && isEyeball &&
                                dictionary.TryGetValue("IrisColorGradient", out var irisGradObj) &&
                                irisGradObj is IRedRef irisGradRef &&
                                irisGradRef.DepotPath != ResourcePath.Empty)
                            {
                                try
                                {
                                    var gradFile = GetProjectOrDepotFile(irisGradRef.DepotPath);
                                    if (gradFile?.RootChunk is CGradient gradient)
                                    {
                                        var entries = new List<GradientEntry>();
                                        foreach (var e in gradient.GradientEntries)
                                            entries.Add(new GradientEntry(e.Value, e.Color.Red, e.Color.Green, e.Color.Blue));
                                        entries.Sort((a, b) => a.Value.CompareTo(b.Value));

                                        Bitmap? irisMask = null;
                                        if (dictionary.TryGetValue("IrisMask", out var maskObj) &&
                                            maskObj is CResourceReference<ITexture> maskRef &&
                                            maskRef.DepotPath != ResourcePath.Empty)
                                        {
                                            var xbm = GetProjectOrDepotFile(maskRef.DepotPath);
                                            if (xbm?.RootChunk is ITexture it)
                                            {
                                                using var stream = new MemoryStream();
                                                ModTools.ConvertRedClassToDdsStream(it, stream, out _, out var format, true);
                                                stream.Position = 0;
                                                var bmpSource = await ImageDecoder.RenderToBitmapImageDds(stream, format);
                                                if (bmpSource != null)
                                                {
                                                    if (bmpSource.CanFreeze && !bmpSource.IsFrozen)
                                                        bmpSource.Freeze();
                                                    irisMask = BitmapSourceToBitmap(bmpSource);
                                                }
                                            }
                                        }

                                        if (irisMask != null && entries.Count > 0)
                                        {
                                            ApplyIrisGradient(albedoBmp, irisMask, entries);
                                            irisMask.Dispose();
                                        }
                                    }
                                }
                                catch (Exception ex)
                                {
                                    Parent?.GetLoggerService()?.Warning($"[Eye] Iris gradient failed: {ex.Message}");
                                }
                            }

                            if (albedoBmp != null && isEyeShadow &&
                                dictionary.TryGetValue("ShadowColor", out var colObj) && colObj is CColor ccol)
                            {
                                float tintR = ccol.Red / 255f, tintG = ccol.Green / 255f, tintB = ccol.Blue / 255f;
                                var rect = new Rectangle(0, 0, albedoBmp.Width, albedoBmp.Height);
                                var data = albedoBmp.LockBits(rect, ImageLockMode.ReadWrite, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                                try
                                {
                                    unsafe
                                    {
                                        byte* ptr = (byte*)data.Scan0;
                                        int stride = data.Stride;
                                        for (int y = 0; y < albedoBmp.Height; y++)
                                            for (int x = 0; x < albedoBmp.Width; x++)
                                            {
                                                int off = y * stride + x * 4;
                                                ptr[off + 0] = (byte)Math.Min(255, ptr[off + 0] * tintB);
                                                ptr[off + 1] = (byte)Math.Min(255, ptr[off + 1] * tintG);
                                                ptr[off + 2] = (byte)Math.Min(255, ptr[off + 2] * tintR);
                                            }
                                    }
                                }
                                finally { albedoBmp.UnlockBits(data); }
                            }
                        }

                        if (albedoBmp != null)
                        {
                            SavePngAtomic(albedoBmp, filename_bd);
                            albedoBmp.Dispose();
                        }

                        // Normal from template or instance
                        if (!File.Exists(filename_bn) &&
                            dictionary.TryGetValue("Normal", out var eyeNormObj) &&
                            eyeNormObj is CResourceReference<ITexture> eyeNormRef &&
                            eyeNormRef.DepotPath != ResourcePath.Empty)
                        {
                            var xbm = GetProjectOrDepotFile(eyeNormRef.DepotPath);
                            if (xbm?.RootChunk is ITexture it)
                            {
                                using var stream = new MemoryStream();
                                ModTools.ConvertRedClassToDdsStream(it, stream, out _, out var format, true);
                                stream.Position = 0;
                                var bmpSource = await ImageDecoder.RenderToBitmapImageDds(stream, format);
                                if (bmpSource != null)
                                {
                                    if (bmpSource.CanFreeze && !bmpSource.IsFrozen)
                                        bmpSource.Freeze();
                                    using var bmp = BitmapSourceToBitmap(bmpSource);

                                    // Reconstruct Z into B like nails
                                    var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
                                    var data = bmp.LockBits(rect, ImageLockMode.ReadWrite, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                                    try
                                    {
                                        unsafe
                                        {
                                            byte* ptr = (byte*)data.Scan0;
                                            int stride = data.Stride;
                                            for (int y = 0; y < bmp.Height; y++)
                                                for (int x = 0; x < bmp.Width; x++)
                                                {
                                                    int off = y * stride + x * 4;
                                                    float nx = (ptr[off + 2] / 255f) * 2f - 1f;
                                                    float ny = (ptr[off + 1] / 255f) * 2f - 1f;
                                                    float nz = MathF.Sqrt(Math.Max(0f, 1f - nx * nx - ny * ny));
                                                    ny = -ny;
                                                    ptr[off + 2] = (byte)((nx * 0.5f + 0.5f) * 255f);
                                                    ptr[off + 1] = (byte)((ny * 0.5f + 0.5f) * 255f);
                                                    ptr[off + 0] = (byte)((nz * 0.5f + 0.5f) * 255f);
                                                }
                                        }
                                    }
                                    finally { bmp.UnlockBits(data); }

                                    SavePngAtomic(bmp, filename_bn);
                                }
                            }
                        }

                        // Roughness → RM map
                        if (!File.Exists(filename_rm) &&
                            dictionary.TryGetValue("Roughness", out var eyeRoughObj) &&
                            eyeRoughObj is CResourceReference<ITexture> eyeRoughRef &&
                            eyeRoughRef.DepotPath != ResourcePath.Empty)
                        {
                            var xbm = GetProjectOrDepotFile(eyeRoughRef.DepotPath);
                            if (xbm?.RootChunk is ITexture it)
                            {
                                using var stream = new MemoryStream();
                                ModTools.ConvertRedClassToDdsStream(it, stream, out _, out var format, true);
                                stream.Position = 0;
                                var bmpSource = await ImageDecoder.RenderToBitmapImageDds(stream, format);
                                if (bmpSource != null)
                                {
                                    if (bmpSource.CanFreeze && !bmpSource.IsFrozen)
                                        bmpSource.Freeze();
                                    using var bmp = BitmapSourceToBitmap(bmpSource);
                                    // Force grayscale — roughness should not be tinted
                                    var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
                                    var data = bmp.LockBits(rect, ImageLockMode.ReadWrite, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                                    try
                                    {
                                        unsafe
                                        {
                                            byte* ptr = (byte*)data.Scan0;
                                            int stride = data.Stride;
                                            for (int y = 0; y < bmp.Height; y++)
                                                for (int x = 0; x < bmp.Width; x++)
                                                {
                                                    int off = y * stride + x * 4;
                                                    byte lum = (byte)(ptr[off + 2] * 0.3f + ptr[off + 1] * 0.59f + ptr[off] * 0.11f);
                                                    ptr[off + 0] = lum;
                                                    ptr[off + 1] = lum;
                                                    ptr[off + 2] = lum;
                                                }
                                        }
                                    }
                                    finally { bmp.UnlockBits(data); }
                                    SavePngAtomic(bmp, filename_rm);
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Parent?.GetLoggerService()?.Warning(
                            $"[Eye] Failed to bake '{material?.Name}': {ex.GetType().Name}: {ex.Message}");
                    }
                }
            }
            // === END EYES ===

            // === GLASS ===
            // Addon: glass lobe (TintColor) mixed with surface lobe (MaskTexture)
            // by Mask.Alpha * MaskOpacity. Missing Opacity defaults to 1 (addon scalar default).
            if (Has(kind, MaterialKind.Glass))
            {
                Bitmap? colorBmp = null;
                Bitmap? tintBmp = null;
                Bitmap? maskBmp = null;
                try
                {
                    var (gBd, gBn, gRm) = GetMaterialFilePathsFromCache(material?.Name ?? "glass");
                    var deferredGlass = IsDeferredGlass(material?.Name, material);

                    // Mean of the Roughness texture's red channel: the glass lobe's roughness is
                    // that plus GlassRoughnessBias (see SetupPBRMaterial). Placeholders need no read.
                    if (!deferredGlass && material?.Name is { } glassName &&
                        !_glassRoughnessMean.ContainsKey(glassName) &&
                        dictionary.TryGetValue("Roughness", out var meanRoughObj) &&
                        meanRoughObj is CResourceReference<ITexture> meanRoughRef &&
                        meanRoughRef.DepotPath != ResourcePath.Empty &&
                        PlaceholderTextureValue(meanRoughRef.DepotPath.GetResolvedText()) == null)
                    {
                        using var meanBmp = await LoadTextureAsBitmap(meanRoughRef.DepotPath);
                        if (meanBmp != null)
                        {
                            _glassRoughnessMean[glassName] = MeanRed(meanBmp);
                        }
                    }
                    if (forceBake || !File.Exists(gBd) || (deferredGlass && !File.Exists(gRm)))
                    {
                        static bool IsPlaceholderTex(string path)
                        {
                            var file = Path.GetFileName(path.Replace('/', '\\'));
                            return file.Equals("white.xbm", StringComparison.OrdinalIgnoreCase)
                                || file.Equals("black.xbm", StringComparison.OrdinalIgnoreCase)
                                || file.Equals("grey.xbm", StringComparison.OrdinalIgnoreCase)
                                || path.Contains("editor\\", StringComparison.OrdinalIgnoreCase)
                                || path.Contains("editor/", StringComparison.OrdinalIgnoreCase)
                                || path.Contains("placeholder", StringComparison.OrdinalIgnoreCase);
                        }

                        // Unspecified Opacity. Preview fallback is also 1.
                        float op = GlassDefaultOpacity;
                        if (dictionary.TryGetValue("Opacity", out var opObj))
                            op = Math.Clamp(ReadFloat(opObj), 0f, 1f);
                        float maskOp = 0f;
                        if (dictionary.TryGetValue("MaskOpacity", out var moObj))
                            maskOp = Math.Clamp(ReadFloat(moObj), 0f, 1f);

                        // glass_deferred lobes (opaque): glass = tint, GlassMetalness, roughness 0.1;
                        // surface = MaskTexture (attenuated by the tint), SurfaceMetalness,
                        // Roughness.r + MaskRoughnessBias. Mixed by Mask.a * MaskOpacity.
                        float glassMetal = DeferredGlassMetalness, surfaceMetal = 0f, maskRoughBias = 0f, tintAtten = 0f;
                        if (deferredGlass)
                        {
                            if (dictionary.TryGetValue("GlassMetalness", out var gmObj))
                                glassMetal = Math.Clamp(ReadFloat(gmObj), 0f, 1f);
                            if (dictionary.TryGetValue("SurfaceMetalness", out var smObj))
                                surfaceMetal = Math.Clamp(ReadFloat(smObj), 0f, 1f);
                            if (dictionary.TryGetValue("MaskRoughnessBias", out var mrbObj))
                                maskRoughBias = Math.Clamp(ReadFloat(mrbObj), -1f, 1f);
                            if (dictionary.TryGetValue("TintColorAttenuation", out var taObj))
                                tintAtten = Math.Clamp(ReadFloat(taObj), 0f, 1f);
                        }

                        float tr = 1f, tg = 1f, tb = 1f;
                        if (dictionary.TryGetValue("TintColor", out var tcObj))
                        {
                            if (tcObj is CColor cc)
                            {
                                tr = cc.Red / 255f;
                                tg = cc.Green / 255f;
                                tb = cc.Blue / 255f;
                            }
                            else if (tcObj is Vector4 tv)
                            {
                                tr = tv.X;
                                tg = tv.Y;
                                tb = tv.Z;
                            }
                            else if (tcObj is System.Numerics.Vector4 ntv)
                            {
                                tr = ntv.X;
                                tg = ntv.Y;
                                tb = ntv.Z;
                            }
                        }

                        float uvTX = 1f, uvTY = 1f, uvOX = 0f, uvOY = 0f;
                        if (dictionary.TryGetValue("UvTilingX", out var uvtx))
                            uvTX = ReadFloat(uvtx);
                        if (dictionary.TryGetValue("UvTilingY", out var uvty))
                            uvTY = ReadFloat(uvty);
                        if (dictionary.TryGetValue("UvOffsetX", out var uvox))
                            uvOX = ReadFloat(uvox);
                        if (dictionary.TryGetValue("UvOffsetY", out var uvoy))
                            uvOY = ReadFloat(uvoy);
                        if (uvTX == 0)
                            uvTX = 1f;
                        if (uvTY == 0)
                            uvTY = 1f;

                        if (dictionary.TryGetValue("GlassTint", out var gtObj) &&
                            gtObj is CResourceReference<ITexture> gtRef &&
                            gtRef.DepotPath != ResourcePath.Empty)
                        {
                            var tintPath = gtRef.DepotPath.GetResolvedText() ?? "";
                            if (!IsPlaceholderTex(tintPath))
                                tintBmp = await LoadTextureAsBitmap(gtRef.DepotPath);
                        }
                        if (dictionary.TryGetValue("MaskTexture", out var mObj) &&
                            mObj is CResourceReference<ITexture> mRef &&
                            mRef.DepotPath != ResourcePath.Empty)
                        {
                            var maskPath = mRef.DepotPath.GetResolvedText() ?? "";
                            if (!IsPlaceholderTex(maskPath))
                                maskBmp = await LoadTextureAsBitmap(mRef.DepotPath);
                        }

                        Bitmap? roughBmp = null;
                        if (deferredGlass &&
                            dictionary.TryGetValue("Roughness", out var rgObj) &&
                            rgObj is CResourceReference<ITexture> rgRef &&
                            rgRef.DepotPath != ResourcePath.Empty)
                        {
                            roughBmp = await LoadTextureAsBitmap(rgRef.DepotPath);
                            if (roughBmp != null)
                            {
                                var (rTX, rTY, rOX, rOY) = ReadTileOffset(dictionary, "RoughnessTileAndOffset");
                                var roughTiled = ApplyUvTileOffset(roughBmp, uvTX * rTX, uvTY * rTY, uvOX * rTX + rOX, uvOY * rTY + rOY);
                                if (!ReferenceEquals(roughTiled, roughBmp))
                                {
                                    roughBmp.Dispose();
                                    roughBmp = roughTiled;
                                }
                            }
                        }

                        var (gtTX, gtTY, gtOX, gtOY) = ReadTileOffset(dictionary, "GlassTintTileAndOffset");
                        if (tintBmp != null)
                        {
                            var tintTiled = ApplyUvTileOffset(tintBmp, uvTX * gtTX, uvTY * gtTY, uvOX * gtTX + gtOX, uvOY * gtTY + gtOY);
                            if (!ReferenceEquals(tintTiled, tintBmp))
                            {
                                tintBmp.Dispose();
                                tintBmp = tintTiled;
                            }
                        }
                        if (maskBmp != null)
                        {
                            var maskTiled = ApplyUvTileOffset(maskBmp, uvTX, uvTY, uvOX, uvOY);
                            if (!ReferenceEquals(maskTiled, maskBmp))
                            {
                                maskBmp.Dispose();
                                maskBmp = maskTiled;
                            }
                        }

                        // Template convention is MaskTexture.a; single-channel masks carry it in R.
                        var glassMaskChannel = maskBmp != null ? PickCoverageChannel(maskBmp, ChannelA) : ChannelA;

                        int w = maskBmp?.Width ?? tintBmp?.Width ?? 1024;
                        int h = maskBmp?.Height ?? tintBmp?.Height ?? 1024;
                        colorBmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                        using var rmBmp = deferredGlass ? new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb) : null;

                        var rect = new Rectangle(0, 0, w, h);
                        System.Drawing.Imaging.BitmapData? dst = null, td = null, md = null, rmd = null, rgd = null;
                        try
                        {
                            dst = colorBmp.LockBits(rect, ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                            if (tintBmp != null)
                                td = tintBmp.LockBits(new Rectangle(0, 0, tintBmp.Width, tintBmp.Height), ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                            if (maskBmp != null)
                                md = maskBmp.LockBits(new Rectangle(0, 0, maskBmp.Width, maskBmp.Height), ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                            if (rmBmp != null)
                                rmd = rmBmp.LockBits(rect, ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                            if (roughBmp != null)
                                rgd = roughBmp.LockBits(new Rectangle(0, 0, roughBmp.Width, roughBmp.Height), ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                            unsafe
                            {
                                byte* rmp = rmd == null ? null : (byte*)rmd.Scan0;
                                byte* rgp = rgd == null ? null : (byte*)rgd.Scan0;
                                int rmStride = rmd?.Stride ?? 0;
                                int rgStride = rgd?.Stride ?? 0;
                                int rgw = roughBmp?.Width ?? 1, rgh = roughBmp?.Height ?? 1;
                                byte* dp = (byte*)dst!.Scan0;
                                byte* tp = td == null ? null : (byte*)td.Scan0;
                                byte* mp = md == null ? null : (byte*)md.Scan0;
                                int dStride = dst!.Stride;
                                int tStride = td?.Stride ?? 0;
                                int mStride = md?.Stride ?? 0;
                                int tw = tintBmp?.Width ?? 1, th = tintBmp?.Height ?? 1;
                                int mw = maskBmp?.Width ?? 1, mh = maskBmp?.Height ?? 1;
                                // Opacity = how much glass there is, not coverage: the glass itself
                                // stays see-through (GlassPreviewAlpha); a label (MaskTexture) is opaque.
                                byte glassA = (byte)(Math.Clamp(op, 0f, 1f) * (deferredGlass ? 1f : GlassPreviewAlpha) * 255f);
                                byte br = (byte)(Math.Clamp(tr, 0f, 1f) * 255f);
                                byte bg = (byte)(Math.Clamp(tg, 0f, 1f) * 255f);
                                byte bb = (byte)(Math.Clamp(tb, 0f, 1f) * 255f);
                                for (int y = 0; y < h; y++)
                                {
                                    byte* drow = dp + y * dStride;
                                    for (int x = 0; x < w; x++)
                                    {
                                        // Glass base: TintColor * GlassTint
                                        byte gr = br, gg = bg, gb = bb, ga = glassA;
                                        if (tp != null)
                                        {
                                            int tx = x * tw / w;
                                            int ty = y * th / h;
                                            byte* tpx = tp + ty * tStride + tx * 4;
                                            gb = (byte)(tpx[0] * tb);
                                            gg = (byte)(tpx[1] * tg);
                                            gr = (byte)(tpx[2] * tr);
                                        }
                                        if (rmp != null)
                                        {
                                            // glass_deferred: opaque lobe mix, color + roughness/metalness
                                            float f = 0f;
                                            byte sr = gr, sg = gg, sb = gb;
                                            if (mp != null && maskOp > 0.001f)
                                            {
                                                int mx = x * mw / w;
                                                int my = y * mh / h;
                                                byte* mpx = mp + my * mStride + mx * 4;
                                                f = (mpx[glassMaskChannel] / 255f) * maskOp;
                                                // Surface color: mask * lerp(1, tint, TintColorAttenuation)
                                                sb = (byte)(mpx[0] * (1f - tintAtten + tintAtten * gb / 255f));
                                                sg = (byte)(mpx[1] * (1f - tintAtten + tintAtten * gg / 255f));
                                                sr = (byte)(mpx[2] * (1f - tintAtten + tintAtten * gr / 255f));
                                            }
                                            float surfRough = 0.5f;
                                            if (rgp != null)
                                            {
                                                int rx = x * rgw / w;
                                                int ry = y * rgh / h;
                                                surfRough = rgp[ry * rgStride + rx * 4 + 2] / 255f;
                                            }
                                            surfRough = Math.Clamp(surfRough + maskRoughBias, 0f, 1f);
                                            float rough = DeferredGlassRoughness + (surfRough - DeferredGlassRoughness) * f;
                                            float metal = glassMetal + (surfaceMetal - glassMetal) * f;
                                            int ro = x * 4;
                                            byte* rmrow = rmp + y * rmStride;
                                            rmrow[ro + 0] = (byte)(Math.Clamp(metal, 0f, 1f) * 255f);   // B metalness
                                            rmrow[ro + 1] = (byte)(Math.Clamp(rough, 0f, 1f) * 255f);   // G roughness
                                            rmrow[ro + 2] = 255;
                                            rmrow[ro + 3] = 255;

                                            int o2 = x * 4;
                                            drow[o2 + 0] = (byte)(gb + (sb - gb) * f);
                                            drow[o2 + 1] = (byte)(gg + (sg - gg) * f);
                                            drow[o2 + 2] = (byte)(gr + (sr - gr) * f);
                                            drow[o2 + 3] = 255;
                                            continue;
                                        }

                                        // Label over glass by Mask.A * MaskOpacity (addon MixShader factor)
                                        if (mp != null && maskOp > 0.001f)
                                        {
                                            int mx = x * mw / w;
                                            int my = y * mh / h;
                                            byte* mpx = mp + my * mStride + mx * 4;
                                            float f = (mpx[glassMaskChannel] / 255f) * maskOp;
                                            gb = (byte)(gb * (1f - f) + mpx[0] * f);
                                            gg = (byte)(gg * (1f - f) + mpx[1] * f);
                                            gr = (byte)(gr * (1f - f) + mpx[2] * f);
                                            ga = (byte)(ga * (1f - f) + 255f * f);
                                        }
                                        int o = x * 4;
                                        drow[o + 0] = gb;
                                        drow[o + 1] = gg;
                                        drow[o + 2] = gr;
                                        drow[o + 3] = ga;
                                    }
                                }
                            }
                        }
                        finally
                        {
                            if (dst != null)
                                colorBmp.UnlockBits(dst);
                            if (td != null && tintBmp != null)
                                tintBmp.UnlockBits(td);
                            if (md != null && maskBmp != null)
                                maskBmp.UnlockBits(md);
                            if (rmd != null && rmBmp != null)
                                rmBmp.UnlockBits(rmd);
                            if (rgd != null && roughBmp != null)
                                roughBmp.UnlockBits(rgd);
                        }

                        roughBmp?.Dispose();
                        if (rmBmp != null)
                            SavePngAtomic(rmBmp, gRm);
                        SavePngAtomic(colorBmp, gBd);
                        colorBmp.Dispose();
                        colorBmp = null;
                        tintBmp?.Dispose();
                        tintBmp = null;
                        maskBmp?.Dispose();
                        maskBmp = null;

                        if (dictionary.TryGetValue("Normal", out var nObj) &&
                            nObj is CResourceReference<ITexture> nRef &&
                            nRef.DepotPath != ResourcePath.Empty)
                        {
                            var nPath = nRef.DepotPath.GetResolvedText() ?? "";
                            if (!IsPlaceholderTex(nPath) && !nPath.Contains("flat_normal", StringComparison.OrdinalIgnoreCase))
                            {
                                var nBmp = await LoadTextureAsBitmap(nRef.DepotPath);
                                if (nBmp != null)
                                {
                                    Bitmap? nTiled = null;
                                    try
                                    {
                                        var (nTX, nTY, nOX, nOY) = ReadTileOffset(dictionary, "NormalTileAndOffset");
                                        nTiled = ApplyUvTileOffset(nBmp, uvTX * nTX, uvTY * nTY, uvOX * nTX + nOX, uvOY * nTY + nOY);
                                        // On glass the normal map only bends the reflections, so
                                        // NormalMapAffectsSpecular (0..1, default 1) scales it as well.
                                        var specularShare = material == null ? 1f
                                            : Math.Clamp(FindMaterialFloat(material, "NormalMapAffectsSpecular") ?? 1f, 0f, 1f);
                                        if (dictionary.TryGetValue("NormalStrength", out var nsObj) || specularShare < 0.999f)
                                        {
                                            var strength = (nsObj != null ? ReadFloat(nsObj) : 1f) * specularShare;
                                            if (Math.Abs(strength - 1f) > 0.001f)
                                            {
                                                if (ReferenceEquals(nTiled, nBmp))
                                                    nTiled = new Bitmap(nBmp);
                                                ScaleNormalStrength(nTiled, Math.Max(0f, strength));
                                            }
                                        }
                                        SavePngAtomic(nTiled, gBn);
                                    }
                                    finally
                                    {
                                        if (nTiled != null && !ReferenceEquals(nTiled, nBmp))
                                            nTiled.Dispose();
                                        nBmp.Dispose();
                                    }
                                }
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Parent?.GetLoggerService()?.Warning(
                        $"[Glass] Failed to bake '{material?.Name}': {ex.GetType().Name}: {ex.Message}");
                    colorBmp?.Dispose();
                    tintBmp?.Dispose();
                    maskBmp?.Dispose();
                }
            }
            // === END GLASS ===

            // === HAIR ===
            bool isHair = Has(kind, MaterialKind.Hair);

            // External materials loading
            if (isHair && material?.Instance == null && material?.Name != null)
            {
                CMesh? meshData = _data as CMesh;
                if (meshData == null)
                {
                    var meshName = material.Name;
                    var lastSepIdx = meshName.LastIndexOf("__", StringComparison.Ordinal);
                    if (lastSepIdx > 0)
                        meshName = meshName.Substring(0, lastSepIdx);
                    // Strip the 8-char hash we append: name_HASH__mat → name
                    var hashIdx = meshName.LastIndexOf('_');
                    if (hashIdx > 0 && meshName.Length - hashIdx == 9 &&
                        meshName.Skip(hashIdx + 1).All(c => "0123456789ABCDEFabcdef".Contains(c)))
                        meshName = meshName.Substring(0, hashIdx);
                    var folderName = meshName.Replace("_cap", "", StringComparison.OrdinalIgnoreCase);
                    var meshPath = $"base\\characters\\common\\hair\\{folderName}\\{meshName}.mesh";
                    try
                    {
                        var meshFile = GetProjectOrDepotFile(meshPath);
                        if (meshFile?.RootChunk is CMesh loadedMesh)
                            meshData = loadedMesh;
                    }
                    catch { }
                }
                if (meshData != null)
                {
                    var rawName = material.Name;
                    var lastSep = rawName.LastIndexOf("__", StringComparison.Ordinal);
                    if (lastSep >= 0)
                        rawName = rawName.Substring(lastSep + 2);
                    bool isCap = rawName.Contains("_cap", StringComparison.OrdinalIgnoreCase);
                    bool isShort = rawName.Contains("_short", StringComparison.OrdinalIgnoreCase) || rawName.Contains("_cards", StringComparison.OrdinalIgnoreCase);
                    var baseName = rawName
                        .Replace("_cards_short", "", StringComparison.OrdinalIgnoreCase)
                        .Replace("_cards", "", StringComparison.OrdinalIgnoreCase)
                        .Replace("_cap", "", StringComparison.OrdinalIgnoreCase)
                        .Replace("_short", "", StringComparison.OrdinalIgnoreCase);

                    CMaterialInstance? bestMatch = null;
                    foreach (var extRef in meshData.ExternalMaterials)
                    {
                        if (extRef.DepotPath == ResourcePath.Empty)
                            continue;
                        var extPath = extRef.DepotPath.GetResolvedText() ?? "";
                        var extName = Path.GetFileNameWithoutExtension(extPath);
                        if (!extName.Contains(baseName, StringComparison.OrdinalIgnoreCase))
                            continue;
                        bool extIsCap = extName.Contains("_cap", StringComparison.OrdinalIgnoreCase);
                        if ((isCap && extIsCap) || (!isCap && !extIsCap))
                        {
                            try
                            {
                                var extFile = GetProjectOrDepotFile(extRef.DepotPath);
                                if (extFile?.RootChunk is CMaterialInstance extInst)
                                {
                                    bestMatch = extInst;
                                    break;
                                }
                            }
                            catch { }
                        }
                    }
                    if (bestMatch == null && meshData.PreloadExternalMaterials != null)
                    {
                        foreach (var preRef in meshData.PreloadExternalMaterials)
                        {
                            if (preRef.DepotPath == ResourcePath.Empty)
                                continue;
                            try
                            {
                                var preFile = GetProjectOrDepotFile(preRef.DepotPath);
                                if (preFile?.RootChunk is CMaterialInstance preInst)
                                {
                                    bestMatch = preInst;
                                    break;
                                }
                            }
                            catch { }
                        }
                    }
                    if (bestMatch != null)
                    {
                        material.Instance = bestMatch;
                    }
                }
            }

            if (isHair)
            {

                Dictionary<string, object> flatDict = new();
                void CollectFromMaterial(IMaterial? mat, int depth = 0)
                {
                    if (mat == null || depth > 8)
                        return;
                    if (mat is CMaterialInstance mi)
                    {
                        foreach (var kvp in mi.Values)
                        {
                            var key = kvp.Key.GetResolvedText();
                            if (!string.IsNullOrEmpty(key) && !flatDict.ContainsKey(key))
                                flatDict[key] = kvp.Value;
                        }
                        if (mi.BaseMaterial.DepotPath != ResourcePath.Empty)
                        {
                            try
                            {
                                var baseFile = GetProjectOrDepotFile(mi.BaseMaterial.DepotPath);
                                CollectFromMaterial(baseFile?.RootChunk as IMaterial, depth + 1);
                            }
                            catch { }
                        }
                    }
                }
                if (material?.Instance != null)
                    CollectFromMaterial(material.Instance);
                foreach (var kv in flatDict)
                    if (!dictionary.ContainsKey(kv.Key))
                        dictionary[kv.Key] = kv.Value;

                try
                {
                    Bitmap? idBmp = null;
                    Bitmap? gradBmp = null;
                    Bitmap? alphaBmp = null;
                    bool isCapMat = material?.Name?.Contains("_cap", StringComparison.OrdinalIgnoreCase) == true;

                    // === Load HairProfile ===
                    List<GradientEntry> idEntries = new();
                    List<GradientEntry> rootToTipEntries = new();

                    if (dictionary.TryGetValue("HairProfile", out var profileObj) &&
                        profileObj is IRedRef profileRef &&
                        profileRef.DepotPath != ResourcePath.Empty)
                    {
                        try
                        {
                            var profileFile = GetProjectOrDepotFile(profileRef.DepotPath);
                            if (profileFile?.RootChunk is CHairProfile hp)
                            {
                                foreach (var entry in hp.GradientEntriesID)
                                    idEntries.Add(new GradientEntry(entry.Value, entry.Color.Red, entry.Color.Green, entry.Color.Blue));
                                foreach (var entry in hp.GradientEntriesRootToTip)
                                    rootToTipEntries.Add(new GradientEntry(entry.Value, entry.Color.Red, entry.Color.Green, entry.Color.Blue));
                                idEntries.Sort((a, b) => a.Value.CompareTo(b.Value));
                                rootToTipEntries.Sort((a, b) => a.Value.CompareTo(b.Value));
                            }
                        }
                        catch (Exception ex)
                        {
                            Parent?.GetLoggerService()?.Warning($"[Hair] Profile failed: {ex.Message}");
                        }
                    }

                    // === Load Strand_ID ===
                    if (dictionary.TryGetValue("Strand_ID", out var idObj) &&
                        idObj is CResourceReference<ITexture> idRef && idRef.DepotPath != ResourcePath.Empty)
                    {
                        var xbm = GetProjectOrDepotFile(idRef.DepotPath);
                        if (xbm?.RootChunk is ITexture it)
                        {
                            using var stream = new MemoryStream();
                            ModTools.ConvertRedClassToDdsStream(it, stream, out _, out var format, true);
                            stream.Position = 0;
                            var bmpSource = await ImageDecoder.RenderToBitmapImageDds(stream, format);
                            if (bmpSource != null)
                            {
                                if (bmpSource.CanFreeze && !bmpSource.IsFrozen)
                                    bmpSource.Freeze();
                                idBmp = BitmapSourceToBitmap(bmpSource);
                            }
                        }
                    }

                    // === Load Strand_Gradient ===
                    if (dictionary.TryGetValue("Strand_Gradient", out var gradObj) &&
                        gradObj is CResourceReference<ITexture> gradRef && gradRef.DepotPath != ResourcePath.Empty)
                    {
                        var xbm = GetProjectOrDepotFile(gradRef.DepotPath);
                        if (xbm?.RootChunk is ITexture it)
                        {
                            using var stream = new MemoryStream();
                            ModTools.ConvertRedClassToDdsStream(it, stream, out _, out var format, true);
                            stream.Position = 0;
                            var bmpSource = await ImageDecoder.RenderToBitmapImageDds(stream, format);
                            if (bmpSource != null)
                            {
                                if (bmpSource.CanFreeze && !bmpSource.IsFrozen)
                                    bmpSource.Freeze();
                                gradBmp = BitmapSourceToBitmap(bmpSource);
                            }
                        }
                    }

                    // === Load color + alpha for hair cap ===
                    // DiffuseTexture = base color (gradient mixes with it)
                    // MaskTexture = coverage / alpha only
                    // If DiffuseTexture is a tiny placeholder, fall back to MaskTexture size for the bake
                    if (isCapMat)
                    {
                        Bitmap? diffuseBmp = null;
                        Bitmap? maskBmp = null;

                        // Load DiffuseTexture (color base)
                        if (dictionary.TryGetValue("DiffuseTexture", out var diffObj) &&
                            diffObj is CResourceReference<ITexture> diffRef && diffRef.DepotPath != ResourcePath.Empty)
                        {
                            var xbm = GetProjectOrDepotFile(diffRef.DepotPath);
                            if (xbm?.RootChunk is ITexture it)
                            {
                                using var stream = new MemoryStream();
                                ModTools.ConvertRedClassToDdsStream(it, stream, out _, out var format, true);
                                stream.Position = 0;
                                var bmpSource = await ImageDecoder.RenderToBitmapImageDds(stream, format);
                                if (bmpSource != null)
                                {
                                    if (bmpSource.CanFreeze && !bmpSource.IsFrozen)
                                        bmpSource.Freeze();
                                    diffuseBmp = BitmapSourceToBitmap(bmpSource);
                                }
                            }
                        }

                        // Load MaskTexture (alpha / coverage)
                        if (dictionary.TryGetValue("MaskTexture", out var maskObj) &&
                            maskObj is CResourceReference<ITexture> maskRef && maskRef.DepotPath != ResourcePath.Empty)
                        {
                            var xbm = GetProjectOrDepotFile(maskRef.DepotPath);
                            if (xbm?.RootChunk is ITexture it)
                            {
                                using var stream = new MemoryStream();
                                ModTools.ConvertRedClassToDdsStream(it, stream, out _, out var format, true);
                                stream.Position = 0;
                                var bmpSource = await ImageDecoder.RenderToBitmapImageDds(stream, format);
                                if (bmpSource != null)
                                {
                                    if (bmpSource.CanFreeze && !bmpSource.IsFrozen)
                                        bmpSource.Freeze();
                                    maskBmp = BitmapSourceToBitmap(bmpSource);
                                }
                            }
                        }

                        // Decide color base: prefer real DiffuseTexture; if it's a tiny placeholder, use MaskTexture size
                        const int placeholderMax = 32; // grey.xbm / white.xbm etc. are usually 1x1 or 16x16
                        bool diffuseIsPlaceholder = diffuseBmp != null &&
                                                    (diffuseBmp.Width <= placeholderMax && diffuseBmp.Height <= placeholderMax);

                        if (diffuseBmp != null && !diffuseIsPlaceholder)
                        {
                            idBmp?.Dispose();
                            idBmp = diffuseBmp;
                            diffuseBmp = null;
                        }
                        else if (maskBmp != null)
                        {
                            // Use mask as color canvas size (will be recolored by GradientMap)
                            idBmp?.Dispose();
                            idBmp = new Bitmap(maskBmp.Width, maskBmp.Height);
                            using (var g = Graphics.FromImage(idBmp))
                                g.Clear(Color.White);
                        }

                        // Alpha always from MaskTexture when available
                        if (maskBmp != null)
                        {
                            alphaBmp?.Dispose();
                            alphaBmp = maskBmp;
                            maskBmp = null;
                        }

                        diffuseBmp?.Dispose();
                    }

                    // === Load Alpha ===
                    string[] alphaKeys = isCapMat ? new[] { "MaskTexture", "Strand_Alpha" } : new[] { "Strand_Alpha", "MaskTexture" };
                    foreach (var key in alphaKeys)
                    {
                        if (dictionary.TryGetValue(key, out var aObj) &&
                            aObj is CResourceReference<ITexture> aRef && aRef.DepotPath != ResourcePath.Empty)
                        {
                            var xbm = GetProjectOrDepotFile(aRef.DepotPath);
                            if (xbm?.RootChunk is ITexture it)
                            {
                                using var stream = new MemoryStream();
                                ModTools.ConvertRedClassToDdsStream(it, stream, out _, out var format, true);
                                stream.Position = 0;
                                var bmpSource = await ImageDecoder.RenderToBitmapImageDds(stream, format);
                                if (bmpSource != null)
                                {
                                    if (bmpSource.CanFreeze && !bmpSource.IsFrozen)
                                        bmpSource.Freeze();
                                    alphaBmp = BitmapSourceToBitmap(bmpSource);
                                    break;
                                }
                            }
                        }
                    }

                    if (isCapMat && alphaBmp == null)
                    {
                        // Cap materials (hat hair, beard) often bake alpha from the diffuse itself.
                        // Missing Strand_Alpha is expected, not an error.
                        PreviewTrace($"[Hair] Cap material '{material?.Name}' has no MaskTexture / Strand_Alpha");
                    }

                    // === Haircard color (not for cap) ===
                    // hair.py: Strand_ID.r → profile ID ramp, Strand_Gradient.r → Root-to-Tip ramp,
                    // Overlay (Multiply×2 / inverted path chosen by Root-to-Tip luminance),
                    // then Hair Global Albedo ×0.6. Blender does all of this in linear color
                    // (ramp colors are converted from sRGB), so the bake does too and encodes
                    // to sRGB once at the end. Doing it on sRGB bytes flattened the contrast.
                    Bitmap? colorBmp = null;
                    if (idBmp != null && gradBmp != null && !isCapMat)
                    {
                        if (gradBmp.Width != idBmp.Width || gradBmp.Height != idBmp.Height)
                        {
                            var resized = new Bitmap(idBmp.Width, idBmp.Height);
                            using (var g = Graphics.FromImage(resized))
                                g.DrawImage(gradBmp, 0, 0, idBmp.Width, idBmp.Height);
                            gradBmp.Dispose();
                            gradBmp = resized;
                        }

                        BakeHairCardColor(idBmp, gradBmp, idEntries, rootToTipEntries);
                        colorBmp = idBmp;
                        gradBmp.Dispose();
                    }
                    else
                    {
                        if (!isCapMat)
                        {
                            if (idBmp != null && idEntries.Count > 0)
                                ApplyColorRamp(idBmp, idEntries);
                            if (gradBmp != null && rootToTipEntries.Count > 0)
                                ApplyColorRamp(gradBmp, rootToTipEntries);
                        }
                        colorBmp = idBmp ?? gradBmp;
                    }

                    // === For cap: apply GradientMap to DiffuseTexture (or white canvas at mask size) ===
                    if (isCapMat && colorBmp != null)
                    {
                        // Keep the larger resolution between color base and MaskTexture
                        int targetW = colorBmp.Width;
                        int targetH = colorBmp.Height;

                        if (alphaBmp != null && alphaBmp.Width * alphaBmp.Height > targetW * targetH)
                        {
                            targetW = alphaBmp.Width;
                            targetH = alphaBmp.Height;
                        }

                        if (colorBmp.Width != targetW || colorBmp.Height != targetH)
                        {
                            var resizedColor = new Bitmap(targetW, targetH);
                            using (var g = Graphics.FromImage(resizedColor))
                                g.DrawImage(colorBmp, 0, 0, targetW, targetH);
                            colorBmp.Dispose();
                            colorBmp = resizedColor;
                        }

                        // Gradient mixes with DiffuseTexture (or white base), not with the mask
                        if (dictionary.TryGetValue("GradientMap", out var gradMapObj) &&
                            gradMapObj is CResourceReference<ITexture> gradMapRef &&
                            gradMapRef.DepotPath != ResourcePath.Empty)
                        {
                            var xbm = GetProjectOrDepotFile(gradMapRef.DepotPath);
                            if (xbm?.RootChunk is ITexture it)
                            {
                                using var stream = new MemoryStream();
                                ModTools.ConvertRedClassToDdsStream(it, stream, out _, out var format, true);
                                stream.Position = 0;
                                var bmpSource = await ImageDecoder.RenderToBitmapImageDds(stream, format);
                                if (bmpSource != null)
                                {
                                    if (bmpSource.CanFreeze && !bmpSource.IsFrozen)
                                        bmpSource.Freeze();
                                    using var gradMapBmp = BitmapSourceToBitmap(bmpSource);
                                    if (gradMapBmp.Width > 0)
                                    {
                                        ApplyGradientMapLookup(colorBmp, gradMapBmp);
                                    }
                                }
                            }
                        }

                        // Bake global albedo ×0.6 for caps too (same as haircards)
                        {
                            var albedoRect = new Rectangle(0, 0, colorBmp.Width, colorBmp.Height);
                            var albedoData = colorBmp.LockBits(albedoRect, ImageLockMode.ReadWrite,
                                System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                            try
                            {
                                unsafe
                                {
                                    byte* p = (byte*)albedoData.Scan0;
                                    int st = albedoData.Stride;
                                    const float k = 0.6f;
                                    for (int yy = 0; yy < colorBmp.Height; yy++)
                                        for (int xx = 0; xx < colorBmp.Width; xx++)
                                        {
                                            int o = yy * st + xx * 4;
                                            p[o + 0] = (byte)(p[o + 0] * k);
                                            p[o + 1] = (byte)(p[o + 1] * k);
                                            p[o + 2] = (byte)(p[o + 2] * k);
                                        }
                                }
                            }
                            finally { colorBmp.UnlockBits(albedoData); }
                        }
                    }

                    // === Apply alpha and save ===
                    if (colorBmp != null)
                    {
                        if (alphaBmp != null && (alphaBmp.Width != colorBmp.Width || alphaBmp.Height != colorBmp.Height))
                        {
                            var resized = new Bitmap(colorBmp.Width, colorBmp.Height);
                            using (var g = Graphics.FromImage(resized))
                                g.DrawImage(alphaBmp, 0, 0, colorBmp.Width, colorBmp.Height);
                            alphaBmp.Dispose();
                            alphaBmp = resized;
                        }

                        var rect = new Rectangle(0, 0, colorBmp.Width, colorBmp.Height);
                        var data = colorBmp.LockBits(rect, ImageLockMode.ReadWrite, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                        // Cap: MaskTexture.r by convention. Cards: Strand_Alpha may be single-channel
                        // (BC4, value in R) or a real alpha channel. Decided once per texture: the
                        // old per-pixel check switched to R inside fully opaque (A=255) areas.
                        var hairAlphaChannel = alphaBmp == null
                            ? ChannelA
                            : PickCoverageChannel(alphaBmp, isCapMat ? ChannelR : ChannelA);
                        BitmapData? alphaData = alphaBmp?.LockBits(rect, ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                        try
                        {
                            unsafe
                            {
                                byte* ptr = (byte*)data.Scan0;
                                byte* aPtr = alphaData != null ? (byte*)alphaData.Scan0 : null;
                                int stride = data.Stride;
                                // 4x4 Bayer matrix for haircard dither (outside the pixel loop)
                                ReadOnlySpan<int> bayer4 = stackalloc int[]
                                {
                                    0, 8, 2, 10,
                                    12, 4, 14, 6,
                                    3, 11, 1, 9,
                                    15, 7, 13, 5
                                };
                                for (int y = 0; y < colorBmp.Height; y++)
                                {
                                    for (int x = 0; x < colorBmp.Width; x++)
                                    {
                                        int off = y * stride + x * 4;
                                        byte a;
                                        if (aPtr != null)
                                        {
                                            a = aPtr[off + hairAlphaChannel];
                                        }
                                        else
                                        {
                                            a = ptr[off + 3];
                                        }

                                        if (isCapMat)
                                        {
                                            // Direct coverage from MaskTexture.r
                                            float coverage = a / 255f;
                                            ptr[off + 3] = (byte)(coverage * 255f);
                                            if (coverage < 0.02f)
                                            {
                                                ptr[off + 0] = ptr[off + 1] = ptr[off + 2] = 0;
                                            }
                                        }
                                        else
                                        {
                                            // Haircards: hard alpha clip + ordered dither near the edge
                                            // (approximates EEVEE dither: softer silhouette, still binary alpha so no blend trails).
                                            float af = a / 255f;
                                            const float cutoff = 0.33f;
                                            int bi = (x & 3) + ((y & 3) << 2);
                                            float d = (bayer4[bi] / 15f) - 0.5f;
                                            float threshold = cutoff + d * 0.12f;
                                            af = af < threshold ? 0f : 1f;
                                            ptr[off + 3] = (byte)(af * 255f);
                                        }
                                    }
                                }
                            }
                        }
                        finally
                        {
                            colorBmp.UnlockBits(data);
                            if (alphaData != null)
                                alphaBmp!.UnlockBits(alphaData);
                        }


                        SavePngAtomic(colorBmp, filename_bd);
                        colorBmp.Dispose();
                        alphaBmp?.Dispose();
                    }
                }
                catch (Exception ex)
                {
                    Parent?.GetLoggerService()?.Warning($"[Hair] Failed: {ex.Message}");
                }
            }
            // === END HAIR ===

            // === NAILS ===
            if (Has(kind, MaterialKind.Nail))
            {
                try
                {
                    Bitmap? albedoBmp = null;

                    // == BaseColor ==
                    if (dictionary.TryGetValue("BaseColor", out var baseObj) &&
                        baseObj is CResourceReference<ITexture> baseRef &&
                        baseRef.DepotPath != ResourcePath.Empty)
                    {
                        var xbm = GetProjectOrDepotFile(baseRef.DepotPath);
                        if (xbm?.RootChunk is ITexture it)
                        {
                            using var stream = new MemoryStream();
                            ModTools.ConvertRedClassToDdsStream(it, stream, out _, out var format, true);
                            stream.Position = 0;
                            var bmpSource = await ImageDecoder.RenderToBitmapImageDds(stream, format);
                            if (bmpSource != null)
                            {
                                if (bmpSource.CanFreeze && !bmpSource.IsFrozen)
                                    bmpSource.Freeze();
                                albedoBmp = BitmapSourceToBitmap(bmpSource);
                            }
                        }
                    }

                    // Normal
                    if (dictionary.TryGetValue("Normal", out var normObj) &&
                        normObj is CResourceReference<ITexture> normRef &&
                        normRef.DepotPath != ResourcePath.Empty)
                    {
                        var xbm = GetProjectOrDepotFile(normRef.DepotPath);
                        if (xbm?.RootChunk is ITexture it)
                        {
                            using var stream = new MemoryStream();
                            ModTools.ConvertRedClassToDdsStream(it, stream, out _, out var format, true);
                            stream.Position = 0;
                            var bmpSource = await ImageDecoder.RenderToBitmapImageDds(stream, format);
                            if (bmpSource != null)
                            {
                                if (bmpSource.CanFreeze && !bmpSource.IsFrozen)
                                    bmpSource.Freeze();
                                using var bmp = BitmapSourceToBitmap(bmpSource);

                                var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
                                var data = bmp.LockBits(rect, ImageLockMode.ReadWrite, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                                try
                                {
                                    unsafe
                                    {
                                        byte* ptr = (byte*)data.Scan0;
                                        int stride = data.Stride;
                                        for (int y = 0; y < bmp.Height; y++)
                                        {
                                            for (int x = 0; x < bmp.Width; x++)
                                            {
                                                int off = y * stride + x * 4;
                                                float nx = (ptr[off + 2] / 255f) * 2f - 1f;
                                                float ny = (ptr[off + 1] / 255f) * 2f - 1f;
                                                float nz = MathF.Sqrt(Math.Max(0f, 1f - nx * nx - ny * ny));
                                                ny = -ny;

                                                ptr[off + 2] = (byte)((nx * 0.5f + 0.5f) * 255f);
                                                ptr[off + 1] = (byte)((ny * 0.5f + 0.5f) * 255f);
                                                ptr[off + 0] = (byte)((nz * 0.5f + 0.5f) * 255f);
                                            }
                                        }
                                    }
                                }
                                finally { bmp.UnlockBits(data); }

                                SavePngAtomic(bmp, filename_bn);
                            }
                        }
                    }

                    // Roughness
                    if (dictionary.TryGetValue("Roughness", out var roughObj) &&
                        roughObj is CResourceReference<ITexture> roughRef &&
                        roughRef.DepotPath != ResourcePath.Empty)
                    {
                        var xbm = GetProjectOrDepotFile(roughRef.DepotPath);
                        if (xbm?.RootChunk is ITexture it)
                        {
                            using var stream = new MemoryStream();
                            ModTools.ConvertRedClassToDdsStream(it, stream, out _, out var format, true);
                            stream.Position = 0;
                            var bmpSource = await ImageDecoder.RenderToBitmapImageDds(stream, format);
                            if (bmpSource != null)
                            {
                                if (bmpSource.CanFreeze && !bmpSource.IsFrozen)
                                    bmpSource.Freeze();
                                using var rmBmp = BitmapSourceToBitmap(bmpSource);
                                SavePngAtomic(rmBmp, filename_rm);
                            }
                        }
                    }

                    if (albedoBmp != null)
                    {
                        ApplyBaseColorScale(albedoBmp, dictionary);
                    }

                    if (albedoBmp != null)
                    {
                        SavePngAtomic(albedoBmp, filename_bd);
                        albedoBmp.Dispose();
                    }
                }
                catch (Exception ex)
                {
                    Parent?.GetLoggerService()?.Warning($"[Nail] Failed: {ex.Message}");
                }
            }
            // === END NAILS ===

            #endregion

            #region diffuseMaps

        DiffuseMaps:

            // mesh_decal_wet_character: water droplets. DiffuseTexture is both
            // color and alpha mask; UVScale tiles it into fine drops.
            if (!File.Exists(filename_bd) &&
                material?.Instance is CMaterialInstance wetInst &&
                wetInst.BaseMaterial.DepotPath.GetResolvedText()?.Contains("mesh_decal_wet_character") == true &&
                dictionary.TryGetValue("DiffuseTexture", out var wetDiff) &&
                wetDiff is CResourceReference<ITexture> wetRef &&
                wetRef.DepotPath != ResourcePath.Empty)
            {
                try
                {
                    var wetXbm = GetProjectOrDepotFile(wetRef.DepotPath);
                    if (wetXbm?.RootChunk is ITexture wetIt)
                    {
                        using var wetStream = new MemoryStream();
                        ModTools.ConvertRedClassToDdsStream(wetIt, wetStream, out _, out var wetFmt, true);
                        wetStream.Position = 0;
                        var wetSrc = await ImageDecoder.RenderToBitmapImageDds(wetStream, wetFmt);
                        if (wetSrc != null)
                        {
                            if (wetSrc.CanFreeze && !wetSrc.IsFrozen)
                                wetSrc.Freeze();
                            using var srcBmp = BitmapSourceToBitmap(wetSrc);

                            float uvScaleX = 1f, uvScaleY = 1f;
                            if (dictionary.TryGetValue("UVScaleX", out var sx))
                                uvScaleX = Math.Max(1f, ReadFloat(sx));
                            if (dictionary.TryGetValue("UVScaleY", out var sy))
                                uvScaleY = Math.Max(1f, ReadFloat(sy));

                            int tilesX = (int)Math.Min(uvScaleX, 8);
                            int tilesY = (int)Math.Min(uvScaleY, 8);
                            int outW = srcBmp.Width * tilesX;
                            int outH = srcBmp.Height * tilesY;

                            using var tiled = new Bitmap(outW, outH, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                            using (var g = Graphics.FromImage(tiled))
                            {
                                for (int ty = 0; ty < tilesY; ty++)
                                    for (int tx = 0; tx < tilesX; tx++)
                                        g.DrawImage(srcBmp, tx * srcBmp.Width, ty * srcBmp.Height);
                            }

                            // Use luminance as alpha (droplet coverage)
                            var rect = new Rectangle(0, 0, outW, outH);
                            var data = tiled.LockBits(rect, ImageLockMode.ReadWrite, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                            try
                            {
                                unsafe
                                {
                                    byte* ptr = (byte*)data.Scan0;
                                    int stride = data.Stride;
                                    for (int y = 0; y < outH; y++)
                                        for (int x = 0; x < outW; x++)
                                        {
                                            int off = y * stride + x * 4;
                                            float lum = (ptr[off + 2] * 0.3f + ptr[off + 1] * 0.59f + ptr[off] * 0.11f) / 255f;
                                            ptr[off + 3] = (byte)(lum * 255f);
                                        }
                                }
                            }
                            finally { tiled.UnlockBits(data); }

                            SavePngAtomic(tiled, filename_bd);
                        }
                    }
                }
                catch { /* best-effort */ }
            }

            // Hair / cap already baked filename_bd (gradient + mask). Don't overwrite with
            // a template-default DiffuseTexture placeholder (grey.xbm → solid gray).
            if (!File.Exists(filename_bd) &&
                dictionary.TryGetValue("DiffuseTexture", out var diffuse) &&
                diffuse is CResourceReference<ITexture> crrd)
            {
                var xbm = GetProjectOrDepotFile(crrd.DepotPath);
                if (xbm?.RootChunk is ITexture it)
                {
                    try
                    {
                        using var pngStream = new MemoryStream();
                        ModTools.ConvertRedClassToDdsStream(it, pngStream, out _, out var fmt, true);
                        pngStream.Position = 0;
                        var bmpSource = await ImageDecoder.RenderToBitmapImageDds(pngStream, fmt);
                        if (bmpSource != null)
                        {
                            if (bmpSource.CanFreeze && !bmpSource.IsFrozen)
                                bmpSource.Freeze();
                            var raw = BitmapSourceToBitmap(bmpSource);
                            var bmp = ExpandPlaceholder(raw);
                            // ExpandPlaceholder disposes raw when it replaces it
                            bool expanded = !ReferenceEquals(bmp, raw);

                            // DiffuseColor tint (mesh_decal). Preserve alpha — decals use it for coverage.
                            if (dictionary.TryGetValue("DiffuseColor", out var dcObj) && dcObj is CColor dc)
                            {
                                float dr = dc.Red / 255f, dg = dc.Green / 255f, db = dc.Blue / 255f;
                                if (dr < 0.99f || dg < 0.99f || db < 0.99f)
                                {
                                    var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
                                    var data = bmp.LockBits(rect, ImageLockMode.ReadWrite, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                                    try
                                    {
                                        unsafe
                                        {
                                            byte* ptr = (byte*)data.Scan0;
                                            int stride = data.Stride;
                                            for (int y = 0; y < bmp.Height; y++)
                                                for (int x = 0; x < bmp.Width; x++)
                                                {
                                                    int off = y * stride + x * 4;
                                                    ptr[off + 0] = (byte)(ptr[off + 0] * db);
                                                    ptr[off + 1] = (byte)(ptr[off + 1] * dg);
                                                    ptr[off + 2] = (byte)(ptr[off + 2] * dr);
                                                }
                                        }
                                    }
                                    finally { bmp.UnlockBits(data); }
                                }
                            }

                            // Mesh decals (stitches, zipper, etc.): coverage is often in MaskTexture.r.
                            // Multiply it into PNG alpha so IsTransparent doesn't punch holes.
                            await ApplyMaskCoverageToAlpha(bmp, dictionary);
                            DilateColorIntoTransparent(bmp);

                            SavePngAtomic(bmp, filename_bd);
                            bmp.Dispose();
                            if (!expanded)
                                raw.Dispose();
                        }
                    }
                    catch { /* best-effort */ }
                }
            }

            if (dictionary.TryGetValue("ParalaxTexture", out var paralax) &&
                paralax is CResourceReference<ITexture> crrp)
            {
                var xbm = GetProjectOrDepotFile(crrp.DepotPath);
                if (xbm?.RootChunk is not ITexture it)
                {
                    goto NormalMaps;
                }

                // PNG only — no DDS cache
                try
                {
                    using var pngStream = new MemoryStream();
                    ModTools.ConvertRedClassToDdsStream(it, pngStream, out _, out var fmt, true);
                    pngStream.Position = 0;
                    var bmpSource = await ImageDecoder.RenderToBitmapImageDds(pngStream, fmt);
                    if (bmpSource != null)
                    {
                        if (bmpSource.CanFreeze && !bmpSource.IsFrozen)
                            bmpSource.Freeze();
                        using var bmp = BitmapSourceToBitmap(bmpSource);
                        SavePngAtomic(bmp, filename_bd);
                    }
                }
                catch { /* best-effort */ }
            }

            if (dictionary.TryGetValue("BaseColor", out var baseColorTex) &&
                baseColorTex is CResourceReference<ITexture> crrbc)
            {
                var xbm = GetProjectOrDepotFile(crrbc.DepotPath);
                if (xbm?.RootChunk is not ITexture it)
                {
                    goto NormalMaps;
                }

                // PNG only for preview
                try
                {
                    using var pngStream = new MemoryStream();
                    ModTools.ConvertRedClassToDdsStream(it, pngStream, out _, out var fmt, true);
                    pngStream.Position = 0;
                    var bmpSource = await ImageDecoder.RenderToBitmapImageDds(pngStream, fmt);
                    if (bmpSource != null)
                    {
                        if (bmpSource.CanFreeze && !bmpSource.IsFrozen)
                            bmpSource.Freeze();
                        using var bmp = BitmapSourceToBitmap(bmpSource);

                        // BaseColorScale (e.g. nails use 0,0,0 for black)
                        ApplyBaseColorScale(bmp, dictionary);

                        // Vegetation: leaves recolored by the color gradient of their foliage profile
                        if (ApplyFoliageProfileTint(bmp, material, dictionary))
                        {
                            try
                            { File.WriteAllText(filename_bd + ".foliage", string.Empty); }
                            catch { /* ignore */ }
                        }

                        // Opaque vegetation (trunks, bark): the diffuse alpha is not coverage.
                        if (IsOpaqueSpeedTree(material))
                        {
                            var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
                            var data = bmp.LockBits(rect, ImageLockMode.ReadWrite, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                            try
                            {
                                unsafe
                                {
                                    byte* ptr = (byte*)data.Scan0;
                                    int stride = data.Stride;
                                    for (int y = 0; y < bmp.Height; y++)
                                        for (int x = 0; x < bmp.Width; x++)
                                            ptr[y * stride + x * 4 + 3] = 255;
                                }
                            }
                            finally { bmp.UnlockBits(data); }

                            try
                            { File.WriteAllText(filename_bd + ".opaque", string.Empty); }
                            catch { /* ignore */ }
                        }

                        // Cutout (chains, fences): hard alpha clip.
                        // Binary alpha so soft edges don't halo on the body.
                        bool isChain = material?.Name?.Contains("chain", StringComparison.OrdinalIgnoreCase) == true;
                        if (isChain || dictionary.ContainsKey("AlphaThreshold"))
                        {
                            byte threshByte = 128;
                            if (dictionary.TryGetValue("AlphaThreshold", out var atObj))
                            {
                                float t = ReadFloat(atObj);
                                if (t > 0.001f && t < 0.99f)
                                    threshByte = (byte)(t * 255f);
                            }

                            var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
                            var data = bmp.LockBits(rect, ImageLockMode.ReadWrite, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                            try
                            {
                                unsafe
                                {
                                    byte* ptr = (byte*)data.Scan0;
                                    int stride = data.Stride;
                                    for (int y = 0; y < bmp.Height; y++)
                                        for (int x = 0; x < bmp.Width; x++)
                                        {
                                            int off = y * stride + x * 4;
                                            ptr[off + 3] = ptr[off + 3] >= threshByte ? (byte)255 : (byte)0;
                                        }
                                }
                            }
                            finally { bmp.UnlockBits(data); }

                            // Give the cut-away pixels the color of the nearest visible ones,
                            // so texture filtering at the edge does not pull in a dark/light fringe.
                            DilateColorIntoTransparent(bmp);
                        }

                        SavePngAtomic(bmp, filename_bd);
                    }
                }
                catch
                {

                }
            }

            // AdTexture (billboards / screens) → albedo. Skip Emissive/EmissiveMask for
            // regular decals so we don't overwrite the DiffuseTexture bake with a placeholder.
            if (!File.Exists(filename_bd) &&
                dictionary.TryGetValue("AdTexture", out var adTex) &&
                adTex is CResourceReference<ITexture> adRef &&
                adRef.DepotPath != ResourcePath.Empty)
            {
                var xbm = GetProjectOrDepotFile(adRef.DepotPath);
                if (xbm?.RootChunk is ITexture adIt)
                {
                    try
                    {
                        using var pngStream = new MemoryStream();
                        ModTools.ConvertRedClassToDdsStream(adIt, pngStream, out _, out var adFmt, true);
                        pngStream.Position = 0;
                        var bmpSource = await ImageDecoder.RenderToBitmapImageDds(pngStream, adFmt);
                        if (bmpSource != null)
                        {
                            if (bmpSource.CanFreeze && !bmpSource.IsFrozen)
                                bmpSource.Freeze();
                            var raw = BitmapSourceToBitmap(bmpSource);
                            var bmp = ExpandPlaceholder(raw);
                            SavePngAtomic(bmp, filename_bd);
                            bmp.Dispose();
                        }
                    }
                    catch (Exception ex)
                    {
                        Parent?.GetLoggerService()?.Warning($"[Emissive] AdTexture failed: {ex.Message}");
                    }
                }
            }
            #endregion

        NormalMaps:

            if (File.Exists(filename_bn))
            {
                goto SkipNormals;
            }

            // Extract normals for decals and metal_base; multilayer bake handles the rest
            var matKind = ClassifyMaterialFor(material?.Name, material);
            bool isMetalBaseMat = GetTemplateFileName(material).StartsWith("metal_base", StringComparison.Ordinal) ||
                                  material?.Name?.Contains("chain", StringComparison.OrdinalIgnoreCase) == true ||
                                  material?.Name?.Contains("metal_base", StringComparison.OrdinalIgnoreCase) == true;
            if (!Has(matKind, MaterialKind.Decal) && !isMetalBaseMat && !IsSpeedTreeMaterial(material))
            {
                goto SkipNormals;
            }

            // Decals / metal_base use "Normal" or "NormalTexture"
            object? normalRaw = null;
            if (dictionary.TryGetValue("NormalTexture", out var normalTex))
                normalRaw = normalTex;
            else if (dictionary.TryGetValue("Normal", out var normalObj))
                normalRaw = normalObj;

            if (normalRaw is CResourceReference<ITexture> decalNormalRef &&
                decalNormalRef.DepotPath != ResourcePath.Empty)
            {
                var xbm = GetProjectOrDepotFile(decalNormalRef.DepotPath);
                if (xbm?.RootChunk is ITexture it)
                {
                    try
                    {
                        using var stream = new MemoryStream();
                        ModTools.ConvertRedClassToDdsStream(it, stream, out _, out var fmt, true);
                        stream.Position = 0;

                        var bmpSrc = await ImageDecoder.RenderToBitmapImageDds(stream, fmt);
                        if (bmpSrc != null)
                        {
                            if (bmpSrc.CanFreeze && !bmpSrc.IsFrozen)
                                bmpSrc.Freeze();
                            var raw = BitmapSourceToBitmap(bmpSrc);
                            var bmp = ExpandPlaceholder(raw);
                            bool expanded = !ReferenceEquals(bmp, raw);

                            // Same as nails: reconstruct Z into B, flip Y → blue normal
                            var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
                            var data = bmp.LockBits(rect, ImageLockMode.ReadWrite, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                            try
                            {
                                unsafe
                                {
                                    byte* ptr = (byte*)data.Scan0;
                                    int stride = data.Stride;
                                    for (int y = 0; y < bmp.Height; y++)
                                        for (int x = 0; x < bmp.Width; x++)
                                        {
                                            int off = y * stride + x * 4;
                                            float nx = (ptr[off + 2] / 255f) * 2f - 1f;
                                            float ny = (ptr[off + 1] / 255f) * 2f - 1f;
                                            float nz = MathF.Sqrt(Math.Max(0f, 1f - nx * nx - ny * ny));
                                            ny = -ny;

                                            ptr[off + 2] = (byte)((nx * 0.5f + 0.5f) * 255f);
                                            ptr[off + 1] = (byte)((ny * 0.5f + 0.5f) * 255f);
                                            ptr[off + 0] = (byte)((nz * 0.5f + 0.5f) * 255f);
                                        }
                                }
                            }
                            finally { bmp.UnlockBits(data); }

                            SavePngAtomic(bmp, filename_bn);
                            bmp.Dispose();
                            if (!expanded)
                                raw.Dispose();
                        }
                    }
                    catch
                    {
                        // best-effort
                    }
                }
            }

            // Bake RM if decal, zipper/stitch, or explicit roughness/metalness textures exist.
            bool needsRm = Has(matKind, MaterialKind.Decal) ||
                           material?.Name?.Contains("zipper", StringComparison.OrdinalIgnoreCase) == true ||
                           material?.Name?.Contains("stitch", StringComparison.OrdinalIgnoreCase) == true ||
                           dictionary.ContainsKey("RoughnessTexture") ||
                           dictionary.ContainsKey("Roughness") ||
                           dictionary.ContainsKey("MetalnessTexture") ||
                           dictionary.ContainsKey("Metalness");
            if (needsRm && !File.Exists(filename_rm))
            {
                try
                {
                    Bitmap? roughBmp = null;
                    Bitmap? metalBmp = null;

                    async Task<Bitmap?> LoadRef(string key)
                    {
                        if (!dictionary.TryGetValue(key, out var obj) ||
                            obj is not CResourceReference<ITexture> r ||
                            r.DepotPath == ResourcePath.Empty)
                            return null;
                        var xbm = GetProjectOrDepotFile(r.DepotPath);
                        if (xbm?.RootChunk is not ITexture itx)
                            return null;
                        using var stream = new MemoryStream();
                        ModTools.ConvertRedClassToDdsStream(itx, stream, out _, out var fmt, true);
                        stream.Position = 0;
                        var src = await ImageDecoder.RenderToBitmapImageDds(stream, fmt);
                        if (src == null)
                            return null;
                        if (src.CanFreeze && !src.IsFrozen)
                            src.Freeze();
                        return ExpandPlaceholder(BitmapSourceToBitmap(src));
                    }

                    if (dictionary.TryGetValue("RoughnessTexture", out _))
                        roughBmp = await LoadRef("RoughnessTexture");
                    if (dictionary.TryGetValue("MetalnessTexture", out _))
                        metalBmp = await LoadRef("MetalnessTexture");

                    // Canvas size: prefer real MetalnessTexture, ignore tiny placeholders (≤32)
                    const int placeholderMax = 32;
                    bool metalIsReal = metalBmp != null && metalBmp.Width > placeholderMax && metalBmp.Height > placeholderMax;
                    bool roughIsReal = roughBmp != null && roughBmp.Width > placeholderMax && roughBmp.Height > placeholderMax;

                    int w, h;
                    if (metalIsReal)
                    {
                        w = metalBmp!.Width;
                        h = metalBmp.Height;
                    }
                    else if (roughIsReal)
                    {
                        w = roughBmp!.Width;
                        h = roughBmp.Height;
                    }
                    else
                    {
                        // Both placeholders or missing — try DiffuseTexture size so cyberware keeps detail
                        w = Math.Max(roughBmp?.Width ?? 1, metalBmp?.Width ?? 1);
                        h = Math.Max(roughBmp?.Height ?? 1, metalBmp?.Height ?? 1);
                        if (dictionary.TryGetValue("DiffuseTexture", out var diffObj) &&
                            diffObj is CResourceReference<ITexture> diffRef &&
                            diffRef.DepotPath != ResourcePath.Empty)
                        {
                            var diffXbm = GetProjectOrDepotFile(diffRef.DepotPath);
                            if (diffXbm?.RootChunk is ITexture diffIt)
                            {
                                var redImg = RedImage.FromRedClass(diffIt);
                                if (redImg != null && redImg.Metadata.Width > placeholderMax)
                                {
                                    w = (int)redImg.Metadata.Width;
                                    h = (int)redImg.Metadata.Height;
                                }
                            }
                        }
                    }


                    if (roughBmp != null || metalBmp != null || w > 1)
                    {
                        // mesh_decal: result = texture * scale + bias (matches template / addon)
                        static float ReadScalar(Dictionary<string, object> dict, string key, float fallback)
                        {
                            if (!dict.TryGetValue(key, out var obj))
                                return fallback;
                            if (obj is CFloat cf)
                                return (float)cf;
                            if (obj is float f)
                                return f;
                            if (obj is double d)
                                return (float)d;
                            return fallback;
                        }
                        float roughScale = ReadScalar(dictionary, "RoughnessScale", 1f);
                        float roughBias = ReadScalar(dictionary, "RoughnessBias", 0f);
                        float metalScale = ReadScalar(dictionary, "MetalnessScale", 1f);
                        float metalBias = ReadScalar(dictionary, "MetalnessBias", 0f);

                        using var rm = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);

                        Bitmap? roughScaled = roughBmp;
                        Bitmap? metalScaled = metalBmp;
                        if (roughBmp != null && (roughBmp.Width != w || roughBmp.Height != h))
                        {
                            roughScaled = new Bitmap(w, h);
                            using (var g = Graphics.FromImage(roughScaled))
                                g.DrawImage(roughBmp, 0, 0, w, h);
                        }
                        if (metalBmp != null && (metalBmp.Width != w || metalBmp.Height != h))
                        {
                            metalScaled = new Bitmap(w, h);
                            using (var g = Graphics.FromImage(metalScaled))
                                g.DrawImage(metalBmp, 0, 0, w, h);
                        }

                        var rect = new Rectangle(0, 0, w, h);
                        var rmData = rm.LockBits(rect, ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                        BitmapData? rData = roughScaled?.LockBits(rect, ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                        BitmapData? mData = metalScaled?.LockBits(rect, ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                        try
                        {
                            unsafe
                            {
                                byte* rmPtr = (byte*)rmData.Scan0;
                                byte* rPtr = rData != null ? (byte*)rData.Scan0 : null;
                                byte* mPtr = mData != null ? (byte*)mData.Scan0 : null;
                                int rmStride = rmData.Stride;
                                int rStride = rData?.Stride ?? 0;
                                int mStride = mData?.Stride ?? 0;
                                for (int y = 0; y < h; y++)
                                {
                                    for (int x = 0; x < w; x++)
                                    {
                                        int o = y * rmStride + x * 4;
                                        // Roughness: G channel * scale + bias (default 0.5)
                                        float rough = 0.5f;
                                        if (rPtr != null)
                                            rough = rPtr[y * rStride + x * 4 + 1] / 255f;
                                        rough = Math.Clamp(rough * roughScale + roughBias, 0f, 1f);
                                        // Metalness: B channel * scale + bias (default 0)
                                        float metal = 0f;
                                        if (mPtr != null)
                                            metal = mPtr[y * mStride + x * 4 + 0] / 255f;
                                        metal = Math.Clamp(metal * metalScale + metalBias, 0f, 1f);
                                        rmPtr[o + 0] = (byte)(metal * 255f); // B metal
                                        rmPtr[o + 1] = (byte)(rough * 255f); // G rough
                                        rmPtr[o + 2] = 0;
                                        rmPtr[o + 3] = 255;
                                    }
                                }
                            }
                        }
                        finally
                        {
                            rm.UnlockBits(rmData);
                            if (rData != null)
                                roughScaled!.UnlockBits(rData);
                            if (mData != null)
                                metalScaled!.UnlockBits(mData);
                        }

                        SavePngAtomic(rm, filename_rm);
                        if (roughScaled != roughBmp)
                            roughScaled?.Dispose();
                        if (metalScaled != metalBmp)
                            metalScaled?.Dispose();
                        roughBmp?.Dispose();
                        metalBmp?.Dispose();
                    }
                }
                catch (Exception ex)
                {
                    Parent?.GetLoggerService()?.Warning($"[Decal] RM bake failed: {ex.Message}");
                }
            }

            #region skipNormals

        SkipNormals:
            // Remove zero-size files left by materials without real textures (e.g. splineModeling fallback)
            foreach (var f in new[] { filename_bd, filename_bn, filename_rm })
            {
                try
                {
                    if (File.Exists(f) && new FileInfo(f).Length == 0)
                        File.Delete(f);
                }
                catch { /* ignore */ }
            }

            #endregion

            // mesh_decal UV transform, flipbook frame and coverage (contrast, secondary mask).
            if (material != null && IsUvTransformedDecal(material))
            {
                await PostProcessMeshDecalMaps(material, dictionary, filename_bd, filename_bn, filename_rm);
            }

            // Record what this bake read, so the next pass can skip it if nothing changed.
            WriteBakeDependencies(depsPath, valuesStamp, bakeResolution, filename_bd, filename_bn, filename_rm, emissivePng);
        }
        catch (Exception ex)
        {
            Parent?.GetLoggerService().Error($"Failed to load material '{material?.Name}': {ex.Message}");
        }
        finally
        {
            EndDependencyTracking();
        }
    }

    /** Set default roughness values for material */
    private static void adjustRoughness(Dictionary<string, object> dictionary, Material material)
    {
        material.Values = dictionary;

        if (dictionary.TryGetValue("Metalness", out var metalness) && metalness is CResourceReference<ITexture> metalTexture)
        {
            var metalPath = metalTexture.DepotPath.GetResolvedText() ?? "";
            if (metalPath.Contains("black", StringComparison.OrdinalIgnoreCase))
                material.Metalness = 0;
            else if (metalPath.Contains("white", StringComparison.OrdinalIgnoreCase))
                material.Metalness = 1;
            else if (metalPath.Contains("grey", StringComparison.OrdinalIgnoreCase) || metalPath.Contains("gray", StringComparison.OrdinalIgnoreCase))
                material.Metalness = 0.5f;
        }

        if (dictionary.TryGetValue("MetalnessScale", out var metalnessScale))
        {
            material.Metalness = ReadFloat(metalnessScale);
        }

        if (dictionary.TryGetValue("Roughness", out var roughness) && roughness is CResourceReference<ITexture> roughTexture)
        {
            var roughPath = roughTexture.DepotPath.GetResolvedText() ?? "";
            if (roughPath.Contains("black", StringComparison.OrdinalIgnoreCase))
                material.Roughness = 0;
            else if (roughPath.Contains("white", StringComparison.OrdinalIgnoreCase))
                material.Roughness = 1;
            else if (roughPath.Contains("grey", StringComparison.OrdinalIgnoreCase) || roughPath.Contains("gray", StringComparison.OrdinalIgnoreCase))
                material.Roughness = 0.5f;
        }

        if (dictionary.TryGetValue("RoughnessScale", out var roughnessScale))
        {
            material.Roughness = ReadFloat(roughnessScale);
        }
    }

    public byte ToBlue(byte r, byte g)
    {
        float x = r / 255f * 2f - 1f;
        float y = g / 255f * 2f - 1f;
        float z2 = 1f - x * x - y * y;
        float z = z2 > 0f ? MathF.Sqrt(z2) : 0f;
        return (byte)Math.Clamp(Math.Round((z + 1f) / 2f * 255f), 0, 255);
    }

    /// <summary>
    /// Blender mask_mixer: safeC = max(c,1e-5), burn = mask+mb-1,
    /// mixed = lerp(burn, mask, safeC), out = saturate(mixed / safeC).
    /// contrast=0 thresholds the microblend pattern.
    /// </summary>
    /// <summary>The engine's default microblend (the placeholder default .mlsetup files use).</summary>
    private static readonly ResourcePath s_defaultMicroblend = @"base\surfaces\microblends\default.xbm";

    /// <summary>
    /// A layer's microblend, or the default one when its path leads nowhere (missing file, not
    /// a texture): without any the mask mixer divides the bare mask by the contrast and the
    /// layer spreads with hard edges. An empty path stays empty.
    /// </summary>
    private ResourcePath MicroblendOrDefault(ResourcePath path, string? context = null)
    {
        if (path == ResourcePath.Empty || GetProjectOrDepotFile(path)?.RootChunk is ITexture)
        {
            return path;
        }

        // "none" is how a setup says it has no microblend of its own: the default one, quietly
        if (!string.Equals(path.GetResolvedText(), "none", StringComparison.OrdinalIgnoreCase))
        {
            WarnMissingFile("microblend", path, (context ?? "") + " - using the default microblend");
        }

        return GetProjectOrDepotFile(s_defaultMicroblend)?.RootChunk is ITexture ? s_defaultMicroblend : path;
    }

    private static float ApplyMicroblendContrast(float mask, float mbAlpha, float contrast)
    {
        var safeC = Math.Max(contrast, 1e-5f);
        var burn = mask + mbAlpha - 1f;
        var mixed = burn + ((mask - burn) * safeC);
        return Math.Clamp(mixed / safeC, 0f, 1f);
    }

    /// <summary>
    /// Override entry for a layer: the entry named by the layer; if the template has no
    /// entry of that name, the entry named by the template's defaultOverrides (the variant
    /// the template itself uses by default); otherwise none (caller uses white / 1 / identity).
    /// Names are matched exactly ("null", "None" and "null_null" are different names).
    /// The Blender addon stops at the first step; the defaultOverrides step follows the
    /// template's own default selection.
    /// </summary>
    static T? FindOverride<T>(IList<T>? list, CName key, CName? defaultKey, Func<T, CName> nameOf) where T : class
    {
        if (list == null)
        {
            return null;
        }

        foreach (var item in list)
        {
            if (item != null && nameOf(item) == key)
            {
                return item;
            }
        }

        if (defaultKey is { } fallback && fallback != CName.Empty && fallback != key)
        {
            foreach (var item in list)
            {
                if (item != null && nameOf(item) == fallback)
                {
                    return item;
                }
            }
        }

        return null;
    }


    /// <summary>
    /// Reads levels (scale, offset) from an override list with proper null-key fallback.
    /// Returns identity (1, 0) when nothing is found.
    /// Works with CArrayFixedSize<CFloat> (or any type with Count + indexer castable to float).
    /// </summary>
    static void TryGetLevels<T>(IList<T>? list, CName key, CName? defaultKey, Func<T, CName> nameOf, Func<T, object?> getVec,
                                 out float scale, out float offset) where T : class
    {
        scale = 1f;
        offset = 0f;

        // Layer's entry, then the template's default entry, otherwise identity (1, 0).
        var ov = FindOverride(list, key, defaultKey, nameOf);
        if (ov == null)
            return;

        var vecObj = getVec(ov);
        if (vecObj is System.Collections.IList vec && vec.Count >= 2)
        {
            scale = ToFloat(vec[0]);
            offset = ToFloat(vec[1]);
        }

        static float ToFloat(object? o)
        {
            if (o == null)
                return 0f;
            if (o is CFloat cf)
                return (float)cf;
            if (o is float f)
                return f;
            if (o is double d)
                return (float)d;
            if (o is int i)
                return i;
            if (o is IConvertible ic)
                return Convert.ToSingle(ic);
            return 0f;
        }
    }

    /// <summary>A float parameter of a material: its own values, then up its instance chain.</summary>
    /// <summary>
    /// A decal's NormalAlpha as set in it or the .mi it is based on (1 where none sets it: the normal stays as it was).
    /// </summary>
    private float DecalNormalAlpha(string name)
    {
        if (!TryGetRawMaterial(name, out var raw) || raw == null)
        {
            return 1f;
        }

        if (raw.Values?.TryGetValue("NormalAlpha", out var own) == true && own != null)
        {
            return ReadFloat(own);
        }

        var current = raw.Instance as CMaterialInstance;
        for (var depth = 0; current != null && depth < 8; depth++)
        {
            foreach (var pair in current.Values)
            {
                if (pair.Key.ToString() == "NormalAlpha")
                {
                    return ReadFloat(pair.Value);
                }
            }

            current = current.BaseMaterial.DepotPath == ResourcePath.Empty
                ? null
                : GetProjectOrDepotFile(current.BaseMaterial.DepotPath)?.RootChunk as CMaterialInstance;
        }

        return 1f;
    }

    private float? FindMaterialFloat(Material? material, string key) =>
        material != null && FindMaterialValue(material, key) is { } value ? ReadFloat(value) : null;

    /// <summary>
    /// A parameter of a material: its own values, then up its instance chain, then the default
    /// the chain's template (.mt / .remt) declares for it (unless templateDefault is false: only
    /// what the material or a .mi it is based on sets).
    /// </summary>
    private object? FindMaterialValue(Material material, string key, bool templateDefault = true)
    {
        if (material.Values.TryGetValue(key, out var own) && own != null)
        {
            return own;
        }

        var current = material.Instance as CMaterialInstance;
        for (var depth = 0; current != null && depth < 8; depth++)
        {
            foreach (var pair in current.Values)
            {
                if (pair.Key.ToString() == key)
                {
                    return pair.Value;
                }
            }

            if (current.BaseMaterial.DepotPath == ResourcePath.Empty)
            {
                break;
            }

            switch (GetProjectOrDepotFile(current.BaseMaterial.DepotPath)?.RootChunk)
            {
                case CMaterialInstance next:
                    current = next;
                    break;
                case CMaterialTemplate template:
                    return templateDefault ? TemplateDefault(template, key) : null;
                default:
                    return null;
            }
        }

        return null;
    }

    /// <summary>
    /// The default a material template declares for a parameter. Scalars carry their range too
    /// (what the editor shows as "min..max"); the default is kept inside it.
    /// </summary>
    private static object? TemplateDefault(CMaterialTemplate template, string key)
    {
        if (template.Parameters == null)
        {
            return null;
        }

        foreach (var list in template.Parameters)
        {
            if (list == null)
            {
                continue;
            }

            foreach (var handle in list)
            {
                if (handle?.GetValue() is not CMaterialParameter parameter || parameter.ParameterName.ToString() != key)
                {
                    continue;
                }

                switch (parameter)
                {
                    case CMaterialParameterScalar scalar:
                        float value = scalar.Scalar, min = scalar.Min, max = scalar.Max;
                        return (CFloat)(min < max ? Math.Clamp(value, min, max) : value);
                    case CMaterialParameterColor color:
                        return color.Color;
                    case CMaterialParameterVector vector:
                        return vector.Vector;
                    case CMaterialParameterTexture texture when texture.Texture.DepotPath != ResourcePath.Empty:
                        return texture.Texture;
                    default:
                        return null;
                }
            }
        }

        return null;
    }

    /// <summary>Linear 0..1 RGB of a Color / Vector4 material value.</summary>
    private static SharpDX.Vector3? ReadColor(object? obj) => obj switch
    {
        CColor c => new SharpDX.Vector3(c.Red / 255f, c.Green / 255f, c.Blue / 255f),
        Vector4 v => new SharpDX.Vector3(v.X, v.Y, v.Z),
        _ => null,
    };

    /// <summary>Glass material → mean red of its Roughness texture (filled when materials are generated).</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, float> _glassRoughnessMean = new();

    /// <summary>The value of a solid placeholder texture (white / gray / black), or null for a real one.</summary>
    private static float? PlaceholderTextureValue(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        var file = Path.GetFileNameWithoutExtension(path.Replace('/', '\\'));
        return file.ToLowerInvariant() switch
        {
            "white" or "small_white" => 1f,
            "black" or "small_black" => 0f,
            "grey" or "gray" or "small_grey" => 0.5f,
            _ => null,
        };
    }

    /// <summary>Mean of a bitmap's red channel, 0..1 (sampled on a grid for big textures).</summary>
    private static float MeanRed(Bitmap bmp)
    {
        var step = Math.Max(1, Math.Max(bmp.Width, bmp.Height) / 128);
        double sum = 0;
        var count = 0;
        for (var y = 0; y < bmp.Height; y += step)
        {
            for (var x = 0; x < bmp.Width; x += step)
            {
                sum += bmp.GetPixel(x, y).R;
                count++;
            }
        }

        return count == 0 ? 0.5f : (float)(sum / count / 255.0);
    }

    private static float ReadFloat(object? obj)
    {
        if (obj is CFloat cf)
            return (float)cf;
        if (obj is float f)
            return f;
        if (obj is double d)
            return (float)d;
        if (obj is int i)
            return i;
        if (obj is CInt32 ci)
            return (int)ci;
        if (obj is string s && float.TryParse(s, out var parsed))
            return parsed;
        return 0f;
    }

    private static float Lerp(float a, float b, float t) => a + ((b - a) * t);

    private static Bitmap BitmapSourceToBitmap(BitmapSource src)
    {
        if (src.CanFreeze && !src.IsFrozen)
        {
            src.Freeze();
        }

        return CopyFrozenToGdi(src);
    }

    private static Bitmap CopyFrozenToGdi(BitmapSource src)
    {
        var w = src.PixelWidth;
        var h = src.PixelHeight;
        if (w <= 0 || h <= 0)
            return new Bitmap(1, 1, System.Drawing.Imaging.PixelFormat.Format32bppArgb);

        var stride = w * 4;
        var bits = new byte[stride * h];

        if (src.Format != PixelFormats.Bgra32)
        {
            var conv = new FormatConvertedBitmap();
            conv.BeginInit();
            conv.Source = src;
            conv.DestinationFormat = PixelFormats.Bgra32;
            conv.EndInit();
            if (conv.CanFreeze)
            {
                conv.Freeze();
            }

            conv.CopyPixels(bits, stride, 0);
        }
        else
        {
            src.CopyPixels(bits, stride, 0);
        }

        var bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly,
            System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            Marshal.Copy(bits, 0, data.Scan0, bits.Length);
        }
        finally
        {
            bmp.UnlockBits(data);
        }

        return bmp;
    }

    private async Task<Bitmap?> LoadTextureAsBitmap(ResourcePath depotPath)
    {
        if (depotPath == ResourcePath.Empty)
        {
            return null;
        }

        try
        {
            var file = GetProjectOrDepotFile(depotPath);
            if (file?.RootChunk is not ITexture it)
            {
                WarnMissingFile("texture", depotPath);
                return null;
            }

            using var stream = new MemoryStream();
            ModTools.ConvertRedClassToDdsStream(it, stream, out _, out var format, true);
            stream.Position = 0;

            var bmpSource = await ImageDecoder.RenderToBitmapImageDds(stream, format);
            if (bmpSource == null)
            {
                return null;
            }

            if (bmpSource.CanFreeze && !bmpSource.IsFrozen)
            {
                bmpSource.Freeze();
            }

            return ExpandPlaceholder(BitmapSourceToBitmap(bmpSource));
        }
        catch (Exception ex)
        {
            _loggerService.Warning($"Failed to load microblend/texture {depotPath}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Edge padding: fills the RGB of fully transparent pixels with the average color of
    /// their visible neighbors, growing outward a few pixels per pass. Alpha is untouched.
    /// Bilinear filtering and mipmaps then blend the edge with the object's own color
    /// instead of whatever the transparent area held (usually black), which showed as a
    /// fringe or "trail" around cut-out shapes.
    /// </summary>
    private static void DilateColorIntoTransparent(Bitmap bmp, int passes = 8)
    {
        int w = bmp.Width, h = bmp.Height;
        if (w < 2 || h < 2)
            return;

        var rect = new Rectangle(0, 0, w, h);
        var data = bmp.LockBits(rect, ImageLockMode.ReadWrite, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            var stride = data.Stride;
            var pixels = new byte[stride * h];
            Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);

            // filled[i]: pixel has a usable color (visible, or filled in an earlier pass)
            var filled = new bool[w * h];
            var any = false;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    var visible = pixels[y * stride + x * 4 + 3] > 0;
                    filled[y * w + x] = visible;
                    any |= !visible;
                }

            if (!any)
                return;

            var next = new List<(int Index, byte B, byte G, byte R)>();
            for (var pass = 0; pass < passes; pass++)
            {
                next.Clear();
                for (int y = 0; y < h; y++)
                {
                    for (int x = 0; x < w; x++)
                    {
                        if (filled[y * w + x])
                            continue;

                        int sb = 0, sg = 0, sr = 0, n = 0;
                        for (int dy = -1; dy <= 1; dy++)
                        {
                            var ny = y + dy;
                            if (ny < 0 || ny >= h)
                                continue;
                            for (int dx = -1; dx <= 1; dx++)
                            {
                                var nx = x + dx;
                                if (nx < 0 || nx >= w || !filled[ny * w + nx])
                                    continue;
                                var o = ny * stride + nx * 4;
                                sb += pixels[o];
                                sg += pixels[o + 1];
                                sr += pixels[o + 2];
                                n++;
                            }
                        }

                        if (n > 0)
                            next.Add((y * w + x, (byte)(sb / n), (byte)(sg / n), (byte)(sr / n)));
                    }
                }

                if (next.Count == 0)
                    break;

                foreach (var (index, b, g, r) in next)
                {
                    var o = (index / w) * stride + (index % w) * 4;
                    pixels[o] = b;
                    pixels[o + 1] = g;
                    pixels[o + 2] = r;
                    filled[index] = true;
                }
            }

            Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }

    /// <summary>
    /// Bake Blender Mapping (Point): out = uv * scale + location, with wrap.
    /// Used by glass UvTiling/UvOffset and *TileAndOffset vectors.
    /// </summary>
    private static Bitmap ApplyUvTileOffset(Bitmap src, float tileX, float tileY, float offX, float offY)
    {
        if (Math.Abs(tileX - 1f) < 0.001f && Math.Abs(tileY - 1f) < 0.001f
            && Math.Abs(offX) < 0.001f && Math.Abs(offY) < 0.001f)
            return src;

        tileX = Math.Clamp(tileX, 0.05f, 16f);
        tileY = Math.Clamp(tileY, 0.05f, 16f);
        int w = src.Width, h = src.Height;
        var dst = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);

        var srcRect = new Rectangle(0, 0, w, h);
        var srcData = src.LockBits(srcRect, ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var dstData = dst.LockBits(srcRect, ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            unsafe
            {
                byte* sp = (byte*)srcData.Scan0;
                byte* dp = (byte*)dstData.Scan0;
                int sStride = srcData.Stride;
                int dStride = dstData.Stride;
                for (int y = 0; y < h; y++)
                {
                    // Blender V is bottom-up; image rows are top-down.
                    float vb = 1f - (y + 0.5f) / h;
                    float tvb = vb * tileY + offY;
                    tvb -= MathF.Floor(tvb);
                    int sy = (int)((1f - tvb) * h) % h;
                    if (sy < 0)
                        sy += h;
                    byte* drow = dp + y * dStride;
                    byte* srow = sp + sy * sStride;
                    for (int x = 0; x < w; x++)
                    {
                        float u = (x + 0.5f) / w;
                        float tu = u * tileX + offX;
                        tu -= MathF.Floor(tu);
                        int sx = (int)(tu * w) % w;
                        if (sx < 0)
                            sx += w;
                        int so = sx * 4;
                        int dof = x * 4;
                        drow[dof + 0] = srow[so + 0];
                        drow[dof + 1] = srow[so + 1];
                        drow[dof + 2] = srow[so + 2];
                        drow[dof + 3] = srow[so + 3];
                    }
                }
            }
        }
        finally
        {
            src.UnlockBits(srcData);
            dst.UnlockBits(dstData);
        }
        return dst;
    }

    private static (float tileX, float tileY, float offX, float offY) ReadTileOffset(
        Dictionary<string, object> values, string key, float defTileX = 1f, float defTileY = 1f)
    {
        if (!values.TryGetValue(key, out var obj))
            return (defTileX, defTileY, 0f, 0f);
        if (obj is Vector4 v)
            return (v.X == 0 ? defTileX : v.X, v.Y == 0 ? defTileY : v.Y, v.Z, v.W);
        if (obj is System.Numerics.Vector4 nv)
            return (nv.X == 0 ? defTileX : nv.X, nv.Y == 0 ? defTileY : nv.Y, nv.Z, nv.W);
        return (defTileX, defTileY, 0f, 0f);
    }

    /// <summary>
    /// Tiny solid placeholders (4x4 / 16x16 / 32x32 black/white/gray/normal)
    /// get edge artifacts when upscaled. Replace them with a solid 1024x1024
    /// of the same color, matching the Blender workflow.
    /// </summary>
    private static Bitmap ExpandPlaceholder(Bitmap bmp)
    {
        const int placeholderMax = 32;
        const int target = 1024;
        if (bmp.Width > placeholderMax || bmp.Height > placeholderMax)
            return bmp;

        // Sample center and a few corners; if they differ a lot it's not a solid placeholder
        var c = bmp.GetPixel(bmp.Width / 2, bmp.Height / 2);
        var tl = bmp.GetPixel(0, 0);
        var br = bmp.GetPixel(bmp.Width - 1, bmp.Height - 1);
        int Diff(Color a, Color b) =>
            Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);
        if (Diff(c, tl) > 24 || Diff(c, br) > 24)
            return bmp;

        var solid = new Bitmap(target, target, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(solid))
        using (var brush = new SolidBrush(c))
            g.FillRectangle(brush, 0, 0, target, target);
        bmp.Dispose();
        return solid;
    }

    #region meshpreviewsector

    public partial class MeshComponentSelector : ObservableObject
    {
        private const string s_noSelection = "No_Selection";

        public string Name
        {
            get => _name;
            private set => SetProperty(ref _name, value);
        }

        public string WorldNodeIndex
        {
            get => _worldNodeIndex;
            private set => SetProperty(ref _worldNodeIndex, value);
        }

        public bool IsValid
        {
            get => _isValid;
            private set => SetProperty(ref _isValid, value);
        }

        private MeshComponent? _meshComponent;
        private string _name = s_noSelection;
        private string _worldNodeIndex = string.Empty;
        private bool _isValid;

        public MeshComponent? SelectedMesh
        {
            get => _meshComponent;
            set
            {
                _meshComponent = value;
                Name = value == null ? s_noSelection : value.Name.StartsWith("_") ? value.Name[1..] : value.Name;
                WorldNodeIndex = value == null ? string.Empty : "[" + value.WorldNodeIndex + "]";
                IsValid = value != null;
            }
        }

        public void Unselect() => SelectedMesh = null;
    }

    [ObservableProperty] private MeshComponentSelector _currentSelection = new();



    private System.Diagnostics.Stopwatch? _sectorFirstFrame;
    private long _sectorBuildMs;
    private long _sectorReadMs;
    private string? _sectorReadDetail;

    /// <summary>Called by the view after each rendered frame: logs how long the sector took to show.</summary>
    public void OnViewportRendered()
    {
        if (_sectorFirstFrame is { } sw)
        {
            _sectorFirstFrame = null;
            PreviewTrace($"[Sector] files read in {_sectorReadMs} ms ({_sectorReadDetail}), built in {_sectorBuildMs} ms, " +
                                 $"first frame {sw.ElapsedMilliseconds} ms later");
        }
    }

    public void RenderSectorSolo()
    {
        RetoreSelectedMeshMaterial();
        CurrentSelection = new();
        if (IsRendered)
        {
            return;
        }
        IsRendered = true;
        if (_data is worldStreamingSector wss)
        {
            _ = RenderSectorSoloAsync(wss);
        }
    }

    /// <summary>Text over the viewport while a sector loads; null when it is shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSectorLoading))]
    private string? _sectorLoadingText;

    public bool IsSectorLoading => SectorLoadingText != null;

    /// <summary>Set when the view should frame the whole scene after its next frame.</summary>
    public bool ZoomExtentsRequested { get; set; }

    private bool _sectorFilesPrefetched;

    /// <summary>
    /// The sector's files are read on a background thread (the window stays responsive and shows
    /// how many are read), then the scene is built on the UI thread from the read files.
    /// </summary>
    private async Task RenderSectorSoloAsync(worldStreamingSector wss)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        long readMs = 0;
        SectorLoadingText = "Reading the sector's files…";
        try
        {
            TakeProjectFileSnapshot(ResolveArchiveManager());
            var snapshotMs = sw.ElapsedMilliseconds;
            PrepareSectorEmbeddedFiles(wss, null);
            var embeddedMs = sw.ElapsedMilliseconds - snapshotMs;
            if (wss.Nodes.Any(h => h?.Chunk is worldCookedCollisionNode))
            {
                _geometryCacheService.Preload();
            }

            _prefetchRead = 0;
            lock (_slowReads)
            {
                _slowReads.Clear();
            }
            _prefetchProgress = new Progress<int>(n =>
            {
                if (SectorLoadingText != null && _sectorFilesPrefetched == false)
                {
                    SectorLoadingText = $"Reading the sector's files… {n}";
                }
            });

            long prefetchMs = 0;
            var gcPause = GC.GetTotalPauseDuration();
            var gen2 = GC.CollectionCount(2);
            await Task.Run(() =>
            {
                var t = System.Diagnostics.Stopwatch.StartNew();
                PrefetchSectorFiles(wss);
                prefetchMs = t.ElapsedMilliseconds;
            });
            _prefetchProgress = null;
            readMs = sw.ElapsedMilliseconds;
            // where the reading time went: listing the project, the sector's embedded files,
            // the parallel read itself, and waiting for the UI thread to come back
            _sectorReadDetail = $"project listing {snapshotMs} ms, embedded {embeddedMs} ms, " +
                                $"{_prefetchRead} files {prefetchMs} ms (GC pauses {(GC.GetTotalPauseDuration() - gcPause).TotalMilliseconds:0} ms, " +
                                $"{GC.CollectionCount(2) - gen2} full), UI wait {readMs - snapshotMs - embeddedMs - prefetchMs} ms";
            lock (_slowReads)
            {
                if (_slowReads.Count > 0)
                {
                    PreviewTrace("[Sector] slowest files: " + string.Join(", ", _slowReads
                        .OrderByDescending(r => r.Ms).Take(8)
                        .Select(r => $"{Path.GetFileName(r.Path)} {r.Ms} ms")));
                }
            }
            if (_disposed)
            {
                return;
            }

            // let the text be drawn before the UI thread is busy building
            SectorLoadingText = "Building the scene…";
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            if (_disposed)
            {
                return;
            }

            _sectorFilesPrefetched = true;
            _soloSector = RenderSector(wss, Appearances[0]);
            _soloSector.Text = Path.GetFileNameWithoutExtension(Parent.ContentId);
            FillSoloSectorVariants(_soloSector);
            ReleaseSectorMeshFiles();

            // the tree, the LOD picker and the camera were set up for the empty scene
            OnPropertyChanged(nameof(SelectedModelGroup));
            OnPropertyChanged(nameof(LodLevels));
            OnPropertyChanged(nameof(SelectedLod));
            ZoomExtentsRequested = SelectedItem == null;
            _sectorBuildMs = sw.ElapsedMilliseconds - readMs;
            _sectorReadMs = readMs;
            _sectorFirstFrame = System.Diagnostics.Stopwatch.StartNew();
        }
        catch (Exception ex)
        {
            _loggerService.Error($"Failed to load the sector preview: {ex.Message}");
            _loggerService.Error(ex);
        }
        finally
        {
            _sectorFilesPrefetched = false;
            _prefetchProgress = null;
            _sectorEmbeddedFiles = null;
            _projectFileSnapshot = null;
            _modArchiveSnapshot = null;
            _gameArchiveSnapshot = null;
            SectorLoadingText = null;
        }
    }

    /// <summary>
    /// After the scene is built the sector's meshes live on as preview geometry: their files
    /// (vertex and index buffers - most of the read data) are dropped from the file cache.
    /// Materials, entities and appearances stay for material generation and live updates;
    /// a mesh needed again is simply read again.
    /// </summary>
    private void ReleaseSectorMeshFiles()
    {
        var released = 0;
        foreach (var (path, file) in _fileCache)
        {
            if (file?.RootChunk is CMesh && _fileCache.TryRemove(path, out _))
            {
                released++;
            }
        }

        if (released > 0)
        {
            PreviewTrace($"[Sector] released {released} mesh files from the cache");
        }
    }

    // Built once per mesh path, then shared by every node / instance that uses the mesh.
    // Clones share Geometry and Material; only the scene-graph node is per instance.
    private readonly Dictionary<string, List<SubmeshComponent>> _sectorMeshTemplates = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<Material>> _sectorMaterialCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Index of the mesh appearance with this name; 0 (the first) if there is none.</summary>
    private static int GetMeshAppearanceIndex(CMesh mesh, CName appearance)
    {
        for (var i = 0; i < mesh.Appearances.Count; i++)
        {
            if (mesh.Appearances[i]?.Chunk is { } meshApp && meshApp.Name == appearance)
            {
                return i;
            }
        }

        return 0;
    }

    private List<Material> GetSectorMaterials(CMesh mesh, CName appearance, string meshPath)
    {
        var key = meshPath + "|" + appearance;
        if (!_sectorMaterialCache.TryGetValue(key, out var list))
        {
            list = GetMaterialsForAppearance(mesh, appearance, meshPath);
            _sectorMaterialCache[key] = list;
        }

        return list;
    }

    /// <summary>
    /// MakeMesh with reuse: the geometry for a given mesh / chunk mask / appearance is
    /// built once, then every placement gets its own scene node sharing Geometry and Material.
    /// Used for sector nodes, their instances, and entity components (sectors place the
    /// same .ent and .mesh many times).
    /// </summary>
    private List<SubmeshComponent> MakeMeshShared(CMesh mesh, ulong chunkMask, int appearanceIndex, string meshPath,
        (System.Numerics.Matrix4x4[] Corrections, string Rig)? skin = null)
    {
        if (string.IsNullOrEmpty(meshPath))
        {
            // No stable key: build without sharing.
            return MakeMesh(mesh, chunkMask, appearanceIndex, meshPath, skin?.Corrections);
        }

        // moved to a rig's rest pose: shared only with the parts skinned to the same rig
        var key = skin is { Rig: var rig }
            ? $"{meshPath}|{chunkMask}|{appearanceIndex}|{rig}"
            : $"{meshPath}|{chunkMask}|{appearanceIndex}";
        if (!_sectorMeshTemplates.TryGetValue(key, out var template))
        {
            template = MakeMesh(mesh, chunkMask, appearanceIndex, meshPath, skin?.Corrections);
            _sectorMeshTemplates[key] = template;
        }

        var result = new List<SubmeshComponent>(template.Count);
        foreach (var t in template)
        {
            result.Add(new SubmeshComponent()
            {
                Name = t.Name,
                Text = t.Text,
                LOD = t.LOD,
                IsRendering = t.IsRendering,
                EnabledWithMask = t.EnabledWithMask,
                Geometry = t.Geometry,
                Material = t.Material,
                MaterialName = t.MaterialName,
                DepthBias = t.DepthBias,
                IsTransparent = t.IsTransparent,
                CullMode = t.CullMode,
                FrontCounterClockwise = t.FrontCounterClockwise,
            });
        }

        return result;
    }

    #region sector prefetch

    /// <summary>
    /// Walks the sector's references in waves (meshes and entities, then their materials,
    /// appearances and component meshes, then parts) and loads each wave in parallel
    /// into _fileCache. The render pass then finds everything already loaded.
    /// Only used when an archive manager is available (its reads are independent);
    /// a file that fails here is simply loaded again by the normal sequential path.
    /// </summary>
    private void PrefetchSectorFiles(worldStreamingSector data)
    {
        var am = ResolveArchiveManager();
        if (am == null)
            return;

        var wave = new HashSet<ResourcePath>();
        var wantedEntityApps = new Dictionary<ResourcePath, HashSet<string>>();
        foreach (var handle in data.Nodes)
        {
            switch (handle?.Chunk)
            {
                case IRedMeshNode irmn:
                    wave.Add(irmn.Mesh.DepotPath);
                    if (irmn is worldFoliageNode fn)
                        wave.Add(fn.FoliageResource.DepotPath);
                    else if (irmn is worldInstancedDestructibleMeshNode idmn)
                        wave.Add(idmn.StaticMesh.DepotPath);
                    break;
                case worldEntityNode wen:
                    wave.Add(wen.EntityTemplate.DepotPath);
                    AddWantedEntityAppearance(wantedEntityApps, wen);
                    break;
                case worldTerrainMeshNode tmn:
                    wave.Add(tmn.MeshRef.DepotPath);
                    break;
                case worldPhysicalDestructionNode pdn:
                    wave.Add(pdn.Mesh.DepotPath);
                    break;
                // game 2.5 cooked nodes keep their meshes in inner nodes
                case worldInstancedMeshNode { Buffer.Data: worldInstancedMeshNodeBuffer imnb }:
                    foreach (var inner in imnb.InnerNodes)
                        wave.Add(inner.Mesh.DepotPath);
                    break;
                case worldCookedBendedMeshNode { Buffer.Data: worldCookedBendedMeshNodeBuffer bmnb }:
                    foreach (var inner in bmnb.InnerNodes)
                        wave.Add(inner.Mesh.DepotPath);
                    break;
                case worldCookedStaticMeshNode { Buffer.Data: worldCookedStaticMeshNodeBuffer smnb }:
                    foreach (var inner in smnb.InnerNodes)
                        wave.Add(inner.Mesh.DepotPath);
                    break;
                case worldCookedGenericProxyMeshNode { Buffer.Data: worldCookedGenericProxyMeshNode_Buffer gpnb }:
                    foreach (var inner in gpnb.InnerNodes)
                        wave.Add(inner.Mesh.DepotPath);
                    break;
            }
        }

        var wantedApps = new Dictionary<ResourcePath, HashSet<string>>();
        // entity -> appearance -> part -> mesh -> .mi -> base .mi chain: deeper than meshes alone
        var walked = new HashSet<ResourcePath>();
        for (var depth = 0; depth < 10 && wave.Count > 0; depth++)
        {
            wave.RemoveWhere(p => p == ResourcePath.Empty || !walked.Add(p));

            // Embedded files (the sector's inplace resource holds devices, lootables...) are not
            // read from the archive, whose copy would hide them, but what they reference is.
            var embedded = new List<(ResourcePath Path, RedBaseClass Root)>();
            foreach (var p in wave)
            {
                if (EmbeddedForSector(p) is { } content)
                    embedded.Add((p, content));
            }

            var toRead = wave.Where(p => !_fileCache.ContainsKey(p) && EmbeddedForSector(p) == null).ToList();
            PrefetchFiles(am, toRead);

            var next = new HashSet<ResourcePath>();
            foreach (var (path, root) in embedded)
            {
                CollectPrefetchRefs(root, path, next, wantedApps, wantedEntityApps);
            }

            foreach (var path in wave)
            {
                if (EmbeddedForSector(path) == null && _fileCache.TryGetValue(path, out var file) && file?.RootChunk is { } root)
                    CollectPrefetchRefs(root, path, next, wantedApps, wantedEntityApps);
            }

            wave = next;
        }
    }

    private void PrefetchFiles(IArchiveManager am, ICollection<ResourcePath> paths)
    {
        if (paths.Count == 0)
            return;

        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount - 1) };
        Parallel.ForEach(paths, options, path =>
        {
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                var file = ReadDepotFile(am, path);
                if (file != null)
                {
                    KeepEmbeddedFiles(file);
                    _fileCache.TryAdd(path, file);
                }
            }
            catch
            {
                // left out of the cache: the sequential path loads it (and reports errors)
            }

            NoteSlowRead(path, System.Diagnostics.Stopwatch.GetTimestamp() - start);
            var read = System.Threading.Interlocked.Increment(ref _prefetchRead);
            if (read % 25 == 0)
                _prefetchProgress?.Report(read);
        });
    }

    // the slowest files of the running prefetch (path, ms), for the timing line
    private readonly List<(string Path, long Ms)> _slowReads = new();

    private void NoteSlowRead(ResourcePath path, long ticks)
    {
        var ms = ticks * 1000 / System.Diagnostics.Stopwatch.Frequency;
        if (ms < 200)
            return;

        lock (_slowReads)
        {
            _slowReads.Add((path.GetResolvedText() ?? path.ToString() ?? "?", ms));
        }
    }

    // files read by the running prefetch, reported to the loading text of the preview
    private int _prefetchRead;
    private IProgress<int>? _prefetchProgress;

    // The project "archive" (FileSystemArchive) walks the whole project folder and hashes every
    // path on each lookup (ArchiveManager.GetGameFile) and again on each extract (TryGetFile):
    // with a big project that was most of the sector load time. While a sector is built the
    // project folder is listed once (hash -> file on disk) and project files are read directly.
    private Dictionary<ulong, string?>? _projectFileSnapshot;

    // ArchiveManager.GetGameFile copies its archive list (under a lock) twice per lookup; the
    // build takes the lists once and looks files up in the same order: project, mods, game.
    private IGameArchive[]? _modArchiveSnapshot;
    private IGameArchive[]? _gameArchiveSnapshot;

    private void TakeProjectFileSnapshot(IArchiveManager? am)
    {
        try
        {
            var files = new Dictionary<ulong, string?>();
            if (am?.ProjectArchive is FileSystemArchive fsa &&
                fsa.Project.ModDirectory is { Length: > 0 } modDirectory && Directory.Exists(modDirectory))
            {
                foreach (var filePath in Directory.EnumerateFiles(modDirectory, "*", SearchOption.AllDirectories))
                {
                    // same key as FileSystemArchive: the path relative to the archive folder
                    files.TryAdd(ResourcePath.CalculateHash(filePath[(modDirectory.Length + 1)..]), filePath);
                }
            }
            else if (am?.ProjectArchive is { } other)
            {
                foreach (var hash in other.Files.Keys)
                    files.TryAdd(hash, null); // unknown kind of project archive: read through it
            }

            _projectFileSnapshot = files;
            _modArchiveSnapshot = am?.GetModArchives().ToArray();
            _gameArchiveSnapshot = am?.GetGameArchives().ToArray();
        }
        catch
        {
            _projectFileSnapshot = null; // lookups go through the archive manager as before
            _modArchiveSnapshot = null;
            _gameArchiveSnapshot = null;
        }
    }

    /// <summary>GetCR2WFile (project, mods, game), using the snapshot while a sector is built.</summary>
    private CR2WFile? ReadDepotFile(IArchiveManager am, ResourcePath path)
    {
        if (_projectFileSnapshot is not { } project || _modArchiveSnapshot is not { } mods || _gameArchiveSnapshot is not { } game)
        {
            return am.GetCR2WFile(path, includeMods: true, includeProject: true);
        }

        var hash = path.GetRedHash();
        if (project.TryGetValue(hash, out var projectPath))
        {
            if (projectPath == null)
            {
                return am.GetCR2WFile(path, includeMods: true, includeProject: true);
            }

            using var fs = new FileStream(projectPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return ParseRed4File(fs);
        }

        IGameFile? gameFile = null;
        foreach (var archive in mods)
        {
            if (archive.Files.TryGetValue(hash, out gameFile))
                break;
        }

        if (gameFile == null)
        {
            foreach (var archive in game)
            {
                if (archive.Files.TryGetValue(hash, out gameFile))
                    break;
            }
        }

        if (gameFile == null)
        {
            return null;
        }

        using var ms = new MemoryStream();
        gameFile.Extract(ms);
        ms.Position = 0;
        return ParseRed4File(ms);
    }

    private static CR2WFile? ParseRed4File(Stream stream)
    {
        using var reader = new CR2WReader(stream, System.Text.Encoding.Default, true);
        return reader.ReadFile(out var file) == WolvenKit.RED4.Archive.IO.EFileReadErrorCodes.NoError ? file : null;
    }

    /// <summary>The ent appearance a sector entity node uses (see SectorEntityAppearances).</summary>
    private static void AddWantedEntityAppearance(Dictionary<ResourcePath, HashSet<string>> wanted, worldEntityNode wen)
    {
        var path = wen.EntityTemplate.DepotPath;
        if (!wanted.TryGetValue(path, out var names))
        {
            names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            wanted[path] = names;
        }

        // empty: the node shows the entity's default appearance
        names.Add(StringHelper.StringifyOrNull(wen.AppearanceName) ?? string.Empty);
    }

    private static void CollectPrefetchRefs(RedBaseClass root, ResourcePath self,
        HashSet<ResourcePath> next, Dictionary<ResourcePath, HashSet<string>> wantedApps,
        Dictionary<ResourcePath, HashSet<string>> wantedEntityApps)
    {
        switch (root)
        {
            case CMesh mesh:
                foreach (var r in mesh.ExternalMaterials)
                    next.Add(r.DepotPath);
                if (mesh.PreloadExternalMaterials != null)
                {
                    foreach (var r in mesh.PreloadExternalMaterials)
                        next.Add(r.DepotPath);
                }

                // Local instances: their base .mi chain is walked to classify the material.
                if (mesh.LocalMaterialBuffer?.Materials is { } local)
                {
                    foreach (var m in local)
                        AddMaterialBase(m as CMaterialInstance, next);
                }
                if (mesh.LocalMaterialBuffer?.RawData?.Buffer.Data is CR2WList raw)
                {
                    foreach (var f in raw.Files)
                        AddMaterialBase(f.RootChunk as CMaterialInstance, next);
                }
                foreach (var h in mesh.PreloadLocalMaterialInstances)
                    AddMaterialBase(h?.GetValue() as CMaterialInstance, next);
                break;

            case CMaterialInstance mi:
                AddMaterialBase(mi, next);
                break;

            case entEntityTemplate ent:
                // The same choice as the build (SectorEntityAppearances): the node's appearance, else
                // the default one, else the first ("random" defaults name no appearance).
                wantedEntityApps.TryGetValue(self, out var nodeApps);
                var chosen = new HashSet<entTemplateAppearance>();
                if (nodeApps is { Count: > 0 })
                {
                    foreach (var nodeApp in nodeApps)
                        chosen.UnionWith(SectorEntityAppearances(ent, nodeApp));
                }
                else
                {
                    chosen.UnionWith(SectorEntityAppearances(ent, null));
                }

                foreach (var a in chosen)
                {
                    var appPath = a.AppearanceResource.DepotPath;
                    next.Add(appPath);
                    if (!wantedApps.TryGetValue(appPath, out var names))
                    {
                        names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        wantedApps[appPath] = names;
                    }
                    var appName = StringHelper.StringifyOrNull(a.AppearanceName)
                                  ?? StringHelper.StringifyOrNull(a.Name)
                                  ?? string.Empty;
                    names.Add(appName.Split('&')[0]);
                }
                if (ent.CompiledData.Data is RedPackage pkg)
                    AddComponentRefs(pkg.Chunks, next);
                // appearance parts are read from their components list (LoadPartsValues)
                AddComponentRefs(ent.Components, next);
                break;

            case appearanceAppearanceResource aar:
                wantedApps.TryGetValue(self, out var wanted);
                foreach (var h in aar.Appearances)
                {
                    if (h.GetValue() is not appearanceAppearanceDefinition def)
                        continue;
                    var defName = (StringHelper.StringifyOrNull(def.Name) ?? string.Empty).Split('&')[0];
                    if (wanted != null && !wanted.Contains(defName))
                        continue;
                    if (def.CompiledData?.Data is RedPackage apkg)
                        AddComponentRefs(apkg.Chunks, next);
                    foreach (var pv in def.PartsValues)
                    {
                        if (pv is appearanceAppearancePart part)
                            next.Add(part.Resource.DepotPath);
                    }
                }
                break;
        }
    }

    /// <summary>The base of a material instance, unless it is the template (.mt / .remt, not read for the preview).</summary>
    private static void AddMaterialBase(CMaterialInstance? instance, HashSet<ResourcePath> next)
    {
        if (instance == null || instance.BaseMaterial.DepotPath == ResourcePath.Empty)
            return;

        var text = instance.BaseMaterial.DepotPath.GetResolvedText() ?? string.Empty;
        if (text.EndsWith(".mt", StringComparison.OrdinalIgnoreCase) || text.EndsWith(".remt", StringComparison.OrdinalIgnoreCase))
            return;

        next.Add(instance.BaseMaterial.DepotPath);
    }

    private static void AddComponentRefs(IEnumerable<RedBaseClass> chunks, HashSet<ResourcePath> next)
    {
        foreach (var c in chunks)
        {
            switch (c)
            {
                case entSkinnedClothComponent cloth:
                    next.Add(cloth.GraphicsMesh.DepotPath);
                    break;
                case IRedMeshComponent mc:
                    next.Add(mc.Mesh.DepotPath);
                    break;
                case entPhysicalDestructionComponent destruction:
                    next.Add(destruction.Mesh.DepotPath);
                    break;
                case entClothComponent clothMesh:
                    next.Add(clothMesh.Mesh.DepotPath);
                    break;
                case entAnimatedComponent anim:
                    next.Add(anim.Rig.DepotPath);
                    break;
            }
        }
    }

    #endregion

    /// <param name="sectorFile">the sector's file when it is not the open document (block preview), for its embedded files</param>
    public SectorGroup RenderSector(worldStreamingSector data, Appearance app, CR2WFile? sectorFile = null)
    {
        var ownSnapshot = _projectFileSnapshot == null;
        if (ownSnapshot)
        {
            TakeProjectFileSnapshot(ResolveArchiveManager());
        }

        PrepareSectorEmbeddedFiles(data, sectorFile);
        try
        {
            return RenderSectorContent(data, app);
        }
        finally
        {
            _sectorEmbeddedFiles = null;
            if (ownSnapshot)
            {
                _projectFileSnapshot = null;
                _modArchiveSnapshot = null;
                _gameArchiveSnapshot = null;
            }
        }
    }

    private SectorGroup RenderSectorContent(worldStreamingSector data, Appearance app)
    {
        if (data.NodeData.Data is not worldNodeDataBuffer buffer)
        {
            throw new ArgumentNullException();
        }

        // The collision geometry cache (all of Night City) is read on first use and takes
        // seconds: start it now, so it loads while the sector's files are prefetched.
        if (data.Nodes.Any(h => h?.Chunk is worldCookedCollisionNode))
        {
            _geometryCacheService.Preload();
        }

        // Read every file the sector will need up front, in parallel.
        // Sequential archive reads were most of the sector load time.
        // (The solo sector preview has done it in the background already.)
        if (!_sectorFilesPrefetched)
        {
            PrefetchSectorFiles(data);
        }

        // what each nodeData entry placed, for the variant list and the proxy switch
        BeginSectorRegistry();

        var ssTransforms = buffer.Lookup;

        var groups = new List<Element3D>();
        foreach (var (handleIndex, transforms) in ssTransforms)
        {
            var handle = data.Nodes[(int)handleIndex].NotNull();
            var name = handle.Chunk.NotNull().DebugName.ToString().NotNull();
            name = "_" + name.Replace(" ", "_").Replace("[", "").Replace("]", "").Replace("{", "").Replace("}", "").Replace("\\", "_").Replace(".", "_").Replace("!", "").Replace("-", "_") ?? "none";

            var indexStr = string.Join(", ", transforms.Select(x => buffer.IndexOf(x)));
            var typeStr = handle.Chunk.GetType().Name;

            if (handle.Chunk is worldFoliageNode foliageNode)
            {
                AddFoliageSectorMeshes(groups, app, name, typeStr, handleIndex, buffer, transforms, foliageNode);
            }
            else if (handle.Chunk is IRedMeshNode plainMeshNode and not worldInstancedDestructibleMeshNode)
            {
                // worldBendedMeshNode (roads...) and worldCableMeshNode carry their deformation frames.
                IReadOnlyList<CMatrix>? frames = plainMeshNode is worldBendedMeshNode { DeformationData.Count: >= 2 } wbmn
                    ? wbmn.DeformationData.ToList()
                    : null;
                var placements = transforms
                    .Select(t => new SectorMeshPlacement(buffer.IndexOf(t), SectorNodeMatrix(t), frames))
                    .ToList();
                AddSectorMeshGroup(groups, app, name, typeStr, handleIndex, plainMeshNode.Mesh.DepotPath, plainMeshNode.MeshAppearance,
                    placements, plainMeshNode is worldCableMeshNode ? SectorBendAxis.NegativeX : SectorBendAxis.PositiveY);
            }
            else if (handle.Chunk is worldInstancedDestructibleMeshNode destructibleNode)
            {
                AddDestructibleSectorMeshes(groups, app, name, typeStr, handleIndex, buffer, transforms, destructibleNode);
            }
            else if (handle.Chunk is worldTerrainMeshNode terrainNode)
            {
                // terrain was not drawn; its mesh is a reference or kept in the node
                var placements = transforms.Select(t => new SectorMeshPlacement(buffer.IndexOf(t), SectorNodeMatrix(t))).ToList();
                AddSectorMeshGroup(groups, app, name, typeStr, handleIndex, terrainNode.MeshRef.DepotPath, CName.Empty, placements,
                    embeddedMesh: terrainNode.Mesh?.Chunk);
            }
            else if (handle.Chunk is worldPhysicalDestructionNode physicalNode)
            {
                // destructible props (not a worldMeshNode): were not drawn
                var placements = transforms.Select(t => new SectorMeshPlacement(buffer.IndexOf(t), SectorNodeMatrix(t))).ToList();
                AddSectorMeshGroup(groups, app, name, typeStr, handleIndex, physicalNode.Mesh.DepotPath, physicalNode.MeshAppearance, placements);
            }
            else if (handle.Chunk is worldInstancedMeshNode imn)
            {
                if (imn.Buffer.Data is worldInstancedMeshNodeBuffer imnb && imn.CookedWorldTransformsBuffer.Data is WorldTransformsBuffer wtb)
                {
                    AddInstancedSectorMeshes(groups, app, name, typeStr, handleIndex, buffer, transforms, imnb, wtb);
                }
            }
            else if (handle.Chunk is worldCookedAcousticSectorNode)
            {

            }
            else if (handle.Chunk is worldCookedBendedMeshNode wcbmn)
            {
                // Cables are bended meshes too (worldCookedCableMeshNode derives from it), along -X.
                if (wcbmn.Buffer.Data is worldCookedBendedMeshNodeBuffer wcbmnb)
                {
                    AddCookedSectorMeshes(groups, app, name, typeStr, handleIndex, buffer, transforms, wcbmnb.InnerNodes.Count,
                        i => (wcbmnb.InnerNodes[i].Mesh.DepotPath, wcbmnb.InnerNodes[i].MeshAppearance),
                        i => SliceFrames(wcbmnb.DeformationData, wcbmnb.InnerNodes[i].DeformationDataStartIndex, wcbmnb.InnerNodes[i].DeformationDataCount),
                        handle.Chunk is worldCookedCableMeshNode ? SectorBendAxis.NegativeX : SectorBendAxis.PositiveY);
                }
            }
            else if (handle.Chunk is worldCookedCollisionNode wcn)
            {
                if (wcn.Buffer.Data is not worldCookedCollisionInfoBuffer b || wcn.CompiledData.Data is not worldCookedCollisionNodeBuffer cb)
                {
                    continue;
                }

                for (var m = 0; m < b.CollisionNodeInfos.Count; m++)
                {
                    var nodeInfo = b.CollisionNodeInfos[m];
                    var node = cb.CollisionNodes[m];

                    var mesh = new MeshComponent()
                    {
                        WorldNodeIndex = $"{handleIndex}",
                        WorldNodeType = typeStr,
                        WorldNodeDataIndices = indexStr,
                        Name = "collisionNode_" + nodeInfo.SectorHash,
                        Text = "collisionNode_" + nodeInfo.SectorHash
                    };

                    if (mesh.WorldNodeIndex == SelectedNodeIndex)
                    {
                        SelectedItem = mesh;
                    }

                    var colliderMaterial = new PBRMaterial()
                    {
                        EnableAutoTangent = true,
                        RenderShadowMap = true,
                        RenderEnvironmentMap = true,
                        //AlbedoColor = new SharpDX.Color4(0.5f * Random.Shared.NextSingle(), 0f, 0.5f * Random.Shared.NextSingle(), 1f),
                        AlbedoColor = new SharpDX.Color4(0.5f, 0f, 0.5f, 1f),
                        RoughnessFactor = 0.5,
                        MetallicFactor = 0
                    };

                    for (var k = 0; k < node.Actors.Count; k++)
                    {
                        var actor = node.Actors[k];

                        var actorGroup = new MeshComponent()
                        {
                            WorldNodeIndex = $"{handleIndex}",
                            WorldNodeType = typeStr,
                            WorldNodeDataIndices = indexStr,
                            Name = "actor_" + node.Actors.IndexOf(actor),
                            Text = "actor_" + node.Actors.IndexOf(actor),
                            CollisionActorId = $"{k}"
                        };

                        if (mesh.WorldNodeIndex == SelectedNodeIndex)
                        {
                            SelectedItem = mesh;
                        }

                        for (int j = actor.ShapeStartIndex; j < actor.ShapeStartIndex + actor.ShapeCount; j++)
                        {
                            var shape = node.Shapes[j];

                            HelixToolkit.SharpDX.Core.MeshGeometry3D? geometry = null;

                            ulong hash = 0;

                            if (shape.CollisionSourceKey is PhysicsGeometryBoxData boxData)
                            {
                                var mb = new MeshBuilder
                                {
                                    CreateNormals = true
                                };
                                mb.AddBox(new SharpDX.Vector3(0f, 0f, 0f), boxData.Size.X * 2, boxData.Size.Y * 2, boxData.Size.Z * 2);

                                mb.ComputeNormalsAndTangents(MeshFaces.Default, true);

                                geometry = mb.ToMeshGeometry3D();
                            }
                            else if (shape.CollisionSourceKey is PhysicsGeometryConvexMeshData convexMesh2)
                            {
                                hash = convexMesh2.Hash;

                                var geo = _geometryCacheService.GetEntry(nodeInfo.SectorHash, convexMesh2.Hash);

                                if (geo == null)
                                {
                                    //_loggerService.Warning($"Couldn't find entry with hash {shape.Hash} in sector {wcn.SectorHash}, handle[{data.Handles.IndexOf(handle)}], actor[{cb.Actors.IndexOf(actor)}], shape[{actor.Shapes.IndexOf(shape)}]");
                                    continue;
                                }

                                if (geo is ConvexMesh convexMesh)
                                {
                                    var mb = new MeshBuilder
                                    {
                                        CreateNormals = true
                                    };

                                    var positions = new Vector3Collection();
                                    for (var l = 0; l < convexMesh.HullData.HullVertices.Count; l++)
                                    {
                                        positions.Add(convexMesh.HullData.HullVertices[l]);
                                    }

                                    var faceIndex = 0;
                                    for (var l = 0; l < convexMesh.HullData.Polygons.Count; l++)
                                    {
                                        var count = mb.Positions.Count;
                                        var faceData = convexMesh.HullData.Polygons[l];

                                        switch (faceData.NbVerts)
                                        {
                                            case 3:
                                                mb.Positions.Add(positions[convexMesh.HullData.VertexData8[faceIndex]]);
                                                mb.Positions.Add(positions[convexMesh.HullData.VertexData8[faceIndex + 1]]);
                                                mb.Positions.Add(positions[convexMesh.HullData.VertexData8[faceIndex + 2]]);
                                                mb.Normals.Add(faceData.Plane.N);
                                                mb.Normals.Add(faceData.Plane.N);
                                                mb.Normals.Add(faceData.Plane.N);
                                                mb.TriangleIndices.Add(count);
                                                mb.TriangleIndices.Add(count + 1);
                                                mb.TriangleIndices.Add(count + 2);
                                                break;
                                            case 4:
                                                mb.Positions.Add(positions[convexMesh.HullData.VertexData8[faceIndex]]);
                                                mb.Positions.Add(positions[convexMesh.HullData.VertexData8[faceIndex + 1]]);
                                                mb.Positions.Add(positions[convexMesh.HullData.VertexData8[faceIndex + 2]]);
                                                mb.Positions.Add(positions[convexMesh.HullData.VertexData8[faceIndex + 3]]);
                                                mb.Normals.Add(faceData.Plane.N);
                                                mb.Normals.Add(faceData.Plane.N);
                                                mb.Normals.Add(faceData.Plane.N);
                                                mb.Normals.Add(faceData.Plane.N);
                                                mb.TriangleIndices.Add(count);
                                                mb.TriangleIndices.Add(count + 1);
                                                mb.TriangleIndices.Add(count + 2);
                                                mb.TriangleIndices.Add(count + 2);
                                                mb.TriangleIndices.Add(count + 3);
                                                mb.TriangleIndices.Add(count);
                                                break;
                                            default:
                                                for (var n = 0; n < faceData.NbVerts; n++)
                                                {
                                                    mb.Positions.Add(positions[convexMesh.HullData.VertexData8[n]]);
                                                    mb.Normals.Add(faceData.Plane.N);
                                                }
                                                for (var n = 0; n + 2 < faceData.NbVerts; n++)
                                                {
                                                    mb.TriangleIndices.Add(count);
                                                    mb.TriangleIndices.Add(count + n + 1);
                                                    mb.TriangleIndices.Add(count + n + 2);
                                                }
                                                break;
                                        }

                                        faceIndex += faceData.NbVerts;
                                    }

                                    geometry = mb.ToMeshGeometry3D();
                                }
                            }
                            else if (shape.CollisionSourceKey is PhysicsGeometryTriangleMeshData triangleMesh)
                            {
                                hash = triangleMesh.Hash;

                                var geo = _geometryCacheService.GetEntry(nodeInfo.SectorHash, triangleMesh.Hash);

                                if (geo == null)
                                {
                                    //_loggerService.Warning($"Couldn't find entry with hash {shape.Hash} in sector {wcn.SectorHash}, handle[{data.Handles.IndexOf(handle)}], actor[{cb.Actors.IndexOf(actor)}], shape[{actor.Shapes.IndexOf(shape)}]");
                                    continue;
                                }

                                if (geo is BV4TriangleMesh bv4TriangleMesh)
                                {
                                    var mb = new MeshBuilder
                                    {
                                        CreateNormals = true
                                    };

                                    var positions = new Vector3Collection();
                                    for (var i = 0; i < bv4TriangleMesh.Vertices.Count; i++)
                                    {
                                        positions.Add(bv4TriangleMesh.Vertices[i]);
                                    }

                                    foreach (var face in bv4TriangleMesh.Triangles)
                                    {
                                        var points = new List<SharpDX.Vector3>();
                                        foreach (var point in face)
                                        {
                                            points.Add(positions[(int)point]);
                                        }
                                        mb.AddTriangle(points[0], points[1], points[2]);
                                    }

                                    //mb.ComputeNormalsAndTangents(MeshFaces.Default);

                                    geometry = mb.ToMeshGeometry3D();
                                }
                            }

                            if (geometry == null)
                            {
                                continue;
                            }

                            var shapeGroup = new SubmeshComponent()
                            {
                                Name = "shape_" + hash,
                                Text = "shape_" + hash,
                                IsRendering = true,
                                Geometry = geometry,
                                Material = colliderMaterial,
                                IsTransparent = true,
                                CollisionActorId = $"{k}"
                            };

                            var shapeMatrix = new Matrix3D();

                            var shapeQuat = new System.Numerics.Quaternion(0, 0, 0, 1); // check this
                            if (shape.ShapeRotationIndex != -1)
                            {
                                var rotation = node.ShapeRotations[shape.ShapeRotationIndex];
                                shapeQuat = new System.Numerics.Quaternion(rotation.I, rotation.J, rotation.K, rotation.R);
                            }

                            var conversionQuat = System.Numerics.Quaternion.CreateFromAxisAngle(System.Numerics.Vector3.UnitX, -MathF.PI / 2);
                            var adjustedQuat = conversionQuat * shapeQuat;

                            shapeMatrix.Rotate(new System.Windows.Media.Media3D.Quaternion(adjustedQuat.X, adjustedQuat.Y, adjustedQuat.Z, adjustedQuat.W));

                            var shapePos = new Vector3();
                            if (shape.ShapePositionIndex != -1)
                            {
                                shapePos = node.ShapePositions[shape.ShapePositionIndex];
                            }

                            shapeMatrix.Translate(ToVector3D(shapePos));

                            shapeGroup.Transform = new MatrixTransform3D(shapeMatrix);

                            actorGroup.Children.Add(shapeGroup);
                        }

                        var matrix = new Matrix3D();

                        if (actor.ScaleIndex != -1)
                        {
                            matrix.Scale(ToScaleVector3D(node.Scales[actor.ScaleIndex]));
                        }
                        matrix.Rotate(ToQuaternion(actor.Transform.Orientation));
                        matrix.Translate(ToVector3D(actor.Transform.Position));

                        actorGroup.Transform = new MatrixTransform3D(matrix);

                        mesh.Children.Add(actorGroup);
                    }

                    groups.Add(mesh);
                }
            }
            /*else if (handle.Chunk is worldCookedFoliageDestructionNode wcfdn)
            {
                // worldCookedCollisionNode
            }*/
            else if (handle.Chunk is worldCookedGenericProxyMeshNode wcgpmn)
            {
                if (wcgpmn.Buffer.Data is worldCookedGenericProxyMeshNode_Buffer wcgpmnb)
                {
                    AddCookedSectorMeshes(groups, app, name, typeStr, handleIndex, buffer, transforms, wcgpmnb.InnerNodes.Count,
                        i => (wcgpmnb.InnerNodes[i].Mesh.DepotPath, wcgpmnb.InnerNodes[i].MeshAppearance));
                }
            }
            else if (handle.Chunk is worldStaticDecalNode decalNode)
            {
                AddSectorDecal(groups, name, typeStr, handleIndex, buffer, transforms, decalNode);
            }
            else if (handle.Chunk is worldCookedStaticDecalNode wcsdn)
            {
                AddCookedSectorDecals(groups, name, typeStr, handleIndex, buffer, transforms, wcsdn);
            }
            else if (handle.Chunk is worldCookedStaticMeshNode wcsmn)
            {
                if (wcsmn.Buffer.Data is worldCookedStaticMeshNodeBuffer wcsmnb)
                {
                    AddCookedSectorMeshes(groups, app, name, typeStr, handleIndex, buffer, transforms, wcsmnb.InnerNodes.Count,
                        i => (wcsmnb.InnerNodes[i].Mesh.DepotPath, wcsmnb.InnerNodes[i].MeshAppearance));
                }
            }
            else if (handle.Chunk is worldCookedMeshNode wcmn)
            {

            }
            else if (handle.Chunk is worldNavigationNode wnm)
            {
                var emb = Parent?.Cr2wFile?.EmbeddedFiles.FirstOrDefault(x => x.FileName == wnm.NavigationTileResource.DepotPath);
                if (emb == null)
                {
                    continue;
                }

                if (emb.Content is not worldNavigationTileResource wntr)
                {
                    continue;
                }

                foreach (var tile in wntr.TilesData)
                {
                    if (wntr.TileBuffers[(int)(uint)tile.BufferIndex].Data is not TilesBuffer tb)
                    {
                        continue;
                    }

                    var positions = new Vector3Collection();

                    foreach (var v in tb.Vertices)
                    {
                        positions.Add(new SharpDX.Vector3(v.X, v.Y, -v.Z));
                    }

                    var mb = new MeshBuilder();

                    foreach (var f in tb.FaceInfo)
                    {
                        if (f.NumIndices == 3)
                        {
                            mb.AddTriangle(positions[f.Indices[0]], positions[f.Indices[2]], positions[f.Indices[1]]);
                        }
                        else if (f.NumIndices == 2)
                        {
                            mb.AddPipe(positions[f.Indices[0]], positions[f.Indices[1]], 0, 0.1, 16);
                        }
                    }

                    mb.ComputeNormalsAndTangents(MeshFaces.Default);

                    var material = SetupPBRMaterial("DefaultMaterial");
                    material.AlbedoColor = new SharpDX.Color4(1f, 1f, 1f, 0.5f);
                    //material.AlbedoColor = new SharpDX.Color4(.5f, .5f, .5f, 1.0f);

                    var mesh = new MeshGeometryModel3D()
                    {
                        Geometry = mb.ToMeshGeometry3D(),
                        Material = material,
                        IsTransparent = true
                        //Transform = new TranslateTransform3D(tile.TileX * 100, 0, tile.TileY * 100)
                    };

                    var group = new MeshComponent()
                    {
                        Name = name,
                        Text = name,
                        WorldNodeIndex = string.Empty,
                        WorldNodeDataIndices = string.Empty
                    };

                    group.Children.Add(mesh);

                    groups.Add(group);
                }
            }
            else if (handle.Chunk is worldEntityNode wen)
            {
                try
                {
                    var entFile = GetProjectOrDepotFile(wen.EntityTemplate.DepotPath);

                    if (entFile != null && entFile.RootChunk is entEntityTemplate eet)
                    {
                        // One row for the node, like mesh nodes: a click on the entity in the
                        // viewport selects it in the tree, selecting it highlights the entity.
                        var row = new MeshComponent()
                        {
                            Name = name,
                            Text = name,
                            WorldNodeIndex = $"{handleIndex}",
                            WorldNodeType = typeStr,
                            WorldNodeDataIndices = indexStr,
                            DepotPath = wen.EntityTemplate.DepotPath
                        };

                        // every nodeData entry is one placement of the entity
                        foreach (var transform in transforms)
                        {
                            var entity = RenderEntity(eet, app, sectorAppearance: StringHelper.StringifyOrNull(wen.AppearanceName));
                            if (entity == null)
                            {
                                break;
                            }

                            entity.Name = "Entity";
                            entity.Text = "Entity";
                            entity.Transform = new MatrixTransform3D(SectorNodeMatrix(transform));
                            RegisterSectorPlacement(entity, buffer.IndexOf(transform));

                            row.Children.Add(entity);
                        }

                        if (row.Children.Count > 0)
                        {
                            if (row.WorldNodeIndex == SelectedNodeIndex)
                            {
                                SelectedItem = row;
                            }

                            groups.Add(row);
                        }
                    }
                }
                catch (Exception ex) { Parent?.GetLoggerService().Error(ex); }
            }
            else if (handle.Chunk is worldPopulationSpawnerNode wpsn)
            {
                //var record = _tweakDBService.GetRecord(wpsn.ObjectRecordId);

                //if (record is gamedataVehicle_Record vehicle)
                //{
                //    var entFile = File.GetFileFromDepotPathOrCache(vehicle.EntityTemplatePath.DepotPath);

                //    if (entFile != null && entFile.RootChunk is entEntityTemplate eet)
                //    {
                //        var entity = RenderEntity(eet, app);
                //        if (entity != null)
                //        {
                //            entity.Name = "Entity";

                //            var matrix = new Matrix3D();
                //            matrix.Scale(ToScaleVector3D(transforms[0].Scale));
                //            matrix.Rotate(ToQuaternion(transforms[0].Orientation));
                //            matrix.Translate(ToVector3D(transforms[0].Position));

                //            entity.Transform = new MatrixTransform3D(matrix);

                //            groups.Add(entity);
                //        }
                //    }
                //}
            }
            else if (handle.Chunk is worldAreaShapeNode wasn)
            {
                AddAreaShape(groups, name, typeStr, handleIndex, indexStr, buffer, transforms, wasn);
            }
        }

        var element = new SectorGroup()
        {
            Name = "",
            Text = "",
        };
        // Nodes in folders by type, labeled with their index (see SectorTree)
        LabelSectorNodes(groups, data);
        foreach (var group in GroupSectorNodesByType(groups))
        {
            element.Children.Add(group);
        }

        EndSectorRegistry(element, data, buffer.Count);
        ApplySectorVisibility(element);

        app.ModelGroup.Add(element);

        SelectWorldNode();
        return element;
    }

    public static SharpDX.Vector3 ToVector3(Vector3 v) => new(v.X, v.Y, v.Z);

    /// <summary>
    /// Tree → viewport: selecting a row in the tree highlights the matching object.
    /// A submesh row highlights its owning component (the instance it belongs to).
    /// Sector / block previews only: other previews have no selection highlight.
    /// </summary>
    partial void OnSelectedItemChanged(object? value)
    {
        SyncMultilayerDebugMaterial(value);

        if (Header != MeshViewHeaders.SectorPreview && Header != MeshViewHeaders.AllSectorPreview)
            return;

        DependencyObject? current = value as DependencyObject;
        while (current != null && current is not MeshComponent)
            current = LogicalTreeHelper.GetParent(current);

        if (current is MeshComponent mesh && !ReferenceEquals(mesh, CurrentSelection.SelectedMesh))
            UpdateSelection(mesh);
    }

    public void UpdateSelection(MeshComponent mesh)
    {
        RetoreSelectedMeshMaterial();

        CurrentSelection.SelectedMesh = mesh;

        UpdateMeshSelectionColor(mesh);
    }

    private void RetoreSelectedMeshMaterial() => UpdateChildrenSubmesh(CurrentSelection.SelectedMesh, (submesh) => submesh.Material = submesh.OriginalMaterial);
    private void UpdateMeshSelectionColor(MeshComponent mesh)
    {
        UpdateChildrenSubmesh(mesh, (submesh) =>
        {
            submesh.OriginalMaterial = submesh.Material;
            submesh.Material = PhongMaterials.Blue;
        });
    }

    private void UpdateChildrenSubmesh(GroupModel3D? mesh, Action<SubmeshComponent>? submeshUpdater)
    {
        if (mesh == null)
        {
            return;
        }

        foreach (var child in mesh.Children)
        {
            switch (child)
            {
                case SubmeshComponent childSubMesh:
                    submeshUpdater?.Invoke(childSubMesh);
                    break;
                // node groups, placements, and the component / rig / bone groups of entities
                case GroupModel3D childGroup:
                    UpdateChildrenSubmesh(childGroup, submeshUpdater);
                    break;
            }
        }
    }

    private void MouseDown3DSector(object sender, MouseDown3DEventArgs args, MouseButtonEventArgs mouseButtonEventArgs)
    {

        if (Header == MeshViewHeaders.SectorPreview && SectorNodeRowOf(args.HitTestResult.ModelHit) is { } mesh)
        {
            if (mouseButtonEventArgs.RightButton == MouseButtonState.Pressed)
            {
                Parent?.GetLoggerService().Info("RighClick: " + mesh.Text);
            }
            else if (mouseButtonEventArgs.LeftButton == MouseButtonState.Pressed)
            {
                UpdateSelection(mesh);
                // Also select it in the tree; the view expands the branch and scrolls to it.
                SelectedItem = mesh;
            }
        }
    }


    /// <summary>
    /// The node row (in a type folder of the sector group) an object hit in the viewport belongs to:
    /// meshes and their instances, entities (any depth of components, rigs and bones), area volumes.
    /// </summary>
    private static MeshComponent? SectorNodeRowOf(object? hit)
    {
        var current = hit as DependencyObject;
        for (var depth = 0; current != null && depth < 64; depth++)
        {
            if (current is MeshComponent { WorldNodeIndex.Length: > 0 } row &&
                (row.Parent is SectorGroup || (IsSectorTypeFolder(row.Parent) && row.Parent is GroupModel3D { Parent: SectorGroup })))
            {
                return row;
            }

            current = (current as FrameworkContentElement)?.Parent ?? LogicalTreeHelper.GetParent(current);
        }

        return null;
    }

    #endregion

    #region meshpreviewblock

    public List<Sector> Sectors { get; set; } = new();

    public Vector3 SearchPoint { get; set; } = new();

    public bool SearchActive = false;

    [RelayCommand]
    private void LoadSector(Sector sector)
    {
        if (sector.IsLoaded)
        {
            return;
        }

        var sectorFile = GetProjectOrDepotFile(sector.DepotPath);

        if (sectorFile?.RootChunk is not worldStreamingSector wss)
        {
            return;
        }

        sector.Element = RenderSector(wss, Appearances[0], sectorFile);

        // the block names the sector's variants and says which the game loads by default
        foreach (var variant in sector.Variants)
        {
            if (variant is not null)
            {
                sector.Element.Variants[(int)(uint)variant.RangeIndex] =
                    (StringHelper.StringifyOrNull(variant.Name) ?? string.Empty, variant.EnabledByDefault);
            }
        }

        ApplySectorVisibility(sector.Element);
        sector.Element.Name = sector.Name.Replace("-", "n");
        sector.Element.Text = sector.Name;
        sector.IsLoaded = true;
        sector.ShowElements = true;
        sector.Text.IsRendering = false;
    }



    [RelayCommand]
    public void ClearSearch()
    {
        SearchActive = false;
        RenderBlock(_data as worldStreamingBlock);
    }

    [RelayCommand]
    public void SearchForPoint()
    {
        SearchActive = true;
        RenderBlock(_data as worldStreamingBlock);
        CenterCameraToCoord(SearchPoint);
    }

    [RelayCommand]
    public void AddSectorsToProject()
    {
        if (SelectedAppearance == null)
        {
            return;
        }

        foreach (var modelGroup in SelectedAppearance.ModelGroup)
        {
            if (!modelGroup.IsRendering || modelGroup is not SectorGroup sectorGroup)
            {
                continue;
            }

            // TODO: Could check if ep1 is found, not sure though if the same filename could be in both folders...

            var path = (ResourcePath)$@"base\worlds\03_night_city\_compiled\default\ep1\{sectorGroup.Text}.streamingsector";
            _gameController.GetController().AddToMod(path);

            path = (ResourcePath)$@"base\worlds\03_night_city\_compiled\default\{sectorGroup.Text}.streamingsector";
            _gameController.GetController().AddToMod(path);

        }
    }

    public void RenderBlockSolo()
    {
        if (IsRendered)
        {
            return;
        }
        IsRendered = true;
        RenderBlock(_data as worldStreamingBlock);
        SelectWorldNode();
    }

    public void RenderBlock(worldStreamingBlock? data)
    {
        if (data is null)
        {
            return;
        }

        Appearances = new();

        var app = new Appearance("All_Sectors");

        Appearances.Add(app);
        SelectedAppearance = app;

        var texts = new GroupModel3DExt()
        {
            Name = "SectorNames",
            Text = "SectorNames"
        };

        var sectors = new List<Sector>();

        var exterior = new GroupModel3DExt()
        {
            Name = "Exterior",
            Text = "Exterior",
        };
        var exterior_0 = new GroupModel3DExt()
        {
            Name = "Exterior_0",
            Text = "Exterior_0",
        };
        var exterior_1 = new GroupModel3DExt()
        {
            Name = "Exterior_1",
            Text = "Exterior_1",
        };
        var exterior_2 = new GroupModel3DExt()
        {
            Name = "Exterior_2",
            Text = "Exterior_2",
        };
        var exterior_3 = new GroupModel3DExt()
        {
            Name = "Exterior_3",
            Text = "Exterior_3",
        };
        var exterior_4 = new GroupModel3DExt()
        {
            Name = "Exterior_4",
            Text = "Exterior_4",
        };
        var exterior_5 = new GroupModel3DExt()
        {
            Name = "Exterior_5",
            Text = "Exterior_5",
        };
        var exterior_6 = new GroupModel3DExt()
        {
            Name = "Exterior_6",
            Text = "Exterior_6",
        };
        exterior.Children.Add(exterior_0);
        exterior.Children.Add(exterior_1);
        exterior.Children.Add(exterior_2);
        exterior.Children.Add(exterior_3);
        exterior.Children.Add(exterior_4);
        exterior.Children.Add(exterior_5);
        exterior.Children.Add(exterior_6);
        var interior = new GroupModel3DExt()
        {
            Name = "Interior",
            Text = "Interior",
        };
        var quest = new GroupModel3DExt()
        {
            Name = "Quest",
            Text = "Quest",
        };
        var navigation = new GroupModel3DExt()
        {
            Name = "Navigation",
            Text = "Navigation",
        };
        var alwaysLoaded = new GroupModel3DExt()
        {
            Name = "AlwaysLoaded",
            Text = "AlwaysLoaded",
        };
        var other = new GroupModel3DExt()
        {
            Name = "Other",
            Text = "Other",
        };

        foreach (var desc in data.Descriptors)
        {
            if (SearchActive && (!(SearchPoint.X < desc.StreamingBox.Max.X) || !(SearchPoint.X > desc.StreamingBox.Min.X) ||
                                 !(SearchPoint.Y < desc.StreamingBox.Max.Y) || !(SearchPoint.Y > desc.StreamingBox.Min.Y) ||
                                 !(SearchPoint.Z < desc.StreamingBox.Max.Z) || !(SearchPoint.Z > desc.StreamingBox.Min.Z)))
            {
                continue;
            }

            var text = new BillboardText3D();
            text.TextInfo.Add(
                new TextInfo(Path.GetFileNameWithoutExtension(desc.Data.DepotPath.GetResolvedText()),
                    new SharpDX.Vector3((desc.StreamingBox.Max.X + desc.StreamingBox.Min.X) / 2, (desc.StreamingBox.Max.Z + desc.StreamingBox.Min.Z) / 2, -(desc.StreamingBox.Max.Y + desc.StreamingBox.Min.Y) / 2))
                {
                    Foreground = SharpDX.Color.Red,
                    Scale = 0.5f
                }
            );

            var bbText = new WKBillboardTextModel3D()
            {
                Geometry = text,
                Name = Path.GetFileNameWithoutExtension(desc.Data.DepotPath.GetResolvedText().NotNull()).Replace("-", "n"),
                Text = Path.GetFileNameWithoutExtension(desc.Data.DepotPath.GetResolvedText().NotNull()),
            };

            if (desc.Category == Enums.worldStreamingSectorCategory.Exterior)
            {
                //var mb = new MeshBuilder();

                //mb.AddBox(text.TextInfo[0].Origin,
                //    desc.StreamingBox.Max.X - desc.StreamingBox.Min.X,
                //    desc.StreamingBox.Max.Y - desc.StreamingBox.Min.Y,
                //    desc.StreamingBox.Max.Z - desc.StreamingBox.Min.Z);
                //mb.ComputeNormalsAndTangents(MeshFaces.Default);

                //var material = SetupPBRMaterial("DefaultMaterial");
                //material.AlbedoColor = new SharpDX.Color4(1f, 1f, 1f, 0.01f);

                //var mesh = new MeshGeometryModel3D()
                //{
                //    Geometry = mb.ToMeshGeometry3D(),
                //    Material = material,
                //    IsTransparent = true
                //};

                if (desc.Level == 0)
                {
                    exterior_0.Children.Add(bbText);
                    //exterior_0.Children.Add(mesh);
                }
                else if (desc.Level == 1)
                {
                    exterior_1.Children.Add(bbText);
                    //exterior_1.Children.Add(mesh);
                }
                else if (desc.Level == 2)
                {
                    exterior_2.Children.Add(bbText);
                    //exterior_2.Children.Add(mesh);
                }
                else if (desc.Level == 3)
                {
                    exterior_3.Children.Add(bbText);
                    //exterior_3.Children.Add(mesh);
                }
                else if (desc.Level == 4)
                {
                    exterior_4.Children.Add(bbText);
                    //exterior_4.Children.Add(mesh);
                }
                else if (desc.Level == 5)
                {
                    exterior_5.Children.Add(bbText);
                    //exterior_5.Children.Add(mesh);
                }
                else if (desc.Level == 6)
                {
                    exterior_6.Children.Add(bbText);
                    //exterior_6.Children.Add(mesh);
                }
                else
                {
                    exterior.Children.Add(bbText);
                    //exterior.Children.Add(mesh);
                }
            }
            else if (desc.Category == Enums.worldStreamingSectorCategory.Interior)
            {
                interior.Children.Add(bbText);
            }
            else if (desc.Category == Enums.worldStreamingSectorCategory.Quest)
            {
                quest.Children.Add(bbText);
            }
            else if (desc.Category == Enums.worldStreamingSectorCategory.Navigation)
            {
                navigation.Children.Add(bbText);
            }
            else if (desc.Category == Enums.worldStreamingSectorCategory.AlwaysLoaded)
            {
                alwaysLoaded.Children.Add(bbText);
            }
            else
            {
                other.Children.Add(bbText);
            }

            sectors.Add(new Sector(Path.GetFileNameWithoutExtension(desc.Data.DepotPath.GetResolvedText().NotNull()), bbText)
            {
                DepotPath = desc.Data.DepotPath,
                NumberOfHandles = desc.NumNodeRanges,
                Variants = desc.Variants
            });
        }
        Sectors = new List<Sector>(sectors.OrderBy(x => x.Name).ToList());
        texts.Children.Add(exterior);
        texts.Children.Add(interior);
        texts.Children.Add(quest);
        texts.Children.Add(navigation);
        texts.Children.Add(alwaysLoaded);
        texts.Children.Add(other);
        app.ModelGroup.Add(texts);

        FillBlockSectorVariants();

    }

    private void MouseDown3DBlock(object sender, MouseDown3DEventArgs args, MouseButtonEventArgs mouseButtonEventArgs)
    {
        if (Header != MeshViewHeaders.AllSectorPreview || mouseButtonEventArgs.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        switch (args.HitTestResult.ModelHit)
        {
            case WKBillboardTextModel3D text:
            {
                var sector = Sectors.FirstOrDefault(x => x.Text == text);
                if (sector is not null)
                {
                    try
                    {
                        LoadSector(sector);
                    }
                    catch (Exception ex)
                    {
                        Parent?.GetLoggerService().Error(ex);
                    }
                }

                args.Handled = true;
                break;
            }
            case MeshComponent group:
                SelectedItem = group;
                args.Handled = true;
                break;
            default:
                break;
        }
    }

    #endregion

    #region meshpreviewentity



    public void RenderEntitySolo()
    {
        if (IsRendered)
        {
            return;
        }
        IsRendered = true;
        try
        {
            RenderEntity(_data as entEntityTemplate);
            // a weapon's entity: its parts come from its records (see RDTMeshViewModel.Weapon.cs)
            LookForWeaponParts();
        }
        catch (Exception e)
        {
            _loggerService.Error(
                $"Failed to render entity. Please ensure that all your component names are unique. If they are, open a ticket:  \n${e}");
        }
    }

    /// <summary>
    /// Rig (entAnimatedComponent) and slot (entSlotComponent) components: the bones and slots
    /// other components are bound to. From the .ent and from the appearance's own components.
    /// </summary>
    private void CollectRigsAndSlots(IList<RedBaseClass> chunks)
    {
        foreach (var component in chunks)
        {
            switch (component)
            {
                case entSlotComponent slotset:
                {
                    var slots = new Dictionary<string, string>();
                    var slotTransforms = new Dictionary<string, Matrix3D>();
                    foreach (var slot in slotset.Slots)
                    {
                        var name = slot.SlotName.ToString().NotNull();

                        if (!slots.ContainsKey(name))
                        {
                            slots.Add(name, slot.BoneName.ToString().NotNull());

                            // the slot's offset from its bone
                            var slotMatrix = new Matrix3D();
                            slotMatrix.Rotate(ToQuaternion(slot.RelativeRotation));
                            slotMatrix.Translate(ToVector3D(slot.RelativePosition));
                            slotTransforms.Add(name, slotMatrix);
                        }
                    }

                    string? bindName = null, slotName = null;
                    if (slotset.ParentTransform?.GetValue() is entHardTransformBinding ehtb)
                    {
                        bindName = ehtb.BindName;
                        slotName = ehtb.SlotName;
                    }

                    var slotSetName = slotset.Name.ToString().NotNull();
                    if (!_slotSets.ContainsKey(slotSetName))
                    {
                        _slotSets.Add(slotSetName,
                            new SlotSet(slotSetName, bindName)
                            {
                                Matrix = ToSeparateMatrix(slotset.LocalTransform),
                                Slots = slots,
                                SlotTransforms = slotTransforms,
                                SlotName = slotName
                            });
                    }

                    break;
                }
                case entAnimatedComponent enc:
                {
                    var rigFile = GetProjectOrDepotFile(enc.Rig.DepotPath);

                    if (rigFile?.RootChunk is animRig rig)
                    {
                        var rigBones = new List<RigBone>();
                        for (var i = 0; i < rig.BoneNames.Count; i++)
                        {
                            var rigBone = new RigBone(rig.BoneNames[i].ToString().NotNull())
                            {
                                Matrix = ToSeparateMatrix(rig.BoneTransforms[i].NotNull())
                            };

                            if (rig.BoneParentIndexes[i] != -1)
                            {
                                rigBones[rig.BoneParentIndexes[i]].AddChild(rigBone);
                            }

                            rigBones.Add(rigBone);
                        }

                        string? bindName = null, slotName = null;
                        if ((enc.ParentTransform?.GetValue() ?? null) is entHardTransformBinding ehtb)
                        {
                            bindName = ehtb.BindName;
                            slotName = ehtb.SlotName;
                        }

                        Rigs[enc.Name.ToString().NotNull()] = new Rig(enc.Name.ToString().NotNull())
                        {
                            Bones = rigBones,
                            BindName = bindName,
                            SlotName = slotName
                        };
                        CollectRigRestPose(enc.Name.ToString().NotNull(), rig, enc.Rig.DepotPath.GetResolvedText(), bindName);
                    }

                    break;
                }

                default:
                    break;
            }
        }

        foreach (var rig in Rigs.Values)
        {
            if (rig.Parent is null && rig.BindName is not null && rig.BindName != rig.Name &&
                Rigs.TryGetValue(rig.BindName, out var parentRig))
            {
                parentRig.AddChild(rig);
            }
        }
    }

    /// <summary>
    /// An entity appearance from its components: bound ones under their parents, materials, meshes (moved to their
    /// rigs' rest pose where they are bound in another) and the LOD table.
    /// </summary>
    private Appearance BuildEntityAppearance(CName name, ResourcePath resource, List<LoadableModel> models)
    {
        var a = new Appearance(name.ToString().NotNull())
        {
            AppearanceName = name,
            Resource = resource,
            Models = models,
        };

        foreach (var model in a.Models)
        {
            if (a.Models.FirstOrDefault(x => x.Name == model.BindName) is var parentModel &&
                parentModel is not null)
            {
                parentModel.AddModel(model);
            }
            else
            {
                a.BindableModels.Add(model);
            }

            foreach (var material in model.Materials)
            {
                _buildingAppearance = a;
                a.RawMaterials[material.Name] = material;
            }

            if (model.MeshFile?.RootChunk is CMesh mesh)
            {
                var meshPath = model.DepotPath.GetResolvedText() ?? string.Empty;
                model.Meshes = MakeMeshShared(mesh, model.ChunkMask, model.AppearanceIndex, meshPath,
                    SkinBindCorrections(mesh, model.SkinName));
            }

            foreach (var m in model.Meshes)
            {
                if (!a.LODLUT.TryGetValue(m.LOD, out var value))
                {
                    value = new List<SubmeshComponent>();
                    a.LODLUT[m.LOD] = value;
                }

                value.Add(m);
            }
        }

        return a;
    }

    public GroupModel3DExt? RenderEntity(entEntityTemplate? ent, Appearance? appearance = null, string? appearanceName = null,
        string? sectorAppearance = null)
    {
        if (ent?.CompiledData.Data is not RedPackage pkg)
        {
            return null;
        }

        // this entity's light components (the appearances' are read with their meshes)
        ClearLightZones();
        CollectLightZones(pkg.Chunks);

        if (appearance != null)
        {
            // Sector: one entity after another. Rigs and slots of the previous entity
            // (same component names, other bones) must not place this one's components.
            Rigs.Clear();
            _slotSets.Clear();
            _rigRestPoses.Clear();
        }

        if (ent.Appearances.Count > 0)
        {
            CollectRigsAndSlots(pkg.Chunks);
            var entPlaced = CollectPlacedComponents(pkg.Chunks);

            List<entTemplateAppearance> appearances;
            if (appearance != null)
            {
                appearances = SectorEntityAppearances(ent, sectorAppearance);
            }
            else if (appearanceName == null)
            {
                appearances = ent.Appearances.ToList();
            }
            else
            {
                appearances = ent.Appearances.Where(x => x is not null && x.AppearanceName == appearanceName).ToList();
            }

            var element = new GroupModel3DExt();

            var idx = -1;
            foreach (var app in appearances)
            {
                idx++;
                if (app is null)
                {
                    _loggerService.Error($"appearance {idx} is null! Skipping...");
                    continue;
                }

                var appFile = GetProjectOrDepotFile(app.AppearanceResource.DepotPath);

                if (appFile is not { RootChunk: appearanceAppearanceResource aar })
                {
                    _loggerService.Error($"Failed to laod appearance {idx} from {app.AppearanceResource.DepotPath}");
                    continue;
                }

                // ArchiveXL dynamic variants will reuse name on empty appearance name
                if (app.AppearanceName == CName.Empty)
                {
                    app.AppearanceName = app.Name;
                }

                var appearanceDefs = aar.Appearances
                    .Select(handle => handle.GetValue())
                    .OfType<appearanceAppearanceDefinition>()
                    .GroupBy(value => (StringHelper.StringifyOrNull(value.Name) ?? string.Empty).Split("&")[0])
                    .ToDictionary(group => group.Key, group => group.First());

                var resolvedName = (StringHelper.StringifyOrNull(app.AppearanceName)
                                    ?? StringHelper.StringifyOrNull(app.Name)
                                    ?? "invalid name")
                    .Split("&")[0];
                if (!appearanceDefs.TryGetValue(resolvedName, out var appDef))
                {
                    _loggerService.Warning(
                        $"No appearance with the name {app.AppearanceName} found in {app.AppearanceResource.DepotPath}");
                    continue;
                }

                List<LoadableModel> loadableModels = new();
                var placed = new Dictionary<string, entIPlacedComponent>(entPlaced);
                if (appDef.CompiledData?.Data is RedPackage appPkg)
                {
                    CollectRigsAndSlots(appPkg.Chunks);
                    foreach (var (placedName, component) in CollectPlacedComponents(appPkg.Chunks))
                    {
                        placed[placedName] = component;
                    }

                    loadableModels.AddRange(LoadMeshes(appPkg.Chunks));
                }

                loadableModels.AddRange(LoadPartsValues(appDef));

                if (loadableModels.Count == 0)
                {
                    // e.g. an "invisible" appearance: valid, there is just nothing to draw
                    _loggerService.Info(
                        $"No components loaded for {app.AppearanceName} from {app.AppearanceResource.DepotPath}");
                    continue;
                }

                LoadPartsOverrides(appDef, loadableModels);
                ResolvePlacedParents(loadableModels, placed);

                var a = BuildEntityAppearance(app.AppearanceName, app.AppearanceResource.DepotPath, loadableModels);

                if (appearance == null)
                {
                    a.ModelGroup.AddRange(AddMeshesToRiggedGroups(a));
                    Appearances.Add(a);
                }
                else
                {
                    //appearance.ModelGroup.AddRange(a.ModelGroup);
                    var group = AddMeshesToRiggedGroups(a);
                    foreach (var model in group)
                    {
                        element.Children.Add(model);
                    }
                }
            }


            if (appearance == null && Appearances.Count > 0)
            {
                SelectedAppearance = Appearances[0];
            }

            return element;
        }

        // ent.appearances.Count == null => it's not a root entity
        CollectRigsAndSlots(pkg.Chunks);
        var rootPlaced = CollectPlacedComponents(pkg.Chunks);

        // a weapon's entity, put together from the parts picked in the weapon section
        if (appearance == null && WeaponSlots.Count > 0)
        {
            RenderWeapon(pkg, rootPlaced);
            return new GroupModel3DExt();
        }

        var models = LoadMeshes(pkg.Chunks);

        if (models.Count == 0)
        {
            return null;
        }

        ResolvePlacedParents(models, rootPlaced);

        var meshApp = appearance ?? new Appearance("Default") { Models = models };

        var cGroup = new MeshComponent() { WorldNodeIndex = string.Empty, WorldNodeDataIndices = string.Empty, };

        foreach (var model in models)
        {
            foreach (var material in model.Materials)
            {
                _buildingAppearance = meshApp;
                meshApp.RawMaterials[material.Name] = material;
            }

            if (model.MeshFile?.RootChunk is CMesh mesh)
            {
                var meshPath = model.DepotPath.GetResolvedText() ?? string.Empty;
                model.Meshes = MakeMeshShared(mesh, model.ChunkMask, model.AppearanceIndex, meshPath,
                    SkinBindCorrections(mesh, model.SkinName));
            }

            // the component's place in the entity (its own transform, then what it is bound to)
            var placedGroup = PlacedModelGroup(model, models);
            cGroup.Children.Add(placedGroup);

            foreach (var m in model.Meshes)
            {
                placedGroup.Children.Add(m);
                if (!meshApp.LODLUT.ContainsKey(m.LOD))
                {
                    meshApp.LODLUT[m.LOD] = new List<SubmeshComponent>();
                }

                meshApp.LODLUT[m.LOD].Add(m);
            }
        }

        if (appearance == null)
        {
            meshApp.ModelGroup.Add(cGroup);
            Appearances.Add(meshApp);

            // Load additional appearance variants from the referenced meshes
            var appearanceNames = models
                .SelectMany(model => model.MeshFile?.RootChunk is CMesh mesh
                    ? mesh.Appearances
                        .Select(h => h.GetValue())
                        .OfType<meshMeshAppearance>()
                        .Select(ma => ma.Name.ToString().NotNull())
                    : Array.Empty<string>())
                .Where(name => !string.IsNullOrWhiteSpace(name) &&
                               !name.Equals("default", StringComparison.OrdinalIgnoreCase) &&
                               !name.Equals(meshApp.AppearanceName?.ToString(), StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var variantName in appearanceNames)
            {
                var variantModels = LoadMeshes(pkg.Chunks, variantName);
                if (variantModels.Count == 0)
                    continue;
                ResolvePlacedParents(variantModels, rootPlaced);

                var variant = new Appearance(variantName)
                {
                    AppearanceName = variantName,
                    Models = variantModels
                };

                var variantGroup = new MeshComponent()
                {
                    WorldNodeIndex = string.Empty,
                    WorldNodeDataIndices = string.Empty
                };

                foreach (var model in variantModels)
                {
                    foreach (var material in model.Materials)
                    {
                        _buildingAppearance = variant;
                        variant.RawMaterials[material.Name] = material;
                    }

                    if (model.MeshFile?.RootChunk is CMesh modelMesh)
                    {
                        var meshPath = model.DepotPath.GetResolvedText() ?? string.Empty;
                        model.Meshes = MakeMeshShared(modelMesh, model.ChunkMask, model.AppearanceIndex, meshPath,
                            SkinBindCorrections(modelMesh, model.SkinName));
                    }

                    var placedGroup = PlacedModelGroup(model, variantModels);
                    variantGroup.Children.Add(placedGroup);

                    foreach (var submesh in model.Meshes)
                    {
                        placedGroup.Children.Add(submesh);
                        if (!variant.LODLUT.TryGetValue(submesh.LOD, out var lodMeshes))
                        {
                            lodMeshes = [];
                            variant.LODLUT[submesh.LOD] = lodMeshes;
                        }
                        lodMeshes.Add(submesh);
                    }
                }

                variant.ModelGroup.Add(variantGroup);
                Appearances.Add(variant);
            }

            SelectedAppearance = meshApp;
        }

        var el = new GroupModel3DExt();
        if (appearance != null)
        {
            // Sector: this entity's components. meshApp is the sector's appearance, whose
            // ModelGroup holds no entity yet, so the entity used to come back empty.
            el.Children.Add(cGroup);
            return el;
        }

        foreach (var model in meshApp.ModelGroup)
        {
            el.Children.Add(model);
        }

        return el;

    }

    #endregion

    private object? findMeshChild(object o)
    {
        switch (o)
        {
            case SectorGroup group:
            {
                foreach (var groupChild in group.Children)
                {
                    if (findMeshChild(groupChild) is { } result)
                    {
                        return result;
                    }
                }

                break;
            }
            case LoadableModel loadableModel:
                return loadableModel;
            case MeshComponent comp:
                if (comp.WorldNodeIndex == SelectedNodeIndex &&
                    (_matchNodeDataIndex is not { } entry || HasNodeDataIndex(comp.WorldNodeDataIndices, entry)))
                {
                    return comp;
                }

                // foreach (var compChild in comp.Children)
                // {
                //     if (findMeshChild(compChild) is { } found)
                //     {
                //         return found;
                //     }
                // }

                break;
            // the type folders of a sector (Meshes, Entities, ...) hold the node rows
            case GroupModel3DExt folder when IsSectorTypeFolder(folder):
                foreach (var folderChild in folder.Children)
                {
                    if (findMeshChild(folderChild) is { } result)
                    {
                        return result;
                    }
                }

                break;
            default:
                break;
        }

        return null;
    }
    // nodeData entry findMeshChild looks for, if any
    private int? _matchNodeDataIndex;

    private static bool HasNodeDataIndex(string? indices, int entry) =>
        !string.IsNullOrEmpty(indices) &&
        indices.Split(',').Any(i => int.TryParse(i.Trim(), System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out var value) && value == entry);

    /// <summary>
    /// Flies the camera so the whole box is in view, from the side it's looked at now (as Shift+click on a mesh).
    /// </summary>
    public void ZoomToBounds(SharpDX.BoundingBox v)
    {
        if (Camera == null)
        {
            return;
        }

        // Calculate the center of the bbox
        var bboxCenter = new SharpDX.Vector3(v.Center.X, v.Center.Y, v.Center.Z);

        // Calculate the maximum extent of the bbox
        var bboxExtent = v.Maximum - v.Minimum;
        var maxExtent = Math.Max(bboxExtent.X, Math.Max(bboxExtent.Y, bboxExtent.Z));

        // Calculate the distance from the camera to ensure the entire bbox is visible (45 degree field of view)
        var distance = maxExtent / (float)Math.Tan(SharpDX.MathUtil.DegreesToRadians(45.0f) / 2);

        var cameraPos = new SharpDX.Vector3((float)Camera.Position.X, (float)Camera.Position.Y, (float)Camera.Position.Z);

        // from the current side; a camera already at the center keeps its look direction
        var away = cameraPos - bboxCenter;
        if (away.LengthSquared() < 1e-6f)
        {
            away = -new SharpDX.Vector3((float)Camera.LookDirection.X, (float)Camera.LookDirection.Y, (float)Camera.LookDirection.Z);
        }

        // Calculate the new camera position and target
        var newPosition = bboxCenter + SharpDX.Vector3.Normalize(away) * distance;
        var newDirection = bboxCenter - newPosition;

        Camera.AnimateTo(
            new System.Windows.Media.Media3D.Point3D(newPosition.X, newPosition.Y, newPosition.Z),
            new Vector3D(newDirection.X, newDirection.Y, newDirection.Z),
            new Vector3D(0, 1, 0),
            s_cameraAnimationTime);
    }

    /// <summary>
    /// Sector objects (node index, nodeData index) to fly the camera to once they're found in the preview: set by
    /// "Show in Sector Preview" of the Sector Objects tab. The view takes them after a frame is drawn (see
    /// <see cref="TryTakePendingZoom"/>), so its own framing of a freshly loaded sector doesn't override the flight.
    /// </summary>
    public IReadOnlyList<(int NodeIndex, int NodeDataIndex)>? PendingZoom
    {
        get => _pendingZoom;
        set
        {
            _pendingZoom = value;
            _pendingZoomFrames = 0;
        }
    }

    private IReadOnlyList<(int NodeIndex, int NodeDataIndex)>? _pendingZoom;

    // frames drawn while the objects of PendingZoom weren't found (the sector still loading)
    private int _pendingZoomFrames;

    // about ten seconds of frames: a sector that loads slower than that is not waited for
    private const int PendingZoomMaxFrames = 600;

    /// <summary>
    /// The box of all objects of <see cref="PendingZoom"/> once they're rendered; then PendingZoom is cleared. Called
    /// by the view after each frame until it succeeds or gives up.
    /// </summary>
    public bool TryTakePendingZoom(out SharpDX.BoundingBox bounds)
    {
        bounds = default;
        if (PendingZoom is not { Count: > 0 } targets)
        {
            return false;
        }

        if (TryGetObjectsBounds(targets, out bounds))
        {
            PendingZoom = null;
            ZoomExtentsRequested = false;
            return true;
        }

        if (++_pendingZoomFrames > PendingZoomMaxFrames)
        {
            PreviewTrace($"[Zoom] none of the {targets.Count} object(s) found in the preview (node {targets[0].NodeIndex}, nodeData #{targets[0].NodeDataIndex})");
            PendingZoom = null;
        }

        return false;
    }

    // The world box of the objects found in the preview (node index, nodeData index); false while none is rendered
    // yet. Computed from the geometry and the transforms down the tree, not from Helix's BoundsWithTransform: that
    // one is only right once the node has been drawn, and parts never drawn (hidden appearance parts, collision)
    // kept their local box near the origin, which put the camera far away.
    private bool TryGetObjectsBounds(IReadOnlyList<(int NodeIndex, int NodeDataIndex)> targets, out SharpDX.BoundingBox bounds)
    {
        SharpDX.BoundingBox? box = null;
        foreach (var (nodeIndex, nodeDataIndex) in targets)
        {
            var index = nodeIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!AddNodeBounds(index, nodeDataIndex))
            {
                // the node's first row, as SelectWorldNode
                AddNodeBounds(index, null);
            }
        }

        bounds = box ?? default;
        return box is not null;

        bool AddNodeBounds(string index, int? entry)
        {
            var found = false;
            foreach (var appearance in Appearances)
            {
                foreach (var model in appearance.ModelGroup.AsList())
                {
                    found |= Visit(model, SharpDX.Matrix.Identity, false);
                }
            }

            return found;

            // inside: within the matching node row, every drawn submesh counts
            bool Visit(object element, SharpDX.Matrix parent, bool inside)
            {
                var world = element is HelixToolkit.Wpf.SharpDX.Element3D { Transform: { } transform } &&
                            !transform.Value.IsIdentity
                    ? ToSharpDxMatrix(transform.Value) * parent
                    : parent;

                switch (element)
                {
                    case SubmeshComponent submesh when inside:
                        if (submesh.IsRendering && submesh.Geometry is { } geometry &&
                            geometry.Bound.Maximum != geometry.Bound.Minimum)
                        {
                            var corners = geometry.Bound.GetCorners();
                            for (var c = 0; c < corners.Length; c++)
                            {
                                corners[c] = SharpDX.Vector3.TransformCoordinate(corners[c], world);
                            }

                            var part = SharpDX.BoundingBox.FromPoints(corners);
                            box = box is { } merged ? SharpDX.BoundingBox.Merge(merged, part) : part;
                        }

                        return true;
                    case MeshComponent row when !inside && row.WorldNodeIndex == index &&
                                                 (entry is not { } e || HasNodeDataIndex(row.WorldNodeDataIndices, e)):
                        foreach (var child in row.Children)
                        {
                            Visit(child, world, true);
                        }

                        return true;
                    case HelixToolkit.Wpf.SharpDX.GroupModel3D group when inside || group is SectorGroup || IsSectorTypeFolder(group):
                        var any = false;
                        foreach (var child in group.Children)
                        {
                            any |= Visit(child, world, inside);
                        }

                        return any;
                    default:
                        return false;
                }
            }
        }
    }

    private static SharpDX.Matrix ToSharpDxMatrix(System.Windows.Media.Media3D.Matrix3D m) => new(
        (float)m.M11, (float)m.M12, (float)m.M13, (float)m.M14,
        (float)m.M21, (float)m.M22, (float)m.M23, (float)m.M24,
        (float)m.M31, (float)m.M32, (float)m.M33, (float)m.M34,
        (float)m.OffsetX, (float)m.OffsetY, (float)m.OffsetZ, (float)m.M44);

    public void SelectWorldNode()
    {
        if (SelectedNodeIndex is null)
        {
            return;
        }

        // the row of the nodeData entry first (cooked nodes have one per inner node), else the node's first row
        _matchNodeDataIndex = SelectedNodeDataIndex;
        try
        {
            var found = FindSelectedWorldNode();
            if (found is null && SelectedNodeDataIndex is not null)
            {
                _matchNodeDataIndex = null;
                found = FindSelectedWorldNode();
            }

            SelectedItem = found;
        }
        finally
        {
            _matchNodeDataIndex = null;
        }
    }

    private object? FindSelectedWorldNode()
    {
        object? selectedMesh = null;
        foreach (var loadableModel in Models)
        {
            if (selectedMesh is not null)
            {
                continue;
            }

            selectedMesh = findMeshChild(loadableModel);
        }

        foreach (var appearance in Appearances)
        {
            appearance.ModelGroup.AsList().ForEach((model) =>
            {
                if (selectedMesh is not null)
                {
                    return;
                }

                selectedMesh = findMeshChild(model);
            });
        }

        return selectedMesh;
    }

    // Hair Gradient
    private record GradientEntry(float Value, byte R, byte G, byte B);

    private static float SrgbToLinear01(float x)
    {
        x = Math.Clamp(x, 0f, 1f);
        return x <= 0.04045f ? x / 12.92f : MathF.Pow((x + 0.055f) / 1.055f, 2.4f);
    }

    private static float LinearToSrgb01(float x)
    {
        x = Math.Clamp(x, 0f, 1f);
        return x <= 0.0031308f ? 12.92f * x : (1.055f * MathF.Pow(x, 1f / 2.4f)) - 0.055f;
    }

    private static byte LinearToSrgbByte(float x) => (byte)Math.Clamp((int)MathF.Round(LinearToSrgb01(x) * 255f), 0, 255);

    /// <summary>The BaseColorScale among a material's values (r, g, b, a), if it has one.</summary>
    private static bool TryGetBaseColorScale(IReadOnlyDictionary<string, object>? values, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out Vector4 scale)
    {
        if (values != null && values.TryGetValue("BaseColorScale", out var value) && value is Vector4 v4)
        {
            scale = v4;
            return true;
        }

        scale = null;
        return false;
    }

    /// <summary>The BaseColorScale of the named material of the shown appearance, if it has one.</summary>
    private bool TryGetBaseColorScale(string materialName, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out Vector4 scale)
    {
        scale = null;
        return TryGetRawMaterial(materialName, out var material) && TryGetBaseColorScale(material?.Values, out scale);
    }

    /// <summary>Multiplies a baked albedo by the material's BaseColorScale, if it has one.</summary>
    private static void ApplyBaseColorScale(Bitmap bmp, IReadOnlyDictionary<string, object> values)
    {
        if (TryGetBaseColorScale(values, out var scale))
        {
            ApplyBaseColorScale(bmp, scale.X, scale.Y, scale.Z);
        }
    }

    /// <summary>
    /// Multiplies an sRGB albedo by BaseColorScale the way the shader does: in linear space
    /// (a scale of 0.67 keeps white at about 84 % on screen, not 67 %). Values above 1 clip.
    /// </summary>
    private static unsafe void ApplyBaseColorScale(Bitmap bmp, float r, float g, float b)
    {
        if (r == 1f && g == 1f && b == 1f)
        {
            return;
        }

        static byte[] Lut(float scale)
        {
            var lut = new byte[256];
            for (var i = 0; i < 256; i++)
            {
                lut[i] = LinearToSrgbByte(SrgbToLinear01(i / 255f) * scale);
            }

            return lut;
        }

        var lr = Lut(r);
        var lg = Lut(g);
        var lb = Lut(b);
        var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
        var data = bmp.LockBits(rect, ImageLockMode.ReadWrite, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            var ptr = (byte*)data.Scan0;
            for (var y = 0; y < bmp.Height; y++)
            {
                var row = ptr + (y * data.Stride);
                for (var x = 0; x < bmp.Width; x++)
                {
                    var px = row + (x * 4);
                    px[0] = lb[px[0]];
                    px[1] = lg[px[1]];
                    px[2] = lr[px[2]];
                }
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }

    /// <summary>
    /// Blender ColorRamp (linear interpolation, constant past the ends) sampled at the 256
    /// possible factor values. Stop colors are sRGB bytes in the profile and are converted
    /// to linear first, like populate_color_ramp in the addon. Result: linear RGB triplets.
    /// No entries → gray ramp (factor used as the value).
    /// </summary>
    private static float[] BuildLinearRampLut(List<GradientEntry> entries)
    {
        var lut = new float[256 * 3];
        if (entries.Count == 0)
        {
            for (var i = 0; i < 256; i++)
            {
                lut[i * 3] = lut[i * 3 + 1] = lut[i * 3 + 2] = i / 255f;
            }
            return lut;
        }

        var stops = entries
            .OrderBy(e => e.Value)
            .Select(e => (e.Value, R: SrgbToLinear01(e.R / 255f), G: SrgbToLinear01(e.G / 255f), B: SrgbToLinear01(e.B / 255f)))
            .ToList();

        for (var i = 0; i < 256; i++)
        {
            var t = i / 255f;
            float r, g, b;
            if (t <= stops[0].Value)
            {
                (r, g, b) = (stops[0].R, stops[0].G, stops[0].B);
            }
            else if (t >= stops[^1].Value)
            {
                (r, g, b) = (stops[^1].R, stops[^1].G, stops[^1].B);
            }
            else
            {
                var k = 0;
                while (k < stops.Count - 2 && t > stops[k + 1].Value)
                    k++;
                var a = stops[k];
                var c = stops[k + 1];
                var range = c.Value - a.Value;
                var f = range > 0 ? (t - a.Value) / range : 0f;
                r = a.R + (c.R - a.R) * f;
                g = a.G + (c.G - a.G) * f;
                b = a.B + (c.B - a.B) * f;
            }

            lut[i * 3] = r;
            lut[i * 3 + 1] = g;
            lut[i * 3 + 2] = b;
        }

        return lut;
    }

    /// <summary>
    /// Single ramp (only one of Strand_ID / Strand_Gradient present): R as factor,
    /// linear interpolation, written back as sRGB.
    /// </summary>
    private void ApplyColorRamp(Bitmap bmp, List<GradientEntry> entries, float gamma = 1f)
    {
        _ = gamma;
        if (entries.Count == 0)
            return;

        var lut = BuildLinearRampLut(entries);
        var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
        var data = bmp.LockBits(rect, ImageLockMode.ReadWrite, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            unsafe
            {
                byte* ptr = (byte*)data.Scan0;
                int stride = data.Stride;
                for (int y = 0; y < bmp.Height; y++)
                    for (int x = 0; x < bmp.Width; x++)
                    {
                        int off = y * stride + x * 4;
                        int i = ptr[off + 2] * 3;
                        ptr[off + 0] = LinearToSrgbByte(lut[i + 2]);
                        ptr[off + 1] = LinearToSrgbByte(lut[i + 1]);
                        ptr[off + 2] = LinearToSrgbByte(lut[i]);
                    }
            }
        }
        finally { bmp.UnlockBits(data); }
    }

    /// <summary>
    /// Haircard albedo exactly as hair.py builds it, in linear color:
    ///   base  = ID ramp(Strand_ID.r),  blend = RootToTip ramp(Strand_Gradient.r)
    ///   low   = base * blend * 2
    ///   high  = 1 - (1 - base) * (1 - blend) * 2
    ///   color = clamp(lum(blend) > 0.5 ? high : low)        (lum weights 0.3/0.59/0.11)
    ///   color = clamp(color * 0.6)                          (Hair Global Albedo)
    /// Written to <paramref name="idBmp"/> RGB as sRGB; alpha is left for the alpha pass.
    /// Not included: the vertex-color hair shadow (ShadowStrength), which is per vertex.
    /// </summary>
    private static void BakeHairCardColor(Bitmap idBmp, Bitmap gradBmp,
        List<GradientEntry> idEntries, List<GradientEntry> rootToTipEntries)
    {
        var idLut = BuildLinearRampLut(idEntries);
        var rtLut = BuildLinearRampLut(rootToTipEntries);

        var rect = new Rectangle(0, 0, idBmp.Width, idBmp.Height);
        var idData = idBmp.LockBits(rect, ImageLockMode.ReadWrite, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var gData = gradBmp.LockBits(rect, ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            unsafe
            {
                byte* ip = (byte*)idData.Scan0;
                byte* gp = (byte*)gData.Scan0;
                int iStride = idData.Stride;
                int gStride = gData.Stride;
                const float globalAlbedo = 0.6f;

                for (int y = 0; y < idBmp.Height; y++)
                {
                    for (int x = 0; x < idBmp.Width; x++)
                    {
                        int io = y * iStride + x * 4;
                        int go = y * gStride + x * 4;
                        int bi = ip[io + 2] * 3;   // Strand_ID.r
                        int si = gp[go + 2] * 3;   // Strand_Gradient.r

                        float br = idLut[bi], bg = idLut[bi + 1], bb = idLut[bi + 2];
                        float sr = rtLut[si], sg = rtLut[si + 1], sb = rtLut[si + 2];

                        float lum = sr * 0.3f + sg * 0.59f + sb * 0.11f;
                        float r, g, b;
                        if (lum > 0.499999f)
                        {
                            r = 1f - (1f - br) * (1f - sr) * 2f;
                            g = 1f - (1f - bg) * (1f - sg) * 2f;
                            b = 1f - (1f - bb) * (1f - sb) * 2f;
                        }
                        else
                        {
                            r = br * sr * 2f;
                            g = bg * sg * 2f;
                            b = bb * sb * 2f;
                        }

                        r = Math.Clamp(r, 0f, 1f) * globalAlbedo;
                        g = Math.Clamp(g, 0f, 1f) * globalAlbedo;
                        b = Math.Clamp(b, 0f, 1f) * globalAlbedo;

                        ip[io + 0] = LinearToSrgbByte(b);
                        ip[io + 1] = LinearToSrgbByte(g);
                        ip[io + 2] = LinearToSrgbByte(r);
                    }
                }
            }
        }
        finally
        {
            idBmp.UnlockBits(idData);
            gradBmp.UnlockBits(gData);
        }
    }

    private (GradientEntry, GradientEntry, float) InterpolateGradient(List<GradientEntry> entries, float t)
    {
        if (entries.Count == 0)
            return (new(0, 128, 128, 128), new(0, 128, 128, 128), 0);
        if (t <= entries[0].Value)
            return (entries[0], entries[0], 0);
        if (t >= entries[^1].Value)
            return (entries[^1], entries[^1], 0);
        for (int i = 0; i < entries.Count - 1; i++)
            if (t >= entries[i].Value && t <= entries[i + 1].Value)
            {
                float range = entries[i + 1].Value - entries[i].Value;
                return (entries[i], entries[i + 1], range > 0 ? (t - entries[i].Value) / range : 0);
            }
        return (entries[0], entries[0], 0);
    }

    /// <summary>
    /// Haircard color mix from hair.py _overlay (node names say Overlay, contents are Multiply):
    /// Overlay Low    = ID_color * RootTip_color          (Multiply, factor 1)
    /// Overlay Low×2  = that * (2,2,2)                    (Multiply by 2)
    /// Overlay High   = 1 - (1-ID)*(1-RootTip)*2          (Invert path)
    /// Result         = mix(low, high) by RootTip luminance >= 0.5
    /// </summary>
    private void OverlayBitmaps(Bitmap baseBmp, Bitmap blendBmp)
    {
        if (baseBmp.Width != blendBmp.Width || baseBmp.Height != blendBmp.Height)
            return;

        var rect = new Rectangle(0, 0, baseBmp.Width, baseBmp.Height);
        var baseData = baseBmp.LockBits(rect, ImageLockMode.ReadWrite, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var blendData = blendBmp.LockBits(rect, ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            unsafe
            {
                byte* b = (byte*)baseData.Scan0;
                byte* s = (byte*)blendData.Scan0;
                int stride = baseData.Stride;
                for (int y = 0; y < baseBmp.Height; y++)
                {
                    for (int x = 0; x < baseBmp.Width; x++)
                    {
                        int off = y * stride + x * 4;

                        float bb = b[off + 0] / 255f;
                        float bg = b[off + 1] / 255f;
                        float br = b[off + 2] / 255f;

                        float sb = s[off + 0] / 255f;
                        float sg = s[off + 1] / 255f;
                        float sr = s[off + 2] / 255f;

                        // Luminance of blend (Root/Tip)
                        float lum = sr * 0.3f + sg * 0.59f + sb * 0.11f;

                        // Overlay Low = base * blend * 2
                        float lowR = Math.Clamp(br * sr * 2f, 0f, 1f);
                        float lowG = Math.Clamp(bg * sg * 2f, 0f, 1f);
                        float lowB = Math.Clamp(bb * sb * 2f, 0f, 1f);

                        // Overlay High = 1 - (1-base)*(1-blend)*2
                        float highR = Math.Clamp(1f - (1f - br) * (1f - sr) * 2f, 0f, 1f);
                        float highG = Math.Clamp(1f - (1f - bg) * (1f - sg) * 2f, 0f, 1f);
                        float highB = Math.Clamp(1f - (1f - bb) * (1f - sb) * 2f, 0f, 1f);

                        float useHigh = lum >= 0.5f ? 1f : 0f;

                        b[off + 2] = (byte)((lowR * (1f - useHigh) + highR * useHigh) * 255f);
                        b[off + 1] = (byte)((lowG * (1f - useHigh) + highG * useHigh) * 255f);
                        b[off + 0] = (byte)((lowB * (1f - useHigh) + highB * useHigh) * 255f);
                    }
                }
            }
        }
        finally
        {
            baseBmp.UnlockBits(baseData);
            blendBmp.UnlockBits(blendData);
        }
    }

    private void ApplyGradientMapLookup(Bitmap target, Bitmap gradientMap)
    {
        int gradY = gradientMap.Height / 2;
        var gradColors = new Color[gradientMap.Width];
        for (int x = 0; x < gradientMap.Width; x++)
            gradColors[x] = gradientMap.GetPixel(x, gradY);

        var rect = new Rectangle(0, 0, target.Width, target.Height);
        var data = target.LockBits(rect, ImageLockMode.ReadWrite, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            unsafe
            {
                byte* ptr = (byte*)data.Scan0;
                int stride = data.Stride;
                for (int y = 0; y < target.Height; y++)
                {
                    for (int x = 0; x < target.Width; x++)
                    {
                        int off = y * stride + x * 4;
                        float lum = (ptr[off + 2] * 0.3f + ptr[off + 1] * 0.59f + ptr[off] * 0.11f) / 255f;
                        int idx = Math.Clamp((int)(lum * (gradColors.Length - 1)), 0, gradColors.Length - 1);
                        var c = gradColors[idx];
                        ptr[off + 0] = c.B;
                        ptr[off + 1] = c.G;
                        ptr[off + 2] = c.R;
                    }
                }
            }
        }
        finally { target.UnlockBits(data); }
    }

    // Eyes Gradient
    private void ApplyIrisGradient(Bitmap albedo, Bitmap mask, List<GradientEntry> entries)
    {
        Bitmap? resizedMask = null;
        if (mask.Width != albedo.Width || mask.Height != albedo.Height)
        {
            resizedMask = new Bitmap(albedo.Width, albedo.Height);
            using (var g = Graphics.FromImage(resizedMask))
                g.DrawImage(mask, 0, 0, albedo.Width, albedo.Height);
            mask = resizedMask;
        }

        var rect = new Rectangle(0, 0, albedo.Width, albedo.Height);
        var albData = albedo.LockBits(rect, ImageLockMode.ReadWrite, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var maskData = mask.LockBits(rect, ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            unsafe
            {
                byte* alb = (byte*)albData.Scan0;
                byte* msk = (byte*)maskData.Scan0;
                int stride = albData.Stride;
                for (int y = 0; y < albedo.Height; y++)
                {
                    for (int x = 0; x < albedo.Width; x++)
                    {
                        int off = y * stride + x * 4;
                        // R channel of mask → Color Ramp input
                        float rampInput = msk[off + 2] / 255f;
                        // Alpha of mask → mix factor
                        float mixFactor = msk[off + 3] / 255f;
                        if (mixFactor < 0.01f)
                            continue;

                        var (c1, c2, blend) = InterpolateGradient(entries, rampInput);
                        float gr = c1.R * (1 - blend) + c2.R * blend;
                        float gg = c1.G * (1 - blend) + c2.G * blend;
                        float gb = c1.B * (1 - blend) + c2.B * blend;

                        // Mix: A = albedo, B = gradient, factor = mask alpha
                        alb[off + 0] = (byte)(alb[off + 0] * (1 - mixFactor) + gb * mixFactor);
                        alb[off + 1] = (byte)(alb[off + 1] * (1 - mixFactor) + gg * mixFactor);
                        alb[off + 2] = (byte)(alb[off + 2] * (1 - mixFactor) + gr * mixFactor);
                    }
                }
            }
        }
        finally
        {
            albedo.UnlockBits(albData);
            mask.UnlockBits(maskData);
            resizedMask?.Dispose();
        }
    }

    [Flags]
    private enum MaterialKind
    {
        None = 0,
        Skin = 1 << 0,
        Hair = 1 << 1,
        Eyebrow = 1 << 2,
        Eye = 1 << 3,
        Makeup = 1 << 4,
        Nail = 1 << 5,
        Decal = 1 << 6,
        Glass = 1 << 7,
    }

    private static bool ContainsAny(string name, params string[] keys)
    {
        foreach (var k in keys)
            if (name.Contains(k, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    /// <summary>
    /// Decal roughness/metalness: placeholder (black=0, white=1) * scale + bias.
    /// </summary>
    private (float roughness, float metalness) GetDecalRoughMetal(string name, bool makeupKeys = false)
    {
        float rough = 0.8f, metal = 0f;

        Material? mat = null;
        if (TryGetRawMaterial(name, out var m))
            mat = m;

        if (mat?.Values == null)
            return (rough, metal);

        float ReadScaleBias(string texKey, string scaleKey, string biasKey, float fallback)
        {
            float baseVal = fallback;
            // Makeup decals name the maps RoughnessTexture / MetalnessTexture.
            if (mat.Values.TryGetValue(makeupKeys ? texKey + "Texture" : texKey, out var texObj) &&
                texObj is CResourceReference<ITexture> texRef)
            {
                var path = texRef.DepotPath.GetResolvedText() ?? "";
                if (path.Contains("black", StringComparison.OrdinalIgnoreCase))
                    baseVal = 0f;
                else if (path.Contains("white", StringComparison.OrdinalIgnoreCase))
                    baseVal = 1f;
                else if (path.Contains("grey", StringComparison.OrdinalIgnoreCase) || path.Contains("gray", StringComparison.OrdinalIgnoreCase))
                    baseVal = 0.5f;
            }

            float scale = 1f, bias = 0f;
            if (mat.Values.TryGetValue(scaleKey, out var scaleObj))
            {
                if (scaleObj is CFloat cf)
                    scale = (float)cf;
                else if (scaleObj is float f)
                    scale = f;
            }
            if (mat.Values.TryGetValue(biasKey, out var biasObj))
            {
                if (biasObj is CFloat cf)
                    bias = (float)cf;
                else if (biasObj is float f)
                    bias = f;
            }

            return Math.Clamp(baseVal * scale + bias, 0f, 1f);
        }

        rough = ReadScaleBias("Roughness", "RoughnessScale", "RoughnessBias", 0.8f);
        metal = ReadScaleBias("Metalness", "MetalnessScale", "MetalnessBias", 0f);
        return (rough, metal);
    }

    /// <summary>Swap G and B so tangent normals read as blue (Z in B).</summary>
    private static void SwapGreenBlue(Bitmap bmp)
    {
        var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
        var data = bmp.LockBits(rect, ImageLockMode.ReadWrite, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            unsafe
            {
                byte* ptr = (byte*)data.Scan0;
                int stride = data.Stride;
                for (int y = 0; y < bmp.Height; y++)
                    for (int x = 0; x < bmp.Width; x++)
                    {
                        int off = y * stride + x * 4;
                        (ptr[off + 0], ptr[off + 1]) = (ptr[off + 1], ptr[off + 0]);
                    }
            }
        }
        finally { bmp.UnlockBits(data); }
    }

    // direct base path (lowercase) -> root template path (lowercase), or "" when unresolved
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _templateCache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Follows BaseMaterial from the instance through any chain of .mi files to the root
    /// template (.mt / .remt). That template is what actually defines the shader, so it is
    /// a far better signal than the material name or the folder of the direct base .mi.
    /// </summary>
    private string? ResolveTemplatePath(CMaterialInstance? instance)
    {
        if (instance == null || instance.BaseMaterial.DepotPath == ResourcePath.Empty)
            return null;

        var directBase = instance.BaseMaterial.DepotPath.GetResolvedText() ?? string.Empty;
        if (directBase.Length == 0)
            return null;

        var cached = _templateCache.GetOrAdd(directBase, _ =>
        {
            var visited = new HashSet<ResourcePath>();
            CMaterialInstance? current = instance;
            while (current != null && current.BaseMaterial.DepotPath != ResourcePath.Empty &&
                   visited.Add(current.BaseMaterial.DepotPath))
            {
                var path = current.BaseMaterial.DepotPath;
                var text = (path.GetResolvedText() ?? string.Empty).Replace('/', '\\').ToLowerInvariant();
                if (text.EndsWith(".mt", StringComparison.Ordinal) || text.EndsWith(".remt", StringComparison.Ordinal))
                    return text;

                CR2WFile? file;
                try
                {
                    file = GetProjectOrDepotFile(path);
                }
                catch
                {
                    return string.Empty;
                }

                switch (file?.RootChunk)
                {
                    case CMaterialTemplate:
                        return text;
                    case CMaterialInstance next:
                        current = next;
                        break;
                    default:
                        return string.Empty;
                }
            }

            return string.Empty;
        });

        return cached.Length == 0 ? null : cached;
    }

    /// <summary>
    /// Makeup roughness / metalness map: G = RoughnessTexture.r * RoughnessScale + RoughnessBias,
    /// B = MetalnessTexture.r * MetalnessScale + MetalnessBias, at the size of the diffuse.
    /// </summary>
    private async Task BakeMakeupRoughMetal(Dictionary<string, object> dictionary, int w, int h, string path)
    {
        float Param(string key, float fallback) =>
            dictionary.TryGetValue(key, out var o) ? ReadFloat(o) : fallback;

        async Task<Bitmap?> Tex(string key) =>
            dictionary.TryGetValue(key, out var o) && o is CResourceReference<ITexture> r && r.DepotPath != ResourcePath.Empty
                ? await LoadTextureAsBitmap(r.DepotPath)
                : null;

        using var rough = await Tex("RoughnessTexture");
        using var metal = await Tex("MetalnessTexture");
        float rScale = Param("RoughnessScale", 1f), rBias = Param("RoughnessBias", 0f);
        float mScale = Param("MetalnessScale", 1f), mBias = Param("MetalnessBias", 0f);

        using var rm = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var rect = new Rectangle(0, 0, w, h);
        var dst = rm.LockBits(rect, ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        System.Drawing.Imaging.BitmapData? rd = null, md = null;
        try
        {
            if (rough != null)
                rd = rough.LockBits(new Rectangle(0, 0, rough.Width, rough.Height), ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            if (metal != null)
                md = metal.LockBits(new Rectangle(0, 0, metal.Width, metal.Height), ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            unsafe
            {
                byte* dp = (byte*)dst.Scan0;
                byte* rp = rd == null ? null : (byte*)rd.Scan0;
                byte* mp = md == null ? null : (byte*)md.Scan0;
                int rw = rough?.Width ?? 1, rh = rough?.Height ?? 1, mw = metal?.Width ?? 1, mh = metal?.Height ?? 1;
                for (var y = 0; y < h; y++)
                {
                    var row = dp + y * dst.Stride;
                    for (var x = 0; x < w; x++)
                    {
                        float r = rp != null ? rp[(y * rh / h) * rd!.Stride + (x * rw / w) * 4 + 2] / 255f : 0.5f;
                        float m = mp != null ? mp[(y * mh / h) * md!.Stride + (x * mw / w) * 4 + 2] / 255f : 0f;
                        row[x * 4 + 0] = (byte)(Math.Clamp(m * mScale + mBias, 0f, 1f) * 255f);
                        row[x * 4 + 1] = (byte)(Math.Clamp(r * rScale + rBias, 0f, 1f) * 255f);
                        row[x * 4 + 2] = 255;
                        row[x * 4 + 3] = 255;
                    }
                }
            }
        }
        finally
        {
            rm.UnlockBits(dst);
            if (rd != null)
                rough!.UnlockBits(rd);
            if (md != null)
                metal!.UnlockBits(md);
        }

        SavePngAtomic(rm, path);
    }

    /// <summary>Tangent normal map: XY scaled by the strength, Z rebuilt (glass NormalStrength).</summary>
    private static void ScaleNormalStrength(Bitmap bmp, float strength)
    {
        var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
        var data = bmp.LockBits(rect, ImageLockMode.ReadWrite, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            unsafe
            {
                for (var y = 0; y < bmp.Height; y++)
                {
                    var row = (byte*)data.Scan0 + y * data.Stride;
                    for (var x = 0; x < bmp.Width; x++)
                    {
                        var px = row + x * 4;
                        var nx = Math.Clamp((px[2] / 255f * 2f - 1f) * strength, -1f, 1f);
                        var ny = Math.Clamp((px[1] / 255f * 2f - 1f) * strength, -1f, 1f);
                        var nz = MathF.Sqrt(Math.Max(0f, 1f - nx * nx - ny * ny));
                        px[2] = (byte)((nx * 0.5f + 0.5f) * 255f);
                        px[1] = (byte)((ny * 0.5f + 0.5f) * 255f);
                        px[0] = (byte)((nz * 0.5f + 0.5f) * 255f);
                    }
                }
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }

    /// <summary>glass_deferred.mt: glass look, but opaque (no transmission).</summary>
    private bool IsDeferredGlass(string? name, Material? material = null)
    {
        if (material == null && (string.IsNullOrEmpty(name) || !TryGetRawMaterial(name, out material)))
            return false;

        return GetTemplateFileName(material).Equals("glass_deferred", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>UVGenScaleOffset of a terrain mesh's material (its local instances), if it has one.</summary>
    private static bool TryGetTerrainUvGen(CMesh mesh, out SharpDX.Vector4 uvGen)
    {
        IEnumerable<CMaterialInstance?> Instances()
        {
            foreach (var h in mesh.PreloadLocalMaterialInstances)
                yield return h?.GetValue() as CMaterialInstance;
            if (mesh.LocalMaterialBuffer?.Materials is { } local)
            {
                foreach (var m in local)
                    yield return m as CMaterialInstance;
            }
        }

        foreach (var instance in Instances())
        {
            if (instance == null)
                continue;

            foreach (var pair in instance.Values)
            {
                if (pair.Key.GetResolvedText() == "UVGenScaleOffset" && pair.Value is Vector4 v &&
                    Math.Abs((float)v.X) > 1e-6f && Math.Abs((float)v.Y) > 1e-6f)
                {
                    uvGen = new SharpDX.Vector4(v.X, v.Y, v.Z, v.W);
                    return true;
                }
            }
        }

        uvGen = default;
        return false;
    }

    /// <summary>Vegetation materials (speedtree_3d_v8_*.mt: twosided, onesided, seams, billboard, gradient recolor).</summary>
    private bool IsSpeedTreeMaterial(Material? material) =>
        GetTemplateFileName(material).StartsWith("speedtree_", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// SpeedTree maps under the names the bake reads: DiffuseMap -> BaseColor (its alpha is the
    /// leaf cut-out), NormalMap -> Normal, and an alpha threshold of 0.5 (as the Blender add-on).
    /// TransGlossMap (translucency / gloss packing) is not interpreted. Existing keys win.
    /// </summary>
    private void AddSpeedTreeAliases(Material? material, Dictionary<string, object> dictionary)
    {
        if (!IsSpeedTreeMaterial(material))
        {
            return;
        }

        if (!dictionary.ContainsKey("BaseColor") && dictionary.TryGetValue("DiffuseMap", out var diffuse))
        {
            dictionary["BaseColor"] = diffuse;
        }

        if (!dictionary.ContainsKey("Normal") && dictionary.TryGetValue("NormalMap", out var normal))
        {
            dictionary["Normal"] = normal;
        }

        // Bark without enableMask is opaque: its diffuse alpha is not a cut-out.
        if (!IsOpaqueSpeedTree(material) && !dictionary.ContainsKey("AlphaThreshold"))
        {
            dictionary["AlphaThreshold"] = (CFloat)0.5f;
        }
    }

    /// <summary>Leaves (not trunks or bark) of a SpeedTree material with a FoliageProfile set.</summary>
    private bool HasFoliageProfile(Material? material, IReadOnlyDictionary<string, object> dictionary) =>
        IsSpeedTreeMaterial(material) && !IsBarkSpeedTree(material) &&
        dictionary.TryGetValue("FoliageProfile", out var value) && value is IRedRef { DepotPath: var path } &&
        path != ResourcePath.Empty;

    /// <summary>
    /// Recolors SpeedTree leaves with the color gradient of their foliage profile (.fp): colorGradient, mixed in by
    /// colorGradientWeight (less by preserveOriginalColor), darkened by colorGradientDarkenWeight. The leaf keeps its
    /// own brightness and detail, the gradient gives the hue (a green atlas becomes a pink sakura). Only green to
    /// yellow pixels count as leaves: the brown branches of an atlas or a billboard keep their color.
    /// An approximation of the game's shader: it gives each tree its own place on the gradient, the preview takes
    /// the middle of the gradient's points (a typical tree).
    /// </summary>
    /// <returns>Whether the bitmap was recolored.</returns>
    private bool ApplyFoliageProfileTint(Bitmap bmp, Material? material, IReadOnlyDictionary<string, object> dictionary)
    {
        if (!HasFoliageProfile(material, dictionary) || dictionary["FoliageProfile"] is not IRedRef profileRef ||
            GetProjectOrDepotFile(profileRef.DepotPath)?.RootChunk is not CFoliageProfile profile)
        {
            return false;
        }

        var weight = Math.Clamp((float)profile.ColorGradientWeight, 0f, 1f) *
                     (1f - Math.Clamp((float)profile.PreserveOriginalColor, 0f, 1f));
        if (weight <= 0f || profile.ColorGradient.DepotPath == ResourcePath.Empty ||
            GetProjectOrDepotFile(profile.ColorGradient.DepotPath)?.RootChunk is not CGradient gradient ||
            gradient.GradientEntries.Count == 0)
        {
            return false;
        }

        var entries = gradient.GradientEntries
            .Select(e => new GradientEntry(e.Value, e.Color.Red, e.Color.Green, e.Color.Blue))
            .OrderBy(e => e.Value)
            .ToList();
        var (c1, c2, blend) = InterpolateGradient(entries, (entries[0].Value + entries[^1].Value) / 2f);
        var tintR = SrgbToLinear01(((c1.R * (1 - blend)) + (c2.R * blend)) / 255f);
        var tintG = SrgbToLinear01(((c1.G * (1 - blend)) + (c2.G * blend)) / 255f);
        var tintB = SrgbToLinear01(((c1.B * (1 - blend)) + (c2.B * blend)) / 255f);
        var tintLuminance = Math.Max((0.2126f * tintR) + (0.7152f * tintG) + (0.0722f * tintB), 1e-4f);
        var darken = 1f - Math.Clamp((float)profile.ColorGradientDarkenWeight, 0f, 1f);

        var linear = new float[256];
        for (var i = 0; i < 256; i++)
        {
            linear[i] = SrgbToLinear01(i / 255f);
        }

        var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
        var data = bmp.LockBits(rect, ImageLockMode.ReadWrite, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            unsafe
            {
                var ptr = (byte*)data.Scan0;
                for (var y = 0; y < bmp.Height; y++)
                {
                    var row = ptr + (y * data.Stride);
                    for (var x = 0; x < bmp.Width; x++)
                    {
                        var px = row + (x * 4);
                        if (px[3] == 0)
                        {
                            continue;
                        }

                        // BGRA
                        var leaf = LeafAmount(px[2], px[1], px[0]) * weight;
                        if (leaf <= 0f)
                        {
                            continue;
                        }

                        var b = linear[px[0]];
                        var g = linear[px[1]];
                        var r = linear[px[2]];
                        var scale = ((0.2126f * r) + (0.7152f * g) + (0.0722f * b)) / tintLuminance * darken;
                        px[0] = LinearToSrgbByte(b + (((tintB * scale) - b) * leaf));
                        px[1] = LinearToSrgbByte(g + (((tintG * scale) - g) * leaf));
                        px[2] = LinearToSrgbByte(r + (((tintR * scale) - r) * leaf));
                    }
                }
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }

        return true;
    }

    /// <summary>
    /// How much a pixel looks like a leaf, 0 to 1: yellow to green hues (about 60° to 160°) with some saturation.
    /// Brown branches (hue under 40°), gray and blue-green get 0, with a soft edge between.
    /// </summary>
    private static float LeafAmount(byte r, byte g, byte b)
    {
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        if (max == 0 || max == min)
        {
            return 0f;
        }

        var delta = (float)(max - min);
        var saturation = delta / max;
        float hue;
        if (max == r)
        {
            hue = 60f * (((g - b) / delta) % 6f);
        }
        else if (max == g)
        {
            hue = 60f * (((b - r) / delta) + 2f);
        }
        else
        {
            hue = 60f * (((r - g) / delta) + 4f);
        }

        if (hue < 0f)
        {
            hue += 360f;
        }

        return SmoothStep(40f, 60f, hue) * (1f - SmoothStep(160f, 190f, hue)) * SmoothStep(0.08f, 0.2f, saturation);

        static float SmoothStep(float from, float to, float x)
        {
            var t = Math.Clamp((x - from) / (to - from), 0f, 1f);
            return t * t * (3f - (2f * t));
        }
    }

    /// <summary>
    /// Bark of vegetation, seen from outside only (culled): one-sided trunks and branches
    /// (speedtree_3d_v8_onesided.mt) and seams, where a branch meets the trunk (speedtree_3d_v8_seams.mt).
    /// </summary>
    private bool IsBarkSpeedTree(Material? material)
    {
        if (!IsSpeedTreeMaterial(material))
        {
            return false;
        }

        var template = GetTemplateFileName(material);
        return (template.Contains("onesided", StringComparison.OrdinalIgnoreCase) &&
                !template.Contains("gradient", StringComparison.OrdinalIgnoreCase)) ||
               template.Contains("seams", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Bark drawn opaque: its instance has enableMask off, so the diffuse alpha is not a cut-out. With enableMask
    /// (seams, the ragged top of a lower trunk such as niwaki_bark_down) the alpha cuts it out, black where it is 0.
    /// </summary>
    private bool IsOpaqueSpeedTree(Material? material) =>
        IsBarkSpeedTree(material) && !(material?.Instance is { } instance && instance.EnableMask);

    /// <summary>A material on invisible.mt (e.g. base\fx\_shaders\invisible.mt): it draws nothing.</summary>
    private bool IsInvisibleMaterial(Material? material) =>
        GetTemplateFileName(material).Equals("invisible", StringComparison.OrdinalIgnoreCase);
    /// <summary>hologram.mt, hologram_two_sided.mt, hologram_txaa.mt, hologram_v2.mt.</summary>
    private bool IsHologram(Material? material) =>
        GetTemplateFileName(material).StartsWith("hologram", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A hologram as a flat glow, an approximation of the Blender add-on's hologram.py: the
    /// SurfaceColor (lit side) mixed with the FallofColor, twice as saturated, emitted and seen
    /// through (Opacity). No scanlines, dots, gradients or Fresnel falloff.
    /// </summary>
    private void SetupHologramMaterial(PBRMaterial material, Material raw)
    {
        static SharpDX.Color4 Color(object? value, float r, float g, float b) => value is CColor c
            ? new SharpDX.Color4(c.Red / 255f, c.Green / 255f, c.Blue / 255f, 1f)
            : new SharpDX.Color4(r / 255f, g / 255f, b / 255f, 1f);

        var surface = Color(FindMaterialValue(raw, "SurfaceColor"), 73f, 168f, 246f);
        var falloff = Color(FindMaterialValue(raw, "FallofColor"), 0f, 136f, 163f);
        // the add-on blends a fifth of the falloff color over the surface color
        var glow = new SharpDX.Color4(
            surface.Red * 0.8f + falloff.Red * 0.2f,
            surface.Green * 0.8f + falloff.Green * 0.2f,
            surface.Blue * 0.8f + falloff.Blue * 0.2f, 1f);
        var gray = (glow.Red + glow.Green + glow.Blue) / 3f;
        glow = new SharpDX.Color4(
            Math.Clamp(gray + (glow.Red - gray) * 2f, 0f, 1f),
            Math.Clamp(gray + (glow.Green - gray) * 2f, 0f, 1f),
            Math.Clamp(gray + (glow.Blue - gray) * 2f, 0f, 1f), 1f);

        var opacity = FindMaterialValue(raw, "Opacity") is { } o ? Math.Clamp(ReadFloat(o), 0f, 1f) : 1f;

        // Scanlines: the shader reads the Scanline texture from the emissive slot.
        var scanlinePng = HologramScanlinePng(raw);
        var hasScanlines = scanlinePng != null && File.Exists(scanlinePng);

        material.AlbedoMap = null;
        material.NormalMap = null;
        material.RoughnessMetallicMap = null;
        material.EmissiveMap = hasScanlines ? GetOrCreateTexture(scanlinePng!) : null;
        material.RenderAlbedoMap = false;
        material.RenderNormalMap = false;
        material.RenderRoughnessMetallicMap = false;
        material.RenderEmissiveMap = hasScanlines;
        material.RenderEnvironmentMap = false;
        if (material is MultilayerPBRMaterial shaderMaterial)
        {
            var thickness = Math.Clamp(FindMaterialFloat(raw, "ScanlineThickness") ?? -0.578947f, -4f, 1f);
            shaderMaterial.Extras = new SurfaceExtras(
                ScanlineDensity: hasScanlines ? Math.Max(0f, FindMaterialFloat(raw, "OpaqueScanlineDensity") ?? 400f) : 0f,
                ScanlineStretch: 1f - thickness);
        }

        material.AlbedoColor = new SharpDX.Color4(0f, 0f, 0f, (hasScanlines ? 0.85f : 0.6f) * opacity);
        material.EmissiveColor = glow;
        material.MetallicFactor = 0f;
        material.RoughnessFactor = 1f;
    }

    /// <summary>The PNG of a hologram's Scanline texture (named after its path), or null without one.</summary>
    private string? HologramScanlinePng(Material material) =>
        FindMaterialValue(material, "Scanline") is IRedRef { DepotPath: var path } && path != ResourcePath.Empty
            ? Path.Combine(ISettingsManager.GetTemp_OBJPath(), $"hologram_scanline_{path.GetRedHash():X16}.png")
            : null;

    private async Task BakeHologramScanlines(Material material, bool force)
    {
        if (HologramScanlinePng(material) is not { } png || (!force && File.Exists(png)) ||
            FindMaterialValue(material, "Scanline") is not IRedRef scanline)
        {
            return;
        }

        if (await LoadTextureAsBitmap(scanline.DepotPath) is { } bmp)
        {
            using (bmp)
            {
                SavePngAtomic(bmp, png);
            }
        }
    }

    private string GetTemplateFileName(Material? material) =>
        Path.GetFileNameWithoutExtension(ResolveTemplatePath(material?.Instance as CMaterialInstance) ?? string.Empty);

    /// <summary>"template|direct base", lowercase, for the substring checks (emissive, wet decal, eye subtypes).</summary>
    private string? GetClassificationPath(Material? material)
    {
        if (material?.Instance is not CMaterialInstance inst)
            return null;

        var template = ResolveTemplatePath(inst) ?? string.Empty;
        var direct = (inst.BaseMaterial.DepotPath.GetResolvedText() ?? string.Empty).Replace('/', '\\').ToLowerInvariant();
        return template + "|" + direct;
    }

    /// <summary>
    /// Material kind, decided by the root template first. Name keywords are only used to
    /// split a template family the template cannot tell apart (hair cap vs other recolor
    /// decal, makeup / brows vs clothing decal, nails on metal_base), or as the old
    /// fallback when the template is unknown (e.g. a custom template from a mod).
    /// </summary>
    private MaterialKind ClassifyMaterialFor(string? name, Material? material = null)
    {
        if (material == null && !string.IsNullOrEmpty(name))
            TryGetRawMaterial(name, out material);

        var instance = material?.Instance as CMaterialInstance;
        var template = ResolveTemplatePath(instance);
        var directBase = instance?.BaseMaterial.DepotPath.GetResolvedText();
        if (template != null && ClassifyByTemplate(template, name, directBase) is { } byTemplate)
            return byTemplate;

        var kind = ClassifyMaterial(name, directBase);

        // The template could not be resolved (e.g. a mod .mi whose chain is incomplete):
        // a skin is still a skin when its base chain goes through the character skin
        // instances, whatever its name says ("..._tattoo" skins are not overlays).
        // ... unless it is multilayered (plastic / chrome skins of some NPCs).
        if (!Has(kind, MaterialKind.Skin) && instance != null && IsSkinByBaseChain(instance) && !IsMultilayered(material))
            return MaterialKind.Skin;
        if (Has(kind, MaterialKind.Skin) && IsMultilayered(material))
            return kind & ~MaterialKind.Skin;

        return kind;
    }

    /// <summary>
    /// Walks the .mi chain (a few levels) looking for the character skin template or the
    /// character skin instances (base\characters\common\skin\…, character_mat_instance).
    /// </summary>
    private bool IsSkinByBaseChain(CMaterialInstance instance)
    {
        CMaterialInstance? current = instance;
        for (var depth = 0; depth < 6 && current != null; depth++)
        {
            if (current.BaseMaterial.DepotPath == ResourcePath.Empty)
                return false;

            var path = (current.BaseMaterial.DepotPath.GetResolvedText() ?? string.Empty).Replace('/', '\\').ToLowerInvariant();
            if (IsSkinPath(path))
                return true;
            if (path.EndsWith(".mt", StringComparison.Ordinal) || path.EndsWith(".remt", StringComparison.Ordinal))
                return false;

            try
            {
                current = GetProjectOrDepotFile(current.BaseMaterial.DepotPath)?.RootChunk as CMaterialInstance;
            }
            catch
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>A multilayered material (its own values or the chain's give a multilayer setup).</summary>
    private bool IsMultilayered(Material? material) =>
        material != null &&
        (material.Values.ContainsKey("MultilayerSetup") || FindMaterialValue(material, "MultilayerSetup") != null);

    private static bool IsSkinPath(string path) =>
        path.EndsWith("skin.mt", StringComparison.Ordinal) ||
        path.EndsWith("skin_blendable.mt", StringComparison.Ordinal) ||
        path.EndsWith("skin_morph.mt", StringComparison.Ordinal) ||
        path.Contains("blackwall_blendable_skin", StringComparison.Ordinal) ||
        path.Contains("character_mat_instance", StringComparison.Ordinal) ||
        path.Contains("\\common\\skin\\", StringComparison.Ordinal);

    private static MaterialKind? ClassifyByTemplate(string templatePath, string? name, string? directBase = null)
    {
        var file = Path.GetFileNameWithoutExtension(templatePath);
        name ??= string.Empty;

        // Game templates: engine\materials\, base\materials\, base\fx\, ep1\fx\ (blackwall_objects).
        // Anything else (custom/mod templates) falls back to the old heuristics.
        var isGameTemplate = templatePath.StartsWith("engine\\", StringComparison.Ordinal) ||
                             templatePath.StartsWith("base\\materials\\", StringComparison.Ordinal) ||
                             templatePath.StartsWith("base\\fx\\", StringComparison.Ordinal) ||
                             templatePath.StartsWith("ep1\\fx\\", StringComparison.Ordinal);

        // skin, skin_blendable, skin_morph, blackwall_blendable_skin; not ver_skinned_mov (destructible palms and
        // plants, vertex-animated). A mod's template: any name with "skin".
        if (isGameTemplate
                ? file is "skin" or "blackwall_blendable_skin" || file.StartsWith("skin_", StringComparison.Ordinal)
                : file.Contains("skin", StringComparison.Ordinal))
            return MaterialKind.Skin;

        if (file is "hair" or "hair_blendable" or "blackwall_blendable_hair")
        {
            // Eyelashes are hair-shaded strands but get their own (dark, Strand_Alpha) bake.
            return name.Contains("lash", StringComparison.OrdinalIgnoreCase) ? MaterialKind.Eye : MaterialKind.Hair;
        }

        // eye, eye_blendable, eye_gradient*, eye_shadow*, blackwall_blendable_eye*
        if (file.StartsWith("eye", StringComparison.Ordinal) ||
            file.StartsWith("blackwall_blendable_eye", StringComparison.Ordinal))
            return MaterialKind.Eye;

        if (file.Contains("glass", StringComparison.Ordinal))
            return MaterialKind.Glass;

        if (file.Contains("decal", StringComparison.Ordinal))
        {
            // Hair caps / beards use mesh_decal_gradientmap_recolor (MaskTexture + GradientMap)
            if (file.Contains("gradientmap_recolor", StringComparison.Ordinal) && IsHairLikeName(name))
                return MaterialKind.Hair;
            // Face overlays are plain mesh_decal: only the name separates them from clothing decals.
            if (ContainsAny(name, "heb_", "hb_", "brow"))
                return MaterialKind.Eyebrow;
            // Face cyberware from the character creator (implants on the "freckles" and lips meshes,
            // .mi under ...\makeup\freckles\cyberware\) is metal with its own roughness / metalness
            // and normal: a decal, not a color-only makeup overlay.
            if (name.Contains("cyberware", StringComparison.OrdinalIgnoreCase) ||
                (directBase != null && directBase.Replace('/', '\\').Contains("\\cyberware\\", StringComparison.OrdinalIgnoreCase)))
                return MaterialKind.Decal;
            // Tattoo decals stay plain decals: the makeup overlay bake (DiffuseTexture tint) made
            // them, and the skin under them, look washed out.
            if (ContainsAny(name, "hx_", "freckle", "frecle", "makeup", "lipstick", "_lips"))
                return MaterialKind.Makeup;
            // Character creator makeup (lips, eyes, cheeks) often has a plain name such as
            // "gold_05_03": its .mi lives under character_customisation_items\makeup\.
            if (directBase != null &&
                directBase.Replace('/', '\\').Contains("character_customisation_items\\makeup\\", StringComparison.OrdinalIgnoreCase))
                return MaterialKind.Makeup;
            return MaterialKind.Decal;
        }

        if (file.StartsWith("metal_base", StringComparison.Ordinal))
        {
            if (name.Contains("nail", StringComparison.OrdinalIgnoreCase))
                return MaterialKind.Nail;
            // Stitches / zippers on metal_base still need decal handling (normals + alpha).
            if (ContainsAny(name, "stitch", "zipper", "sticker"))
                return MaterialKind.Decal;
            return MaterialKind.None;
        }

        return isGameTemplate ? MaterialKind.None : null;
    }

    private static bool IsHairLikeName(string? name) =>
        !string.IsNullOrEmpty(name) &&
        (ContainsAny(name, "hh_", "hair", "dread", "beard", "mustache", "soul_patch", "_cards", "_cap", "strand"));

    private static MaterialKind ClassifyMaterial(string? name, string? basePath = null)
    {
        if (string.IsNullOrEmpty(name) && string.IsNullOrEmpty(basePath))
            return MaterialKind.None;

        var kind = MaterialKind.None;
        var path = (basePath ?? "").Replace('/', '\\').ToLowerInvariant();
        // Hair-like: hh_ / hair / dread / beard, cards/cap, or hair_profiles path
        bool isHairLikeName = !string.IsNullOrEmpty(name) &&
                              (ContainsAny(name, "hh_", "hair", "dread", "beard", "mustache", "soul_patch") ||
                               name.Contains("hair_cap", StringComparison.OrdinalIgnoreCase) ||
                               name.Contains("_hair_cap", StringComparison.OrdinalIgnoreCase) ||
                               name.Contains("hair_card", StringComparison.OrdinalIgnoreCase) ||
                               name.Contains("_cards", StringComparison.OrdinalIgnoreCase) ||
                               name.Contains("_cap", StringComparison.OrdinalIgnoreCase) ||
                               name.Contains("strand", StringComparison.OrdinalIgnoreCase));

        // 1. Base material path (primary, like Blender addon registry)
        if (!string.IsNullOrEmpty(path))
        {
            if (IsSkinPath(path))
                kind |= MaterialKind.Skin;

            if (path.EndsWith("hair.mt") || path.EndsWith("hair_blendable.mt") ||
                path.Contains("blackwall_blendable_hair") || path.Contains("beard") ||
                path.Contains("hair_profiles") || path.Contains("\\hair\\"))
                kind |= MaterialKind.Hair;

            // Decals: skip pure Decal for hair-like names that use mesh_decal_gradientmap_recolor
            // (those keep special Hair/cap processing for MaskTexture + GradientMap)
            if ((path.Contains("mesh_decal") || path.Contains("decal_forward") ||
                 path.Contains("trail_decal") || path.Contains("vehicle_mesh_decal")) &&
                !isHairLikeName)
                kind |= MaterialKind.Decal;

            // metal_base is never a Decal by name alone (matches Blender addon:
            // classification is by base template path only).
            // Pure metal_base goes through the normal PBR path.

            // Eyes: match addon templates and common .mi paths.
            // Eyeball: eye.mt / eye_gradient.mt / eyeball_base.mi
            // Lashes / wetness: eyelash*.mi / eye_shadow*.mi / eye_wet
            if (!path.Contains("makeup") &&
                (path.EndsWith("eye.mt") || path.EndsWith("eye_blendable.mt") ||
                 path.Contains("eye_gradient") || path.Contains("blackwall_blendable_eye") ||
                 path.Contains("eye_shadow") || path.Contains("eye_wet") ||
                 path.Contains("eyelash") || path.Contains("eyeshadow") ||
                 path.Contains("eyeball") || path.Contains("\\eyes\\")))
                kind |= MaterialKind.Eye;

            if (path.Contains("makeup") || path.Contains("freckle") || path.Contains("eyebrow"))
                kind |= MaterialKind.Makeup;

            if (path.Contains("glass"))
                kind |= MaterialKind.Glass;
        }

        // 2. Name keywords (fallback + Hair exception for caps)
        if (!string.IsNullOrEmpty(name))
        {
            // Hair / cap always checked (covers hair caps on mesh_decal_gradientmap_recolor.mt)
            if (isHairLikeName)
                kind |= MaterialKind.Hair;

            // Other keywords only when base path gave nothing.
            // Name-based Decal for stitches/zipper/etc. so they get normals + alpha
            // even when the base template is metal_base (not mesh_decal).
            if (kind == MaterialKind.None)
            {
                if (ContainsAny(name, "h0_", "t0_", "skin", "head", "face"))
                    kind |= MaterialKind.Skin;

                if (ContainsAny(name, "heb_", "hb_", "brow"))
                    kind |= MaterialKind.Eyebrow;

                if ((name.Contains("he_", StringComparison.OrdinalIgnoreCase) &&
                     !name.Contains("heb_", StringComparison.OrdinalIgnoreCase)) ||
                    ContainsAny(name, "eyeball", "eyelash", "lash", "eyeshadow", "eyewetness",
                                "eye_wet", "wetness", "splineModeling", "eye_shadow", "eyemat", "_eye"))
                    kind |= MaterialKind.Eye;

                // A tattoo by name is a decal, unless the name already says skin ("..._skin_tattoo").
                if (ContainsAny(name, "hx_", "freckle", "frecle", "makeup", "lip"))
                    kind |= MaterialKind.Makeup;
                else if (name.Contains("tattoo", StringComparison.OrdinalIgnoreCase) && !Has(kind, MaterialKind.Skin))
                    kind |= MaterialKind.Decal;

                if (name.Contains("nail") || name.StartsWith("an0_") || name.StartsWith("an_"))
                    return MaterialKind.Nail;

                if (ContainsAny(name, "sticker", "decal", "stitch", "zipper", "bead1", "bead2", "bead3", "_scar", "cyberware", "dec1", "dec2", "dec3"))
                    kind |= MaterialKind.Decal;

                if (name.Contains("glass", StringComparison.OrdinalIgnoreCase))
                    kind |= MaterialKind.Glass;
            }
        }

        return kind;
    }
    private static bool Has(MaterialKind kind, MaterialKind flag) => (kind & flag) != 0;
}
