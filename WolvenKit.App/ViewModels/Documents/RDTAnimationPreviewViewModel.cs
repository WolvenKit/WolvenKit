using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HelixToolkit.SharpDX.Core;
using HelixToolkit.Wpf.SharpDX;
using WolvenKit.Common;
using WolvenKit.Common.Interfaces;
using WolvenKit.Core.Interfaces;
using animAnimSet = WolvenKit.RED4.Types.animAnimSet;
using animAnimationType = WolvenKit.RED4.Types.Enums.animAnimationType;
using animRig = WolvenKit.RED4.Types.animRig;
using DxVector3 = SharpDX.Vector3;
using GltfAnimation = SharpGLTF.Schema2.Animation;
using GltfModel = SharpGLTF.Schema2.ModelRoot;
using GltfNode = SharpGLTF.Schema2.Node;
using NMatrix = System.Numerics.Matrix4x4;
using NQuaternion = System.Numerics.Quaternion;
using NVector3 = System.Numerics.Vector3;

namespace WolvenKit.App.ViewModels.Documents;

/// <summary>One animation of the .anims file, as listed in the preview.</summary>
public sealed class AnimationPreviewClip
{
    public AnimationPreviewClip(string name, float duration, string kind, GltfAnimation animation)
    {
        Name = name;
        Duration = duration;
        Kind = kind;
        Animation = animation;
    }

    public string Name { get; }

    /// <summary>Seconds.</summary>
    public float Duration { get; }

    /// <summary>"Normal", "Additive"... (animAnimation.animationType).</summary>
    public string Kind { get; }

    public GltfAnimation Animation { get; }

    /// <summary>Its events (sounds, effects, foot plants...), as marks of the timeline.</summary>
    public IReadOnlyList<AnimationEventMark> Events { get; init; } = [];

    /// <summary>When a workspot item is equipped (held) or unequipped, in seconds, in time order.</summary>
    public IReadOnlyList<AnimationPropChange> PropChanges { get; init; } = [];

    /// <summary>One frame, or two as Blender exports them: a static pose (photo mode, AMM...).</summary>
    public bool IsPose => Duration <= 1.5 / RDTAnimationPreviewViewModel.FramesPerSecond;

    public string Details
    {
        get
        {
            var length = IsPose ? "pose" : $"{Duration:0.00} s";
            var count = Events.Sum(m => m.Count);
            var events = count == 0 ? "" : $" · {count} events";
            return Kind == nameof(animAnimationType.Normal) ? length + events : $"{length} · {Kind}{events}";
        }
    }
}

/// <summary>
/// The "Animation Preview" tab of an .anims file: plays its animations on the skeleton of its rig.
/// The animations are decoded the same way as the glTF export (<see cref="IModTools.GetAnimation"/>), so the preview
/// shows what an export would contain. Only the skeleton for now; additive animations are shown on top of the rig's
/// bind pose, as they are exported.
/// </summary>
public partial class RDTAnimationPreviewViewModel : RedDocumentTabViewModel, IDisposable
{
    /// <summary>The game's animations are sampled at 30 frames per second.</summary>
    public const double FramesPerSecond = 30;

    private readonly animAnimSet _animSet;
    private readonly ILoggerService _loggerService;
    private readonly IModTools _modTools;
    private readonly IArchiveManager _archiveManager;
    private readonly PreviewLogger _quietLogger;

    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = new();
    private TimeSpan _lastTick;

    private bool _loadStarted;
    private bool _decodedRootMotion;
    private bool _disposed;

    // the skeleton: joints of the rig's skin, their parent joint (-1 for none) and the world matrix of
    // a parent that is not a joint (identity when there is none)
    private GltfNode[] _joints = [];
    private int[] _parents = [];
    private NMatrix[] _outerParents = [];
    private NMatrix[] _world = [];
    private bool[] _worldDone = [];

    // not part of the body (see IsHelperName) / the rig's root: drawn only with "Helper bones"
    private bool[] _helpers = [];
    private bool[] _roots = [];

    private JointSampler[] _samplers = [];

