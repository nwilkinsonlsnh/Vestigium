using Vestigium.Helpers.Network;
using Xunit;

namespace Vestigium.Helpers.Network.CrossPlatform.Tests;

public sealed class PR23ProcRootIsolationTests
{
    [Fact]
    public async Task PR23_U21_ProcRoot_is_isolated_per_async_flow()
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var fixture = Task.Run(async () =>
        {
            NetworkTestHooks.ProcRoot = "/tmp/vest-proc-fixture";
            ready.SetResult();
            await release.Task;
            Assert.Equal("/tmp/vest-proc-fixture", NetworkTestHooks.ProcRoot);
            NetworkTestHooks.ProcRoot = null;
        });

        await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var other = await Task.Run(() =>
        {
            var seen = NetworkTestHooks.ProcRoot;
            NetworkTestHooks.ProcRoot = null;
            return seen;
        });
        release.SetResult();
        await fixture.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Null(other);
    }
}
