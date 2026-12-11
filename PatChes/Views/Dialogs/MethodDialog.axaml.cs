using AtomUI.Desktop.Controls;
using Avalonia.Controls;
using PatChes.ViewModels.Dialogs;

namespace PatChes.Views.Dialogs;

public partial class MethodDialog : UserControl
{
    public MethodDialog()
    {
        InitializeComponent();
    }

    private void OnFormSubmitted(object? sender, FormSubmittedEventArgs e)
    {
        if (DataContext is MethodViewModel viewModel && viewModel.ConfirmCommand.CanExecute(null))
            viewModel.ConfirmCommand.Execute(null);
    }
}
