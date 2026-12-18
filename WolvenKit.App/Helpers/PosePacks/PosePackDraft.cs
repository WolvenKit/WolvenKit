using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace WolvenKit.App.Helpers.PosePacks;

// Store the imported metadata so drafts can be opened without the original animation files.
public sealed record PosePackDraft(string Author, string Title, string Category, List<PoseSource> Sources,
    bool Yaml, bool Lua, bool ArchiveXL)
{
    public int Version { get; init; } = 1;
    public bool Localization { get; init; }
    public bool PoseNames { get; init; }
    public bool SplitCategories { get; init; }
    public string? CategoryKey { get; init; }
    public bool LegacyNpc { get; init; }
    public string LocalizationPath { get; init; } = "";

    private static readonly JsonSerializerOptions s_options = new()
    {
        WriteIndented = true,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    public string Serialize() => JsonSerializer.Serialize(this, s_options);

    public static PosePackDraft Parse(string json)
    {
        var draft = JsonSerializer.Deserialize<PosePackDraft>(json, s_options);
        if (draft is not { Version: 1 } || draft.Sources.Any(s => s is null || s.Clips.Count == 0 ||
            s.Clips.Any(c => c is null || string.IsNullOrWhiteSpace(c.Name) || c.Duration < 0 ||
                c.Hand is not ("Left" or "Right"))))
        {
            throw new InvalidDataException("Invalid or unsupported pose pack draft.");
        }
        return draft;
    }
}
