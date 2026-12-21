using System;
using System.Collections.Generic;

namespace WolvenKit.App.Helpers;

internal sealed class PhotoItemGeometry
{
    private readonly Dictionary<string, bool> _items = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _looks = new(StringComparer.Ordinal);

    public bool IsVisible(string item, Func<string, string?> resolve, Func<string, bool> probe)
    {
        if (_items.TryGetValue(item, out var visible)) return visible;
        if (resolve(item) is not { Length: > 0 } path) return _items[item] = false;
        // Keep the appearance suffix. Two presets may share a file but use different meshes.
        if (!_looks.TryGetValue(path, out visible)) _looks[path] = visible = probe(path);
        return _items[item] = visible;
    }

    public void Clear()
    {
        _items.Clear();
        _looks.Clear();
    }
}
