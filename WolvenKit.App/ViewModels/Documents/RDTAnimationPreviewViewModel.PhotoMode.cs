using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WolvenKit.App.Helpers;
using WolvenKit.RED4.Types;

namespace WolvenKit.App.ViewModels.Documents;

public partial class RDTAnimationPreviewViewModel
{
    private const string AutoPhoto = "Auto (animation name)";
    private const string CustomPhoto = "Custom item";
    private readonly Dictionary<CName, HashSet<string>> _photoMatches = new();
    private PhotoModeProp[] _photoDefinitions = [];
    private FoundProp? _photoProp;
    private bool _changingPhoto;
    [ObservableProperty] private bool _usePhotoMode;
    [ObservableProperty] private string[] _photoOptions = [AutoPhoto, CustomPhoto];
    [ObservableProperty] private string? _photoChoice = AutoPhoto;
    [ObservableProperty] private string _photoItem = "";
    [ObservableProperty] private bool _photoLeft;
    [ObservableProperty] private string _photoStatus = "";

    partial void OnUsePhotoModeChanged(bool value)
    {
        HasFoundProps = !value && _foundProps.Count > 0;
        if (value)
        {
            ReloadPhotoMode();
        }
        else
        {
            ApplyPhotoMode();
        }
    }

    partial void OnPhotoChoiceChanged(string? value)
    {
        if (!_changingPhoto && value != null)
        {
            ApplyPhotoMode();
        }
    }

    partial void OnPhotoLeftChanged(bool value)
    {
        if (PhotoChoice == CustomPhoto)
        {
            ApplyPhotoMode();
        }
    }

    [RelayCommand]
    private void UsePhotoItem()
    {
        if (PhotoChoice == CustomPhoto)
        {
            ApplyPhotoMode();
        }
        else
        {
            PhotoChoice = CustomPhoto;
        }
    }

    [RelayCommand]
    private void ReloadPhotoMode()
    {
        _photoMatches.Clear();
        _photoDefinitions = Flat("photo_mode.poseItems.poseItemsDefinitions") is IEnumerable<CString> definitions
            ? definitions.Select(d => PhotoModeProp.Parse(d.ToString())).OfType<PhotoModeProp>().Distinct().ToArray()
            : [];

        // Character lists store literal record names, including IDs absent from the hash dictionary.
        var listed = new[] { "photo_mode.character.malePoses", "photo_mode.character.femalePoses" }
            .SelectMany(path => Flat(path) is IEnumerable<CString> names
                ? names.Select(name => name.ToString()) : Enumerable.Empty<string>());
        foreach (var pose in Records("PhotoModePoses.").Concat(listed).Distinct(StringComparer.Ordinal))
        {
            if (Flat($"{pose}.animationName") is CName animation &&
                Flat($"{pose}.acceptedWeaponConfig") is CName config)
            {
                if (!_photoMatches.TryGetValue(animation, out var matches))
                {
                    _photoMatches[animation] = matches = new(StringComparer.Ordinal);
                }

                matches.Add(config.GetResolvedText() ?? $"0x{(ulong)config:X}");
            }
        }

        var previous = PhotoChoice;
        _changingPhoto = true;
        try
        {
            PhotoOptions = [AutoPhoto, CustomPhoto, .. _photoDefinitions.Select(d => d.Config).Distinct().Order(StringComparer.Ordinal)];
            PhotoChoice = previous != null && PhotoOptions.Contains(previous) ? previous : AutoPhoto;
        }
        finally
        {
            _changingPhoto = false;
        }

        ApplyPhotoMode();
    }

    private void ApplyPhotoMode()
    {
        ResolvePhotoProp();
        UpdatePropSlots();
    }

    private void ResolvePhotoProp()
    {
        _photoProp = null;
        PhotoStatus = "";
        if (!UsePhotoMode || SelectedClip is not { } clip)
        {
            return;
        }

        var choice = PhotoChoice;
        if (choice == AutoPhoto)
        {
            if (!_photoMatches.TryGetValue(clip.Name, out var matches))
            {
                PhotoStatus = _photoDefinitions.Length == 0
                    ? "No definitions. Open Tweak Browser, then reload."
                    : "No matching Photo Mode pose. Select a config or enter an item.";
                return;
            }

            if (matches.Count != 1)
            {
                PhotoStatus = "Choose a configuration: " + string.Join(", ", matches);
                return;
            }

            choice = matches.Single();
        }

        PhotoModeProp prop;
        if (choice == CustomPhoto)
        {
            var item = PhotoItem.Trim();
            if (!item.StartsWith("Items.", StringComparison.Ordinal) || item.Length == 6)
            {
                PhotoStatus = "Enter an Items.* record and click Apply.";
                return;
            }
            prop = new(CustomPhoto, item, PhotoLeft ? "WeaponLeft" : "WeaponRight");
        }
        else
        {
            var options = _photoDefinitions.Where(d => d.Config == choice).ToArray();
            if (options.Length != 1)
            {
                PhotoStatus = $"{choice}: no unique AddItemId. No prop applied.";
                return;
            }
            prop = options[0];
        }

        if (ItemEntity(prop.Item) is not { } entity)
        {
            PhotoStatus = $"Cannot resolve {prop.Item}. {WhyNoLooks(prop.Item)}";
            return;
        }

        PhotoStatus = $"{prop.Config} · {prop.Item} @ {prop.Bone}";
        _photoProp = new($"{entity} @ {prop.Bone}", null, "Photo Mode: " + PhotoStatus);
    }
}
