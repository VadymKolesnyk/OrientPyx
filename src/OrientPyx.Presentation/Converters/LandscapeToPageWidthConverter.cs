using System.Globalization;
using Avalonia.Data.Converters;
using OrientPyx.Presentation.Views.Pages;

namespace OrientPyx.Presentation.Converters;

/// <summary>
/// Maps the protocol's landscape flag to the display size of the document-preview "sheet": an A4 page
/// (<see cref="PreviewSheet"/>, 210 × 297 mm at the preview's scale) plus the sheet's 1-px border on either side, so the
/// page inside the border is the .docx page. Bind the sheet's <c>Width</c> with <c>ConverterParameter=width</c> and its
/// <c>MinHeight</c> with <c>ConverterParameter=height</c>.
/// </summary>
public sealed class LandscapeToPageWidthConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var landscape = value is true;
        var wantsHeight = parameter is string s &&
                          s.Equals("height", StringComparison.OrdinalIgnoreCase);
        var side = wantsHeight ? PreviewSheet.PageHeight(landscape) : PreviewSheet.PageWidth(landscape);
        return side + 2 * PreviewSheet.Border;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => Avalonia.Data.BindingOperations.DoNothing;
}
