using WolvenKit.App.Helpers;
using Xunit;

namespace WolvenKit.UnitTests.App.Helpers;

public class CyberSearchCommandsTests
{
    [Theory]
    [InlineData("/help", CyberSearchCommand.Help)]
    [InlineData(" /HELP ", CyberSearchCommand.Help)]
    [InlineData("/Live On", CyberSearchCommand.LiveOn)]
    [InlineData("/live off", CyberSearchCommand.LiveOff)]
    public void OnlyCompleteCommandsExecute(string input, CyberSearchCommand expected)
    {
        var command = input.Trim();
        for (var length = 1; length < command.Length; length++)
        {
            Assert.Equal(CyberSearchCommand.Incomplete, CyberSearchCommands.Parse(command[..length]));
        }

        Assert.Equal(expected, CyberSearchCommands.Parse(input));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("/helper")]
    [InlineData("/live off/mesh")]
    [InlineData("base/help")]
    [InlineData("r:/help")]
    [InlineData("@:/help")]
    [InlineData("/help > !foo")]
    [InlineData("/other")]
    public void DoesNotReserveOtherSearches(string input) =>
        Assert.Equal(CyberSearchCommand.None, CyberSearchCommands.Parse(input));
}
