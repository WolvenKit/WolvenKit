using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using WolvenKit.RED4.CR2W;
using WolvenKit.RED4.Types;

namespace WolvenKit.App.Helpers.PosePacks;

public sealed partial class PoseClip(string name, float duration) : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    public string Name { get; } = name;
    public float Duration { get; } = duration;
    public bool ForNpcs { get; set; } = true;
    public bool Include { get; set; } = true;
    public string Label { get; set; } = DisplayName(name);

    private static string DisplayName(string value)
    {
        if (value.Length > 6 && value.EndsWith("_baked", StringComparison.OrdinalIgnoreCase))
        {
            value = value[..^6];
        }
        // Separate snake_case, camelCase, acronym boundaries and numbered variants.
        var spaced = Regex.Replace(value, @"(?<=\p{Ll})(?=\p{Lu})|(?<=\p{Lu})(?=\p{Lu}\p{Ll})|(?<=\p{L})(?=\d)", " ");
        var words = Regex.Split(spaced.Trim(), @"[_\s-]+").Where(w => w.Length > 0).ToArray();
        for (var i = 0; i < words.Length; i++)
        {
            var word = words[i];
            words[i] = word switch
            {
                "w" when i > 0 && i < words.Length - 1 => "with",
                "with" or "in" or "on" or "of" or "to" or "and" or "the" when i > 0 => word,
                "smg" or "hmg" or "lmg" or "npc" => word.ToUpperInvariant(),
                _ => char.ToUpperInvariant(word[0]) + word[1..]
            };
        }
        return words.Length == 0 ? value : string.Join(" ", words);
    }

    public void FormatOriginalLabel()
    {
        var formatted = DisplayName(Name);
        if (Label == Name || (Name.EndsWith("_baked", StringComparison.OrdinalIgnoreCase) &&
            Label.Trim() == formatted + " Baked"))
        {
            Label = formatted;
        }
    }
    public CaptureFrame? SourceFrame { get; set; }
    public string? CdprClip { get; set; }
    public string Time { get; set; } = "0";
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    [CommunityToolkit.Mvvm.ComponentModel.NotifyPropertyChangedFor(nameof(IsCustomItem))]
    private string _prop = "POSE_HIDE_WEAPON";
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsCustomItem => Prop.Trim().StartsWith("Items.", StringComparison.Ordinal);
    public static bool IsValidProp(string value) => Regex.IsMatch(value, @"\A(?:POSE_|Items\.)[A-Za-z0-9_]+\z");
    public string Hand { get; set; } = "Right";
}

public sealed class PoseSource(string fileName, string rig, List<PoseClip> clips)
{
    public string FileName { get; } = Path.GetFileName(fileName);
    public string Rig { get; } = rig;
    public bool Included { get; set; } = true;

    private string? _previewSnapshot;

    public void ApplyPropToAll(string value)
    {
        if (!PoseClip.IsValidProp(value)) throw new ArgumentException("Invalid prop or config.", nameof(value));
        foreach (var clip in Clips) clip.Prop = value;
    }

    public void BeginPreview()
    {
        Included = false;
        _previewSnapshot = System.Text.Json.JsonSerializer.Serialize(this);
    }

    public bool ShouldSaveInDraft() => Included || _previewSnapshot is null ||
        _previewSnapshot != System.Text.Json.JsonSerializer.Serialize(this);

    public string DepotPath { get; set; } = "";
    public List<PoseClip> Clips { get; } = clips;
    public string Group { get; set; } = RigName(rig);
    public bool ManAverage { get; set; } = RigName(rig).Equals("man_base", StringComparison.OrdinalIgnoreCase);
    private static readonly string[] s_manAverage =
        ["male", "aymeric", "dante", "dino", "dumdum", "garry", "goro", "altjohnny", "johnnyNPC", "johnny", "kerry", "muamar", "oda", "sebastian", "viktor", "wade"];

    public bool WomanAverage { get; set; } = RigName(rig).Equals("woman_base", StringComparison.OrdinalIgnoreCase);
    private static readonly string[] s_womanAverage =
        ["female", "alex", "alt", "aurore", "bluemoon", "cheri", "claire", "dakota", "evelyn", "hanako", "judy", "lana", "lina", "lizzy", "meredith", "misty", "myers", "panam", "purpleforce", "rachel", "redmenace", "regina", "rita", "rogueold", "rogueyoung", "songbird", "stella", "wakako"];

    public bool ManBig { get; set; } = RigName(rig).Equals("man_big", StringComparison.OrdinalIgnoreCase);
    private static readonly string[] s_manBig =
        ["jackie", "jesse", "kurt", "ozob", "reed", "river", "royce"];

    public bool Massive { get; set; } = RigName(rig).ToLowerInvariant() is "man_massive" or "adam_smasher_skeleton";
    public bool Cat { get; set; } = RigName(rig).Equals("amb_004__cyber_cat_skeleton", StringComparison.OrdinalIgnoreCase);

    [System.Text.Json.Serialization.JsonIgnore]
    public string[] Targets => (WomanAverage ? s_womanAverage : Array.Empty<string>())
        .Concat(ManAverage ? s_manAverage : [])
        .Concat(ManBig ? s_manBig : [])
        .Concat(Massive ? ["adamSmasher"] : Array.Empty<string>())
        .Concat(Cat ? ["quadruped"] : Array.Empty<string>())
        .Distinct().ToArray();

    internal static string TargetGroup(string target) =>
        s_womanAverage.Contains(target) ? "Female" :
        s_manAverage.Contains(target) ? "Male" :
        s_manBig.Contains(target) ? "Man Big" :
        target == "adamSmasher" ? "Massive" : "Cat";

    private static string RigName(string path) =>
        Path.GetFileNameWithoutExtension(path.Replace('\\', '/'));

    public static PoseSource Read(string file, string archive, Red4ParserService parser)
    {
        using var stream = File.OpenRead(file);
        using var reader = new BinaryReader(stream);
        if (!file.EndsWith(".anims", StringComparison.OrdinalIgnoreCase) ||
            !parser.TryReadRed4File(reader, false, out var red) || red.RootChunk is not animAnimSet set)
        {
            throw new InvalidDataException("Expected a RED4 animation set.");
        }

        var source = FromSet(file, set);
        source.DepotPath = ArchiveAnimationPath(archive, file);
        return source;
    }

    public static string ArchiveAnimationPath(string archive, string file)
    {
        var relative = Path.GetRelativePath(archive, file);
        return file.EndsWith(".anims", StringComparison.OrdinalIgnoreCase) &&
               !Path.IsPathRooted(relative) &&
               !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? relative.Replace('/', '\\')
            : "";
    }

    public static PoseSource FromSet(string file, animAnimSet set)
    {
        var clips = set.Animations.Select(entry => entry.Chunk?.Animation.Chunk)
            .OfType<animAnimation>()
            .Where(a => a.AnimationType == Enums.animAnimationType.Normal)
            .Select(a => new PoseClip(a.Name.GetResolvedText() ?? "", a.Duration));
        return Create(file, set.Rig.DepotPath.GetResolvedText() ?? "", clips);
    }

    private static PoseSource Create(string file, string rig, IEnumerable<PoseClip> animations)
    {
        var clips = animations.Where(a => !string.IsNullOrWhiteSpace(a.Name) && a.Name != "None")
            .DistinctBy(a => a.Name).ToList();
        if (clips.Count == 0)
        {
            throw new InvalidDataException("No named, non-additive animations found.");
        }
        return new PoseSource(file, rig, clips);
    }
}
