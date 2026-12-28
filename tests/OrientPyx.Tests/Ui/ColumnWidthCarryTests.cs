using OrientPyx.Presentation.Controls;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Ui;

/// <summary>
/// The participant tables build their columns anew when the set changes (a relay day, «Бали», a language): a width the
/// user dragged stays with its own column and never lands on the one that took its place.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class ColumnWidthCarryTests(HeadlessApp app)
{
    private const string Result = "id:Participants.Col.Result";

    [Fact]
    public async Task ADraggedWidthStaysWithItsColumnWhenOthersComeAndGo()
    {
        await app.OnUiAsync(() =>
        {
            var builder = new DayColumnBuilder(app.Vm.Localization);
            IReadOnlyList<SheetBand> Build(bool extra, IReadOnlyList<SheetBand>? previous) =>
                builder.Build(extra, extra, [], raisedFeeEnabled: extra, paymentPerDay: false, previous, showRelay: extra);

            var plain = Build(false, null);
            Columns(plain)[Result].Width = 333;
            var full = Columns(Build(true, plain));
            var builtFull = Columns(Build(true, null));

            Assert.Equal(333, full[Result].Width);
            Assert.All(full.Where(c => c.Key != Result), c => Assert.Equal(builtFull[c.Key].Width, c.Value.Width));

            // And back: the columns that are gone leave nothing behind.
            var again = Columns(Build(false, Build(true, plain)));
            var builtPlain = Columns(Build(false, null));
            Assert.Equal(333, again[Result].Width);
            Assert.All(again.Where(c => c.Key != Result), c => Assert.Equal(builtPlain[c.Key].Width, c.Value.Width));
            return true;
        });
    }

    private static Dictionary<string, SheetColumn> Columns(IReadOnlyList<SheetBand> bands) =>
        bands.SelectMany(b => b.Columns).ToDictionary(c => c.Key);
}
