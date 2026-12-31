using MonitorSVN.Services;
using Xunit;

namespace MonitorSVN.Tests;

public class ReachabilityTests
{
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task Returns_only_existing_folders_in_the_given_order()
    {
        var found = await Reachability.ExistingAsync(new[] { "c", "x", "a" }, Long, f => f != "x");
        Assert.Equal(new[] { "c", "a" }, found);
    }

    [Fact]
    public async Task Slow_folder_neither_blocks_the_caller_nor_waits_beyond_the_timeout()
    {
        using var release = new ManualResetEventSlim();
        try
        {
            var task = Reachability.ExistingAsync(new[] { "lento", "ok" }, TimeSpan.FromMilliseconds(500),
                f => { if (f == "lento") release.Wait(Long); return true; });
            Assert.False(task.IsCompleted);   // quem chamou segue livre
            Assert.Equal(new[] { "ok" }, await task.WaitAsync(Long));
        }
        finally { release.Set(); }
    }

    [Fact]
    public async Task Cancel_stops_waiting()
    {
        using var release = new ManualResetEventSlim();
        using var cts = new CancellationTokenSource();
        try
        {
            var task = Reachability.ExistingAsync(new[] { "lento" }, Long, _ => { release.Wait(Long); return true; }, cts.Token);
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.WaitAsync(Long));
        }
        finally { release.Set(); }
    }
}
