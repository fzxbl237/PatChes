using AtomUI.Desktop.Controls;
using Avalonia.Controls;
using PatChes.ViewModels.Dialogs;

namespace PatChes.Views.Dialogs;

public partial class CommentDialog : UserControl
{
    public CommentDialog()
    {
        InitializeComponent();
    }

    private void OnFormSubmitted(object? sender, FormSubmittedEventArgs e)
    {
        if (DataContext is CommentViewModel viewModel && viewModel.ConfirmCommand.CanExecute(null))
            viewModel.ConfirmCommand.Execute(null);
    }
}