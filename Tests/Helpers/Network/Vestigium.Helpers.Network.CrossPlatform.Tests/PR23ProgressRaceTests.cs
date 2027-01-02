using Vestigium.Helpers.Network;
using Xunit;

namespace Vestigium.Helpers.Network.CrossPlatform.Tests;

public sealed class PR23ProgressRaceTests
{
    private static NetworkProgress Sample(int sequence) => new()
    {
        JobId = "job-pr23-progress",
        Phase = "Sample",
        Sequence = sequence,
        Sent = sequence,
        Received = sequence,
        LastStatus = sequence.ToString(),
        LastRoundtripMs = sequence
    };

    [Fact]
    public async Task PR23_U15_Each_progress_callback_keeps_the_values_it_reported()
    {
        var seen = new List<NetworkProgress>();
        var job = new NetworkJob<int>("job-pr23-progress", "probe", (_, progress) =>
        {
            foreach (var sequence in new[] { 1, 3, 4, 5 })
                progress!.Report(Sample(sequence));
            return Task.FromResult(0);
        });
        job.ProgressChanged += (_, p) => seen.Add(p);

        await job.RunAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal([1, 3, 4, 5], seen.Select(p => p.Sequence));
        Assert.Equal(4, seen.Distinct(ReferenceEqualityComparer.Instance).Count());
        Assert.All(seen, p => Assert.NotSame(job.Progress, p));
        Assert.Equal(5, job.Progress.Sequence);
        Assert.All(seen, p =>
        {
            Assert.Equal("Sample", p.Phase);
            Assert.Equal(p.Sequence, p.Sent);
            Assert.Equal(p.Sequence, p.Received);
            Assert.Equal(p.Sequence.ToString(), p.LastStatus);
            Assert.Equal(p.Sequence, p.LastRoundtripMs);
            Assert.Equal("job-pr23-progress", p.JobId);
        });
    }

    [Fact]
    public async Task PR23_U16_A_later_report_does_not_change_an_earlier_callback_argument()
    {
        NetworkProgress? first = null;
        var seen = new List<int>();
        var job = new NetworkJob<int>("job-pr23-progress", "probe", (_, progress) =>
        {
            progress!.Report(Sample(3));
            progress.Report(Sample(4));
            return Task.FromResult(0);
        });
        job.ProgressChanged += (_, p) =>
        {
            first ??= p;
            seen.Add(p.Sequence);
        };

        await job.RunAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.NotNull(first);
        Assert.Equal(3, first!.Sequence);
        Assert.Equal([3, 4], seen);
        Assert.Equal(4, job.Progress.Sequence);
    }

    [Fact]
    public async Task PR23_U17_Concurrent_reports_keep_each_callback_consistent_and_complete()
    {
        const int count = 32;
        var seen = new List<NetworkProgress>();
        var inside = 0;
        var overlaps = 0;
        var job = new NetworkJob<int>("job-pr23-progress", "probe", (_, progress) =>
        {
            Parallel.For(1, count + 1, sequence => progress!.Report(Sample(sequence)));
            return Task.FromResult(0);
        });
        job.ProgressChanged += (_, p) =>
        {
            if (Interlocked.Increment(ref inside) != 1)
                Interlocked.Increment(ref overlaps);
            seen.Add(p);
            Interlocked.Decrement(ref inside);
        };

        await job.RunAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(0, overlaps);
        Assert.Equal(count, seen.Count);
        Assert.Equal(Enumerable.Range(1, count), seen.Select(p => p.Sequence).OrderBy(v => v));
        Assert.All(seen, p =>
        {
            Assert.Equal(p.Sequence, p.Sent);
            Assert.Equal(p.Sequence, p.Received);
            Assert.Equal(p.Sequence.ToString(), p.LastStatus);
            Assert.Equal(p.Sequence, p.LastRoundtripMs);
        });
    }

    [Fact]
    public async Task PR23_U18_Progress_callbacks_finish_before_RunAsync_returns()
    {
        var seen = new List<int>();
        var job = new NetworkJob<int>("job-pr23-progress", "probe", (_, progress) =>
        {
            Parallel.For(1, 17, sequence => progress!.Report(Sample(sequence)));
            return Task.FromResult(0);
        });
        job.ProgressChanged += (_, p) => seen.Add(p.Sequence);

        await job.RunAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(Enumerable.Range(1, 16), seen.OrderBy(v => v));
    }
}
