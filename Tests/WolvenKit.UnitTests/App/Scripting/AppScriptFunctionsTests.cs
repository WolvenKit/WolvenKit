using System.Runtime.CompilerServices;
using WolvenKit.App.Scripting;
using WolvenKit.Core.Exceptions;
using Xunit;

namespace WolvenKit.UnitTests.App.Scripting;

public class AppScriptFunctionsTests
{
    [Theory]
    [InlineData("sectorHash", "1", "sectorHash", "sector hash")]
    [InlineData("1", "shapeHash", "shapeHash", "entry hash")]
    [InlineData("", "1", "", "sector hash")]
    [InlineData("1", "-1", "-1", "entry hash")]
    public void ExportGeometryCacheEntry_InvalidHash_NamesTheInvalidArgument(string sectorHash, string entryHash,
        string invalidValue, string argumentName)
    {
        // The hashes are parsed before any service is used, so the services are not needed here.
        var functions = (AppScriptFunctions)RuntimeHelpers.GetUninitializedObject(typeof(AppScriptFunctions));

        var exception = Assert.Throws<WolvenKitException>(() =>
            functions.ExportGeometryCacheEntry(sectorHash, entryHash));

        Assert.Contains(argumentName, exception.Message);
        Assert.Contains($"\"{invalidValue}\"", exception.Message);
        Assert.DoesNotContain("No project loaded", exception.Message);
    }
}
