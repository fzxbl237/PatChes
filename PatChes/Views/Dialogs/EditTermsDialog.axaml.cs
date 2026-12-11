using Avalonia.Controls;
using Avalonia.Interactivity;

namespace PatChes.Views.Dialogs;

public partial class EditTermsDialog : UserControl
{
    public EditTermsDialog()
    {
        InitializeComponent();
    }

    private void OnOkClick(object? sender, RoutedEventArgs e) => DataGrid.CommitEdit();
}
