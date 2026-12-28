using DdlMonitor.Svn;
using Xunit;

namespace DdlMonitor.Tests;

public class CachingSvnClientTests
{
    private sealed class Counting : ISvnClient
    {
        public int Finds;
        public bool Fail;
        public Task<IReadOnlyList<SvnCommit>> GetCommitsAsync(string folderUrl, long? afterRevision, DateOnly sinceDate, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<SvnCommit>>([]);
        public Task<IReadOnlyList<SvnCommit>> FindReqAsync(string folderUrl, int req, CancellationToken ct)
        {
            Finds++;
            if (Fail) throw new SvnException("falhou");
            return Task.FromResult<IReadOnlyList<SvnCommit>>([]);
        }
    }

    [Fact]
    public async Task Second_search_for_the_same_folder_and_req_is_served_from_memory()
    {
        CachingSvnClient.Clear();
        var inner = new Counting();
        var client = new CachingSvnClient(inner);
        await client.FindReqAsync("https://x/pasta-a", 123, default);
        await client.FindReqAsync("https://x/pasta-a", 123, default);
        await client.FindReqAsync("https://x/pasta-a", 124, default);
        await client.FindReqAsync("https://x/pasta-b", 123, default);
        Assert.Equal(3, inner.Finds);
    }

    [Fact]
    public async Task Expired_entries_and_failures_are_searched_again()
    {
        CachingSvnClient.Clear();
        var inner = new Counting();
        var client = new CachingSvnClient(inner, TimeSpan.Zero);
        await client.FindReqAsync("https://x/c", 1, default);
        await client.FindReqAsync("https://x/c", 1, default);
        Assert.Equal(2, inner.Finds);

        CachingSvnClient.Clear();
        inner.Fail = true;
        var cached = new CachingSvnClient(inner);
        await Assert.ThrowsAsync<SvnException>(() => cached.FindReqAsync("https://x/d", 9, default));
        inner.Fail = false;
        await cached.FindReqAsync("https://x/d", 9, default);
        Assert.Equal(4, inner.Finds);
    }
}