    public RDTAnimationPreviewViewModel(animAnimSet animSet, RedDocumentViewModel file, ILoggerService loggerService,
        IModTools modTools, IArchiveManager archiveManager) : base(file, "Animation Preview")
    {
        _animSet = animSet;
        _loggerService = loggerService;
        _modTools = modTools;
        _archiveManager = archiveManager;
        _quietLogger = new PreviewLogger(loggerService);

        EffectsManager = new DefaultEffectsManager();
        Camera = new PerspectiveCamera
        {
            Position = new System.Windows.Media.Media3D.Point3D(0, 1.2, 3.5),
            LookDirection = new System.Windows.Media.Media3D.Vector3D(0, -0.3, -3.5),
            UpDirection = new System.Windows.Media.Media3D.Vector3D(0, 1, 0),
            NearPlaneDistance = 0.01,
            FarPlaneDistance = 1000,
        };

        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
        _timer.Tick += OnTick;
    }

    public override ERedDocumentItemType DocumentItemType => ERedDocumentItemType.W2rcBuffer;

    /// <summary>Null once disposed: the viewport lets it go before it is disposed.</summary>
    [ObservableProperty] private EffectsManager? _effectsManager;

    public HelixToolkit.Wpf.SharpDX.Camera Camera { get; }

    /// <summary>Asks the view to fit the camera to the skeleton.</summary>
    public event EventHandler? FitRequested;

    #region properties

    [ObservableProperty] private LineGeometry3D? _boneLines;

    [ObservableProperty] private PointGeometry3D? _jointPoints;

    [ObservableProperty] private LineGeometry3D? _helperLines;

    [ObservableProperty] private PointGeometry3D? _helperPoints;

    /// <summary>
    /// Also draws the rig's helper bones (IK targets and poles, control groups, weapon slots, trajectory...) and the
    /// lines from the rig's root, dimmed.
    /// </summary>
    [ObservableProperty] private bool _showHelperBones;

    partial void OnShowHelperBonesChanged(bool value) => UpdatePose();

    [ObservableProperty] private LineGeometry3D _gridLines = BuildGrid();

    [ObservableProperty] private string _status = "";

    [ObservableProperty] private bool _isBusy;

    [ObservableProperty] private IReadOnlyList<AnimationPreviewClip> _clips = [];

    [ObservableProperty] private IReadOnlyList<AnimationPreviewClip> _filteredClips = [];

    [ObservableProperty] private string _filterText = "";

    [ObservableProperty] private AnimationPreviewClip? _selectedClip;

    /// <summary>Seconds from the start of the selected animation.</summary>
    [ObservableProperty] private double _time;

    [ObservableProperty] private double _duration;

    [ObservableProperty] private bool _isPlaying;

    [ObservableProperty] private bool _loop = true;

    [ObservableProperty] private double _speed = 1;

    /// <summary>Plays the root motion (the character moves away from the origin); off keeps it in place.</summary>
    [ObservableProperty] private bool _rootMotion;

    [ObservableProperty] private string _timeLabel = "";

    /// <summary>The selected animation: how many bones it moves, or why it could not be read.</summary>
    [ObservableProperty] private string _clipStatus = "";

    /// <summary>The status in full (the rig's path, its bone counts), shown as the status's tooltip.</summary>
    [ObservableProperty] private string? _statusDetails;

    // a long message (a missing rig's path) is cut in the panel: in full in the tooltip, until details replace it
    partial void OnStatusChanged(string value) => StatusDetails = value;

    public IReadOnlyList<double> Speeds { get; } = [0.1, 0.25, 0.5, 1, 1.5, 2];

    private static bool? s_showShortcuts;

    /// <summary>The keyboard shortcuts in the corner of the viewport (the "?" button); kept between sessions.</summary>
    public bool ShowShortcuts
    {
        get => s_showShortcuts ??= LoadShowShortcuts();
        set
        {
            if (ShowShortcuts == value)
            {
                return;
            }

            s_showShortcuts = value;
            OnPropertyChanged();
            SaveShowShortcuts(value);
        }
    }

    private sealed record PreviewSettings(bool ShowShortcuts);

    private static string SettingsPath =>
        System.IO.Path.Combine(WolvenKit.App.Services.ISettingsManager.GetAppData(), "animationPreview.json");

    // shown until it is closed once
    private static bool LoadShowShortcuts()
    {
        try
        {
            if (System.IO.File.Exists(SettingsPath) &&
                System.Text.Json.JsonSerializer.Deserialize<PreviewSettings>(System.IO.File.ReadAllText(SettingsPath)) is { } saved)
            {
                return saved.ShowShortcuts;
            }
        }
        catch
        {
            // unreadable: the default
        }

        return true;
    }

