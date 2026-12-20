using OrientPyx.Presentation.Controls;
using OrientPyx.Presentation.Services;

namespace OrientPyx.Tests.Core;

/// <summary>
/// What the table's fill handle writes (<see cref="SheetFillSeries"/>): a single number / time / date is copied and
/// continues with the toggle key (Ctrl, ⌥ on macOS), a numbered text continues by default, several values continue
/// only with a constant step, anything else repeats; a drag up / left counts down and keeps a repeated list in step.
/// </summary>
public sealed class SheetFillSeriesTests
{
    private static string[] Fill(SheetFillSeries pattern, bool series, params long[] positions)
        => positions.Select(p => pattern.ValueAt(p, series)).ToArray();

    [Fact]
    public void OneNumberIsCopiedAndTheToggleCounts()
    {
        var pattern = SheetFillSeries.Detect(["101"]);
        Assert.True(pattern.HasSeries);
        Assert.False(pattern.UsesSeries(toggle: false));
        Assert.True(pattern.UsesSeries(toggle: true));
        Assert.Equal(["101", "101", "101"], Fill(pattern, series: false, 1, 2, 3));
        Assert.Equal(["102", "103", "104"], Fill(pattern, series: true, 1, 2, 3));
        Assert.Equal(["100", "99"], Fill(pattern, series: true, -1, -2));
    }

    [Fact]
    public void OneTimeIsCopiedAndTheToggleAddsAMinute()
    {
        var pattern = SheetFillSeries.Detect(["10:00"]);
        Assert.False(pattern.UsesSeries(toggle: false));
        Assert.Equal(["10:00", "10:00"], Fill(pattern, series: false, 1, 2));
        Assert.Equal(["10:01", "10:02", "09:59"], Fill(pattern, series: true, 1, 2, -1));
        Assert.Equal(["10:00:30", "10:01:30"], Fill(SheetFillSeries.Detect(["9:59:30"]), series: true, 1, 2));
        Assert.Equal(["00:00", "00:01"], Fill(SheetFillSeries.Detect(["23:59"]), series: true, 1, 2));
    }

    [Fact]
    public void OneDateIsCopiedAndTheToggleAddsADay()
    {
        var pattern = SheetFillSeries.Detect(["31.12.2010"]);
        Assert.False(pattern.UsesSeries(toggle: false));
        Assert.Equal(["31.12.2010"], Fill(pattern, series: false, 1));
        Assert.Equal(["01.01.2011", "02.01.2011", "30.12.2010"], Fill(pattern, series: true, 1, 2, -1));
    }

    [Fact]
    public void ANumberedTextContinuesAndTheToggleCopies()
    {
        var team = SheetFillSeries.Detect(["Команда 1"]);
        Assert.True(team.UsesSeries(toggle: false));
        Assert.False(team.UsesSeries(toggle: true));
        Assert.Equal(["Команда 2", "Команда 3"], Fill(team, series: true, 1, 2));
        Assert.Equal(["Команда 1", "Команда 1"], Fill(team, series: false, 1, 2));
        // Up past zero the number climbs again, as in Excel.
        Assert.Equal(["Команда 0", "Команда 1"], Fill(team, series: true, -1, -2));

        Assert.Equal(["Ч22"], Fill(SheetFillSeries.Detect(["Ч21"]), series: true, 1));
        Assert.Equal(["A008", "A010"], Fill(SheetFillSeries.Detect(["A007"]), series: true, 1, 3));
        Assert.Equal(["Етап 2 (A)"], Fill(SheetFillSeries.Detect(["Етап 1 (A)"]), series: true, 1));
    }

    [Fact]
    public void SeveralNumbersWithAConstantStepContinue()
    {
        var pattern = SheetFillSeries.Detect(["101", "103"]);
        Assert.True(pattern.UsesSeries(toggle: false));
        Assert.Equal(["105", "107", "99"], Fill(pattern, series: true, 2, 3, -1));
        // The toggle repeats the source instead.
        Assert.Equal(["101", "103", "101"], Fill(pattern, series: false, 2, 3, 4));
    }

