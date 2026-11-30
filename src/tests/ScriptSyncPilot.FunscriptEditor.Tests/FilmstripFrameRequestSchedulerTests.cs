using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScriptSyncPilot.FunscriptEditor;

namespace ScriptSyncPilot.FunscriptEditor.Tests;

[TestClass]
public sealed class FilmstripFrameRequestSchedulerTests
{
    [TestMethod]
    public void Planner_ReturnsVisibleRangeWithPrefetchAndClampsToDuration()
    {
        var source = new FilmstripSourceIdentity("movie.mkv", 1);
        var requests = FilmstripFrameRequestPlanner.PlanVisibleRange(source, 10, 20, 5, 5, 22, "NoSbs");

        CollectionAssert.AreEqual(new[] { 5.0, 10.0, 15.0, 20.0 }, requests.Select(request => request.TimestampSeconds).ToArray());
        Assert.IsTrue(requests.All(request => ReferenceEquals(request.Source, source)));
    }

    [TestMethod]
    public async Task Scheduler_CancelsPreviousBatch()
    {
        using var scheduler = new FilmstripFrameRequestScheduler(1);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new FilmstripSourceIdentity("movie.mkv", 1);
        var first = scheduler.ScheduleAsync(
            [new(source, 0, 1, "NoSbs")],
            async (_, token) =>
            {
                started.SetResult();
                try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
                catch (OperationCanceledException) { cancelled.SetResult(); throw; }
            });
        await started.Task;
        var second = scheduler.ScheduleAsync([], static (_, _) => Task.CompletedTask);
        await cancelled.Task;
        await second;
        try
        {
            await first;
            Assert.Fail("The superseded request batch should be cancelled.");
        }
        catch (OperationCanceledException)
        {
        }
    }

    [TestMethod]
    public async Task Scheduler_RespectsConcurrencyLimit()
    {
        using var scheduler = new FilmstripFrameRequestScheduler(2);
        var active = 0;
        var maximum = 0;
        var source = new FilmstripSourceIdentity("movie.mkv", 1);
        var requests = Enumerable.Range(0, 8)
            .Select(index => new FilmstripFrameRequest(source, index, 1, "NoSbs"))
            .ToArray();

        await scheduler.ScheduleAsync(requests, async (_, token) =>
        {
            var current = Interlocked.Increment(ref active);
            InterlockedMax(ref maximum, current);
            await Task.Delay(5, token);
            Interlocked.Decrement(ref active);
        });

        Assert.IsTrue(maximum <= 2, $"Maximum concurrency was {maximum}.");
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int observed;
        do
        {
            observed = Volatile.Read(ref target);
            if (value <= observed) return;
        } while (Interlocked.CompareExchange(ref target, value, observed) != observed);
    }
}
