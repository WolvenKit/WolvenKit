using WolvenKit.App.Helpers;
using Xunit;

namespace WolvenKit.UnitTests.App.Helpers;

public class CyberSearchTests
{
    [Theory]
    [InlineData("Kerry_01", "Character.kerry_01_test", true)]
    [InlineData("Kerry_01", "Character.kerryX01_test", false)]
    [InlineData(".mesh", "someXmesh", false)]
    [InlineData("item > !rare", "Items.Rare", false)]
    [InlineData("item > !rare", "Items.Common", true)]
    [InlineData("red blue", "blue_red", false)]
    [InlineData("r:^red", "BlueRed", false)]
    [InlineData("@:RED", "red", false)]
    public void ParsedAndCompiledTextAgree(string query, string value, bool expected)
    {
        Assert.Equal(expected, CyberSearch.CompileText(query)(value));
        Assert.Equal(expected, System.Linq.Enumerable.All(CyberSearch.Parse(query), step => step.TextMatch!(value)));
    }

    [Fact]
    public void CombinesLiteralWithHash()
    {
        var match = CyberSearch.Compile<string>("item > h:42", s => s, s => (ulong)s.Length);
        Assert.True(match("Items".PadRight(42)));
        Assert.False(match("Items"));
        Assert.False(match("Character".PadRight(42)));
    }
}