    [Fact]
    public void SeveralTimesAndDatesWithAConstantStepContinue()
    {
        var times = SheetFillSeries.Detect(["10:00", "10:02"]);
        Assert.True(times.UsesSeries(toggle: false));
        Assert.Equal(["10:04", "10:06", "09:58"], Fill(times, series: true, 2, 3, -1));

        var dates = SheetFillSeries.Detect(["01.05.2010", "08.05.2010"]);
        Assert.Equal(["15.05.2010"], Fill(dates, series: true, 2));

        var teams = SheetFillSeries.Detect(["Команда 1", "Команда 3"]);
        Assert.Equal(["Команда 5"], Fill(teams, series: true, 2));
    }

    [Fact]
    public void AnUnevenOrMixedSourceRepeats()
    {
        var uneven = SheetFillSeries.Detect(["1", "2", "4"]);
        Assert.False(uneven.HasSeries);
        Assert.Equal(["1", "2", "4", "1"], Fill(uneven, series: true, 3, 4, 5, 6));

        var frames = SheetFillSeries.Detect(["A1", "B2"]);
        Assert.False(frames.HasSeries);

        var text = SheetFillSeries.Detect(["Іваненко"]);
        Assert.False(text.HasSeries);
        Assert.Equal(["Іваненко", "Іваненко"], Fill(text, series: true, 1, -1));

        var same = SheetFillSeries.Detect(["150", "150"]);
        Assert.False(same.HasSeries);
        Assert.Equal(["150"], Fill(same, series: true, 2));

        Assert.Equal([""], Fill(SheetFillSeries.Detect([""]), series: false, 1));
    }

    [Fact]
    public void ARepeatedListUpwardStaysInStep()
    {
        var pattern = SheetFillSeries.Detect(["А", "Б", "В"]);
        // The cell just above the source gets its last value.
        Assert.Equal(["В", "Б", "А", "В"], Fill(pattern, series: false, -1, -2, -3, -4));
    }

    [Fact]
    public void DecimalsKeepTheirPlacesAndSeparator()
    {
        Assert.Equal(["151,50", "152,50"], Fill(SheetFillSeries.Detect(["150,50"]), series: true, 1, 2));
        Assert.Equal(["1.5", "2.0"], Fill(SheetFillSeries.Detect(["0.5", "1"]), series: true, 2, 3));
        // Leading zeros keep their width.
        Assert.Equal(["008", "000", "001"], Fill(SheetFillSeries.Detect(["007"]), series: true, 1, -7, -6));
        Assert.Equal(["0", "1"], Fill(SheetFillSeries.Detect(["-1"]), series: true, 1, 2));
    }

    [Fact]
    public void TheToggleIsCtrlOffMacAndOptionOnMac()
    {
        Assert.True(PlatformKeys.IsFillToggle(Avalonia.Input.KeyModifiers.Control, mac: false));
        Assert.False(PlatformKeys.IsFillToggle(Avalonia.Input.KeyModifiers.Alt, mac: false));
        Assert.True(PlatformKeys.IsFillToggle(Avalonia.Input.KeyModifiers.Alt, mac: true));
        Assert.False(PlatformKeys.IsFillToggle(Avalonia.Input.KeyModifiers.Control, mac: true));
        Assert.True(PlatformKeys.IsFillToggleKey(Avalonia.Input.Key.LeftCtrl, mac: false));
        Assert.True(PlatformKeys.IsFillToggleKey(Avalonia.Input.Key.RightAlt, mac: true));
        Assert.Equal("Ctrl", PlatformKeys.FillToggleName(mac: false));
        Assert.Equal("⌥", PlatformKeys.FillToggleName(mac: true));
    }
}
