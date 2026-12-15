using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;

namespace WolvenKit.App.Helpers;

/// <summary>Immutable search criteria shared by the record and flat scans.</summary>
internal sealed class TweakSearch
{
    private readonly ulong? _decimal;
    private readonly ulong? _hex;
    private readonly Func<string, bool>? _matchName;

    public TweakSearch(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        _decimal = ulong.TryParse(text, out var dec) ? dec : null;
        _hex = ulong.TryParse(text, NumberStyles.HexNumber, CultureInfo.CurrentCulture, out var hex) ? hex : null;
        // Avoid a regex per row for plain identifiers. Keep CyberSearch for its full query language.
        _matchName = text.AsSpan().IndexOfAnyExcept(
            "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_") < 0
            ? name => name.Contains(text, StringComparison.OrdinalIgnoreCase)
            : CyberSearch.CompileText(text);
    }

    public bool Matches(ulong id, string name, bool resolved, bool showUnresolved) =>
        (resolved || showUnresolved) &&
        (_matchName is null || id == _decimal || id == _hex || (resolved && _matchName(name)));

    // Lists are immutable after loading. Avoid a second multi-million-entry list when all rows match.
    public static List<T> Filter<T>(List<T> source, Func<T, bool> matches, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        List<T>? result = null;
        for (var i = 0; i < source.Count; i++)
        {
            if ((i & 255) == 0)
            {
                token.ThrowIfCancellationRequested();
            }

            var entry = source[i];
            if (matches(entry))
            {
                result?.Add(entry);
            }
            else if (result is null)
            {
                result = source.GetRange(0, i);
            }
        }

        token.ThrowIfCancellationRequested();
        return result ?? source;
    }
}
