using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace WolvenKit.App.Helpers.PosePacks;

public sealed class PosePack(string author, string title, string category, IEnumerable<PoseSource> sources)
{
    public string Id { get; } = PackId(author, title);

    private static string PackId(string author, string title, string separator = "_")
    {
        var owner = Identifier(author);
        var name = Identifier(title);
        if (name.StartsWith(owner + "_", StringComparison.OrdinalIgnoreCase))
        {
            name = name[(owner.Length + 1)..].TrimStart('_');
        }
        return (owner + separator + name).ToLowerInvariant();
    }

    public static string PoseId(string author, string title, string group, string animation) =>
        $"PhotoModePoses.{PackId(author, title)}_{Identifier(group).ToLowerInvariant()}_{Identifier(animation).ToLowerInvariant()}";

    public static IEnumerable<string> ConfigurationNames(IEnumerable<string> definitions) =>
        definitions.Select(line => line.Split(':', 2)[0].Trim())
            .Where(name => Regex.IsMatch(name, @"\APOSE_[A-Za-z0-9_]+\z"))
            .OrderBy(name => name.StartsWith("POSE_WEAPON_", StringComparison.Ordinal))
            .ThenBy(name => name, StringComparer.Ordinal)
            .Prepend("POSE_HIDE_WEAPON")
            .Distinct(StringComparer.Ordinal);

    public string FileStem => Id;

    private static string Identifier(string value) => Regex.Replace(value, "[^a-zA-Z0-9_]+", "_").Trim('_');

