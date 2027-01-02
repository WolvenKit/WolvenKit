using System;
using System.IO;
using System.Threading.Tasks;
using Moq;
using WolvenKit.Common.Services;
using Xunit;

namespace WolvenKit.IntegrationTests.App.Services;

public class TweakDBServiceLoadingTests
{
    [Fact]
    public async Task ConcurrentLoadsShareThePendingTaskAndFailureCanBeRetried()
    {
        var hashesLoaded = new TaskCompletionSource();
        var hashes = new Mock<IHashService>();
        hashes.SetupGet(h => h.Loaded).Returns(hashesLoaded.Task);
        var service = new TweakDBService(hashes.Object);
        var missingPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString(), "tweakdb.bin");

        var first = service.LoadDB(missingPath);
        var second = service.LoadDB(missingPath);
        Assert.Same(first, second);
        Assert.False(first.IsCompleted);

        hashesLoaded.SetResult();
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => first);
        Assert.False(service.IsLoaded);
        var retry = service.LoadDB(missingPath);
        Assert.NotSame(first, retry);
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => retry);
    }
}
