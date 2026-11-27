using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Rainy75.App.UI;

// The inline selector shares its window with the items. Finish the header click
// before the ComboBox captures the mouse and scrolls its expanded list into view.
public sealed class InlineMenuToggle : ToggleButton
{
    private bool _pressedHere;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        _pressedHere = true;
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (!_pressedHere) return;
        _pressedHere = false;
        OnClick();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        _pressedHere = false;
        base.OnMouseLeave(e);
    }
}
