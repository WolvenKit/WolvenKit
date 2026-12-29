using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using WolvenKit.App.Helpers.PosePacks;
using WolvenKit.RED4.Types;

namespace WolvenKit.App.Helpers;

public sealed record CaptureItem(string Item, string Hand)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string Label => $"{Item} · {Hand}";

    public static ILookup<string, string> Index(IEnumerable<string> records,
        IReadOnlyDictionary<string, string> factories, Func<string, IRedType?> flat)
    {
        TweakDBID left = "AttachmentSlots.WeaponLeft";
        TweakDBID right = "AttachmentSlots.WeaponRight";
        var pairs = new List<(string Path, string Item)>();
        foreach (var record in records)
        {
            if (flat(record + ".placementSlots") is not IEnumerable<TweakDBID> slots ||
                !slots.Any(s => s.Equals(right) || s.Equals(left))) continue;
            if (flat(record + ".entityTemplatePath") is IRedRef template &&
                template.DepotPath.GetResolvedText() is { Length: > 0 } direct && direct != "None")
                pairs.Add((direct, record));
            else if (flat(record + ".entityName") is CName name && name.GetResolvedText() is { } key &&
                     factories.TryGetValue(key, out var entity))
                pairs.Add((entity, record));
        }
        return pairs.ToLookup(p => p.Path, p => p.Item, StringComparer.OrdinalIgnoreCase);
    }

    // An equip event identifies the item even when the preview resolved an appearance
    // instead of the entity factory's path. Never substitute a different look-alike item.
    public static CaptureItem? FromRecord(string item, string bone, IEnumerable<TweakDBID>? slots)
    {
        if (bone is not ("WeaponRight" or "WeaponLeft") || !item.StartsWith("Items.", StringComparison.Ordinal))
            return null;
        return slots == null || !slots.Any() ? new(item, bone["Weapon".Length..]) : Match(item, bone, slots);
    }

    public static CaptureItem? Match(string item, string bone, IEnumerable<TweakDBID> slots)
    {
        if (bone is not ("WeaponRight" or "WeaponLeft") || !item.StartsWith("Items.", StringComparison.Ordinal) ||
            !slots.Contains((TweakDBID)("AttachmentSlots." + bone))) return null;
        return new(item, bone["Weapon".Length..]);
    }
}

// Project metadata only. A changed or independently replaced .anims must never inherit stale bindings.
public sealed record CaptureItems(string Hash, Dictionary<string, CaptureItem> Bindings)
{
    public Dictionary<string, string> WeaponConfigs { get; init; } = new();
    public Dictionary<string, CaptureFrame> Frames { get; init; } = new();
    public Dictionary<string, string> CdprClips { get; init; } = new();

    public static string MetadataPath(string raw, string depotPath) =>
        Path.Combine(raw, "pose-captures", depotPath + ".items.json");

    public static CaptureItems Read(string path, byte[] data)
    {
        if (!File.Exists(path)) return new("", new());
        var meta = JsonSerializer.Deserialize<CaptureItems>(File.ReadAllBytes(path));
        if (meta?.Hash != Convert.ToHexString(SHA256.HashData(data))) return new("", new());
        return meta;
    }

    public static byte[]? Merge(byte[] original, byte[] captures, IEnumerable<CapturedPose> poses,
        CaptureItems metadata, Func<string, string, CapturedPose.Conflict> resolve)
    {
        var incoming = poses.ToDictionary(p => p.Name);
        var updates = new List<(string Source, string Target)>();
        var bytes = CapturedPose.Merge(original, captures, resolve, (from, to) => updates.Add((from, to)));
        foreach (var (from, to) in updates)
        {
            metadata.Set(to, incoming[from]);
        }
        return bytes;
    }

    public void Set(string name, CapturedPose pose)
    {
        if (pose.WeaponConfig is { } config) WeaponConfigs[name] = config;
        else WeaponConfigs.Remove(name);
        if (pose.WeaponConfig == null && pose.HeldItem is { } item) Bindings[name] = item;
        else Bindings.Remove(name);
        if (pose.SourceFrame is { } frame) Frames[name] = frame;
        else Frames.Remove(name);
        if (pose.CdprClip is { } original) CdprClips[name] = original;
        else CdprClips.Remove(name);
    }

    public static void Apply(string path, string file, PoseSource source)
    {
        if (!File.Exists(path)) return;
        var metadata = Read(path, File.ReadAllBytes(file));
        foreach (var clip in source.Clips)
        {
            clip.SourceFrame = metadata.Frames.GetValueOrDefault(clip.Name);
            clip.CdprClip = metadata.CdprClips.GetValueOrDefault(clip.Name);
            if (metadata.WeaponConfigs.TryGetValue(clip.Name, out var config) && config != null &&
                System.Text.RegularExpressions.Regex.IsMatch(config, @"\APOSE_[A-Za-z0-9_]+\z"))
                clip.Prop = config;
            else if (metadata.Bindings.TryGetValue(clip.Name, out var item) && item?.Hand is "Left" or "Right" &&
                item.Item?.StartsWith("Items.", StringComparison.Ordinal) == true)
            {
                clip.Prop = item.Item;
                clip.Hand = item.Hand;
            }
        }
    }

    public static void Save(string file, byte[] data, bool replace, string path, CaptureItems metadata)
    {
        if (metadata.WeaponConfigs.Count == 0 && metadata.Bindings.Count == 0 && metadata.CdprClips.Count == 0 && metadata.Frames.Count == 0 && !File.Exists(path))
        {
            CapturedPose.Save(file, data, replace);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var previous = File.Exists(path) ? File.ReadAllBytes(path) : null;
        var meta = metadata with { Hash = Convert.ToHexString(SHA256.HashData(data)) };
        CapturedPose.Save(path, JsonSerializer.SerializeToUtf8Bytes(meta), true);
        try
        {
            CapturedPose.Save(file, data, replace);
        }
        catch
        {
            if (previous == null) File.Delete(path);
            else CapturedPose.Save(path, previous, true);
            throw;
        }
    }
}
