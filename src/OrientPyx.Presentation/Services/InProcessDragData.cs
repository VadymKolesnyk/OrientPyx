using Avalonia.Input;

namespace OrientPyx.Presentation.Services;

/// <summary>
/// The payload of an in-app drag (reorder a column, move a group chip). An in-process format alone puts nothing on the
/// macOS pasteboard, and AppKit aborts the whole app when a drag starts with 0 pasteboard items for its 1 drag image
/// («There must be 1 draggingItem per pasteboardItem»). So the same item also carries plain text, which every
/// platform can put on the pasteboard; the drop handlers still read only the in-process format.
/// </summary>
public static class InProcessDragData
{
    public static DataTransfer Create<T>(DataFormat<T> format, T value) where T : class
    {
        var item = DataTransferItem.Create(format, value);
        item.SetText(value as string ?? "OrientPyx");
        var data = new DataTransfer();
        data.Add(item);
        return data;
    }
}
