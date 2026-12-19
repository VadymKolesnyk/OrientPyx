using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace OrientPyx.Presentation.Services;

/// <summary>Opens one XML file through the window's picker and reads its text (a byte-order mark is detected and dropped).</summary>
public static class XmlFilePicker
{
    /// <summary>The picked file's text; null when cancelled or unreadable.</summary>
    public static async Task<string?> ReadAsync(Visual owner, string title)
    {
        if (TopLevel.GetTopLevel(owner) is not { } topLevel)
            return null;
        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("IOF XML")
                {
                    Patterns = ["*.xml"],
                    MimeTypes = ["application/xml", "text/xml"]
                }
            ]
        });
        if (files.Count == 0)
            return null;
        try
        {
            await using var stream = await files[0].OpenReadAsync();
            using var reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true);
            return await reader.ReadToEndAsync();
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}
