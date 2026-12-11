using AtomUI.Desktop.Controls;
using Avalonia.Controls;
using PatChes.ViewModels.Dialogs;

namespace PatChes.Views.Dialogs;

public partial class DocumentDialog : UserControl
{
    public DocumentDialog()
    {
        InitializeComponent();
    }

    private void OnFormSubmitted(object? sender, FormSubmittedEventArgs e)
    {
        if (DataContext is DocumentViewModel viewModel && viewModel.ConfirmCommand.CanExecute(null))
            viewModel.ConfirmCommand.Execute(null);
    }
}