    private static string Quote(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl))
        {
            throw new InvalidDataException("Names must contain visible text and no control characters.");
        }
        return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }

    private IEnumerable<(PoseSource Source, List<PoseClip> Clips)> Selected()
    {
        if (Identifier(author).Length == 0 || Identifier(title).Length == 0)
        {
            throw new InvalidDataException("Author and pack name must each include a Latin letter or digit for the record ID.");
        }
        var found = false;
        foreach (var source in sources.Where(s => s.Included))
        {
            var clips = source.Clips.Where(c => c.Include).ToList();
            if (clips.Count == 0)
            {
                continue;
            }
            found = true;
            yield return (source, clips);
        }
        if (!found)
        {
            throw new InvalidDataException("Select at least one animation.");
        }
    }

    private static string ArchivePath(PoseSource source)
    {
        var path = source.DepotPath.Trim().Replace('/', '\\');
        if (!path.EndsWith(".anims", StringComparison.OrdinalIgnoreCase) ||
            path.IndexOfAny([':', '*', '?', '"', '<', '>', '|']) >= 0 ||
            path.Split('\\').Any(s => s is "" or "." or "..") || path.Any(char.IsControl))
        {
            throw new InvalidDataException($"{source.FileName} needs an archive-relative .anims path.");
        }
        return path;
    }

    public static string DefaultLocalizationPath(IEnumerable<PoseSource> sets)
    {
        var source = sets.FirstOrDefault(s => s.Included && s.Clips.Any(c => c.Include))
            ?? throw new InvalidDataException("Select at least one animation.");
        var set = ArchivePath(source);
        return set[..(set.LastIndexOf('\\') + 1)] + "localization.json";
    }

    public string LocalizationPath(string input)
    {
        var path = input.Trim().Replace('/', '\\');
        if (path.Length == 0)
        {
            path = DefaultLocalizationPath(sources);
        }
        if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
            path.IndexOfAny([':', '*', '?', '"', '<', '>', '|']) >= 0 || path.Any(char.IsControl) ||
            path.Split('\\').Any(part => part.Length == 0 || part.EndsWith('.') || part != part.Trim()))
        {
            throw new InvalidDataException("Use an archive-relative localization .json path.");
        }
        return path;
    }

    public string ArchiveXL(string? localizationPath = null, bool legacyNpc = false)
    {
        var text = new StringBuilder();
        text.AppendLine("animations:");
        var entries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (source, _) in Selected())
        {
            var path = ArchivePath(source);
            if (source.Targets.Length == 0)
            {
                throw new InvalidDataException($"Select at least one Photo Mode rig for {source.FileName}.");
            }

            void Register(bool enabled, string entity)
            {
                if (enabled && entries.Add(entity + ":" + path))
                {
                    text.AppendLine($"  - entity: {entity}");
                    text.AppendLine($"    set: {Quote(path)}");
                }
            }

            text.AppendLine("  # Photo Mode scopes");
            Register(source.WomanAverage, "photomode_wa.ent");
            Register(source.ManAverage, "photomode_ma.ent");
            Register(source.ManBig, "photomode_mb.ent");
            Register(source.Massive, "photomode_mm.ent");
            Register(source.Cat, "photomode_cat.ent");
            const string folder = @"base\characters\entities\photomode_replacer\";
            if (legacyNpc && source.WomanAverage)
            {
                text.AppendLine("  # Female NPC replacers");
                Register(true, folder + "photomode_npc_woman_average.ent");
                Register(true, folder + "photomode_npc_npv_fem1.ent");
                Register(true, folder + "photomode_npc_npv_fem2.ent");
            }
            if (legacyNpc && source.ManAverage)
            {
                text.AppendLine("  # Male NPC replacers");
                Register(true, folder + "photomode_npc_man_average.ent");
                Register(true, folder + "photomode_npc_npv_masc1.ent");
                Register(true, folder + "photomode_npc_npv_masc2.ent");
            }
        }
        if (localizationPath is not null)
        {
            text.AppendLine();
            text.AppendLine("localization:");
            text.AppendLine("  onscreens:");
            text.AppendLine($"    en-us: {Quote(LocalizationPath(localizationPath))}");
        }
        return text.ToString();
    }

    public string WorldBuilder()
    {
        var text = new StringBuilder();
        text.AppendLine("return {");
        text.AppendLine($"  modder = {Quote(author)},");
        text.AppendLine($"  category = {Quote(title.Trim())},");
        text.AppendLine("  animsets = {");
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (source, clips) in Selected())
        {
            var path = ArchivePath(source);
            if (!paths.Add(path))
            {
                throw new InvalidDataException($"{source.FileName} needs a unique .anims path.");
            }
            text.AppendLine("    {");
            text.AppendLine($"      path = {Quote(path)},");
            if (!string.IsNullOrWhiteSpace(source.Group))
            {
                text.AppendLine($"      group = {Quote(source.Group)},");
            }
            text.AppendLine("      clips = {");
            foreach (var clip in clips)
            {
                text.AppendLine($"        {Quote(clip.Name)},");
            }
            text.AppendLine("      },");
            text.AppendLine("      names = {");
            foreach (var clip in clips)
            {
                text.AppendLine($"        [{Quote(clip.Name)}] = {Quote(clip.Label.Trim())},");
            }
            text.AppendLine("      },");
            text.AppendLine("    },");
        }
        text.AppendLine("  },");
        return text.AppendLine("}").ToString();
    }

    public static string DefaultCategoryKey(string author, string title) =>
        "UI-Photomode-" + Regex.Replace(PackId(author, title), "_+", "-");

    public static string LegacyCategoryKey(string author, string title) =>
        "UI-Photomode-" + PackId(author, title, "");

    public static string RigSuffix(string rig) => "_" + Identifier(rig).ToLowerInvariant();

    public string PhotoMode(PoseLocalization? localization = null, bool splitCategories = false, string? categoryKey = null)
    {
        var prefix = string.IsNullOrWhiteSpace(categoryKey) ? LegacyCategoryKey(author, title) : categoryKey.Trim();
        if (localization != null && !Regex.IsMatch(prefix, @"\AUI-Photomode-[a-zA-Z0-9][a-zA-Z0-9_-]*\z"))
        {
            throw new InvalidDataException("Use UI-Photomode- followed by letters, digits, hyphens or underscores.");
        }
        var categoryLabel = localization?.Register(prefix, category.Trim()) ?? category.Trim();
        var baseKey = "PhotoModePoseCategories." + Id;
        var categories = new List<string>();
        var yaml = new StringBuilder();
        yaml.AppendLine();
        yaml.AppendLine("# Pose definitions");
        var lists = new Dictionary<string, List<string>>();
        var props = new Dictionary<string, string>();
        var records = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (source, clips) in Selected())
        {
            var targets = source.Targets;
            if (targets.Length == 0)
            {
                throw new InvalidDataException($"Select at least one Photo Mode rig for {source.FileName}.");
            }
            foreach (var clip in clips)
            {
                if (!float.TryParse(clip.Time, NumberStyles.Float, CultureInfo.InvariantCulture, out var time) ||
                    !float.IsFinite(time) || time < 0 || time > clip.Duration)
                {
                    throw new InvalidDataException($"{clip.Name} needs a time from 0 to {clip.Duration} seconds. Use a decimal point.");
                }
                var eligible = targets.Where(t => clip.ForNpcs || t is "male" or "female").ToArray();
                if (eligible.Length == 0)
                {
                    throw new InvalidDataException($"{clip.Name} needs NPCs enabled or an Average rig for V.");
                }
                foreach (var variant in eligible.GroupBy(t => splitCategories ? RigSuffix(PoseSource.TargetGroup(t)) : ""))
                {
                    var key = baseKey + variant.Key;
                    if (!categories.Contains(key))
                    {
                        categories.Add(key);
                    }
                    var record = PoseId(author, title, source.Group, clip.Name) + variant.Key;
                    if (!records.Add(record))
                    {
                        throw new InvalidDataException($"Duplicate record {record}. Use distinct group names for different sets.");
                    }
                    var config = clip.Prop.Trim();
                    if (!PoseClip.IsValidProp(config) || (clip.IsCustomItem && clip.Hand is not ("Left" or "Right")))
                    {
                        throw new InvalidDataException($"{clip.Name} needs a POSE_* config or Items.* record with a valid slot.");
                    }
                    if (clip.IsCustomItem)
                    {
                        var item = config;
                        config = $"POSE_PROP_{Id}_{item[6..]}_{clip.Hand}";
                        props[config] = $"{config}:AddItemId={item},AttachmentSlots.Weapon{clip.Hand}";
                    }

                    yaml.AppendLine();
                    if (!string.IsNullOrWhiteSpace(clip.CdprClip))
                    {
                        var original = Regex.Replace(clip.CdprClip, @"[\p{Cc}\p{Zl}\p{Zp}]+", " ");
                        yaml.AppendLine($"# Captured from an original CD PROJEKT RED (CDPR) animation: {original}");
                    }
                    if (clip.SourceFrame is { } frame)
                    {
                        if (string.IsNullOrWhiteSpace(clip.CdprClip))
                            yaml.AppendLine("# Source animation: " + Regex.Replace(frame.Clip ?? "", @"[\p{Cc}\p{Zl}\p{Zp}]+", " "));
                        yaml.AppendLine(FormattableString.Invariant($"# Captured frame: {frame.Frame} ({frame.Seconds:0.00} s)"));
                    }
                    yaml.AppendLine($"{record}:");
                    yaml.AppendLine("  $base: PhotoModePoses.idle_stand_01");
                    yaml.AppendLine($"  acceptedWeaponConfig: {config}");
                    yaml.AppendLine($"  animationName: {Quote(clip.Name)}");
                    yaml.AppendLine($"  animationTime: {time.ToString("R", CultureInfo.InvariantCulture)}");
                    yaml.AppendLine($"  category: {key}");
                    var label = localization?.Register($"{prefix}-{Identifier(source.Group)}-{Identifier(clip.Name)}",
                        clip.Label.Trim(), pose: true) ?? clip.Label.Trim();
                    yaml.AppendLine($"  displayName: {Quote(label)}");
                    foreach (var target in variant)
                    {
                        if (!lists.TryGetValue(target, out var list))
                        {
                            lists.Add(target, list = []);
                        }
                        list.Add(record);
                    }
                }
            }
        }

        var header = new StringBuilder();
        header.AppendLine("# Pose categories");
        foreach (var key in categories)
        {
            header.AppendLine($"{key}:");
            header.AppendLine("  $base: PhotoModePoseCategories.idleCategory");
            header.AppendLine($"  categoryName: {key}");
            header.AppendLine($"  displayName: {Quote(categoryLabel)}");
            header.AppendLine();
        }
        header.AppendLine("photo_mode.character.poseCategories:");
        foreach (var key in categories)
        {
            header.AppendLine($"  - !append-once {key}");
        }
        yaml.Insert(0, header.ToString());

        if (props.Count > 0)
        {
            yaml.AppendLine();
            yaml.AppendLine("# Prop definitions");
            yaml.AppendLine("photo_mode.poseItems.poseItemsDefinitions:");
            foreach (var definition in props.Values)
            {
                yaml.AppendLine($"  - !append-once {definition}");
            }
        }
        // Each rig has an independent list even when it shares every pose with another rig.
        var groups = lists.GroupBy(pair => (Rig: PoseSource.TargetGroup(pair.Key), Records: string.Join("\n", pair.Value)))
            .OrderBy(group => group.Key.Rig switch { "Male" => 0, "Female" => 1, _ => 2 }).ToList();
        foreach (var group in groups)
        {
            yaml.AppendLine();
            yaml.AppendLine($"# {group.Key.Rig} poses");
            var first = group.First();
            var anchor = $"{Id}_{first.Key}NPCs";
            yaml.AppendLine($"photo_mode.character.{first.Key}Poses: &{anchor}");
            foreach (var record in first.Value)
            {
                yaml.AppendLine($"  - !append-once {record}");
            }
        }

        foreach (var group in groups.Where(group => group.Skip(1).Any()))
        {
            yaml.AppendLine();
            yaml.AppendLine($"# {group.Key.Rig} NPCs");
            var anchor = $"{Id}_{group.First().Key}NPCs";
            foreach (var target in group.Skip(1))
            {
                yaml.AppendLine($"photo_mode.character.{target.Key}Poses: *{anchor}");
            }
        }
        return yaml.ToString();
    }
}
