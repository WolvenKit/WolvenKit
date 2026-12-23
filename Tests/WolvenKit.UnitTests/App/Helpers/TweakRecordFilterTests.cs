using System.Linq;
using WolvenKit.App.Helpers;
using Xunit;

namespace WolvenKit.UnitTests.App.Helpers;

public class TweakRecordFilterTests
{
    [Theory]
    [InlineData("", "Character", "Character.Alex", true)]
    [InlineData("character.", "Character", "Character.Alex", true)]
    [InlineData("Character.", "Character", "Other.Alex", false)]
    [InlineData("alex", "Character", "Character.Alex", true)]
    [InlineData("CHAR", "Character", "Other.Alex", true)]
    [InlineData("Alex", null, "Other.Alex", true)]
    [InlineData("Alex", "Vehicle", "Vehicle.Car", false)]
    public void MatchesTypeOrRecordName(string text, string? type, string name, bool expected) =>
        Assert.Equal(expected, TweakRecordFilter.Matches(text, type, name));

    [Fact]
    public void RecordPrefixKeepsEveryMatchingGroup()
    {
        var records = new[]
        {
            (Type: "Character", Name: "Character.Alex"),
            (Type: "Character", Name: "Character.Kerry"),
            (Type: "Other", Name: "Character.Example"),
            (Type: "Vehicle", Name: "Vehicle.Car")
        };

        var groups = records.Where(r => TweakRecordFilter.Matches("Character.", r.Type, r.Name))
            .GroupBy(r => r.Type).ToDictionary(g => g.Key, g => g.Count());

        Assert.Equal(2, groups.Count);
        Assert.Equal(2, groups["Character"]);
        Assert.Equal(1, groups["Other"]);
    }
}