    private static void SaveShowShortcuts(bool value)
    {
        try
        {
            System.IO.File.WriteAllText(SettingsPath, System.Text.Json.JsonSerializer.Serialize(new PreviewSettings(value)));
        }
        catch
        {
            // only a convenience
        }
    }

    #endregion

    #region lifecycle

    public override void Load()
    {
        if (!_loadStarted)
        {
            _loadStarted = true;
            _ = LoadAnimationsAsync();
            return;
        }

        if (IsPlaying)
        {
            StartClock();
        }
    }

    // the tab is hidden: nothing to draw
    public override void Unload() => StopClock();

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopClock();
        _timer.Tick -= OnTick;

        // the viewport first lets go of it (and stops drawing with it): disposed under it, a frame still being drawn
        // (closing WolvenKit) fails in Helix's PostRender
        var effects = EffectsManager;
        EffectsManager = null;
        effects?.Dispose();
    }

    #endregion

    #region loading

    private async Task LoadAnimationsAsync()
    {
        var keepClip = SelectedClip?.Name;
        var keepTime = Time;

        IsBusy = true;
        IsPlaying = false;
        _decodedRootMotion = RootMotion;
        Status = "Decoding animations...";

        try
        {
            var sourceRig = _animSet.Rig;
            var rigPath = sourceRig.DepotPath;
            var rigFile = Parent.GetFileFromDepotPathOrCache(rigPath);

            // opened while the game's archives are still loading: the lookup failed (and the document cached the
            // miss), so look again for a while before giving up
            for (var attempt = 0; rigFile?.RootChunk is not animRig && attempt < 15 && !_disposed; attempt++)
            {
                Status = $"Waiting for the rig: {rigPath.GetResolvedText() ?? rigPath.ToString()}";
                await Task.Delay(2000);
                lock (Parent.Files)
                {
                    Parent.Files.Remove(rigPath);
                }

                rigFile = Parent.GetFileFromDepotPathOrCache(rigPath);
            }

            if (rigFile?.RootChunk is not animRig)
            {
                Status = $"Rig not found: {rigPath.GetResolvedText() ?? rigPath.ToString()}";
                _loggerService.Warning($"Animation preview: {Status}");

                // shown again later: try again
                _loadStarted = false;
                return;
            }

            var animsFile = _outputPreview ?? Parent.Cr2wFile;
            var fileName = FileNameForLog();
            var rootMotion = _decodedRootMotion;

            var model = await Task.Run(() =>
            {
                var gltf = GltfModel.CreateModel();
                return _modTools.GetAnimation(animsFile, rigFile!, fileName, ref gltf, true, true, rootMotion,
                    _quietLogger) ? gltf : null;
            });

            if (_disposed)
            {
                return;
            }

            if (model is null || !SetupSkeleton(model))
            {
                Status = "The animations could not be decoded (see the log).";
                return;
            }

            SetCaptureRig(sourceRig);
            LoadRigGraph(rigPath.GetResolvedText());
            _trackNames = ((animRig)rigFile.RootChunk).TrackNames.Select(n => n.GetResolvedText() ?? "").ToArray();
            _isFacial = IsHeadRig(rigPath.GetResolvedText());
            LoadFacialSetup(rigPath.GetResolvedText(), (animRig)rigFile.RootChunk);
            _relaxedFingers = RelaxedFingersOf((animRig)rigFile.RootChunk);

            var kinds = new Dictionary<string, string>();
            foreach (var entry in _animSet.Animations)
            {
                if (entry.Chunk?.Animation.Chunk is { } anim && anim.Name.GetResolvedText() is { } name)
                {
                    kinds.TryAdd(name, ((animAnimationType)anim.AnimationType).ToString());
                }
            }

            var eventContainers = ReadEventContainers();
            Clips = model.LogicalAnimations
                .Select(a =>
                {
                    var duration = a.Channels.Count > 0 ? a.Duration : 0f;
                    return new AnimationPreviewClip(
                        a.Name ?? $"#{a.LogicalIndex}",
                        duration,
                        kinds.TryGetValue(a.Name ?? "", out var kind) ? kind : nameof(animAnimationType.Normal),
                        a)
                    {
                        Events = EventMarksOf(eventContainers.GetValueOrDefault(a.Name ?? ""), duration),
                        PropChanges = PropChangesOf(eventContainers.GetValueOrDefault(a.Name ?? "")),
                    };
                })
                .ToList();
            ApplyFilter();
            UpdatePose();
            SetDefaultBody(rigPath.GetResolvedText());
            if (IsSourcePreview) _ = FindWorkspotPropsAsync();

            Status = $"{Clips.Count} animations · {System.IO.Path.GetFileName(rigPath.GetResolvedText())}";
            StatusDetails = $"{Clips.Count} animations · {_joints.Length} bones ({_helpers.Count(h => h)} helpers) · rig {rigPath.GetResolvedText()}";

            SelectedClip = Clips.FirstOrDefault(c => c.Name == (keepClip ?? _preferredCapture)) ?? FilteredClips.FirstOrDefault();
            if (SelectedClip is not null && SelectedClip.Name == keepClip)
            {
                Time = Math.Min(keepTime, Duration);
            }

            if (keepClip is null)
            {
                FitRequested?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (Exception ex)
        {
            Status = $"The animations could not be decoded: {ex.Message}";
            _loggerService.Error(ex);
        }
        finally
        {
            IsBusy = false;
        }

        // switched while decoding
        if (!_disposed && _decodedRootMotion != RootMotion)
        {
            await LoadAnimationsAsync();
        }
    }

    private string FileNameForLog() =>
        string.IsNullOrEmpty(RelativeFilePath) ? "animation preview" : System.IO.Path.GetFileName(RelativeFilePath);

    private bool SetupSkeleton(GltfModel model)
    {
        var skin = model.LogicalSkins.FirstOrDefault(s => s.Name == "Armature");
        if (skin is null || skin.JointsCount == 0)
        {
            return false;
        }

        _joints = Enumerable.Range(0, skin.JointsCount).Select(i => skin.GetJoint(i).Joint).ToArray();

        ConfigurePropControls();
        var indices = new Dictionary<GltfNode, int>();
        for (var i = 0; i < _joints.Length; i++)
        {
            indices[_joints[i]] = i;
        }

        _parents = new int[_joints.Length];
        _outerParents = new NMatrix[_joints.Length];
        for (var i = 0; i < _joints.Length; i++)
        {
            var parent = _joints[i].VisualParent;
            _parents[i] = parent is not null && indices.TryGetValue(parent, out var p) ? p : -1;
            _outerParents[i] = _parents[i] < 0 && parent is not null ? parent.WorldMatrix : NMatrix.Identity;
        }

        _world = new NMatrix[_joints.Length];
        _followJoint = -2;
        _selectedJoint = -1;
        _worldDone = new bool[_joints.Length];
        // parents come first in the game's rigs; a helper's children are helpers too, except the trajectory's: some
        // rigs hang the whole body under it (a motorbike's Root -> Trajectory -> Base -> ...)
        _helpers = new bool[_joints.Length];
        _roots = new bool[_joints.Length];
        for (var i = 0; i < _joints.Length; i++)
        {
            var parent = _parents[i];
            _roots[i] = parent < 0;
            _helpers[i] = !_roots[i] && (IsHelperName(_joints[i].Name) ||
                                         (parent < i && _helpers[parent] && !IsTrajectory(_joints[parent].Name)));
        }

        _samplers = [];
        return true;
    }

    partial void OnRootMotionChanged(bool value)
    {
        if (_loadStarted && !IsBusy)
        {
            _ = LoadAnimationsAsync();
        }
    }

    #endregion

    #region clip list

    partial void OnFilterTextChanged(string value) => ApplyFilter();

    private void ApplyFilter()
    {
        var filter = FilterText.Trim();
        FilteredClips = filter.Length == 0
            ? Clips
            : Clips.Where(c => c.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    partial void OnSelectedClipChanged(AnimationPreviewClip? value)
    {
        // an error here would be lost in the list's binding: shown in the status and the log instead
        try
        {
            _samplers = value is null ? [] : _joints.Select(j => new JointSampler(j, value.Animation)).ToArray();
            if (value is not null)
            {
                ClipStatus = $"{_samplers.Count(j => j.IsAnimated)} of {_joints.Length} bones animated";
                if (RelaxFingers(value) is > 0 and var relaxed)
                {
                    ClipStatus += $" · fingers relaxed ({relaxed} bones at the rig's rest all along)";
                }
            }
        }
        catch (Exception ex)
        {
            _samplers = [];
            ClipStatus = $"{value?.Name}: could not be read ({ex.Message})";
            _loggerService.Error(ex);
        }

        Duration = value?.Duration ?? 0;
        KeepRange();
        HandStatus = ActiveHand is { } edits ? $"Pasted bones: {edits.Count}" : "";
        NotifyOffset();
        ResolvePhotoProp();
        UpdatePropSlots();
        UpdateBaseChoice();
        ClipEvents = value?.Events ?? [];
        _clipTracks = TracksOf(value);
        Time = 0;
        UpdatePose();
        UpdateCurrentEvents();
        UpdateCurrentTracks();
    }

    #endregion

    #region playback

    partial void OnTimeChanged(double value)
    {
        UpdatePose();
        UpdateCurrentEvents();
        UpdateCurrentTracks();
    }

    partial void OnIsPlayingChanged(bool value)
    {
        if (value)
        {
            // from the range's start when outside it, or at its end without the loop
            if (Time < PlayStart || Time > PlayEnd || (!Loop && Time >= PlayEnd))
            {
                Time = PlayStart;
            }

            StartClock();
        }
        else
        {
            StopClock();
        }
    }

    private void StartClock()
    {
        _clock.Restart();
        _lastTick = TimeSpan.Zero;
        _timer.Start();
    }

    private void StopClock()
    {
        _timer.Stop();
        _clock.Stop();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        var now = _clock.Elapsed;
        var step = (now - _lastTick).TotalSeconds * Speed;
        _lastTick = now;

        if (Duration <= 0)
        {
            IsPlaying = false;
            return;
        }

        var time = Time + step;
        var end = PlayEnd;
        if (time >= end)
        {
            var span = end - PlayStart;
            if (Loop && span > 0)
            {
                time = PlayStart + ((time - end) % span);
            }
            else
            {
                time = end;
                IsPlaying = false;
            }
        }

        Time = time;
    }

    [RelayCommand]
    private void TogglePlay() => IsPlaying = !IsPlaying && SelectedClip is not null;

    [RelayCommand]
    private void GoToStart()
    {
        IsPlaying = false;
        Time = 0;
    }

    [RelayCommand]
    private void PreviousFrame()
    {
        IsPlaying = false;
        Time = Math.Max(0, (Math.Round(Time * FramesPerSecond) - 1) / FramesPerSecond);
    }

    [RelayCommand]
    private void NextFrame()
    {
        IsPlaying = false;
        Time = Math.Min(Duration, (Math.Round(Time * FramesPerSecond) + 1) / FramesPerSecond);
    }

    /// <summary>
    /// One step back or forward (the A / D keys, as in Blender): a frame of an animation, or the previous / next
    /// entry of the list for a static pose.
    /// </summary>
    public void Step(int direction)
    {
        if (SelectedClip is { IsPose: true } || SelectedClip is null)
        {
            SwitchClip(direction);
            return;
        }

        if (direction < 0)
        {
            PreviousFrame();
        }
        else
        {
            NextFrame();
        }
    }

    /// <summary>
    /// The previous / next entry of the list (W / S): paused, at the same time as the one before where it fits, so
    /// two takes of a move can be compared frame by frame.
    /// </summary>
    public void SwitchClip(int direction)
    {
        var clips = FilteredClips;
        if (clips.Count == 0)
        {
            return;
        }

        var time = Time;
        var index = SelectedClip is null ? -1 : IndexOf(clips, SelectedClip);
        index = Math.Clamp(index + direction, 0, clips.Count - 1);

        IsPlaying = false;
        SelectedClip = clips[index];
        Time = Math.Min(time, Duration);
    }

    /// <summary>The first / last frame (Shift + A / D); nothing for a static pose.</summary>
    public void JumpToEnd(int direction)
    {
        if (SelectedClip is null or { IsPose: true })
        {
            return;
        }

        IsPlaying = false;
        Time = direction < 0 ? PlayStart : PlayEnd;
    }

    private static int IndexOf(IReadOnlyList<AnimationPreviewClip> clips, AnimationPreviewClip clip)
    {
        for (var i = 0; i < clips.Count; i++)
        {
            if (ReferenceEquals(clips[i], clip))
            {
                return i;
            }
        }

        return -1;
    }

    #endregion

    #region pose

    private void UpdatePose()
    {
        if (_joints.Length == 0)
        {
            return;
        }

        Array.Clear(_worldDone);
        var time = (float)Time;
        UpdateFacial(time);
        for (var i = 0; i < _joints.Length; i++)
        {
            World(i, time, _world, _worldDone);
        }

        ApplyRigGraph(_world);

        var lines = new Vector3Collection();
        var lineIndices = new IntCollection();
        var points = new Vector3Collection(_joints.Length);
        var helperLines = new Vector3Collection();
        var helperLineIndices = new IntCollection();
        var helperPoints = new Vector3Collection();
        for (var i = 0; i < _joints.Length; i++)
        {
            var position = ToPreview(_world[i].Translation);
            var parent = _parents[i];

            // the body: its bones and joints; the rest (helpers, the root and the lines from it) is dimmed or hidden
            var isBody = !_helpers[i] && !_roots[i];
            (isBody ? points : helperPoints).Add(position);

            if (parent >= 0)
            {
                var bodyLine = isBody && !_roots[parent];
                var (target, indices) = bodyLine ? (lines, lineIndices) : (helperLines, helperLineIndices);
                indices.Add(target.Count);
                target.Add(ToPreview(_world[parent].Translation));
                indices.Add(target.Count);
                target.Add(position);
            }
        }

        BoneLines = new LineGeometry3D { Positions = lines, Indices = lineIndices };
        JointPoints = new PointGeometry3D { Positions = points };
        HelperLines = ShowHelperBones && helperLines.Count > 0
            ? new LineGeometry3D { Positions = helperLines, Indices = helperLineIndices }
            : null;
        HelperPoints = ShowHelperBones && helperPoints.Count > 0 ? new PointGeometry3D { Positions = helperPoints } : null;

        SkinBody();
        FollowCamera();
        UpdateSelectedJoint();

        var frames = (int)Math.Round(Duration * FramesPerSecond);
        var frame = (int)Math.Round(Time * FramesPerSecond);
        TimeLabel = SelectedClip switch
        {
            null => "bind pose",
            { IsPose: true } => "static pose",
            _ => $"{Time:0.00} / {Duration:0.00} s   ·   frame {frame} / {frames}" + (HasRange
                ? $"   ·   loop {Math.Round(PlayStart * FramesPerSecond)}–{Math.Round(PlayEnd * FramesPerSecond)}"
                : ""),
        };
    }

    /// <summary>
    /// Bones that are not part of the body: the trajectory and reference joint, weapon slots, and the player rigs'
    /// control rig (Torso_* groups and IK / pole vector joints, arms_* spaces, arm_* / leg_* IK targets, weapon aim).
    /// Their children are helpers too (but not the trajectory's).
    /// </summary>
    private static bool IsTrajectory(string? name) =>
        string.Equals(name, "Trajectory", StringComparison.OrdinalIgnoreCase);

    private static bool IsHelperName(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        if (name.Equals("Trajectory", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("reference_joint", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("WeaponLeft", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("WeaponRight", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (var prefix in s_helperPrefixes)
        {
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return name.Contains("_ik", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("PoleVector", StringComparison.OrdinalIgnoreCase) ||
               name.Contains("fppCamera", StringComparison.OrdinalIgnoreCase);
    }

    private static readonly string[] s_helperPrefixes = ["Torso_", "arms_", "arm_", "leg_", "legs_", "weapon_target"];

    // parents first; the rig usually lists them first, but nothing relies on it
    private NMatrix SampleLocal(int index, float time)
    {
        var local = _samplers.Length != _joints.Length
            ? _joints[index].LocalMatrix
            : _baseClip is { } baseClip
                ? AdditiveOnBase(index, time, baseClip)
                : _samplers[index].LocalMatrix(time);

        // a face bone of a facial animation: its pose from the head's facial setup
        if (_facialLocals is { } face && index < face.Length && face[index] is { } faceLocal)
        {
            local = faceLocal;
        }

        return ApplyHandPose(index, local);
    }

    private NMatrix World(int index, float time, NMatrix[] world, bool[] done)
    {
        if (done[index])
        {
            return world[index];
        }

        var local = SampleLocal(index, time);
        var parent = _parents[index];
        world[index] = parent >= 0 ? local * World(parent, time, world, done) : local * _outerParents[index];
        done[index] = true;
        return world[index];
    }

    // the exported glTF is already in the preview's axes (Y up)
    private static DxVector3 ToPreview(NVector3 v) => new(v.X, v.Y, v.Z);

    private static LineGeometry3D BuildGrid()
    {
        const float half = 2f;
        const float step = 0.5f;

        var positions = new Vector3Collection();
        var indices = new IntCollection();
        for (var v = -half; v <= half + 0.001f; v += step)
        {
            indices.Add(positions.Count);
            positions.Add(new DxVector3(v, 0, -half));
            indices.Add(positions.Count);
            positions.Add(new DxVector3(v, 0, half));

            indices.Add(positions.Count);
            positions.Add(new DxVector3(-half, 0, v));
            indices.Add(positions.Count);
            positions.Add(new DxVector3(half, 0, v));
        }

        return new LineGeometry3D { Positions = positions, Indices = indices };
    }

    /// <summary>
    /// The decoder's messages are written for the glTF export ("Found 17 animations to export", root motion
    /// conflicts that only matter when re-importing...): the preview keeps only the errors.
    /// </summary>
    private sealed class PreviewLogger : ILoggerService
    {
        private readonly ILoggerService _log;

        public PreviewLogger(ILoggerService log) => _log = log;

        public WolvenKit.Common.LoggerVerbosity LoggerVerbosity => _log.LoggerVerbosity;

        public void SetLoggerVerbosity(WolvenKit.Common.LoggerVerbosity verbosity)
        {
        }

        public void Info(string s)
        {
        }

        public void Warning(string s)
        {
        }

        public void Success(string msg)
        {
        }

        public void Debug(string msg)
        {
        }

        public void Error(string msg) => _log.Error($"Animation preview: {msg}");

        public void Error(Exception exception) => _log.Error(exception);
    }

    /// <summary>Per joint: a finger's rotation in the rig's A-pose (a relaxed hand), else null.</summary>
    private NQuaternion?[] _relaxedFingers = [];

    private static readonly System.Text.RegularExpressions.Regex s_fingerBone =
        new("^(Left|Right)Hand(Thumb|Index|Middle|Ring|Pinky)[0-9]$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>The fingers' rotations in the rig's A-pose, by joint (in the preview's axes, as the keys are exported).</summary>
    private NQuaternion?[] RelaxedFingersOf(animRig rig)
    {
        var byName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < rig.BoneNames.Count; i++)
        {
            if (rig.BoneNames[i].GetResolvedText() is { Length: > 0 } name)
            {
                byName.TryAdd(name, i);
            }
        }

        var relaxed = new NQuaternion?[_joints.Length];
        for (var i = 0; i < _joints.Length; i++)
        {
            if (_joints[i].Name is { } name && s_fingerBone.IsMatch(name) &&
                byName.TryGetValue(name, out var bone) && bone < rig.APoseLS.Count)
            {
                var r = rig.APoseLS[bone].Rotation;
                var q = new NQuaternion(r.I, r.K, -r.J, r.R);
                relaxed[i] = q.LengthSquared() > 1e-8f ? NQuaternion.Normalize(q) : null;
            }
        }

        return relaxed;
    }

    /// <summary>
    /// A clip that leaves the fingers at the rig's rest (straight and spread) all along: in the game the hands come
    /// from another layer then (a scene's synced__ animations: their finger keys are all the rest pose); the preview
    /// shows them in the rig's A-pose, a relaxed hand. Not for additive clips (rest there means no change).
    /// </summary>
    private int RelaxFingers(AnimationPreviewClip clip)
    {
        if (IsAdditiveKind(clip.Kind) || _relaxedFingers.Length != _samplers.Length)
        {
            return 0;
        }

        var count = 0;
        for (var i = 0; i < _samplers.Length; i++)
        {
            if (_relaxedFingers[i] is { } relaxed && _samplers[i].RotationAtBind)
            {
                _samplers[i].RotationOverride = relaxed;
                count++;
            }
        }

        return count;
    }

    /// <summary>The curves of one joint in one animation; the rig's local transform where a curve is missing.</summary>
    /// <remarks>
    /// Sampled from the keys directly (step, linear, or the values of cubic spline keys): SharpGLTF's curve samplers
    /// returned the rest pose for short clips such as two-key static poses.
    /// </remarks>
    private sealed class JointSampler
    {
        private readonly Curve<NVector3>? _translation;
        private readonly Curve<NQuaternion>? _rotation;
        private readonly Curve<NVector3>? _scale;

        private readonly NVector3 _bindTranslation;
        private readonly NQuaternion _bindRotation;
        private readonly NVector3 _bindScale;

        public JointSampler(GltfNode joint, GltfAnimation animation)
        {
            var bind = joint.LocalTransform;
            _bindTranslation = bind.Translation;
            _bindRotation = bind.Rotation;
            _bindScale = bind.Scale;

            var curves = joint.GetCurveSamplers(animation);
            _translation = Curve<NVector3>.From(curves.Translation);
            _rotation = Curve<NQuaternion>.From(curves.Rotation);
            _scale = Curve<NVector3>.From(curves.Scale);
        }

        /// <summary>A rotation shown instead of the animation's (a finger it leaves at rest: relaxed).</summary>
        public NQuaternion? RotationOverride { get; set; }

        /// <summary>Whether the joint's rotation is the rig's rest all along (no curve, or every key at rest).</summary>
        public bool RotationAtBind =>
            _rotation is null || _rotation.All(q => MathF.Abs(NQuaternion.Dot(NQuaternion.Normalize(q), _bindRotation)) > 0.9999f);

        /// <summary>Whether the animation moves this joint at all.</summary>
        public bool IsAnimated => _translation is not null || _rotation is not null || _scale is not null;

        public (NVector3 Translation, NQuaternion Rotation, NVector3 Scale) Bind => (_bindTranslation, _bindRotation, _bindScale);

        public (NVector3 Translation, NQuaternion Rotation, NVector3 Scale) Sample(float time) =>
        (
            _translation?.Sample(time, NVector3.Lerp) ?? _bindTranslation,
            RotationOverride ?? NQuaternion.Normalize(_rotation?.Sample(time, NQuaternion.Slerp) ?? _bindRotation),
            _scale?.Sample(time, NVector3.Lerp) ?? _bindScale
        );

        public NMatrix LocalMatrix(float time)
        {
            var (t, r, s) = Sample(time);
            return Compose(t, r, s);
        }

        public static NMatrix Compose(NVector3 t, NQuaternion r, NVector3 s) =>
            NMatrix.CreateScale(s) * NMatrix.CreateFromQuaternion(r) * NMatrix.CreateTranslation(t);
    }

    private sealed class Curve<T> where T : struct
    {
        private readonly float[] _times;
        private readonly T[] _values;
        private readonly bool _step;

        private Curve(float[] times, T[] values, bool step)
        {
            _times = times;
            _values = values;
            _step = step;
        }

        public static Curve<T>? From(SharpGLTF.Schema2.IAnimationSampler<T>? sampler)
        {
            if (sampler is null)
            {
                return null;
            }

            (float Time, T Value)[] keys = sampler.InterpolationMode == SharpGLTF.Schema2.AnimationInterpolationMode.CUBICSPLINE
                ? sampler.GetCubicKeys().Select(k => (k.Key, k.Value.Value)).ToArray()
                : sampler.GetLinearKeys().Select(k => (k.Key, k.Value)).ToArray();

            if (keys.Length == 0)
            {
                return null;
            }

            Array.Sort(keys, (a, b) => a.Time.CompareTo(b.Time));
            return new Curve<T>(
                keys.Select(k => k.Time).ToArray(),
                keys.Select(k => k.Value).ToArray(),
                sampler.InterpolationMode == SharpGLTF.Schema2.AnimationInterpolationMode.STEP);
        }

        public bool All(Func<T, bool> predicate) => _values.All(predicate);

        public T Sample(float time, Func<T, T, float, T> interpolate)
        {
            if (_times.Length == 1 || time <= _times[0])
            {
                return _values[0];
            }

            var last = _times.Length - 1;
            if (time >= _times[last])
            {
                return _values[last];
            }

            // the last key at or before the time
            var index = Array.BinarySearch(_times, time);
            if (index < 0)
            {
                index = ~index - 1;
            }

            if (_step || index >= last)
            {
                return _values[index];
            }

            var span = _times[index + 1] - _times[index];
            var amount = span > 0 ? (time - _times[index]) / span : 0f;
            return interpolate(_values[index], _values[index + 1], amount);
        }
    }

    #endregion
}
