using System.Windows;

namespace Rainy75.App.UI;

public partial class CloseChoiceDialog : Window
{
    internal CloseBehavior SelectedBehavior { get; private set; } = CloseBehavior.MinimizeToTray;
    public bool RememberChoice { get; private set; }

    public CloseChoiceDialog(Window owner)
    {
        InitializeComponent();
        Owner = owner;
        SourceInitialized += (_, _) => ThemeManager.ApplyWindowChrome(this, ThemeManager.IsDark);
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        SelectedBehavior = ExitChoiceRadio.IsChecked == true
            ? CloseBehavior.Exit
            : CloseBehavior.MinimizeToTray;
        RememberChoice = RememberChoiceBox.IsChecked == true;
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
