using OrientPyx.Presentation.Services;

namespace OrientPyx.Tests.Core;

/// <summary>
/// The fill handle's batch: a check joined while the fill writes reports what it skipped once, after the fill has closed
/// and the last check has finished — not per row, and not at all when nothing was skipped.
/// </summary>
public sealed class SheetFillBatchTests
{
    [Fact]
    public async Task ReportsAllSkipsOnceAfterTheLastCheck()
    {
        var reports = new List<IReadOnlyList<string>>();
        var first = new TaskCompletionSource();
        var second = new TaskCompletionSource();
        Task a, b;
        using (SheetFillBatch.Begin())
        {
            a = SheetFillBatch.Track(reports.Add, async fill =>
            {
                await first.Task;
                fill!.Skip("чіп 1");
            });
            b = SheetFillBatch.Track(reports.Add, async fill =>
            {
                await second.Task;
                fill!.Skip("чіп 2");
            });
        }
        Assert.Null(SheetFillBatch.Current);

        first.SetResult();
        await a;
        Assert.Empty(reports);

        second.SetResult();
        await b;
        var report = Assert.Single(reports);
        Assert.Equal(["чіп 1", "чіп 2"], report);
    }

    [Fact]
    public async Task NothingSkippedReportsNothing_AndAFailedCheckStillLeaves()
    {
        var reports = new List<IReadOnlyList<string>>();
        Task failing, skipping;
        var gate = new TaskCompletionSource();
        using (SheetFillBatch.Begin())
        {
            failing = SheetFillBatch.Track(reports.Add, async _ =>
            {
                await gate.Task;
                throw new InvalidOperationException("store gone");
            });
            skipping = SheetFillBatch.Track(reports.Add, _ => Task.CompletedTask);
        }
        gate.SetResult();
        await Assert.ThrowsAsync<InvalidOperationException>(() => failing);
        await skipping;
        Assert.Empty(reports);
    }

    [Fact]
    public async Task OutsideAFillTheCheckGetsNoBatch()
    {
        SheetFillBatch? seen = null;
        var ran = false;
        await SheetFillBatch.Track(_ => throw new InvalidOperationException("no report outside a fill"), fill =>
        {
            seen = fill;
            ran = true;
            return Task.CompletedTask;
        });
        Assert.True(ran);
        Assert.Null(seen);
    }

    [Fact]
    public async Task AChecksDoneBeforeTheCloseReportOnTheClose()
    {
        var reports = new List<IReadOnlyList<string>>();
        var scope = SheetFillBatch.Begin();
        await SheetFillBatch.Track(reports.Add, fill =>
        {
            fill!.Skip("номер 7");
            return Task.CompletedTask;
        });
        Assert.Empty(reports);
        scope.Dispose();
        Assert.Equal(["номер 7"], Assert.Single(reports));
        scope.Dispose();
        Assert.Single(reports);
    }
}
