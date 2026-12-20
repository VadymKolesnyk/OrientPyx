using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.VisualTree;
using OrientPyx.Presentation.Controls;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Ui;

/// <summary>
/// A text field has the height and corners of a dropdown (Fluent's 32-px ComboBox) and its text sits in the middle. The
/// app style used to make every TextBox 38 px tall, rounder, with its text drawn at the top, so beside a ComboBox it
/// looked bigger and its text rode high. The date field follows the text field; a multi-line box keeps its text at the top.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class InputHeightTests(HeadlessApp app)
{
    [Fact]
    public async Task TextDateAndDropdownFields_AreOneHeight_WithTheTextCentred()
    {
        var (window, text, placeholder, combo, date, multi) = await app.OnUiAsync(() =>
        {
            var text = new TextBox { Width = 200, Text = "Іваненко Петро" };
            var placeholder = new TextBox { Width = 110, PlaceholderText = "Суддів. кат." };
            var combo = new ComboBox { Width = 160, ItemsSource = new[] { "ІІ категорія" }, SelectedIndex = 0 };
            var date = new DatePickerBox { Width = 150, SelectedDate = new DateTime(2026, 12, 20) };
            var multi = new TextBox { Width = 200, MinHeight = 80, AcceptsReturn = true, Text = "Перший рядок" };
            foreach (var control in new Control[] { text, placeholder, combo, date, multi })
                control.VerticalAlignment = VerticalAlignment.Top;
            var root = new StackPanel
            {
                Spacing = 12,
                Margin = new Thickness(16),
                Children =
                {
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { text, placeholder, combo, date } },
                    multi
                }
            };
            var w = new Window { Width = 760, Height = 200, Content = root };
            w.Show();
            return (w, text, placeholder, combo, date, multi);
        });
        try
        {
            await app.SettleAsync();
            await app.SettleAsync();
            var shot = Path.Combine(TestEnvironment.ResultsDir, "input-heights.png");
            await app.OnUiAsync(() =>
            {
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                using var frame = window.CaptureRenderedFrame()
                                  ?? throw new InvalidOperationException("The headless window produced no frame.");
                frame.Save(shot);
            });

            var heights = await app.OnUiAsync(() => (Text: text.Bounds.Height, Placeholder: placeholder.Bounds.Height,
                Combo: combo.Bounds.Height, Date: date.Bounds.Height));
            Assert.Equal(heights.Combo, heights.Text, 1);
            Assert.Equal(heights.Combo, heights.Placeholder, 1);
            Assert.Equal(heights.Combo, heights.Date, 1);

            var corners = await app.OnUiAsync(() => (Combo: combo.CornerRadius, Text: text.CornerRadius, Date: date.CornerRadius));
            Assert.True(corners.Combo.TopLeft > 0, $"the dropdown has no rounded corners: {corners.Combo}");
            Assert.Equal(corners.Combo, corners.Text);
            Assert.Equal(corners.Combo, corners.Date);

            // The text line (or the placeholder line) sits in the middle of the field.
            foreach (var (box, line, what) in await app.OnUiAsync(() => new (Control Box, Control Line, string What)[]
                     {
                         (text, text.FindDescendantOfType<TextPresenter>()!, "text"),
                         (placeholder, PlaceholderLine(placeholder), "placeholder"),
                         (date, date.FindDescendantOfType<TextPresenter>()!, "date")
                     }))
            {
                var (offset, boxHeight) = await app.OnUiAsync(() => (MiddleOffset(box, line), box.Bounds.Height));
                Assert.True(Math.Abs(offset) <= 1.5,
                    $"the {what} line is {offset:0.#} px off the middle of a {boxHeight:0.#}-px field");
            }

            // A multi-line box still writes from the top.
            var (top, inset) = await app.OnUiAsync(() =>
            {
                var line = multi.FindDescendantOfType<TextPresenter>()!;
                return (line.TranslatePoint(new Point(0, 0), multi)!.Value.Y, multi.Padding.Top + multi.BorderThickness.Top);
            });
            Assert.True(top <= inset + 2, $"the multi-line text starts {top:0.#} px down");
        }
        finally
        {
            await app.OnUiAsync(window.Close);
        }
    }

    // The placeholder is a TextBlock in the template showing the PlaceholderText.
    private static Control PlaceholderLine(TextBox box) =>
        box.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == box.PlaceholderText && t.IsVisible);

    // How far the line's vertical middle is from the field's middle (+ = below).
    private static double MiddleOffset(Control box, Control line)
    {
        var top = line.TranslatePoint(new Point(0, 0), box)!.Value.Y;
        return top + line.Bounds.Height / 2 - box.Bounds.Height / 2;
    }
}
