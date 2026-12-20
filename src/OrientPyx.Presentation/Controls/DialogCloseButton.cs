using Avalonia.Controls;
using Avalonia.Layout;

namespace OrientPyx.Presentation.Controls;

/// <summary>
/// The «×» in the top-right corner of every modal (style <c>Button.dialog-close</c> in <c>App.axaml</c>). Dock it right
/// in the dialog's header and bind <see cref="Button.Command"/> to the command Escape runs there (cancel / close), so
/// the cross and Escape always do the same thing. Not a tab stop: the keyboard has Escape, and a dialog that focuses
/// its first control on open must not land on the cross.
/// </summary>
public sealed class DialogCloseButton : Button
{
    protected override Type StyleKeyOverride => typeof(Button);

    public DialogCloseButton()
    {
        Classes.Add("dialog-close");
        Focusable = false;
        Content = new Icon
        {
            Kind = "X",
            Size = 16,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }
}
