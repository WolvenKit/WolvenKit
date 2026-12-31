using System;
using WolvenKit.App.Helpers;
using Xunit;

namespace WolvenKit.UnitTests.App.Helpers;

public class PhotoItemGeometryTests
{
    [Fact]
    public void ChecksGeometryRegardlessOfRecordPrefix()
    {
        var cache = new PhotoItemGeometry();
        Assert.True(cache.IsVisible("Items.Base_A", _ => "gun.app#A", _ => true));
        Assert.False(cache.IsVisible("Items.Preset_B", _ => "gun.app#B", _ => false));
        Assert.False(cache.IsVisible("Items.Base_C", _ => null, _ => throw new Exception()));
    }

    [Fact]
    public void SharesProbesWithoutHidingAliasesAndInvalidatesOnReload()
    {
        var cache = new PhotoItemGeometry();
        var calls = 0;
        bool Probe(string _) => ++calls == 1;
        Assert.True(cache.IsVisible("A", _ => "same.ent", Probe));
        Assert.True(cache.IsVisible("B", _ => "same.ent", Probe));
        Assert.Equal(1, calls);
        cache.Clear();
        Assert.False(cache.IsVisible("A", _ => "same.ent", Probe));
        Assert.False(cache.IsVisible("A", _ => throw new Exception(), Probe));
        Assert.Equal(2, calls);
    }

    [Fact]
    public void FailedProbeCanBeRetried()
    {
        var cache = new PhotoItemGeometry();
        Assert.Throws<InvalidOperationException>(() =>
            cache.IsVisible("A", _ => "gun.mesh", _ => throw new InvalidOperationException()));
        Assert.True(cache.IsVisible("A", _ => "gun.mesh", _ => true));
    }
}
