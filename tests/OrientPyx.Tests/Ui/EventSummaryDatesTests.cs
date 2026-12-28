using OrientPyx.BusinessLogic.Models;
using OrientPyx.Presentation.ViewModels;

namespace OrientPyx.Tests.Ui;

/// <summary>«Вибір змагання» → «Дати»: the range is written without what both ends share.</summary>
public sealed class EventSummaryDatesTests
{
    [Theory]
    [InlineData("2026-05-16", "2026-05-17", "16–17.05.2026")]
    [InlineData("2026-05-30", "2026-06-01", "30.05–01.06.2026")]
    [InlineData("2025-12-31", "2026-01-02", "31.12.2025–02.01.2026")]
    [InlineData("2026-05-16", "2026-05-16", "16.05.2026")]
    [InlineData("2026-05-16", null, "16.05.2026")]
    [InlineData(null, "2026-05-17", "17.05.2026")]
    [InlineData(null, null, "")]
    public void TheRangeIsShort(string? start, string? end, string expected)
    {
        var row = new EventSummaryRowViewModel(new EventSummary { StartDate = Day(start), EndDate = Day(end) });
        Assert.Equal(expected, row.ShortDateRange);
    }

    private static DateTimeOffset? Day(string? date) =>
        date is null ? null : new DateTimeOffset(DateTime.Parse(date, System.Globalization.CultureInfo.InvariantCulture), TimeSpan.Zero);
}
