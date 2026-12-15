using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using WolvenKit.App.Helpers;
using Xunit;

namespace WolvenKit.UnitTests.App.Helpers;

public class TweakSearchTests
{
    [Theory]
    [InlineData("kerry !guitar", 1, "Character.Kerry", true, false, true)]
    [InlineData("kerry !guitar", 1, "Character.Kerry_Guitar", true, false, false)]
    [InlineData("alex|kerry", 1, "Character.Kerry", true, false, true)]
    [InlineData("character > kerry", 1, "Character.Alex", true, false, false)]
    [InlineData("character", 1, "Character.Kerry", true, false, true)]
    [InlineData("KERRY", 1, "Character.Kerry", true, false, true)]
    [InlineData("42", 42, "Unknown", false, true, true)]
    [InlineData("2A", 42, "Unknown", false, true, true)]
    [InlineData("2A", 42, "Unknown", false, false, false)]
    [InlineData("unknown", 42, "Unknown", false, true, false)]
    [InlineData("", 42, "Unknown", false, true, true)]
    [InlineData("", 42, "Unknown", false, false, false)]
    public void MatchesNameOrId(string text, int id, string name, bool resolved, bool showUnknown, bool expected) =>
        Assert.Equal(expected, new TweakSearch(text).Matches((ulong)id, name, resolved, showUnknown));

    [Fact]
    public void FiltersWithoutMutatingTheSharedSource()
    {
        var rows = new List<int> { 1, 2, 3, 4 };
        Assert.Same(rows, TweakSearch.Filter(rows, _ => true, default));
        Assert.Equal(new[] { 1, 2, 4 }, TweakSearch.Filter(rows, i => i != 3, default));
        Assert.Empty(TweakSearch.Filter(rows, _ => false, default));
        Assert.Equal(new[] { 1, 2, 3, 4 }, rows);
    }

    [Fact]
    public void SupersededScanStopsBeforeTheEnd()
    {
        using var request = new CancellationTokenSource();
        var seen = 0;
        Assert.Throws<OperationCanceledException>(() =>
            TweakSearch.Filter(Enumerable.Range(0, 10000).ToList(), i =>
            {
                seen++;
                if (i == 10)
                {
                    request.Cancel();
                }
                return true;
            }, request.Token));
        Assert.InRange(seen, 11, 256);
    }
}
