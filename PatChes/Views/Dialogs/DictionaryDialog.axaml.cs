using AtomUI.Desktop.Controls;
using Avalonia.Controls;
using PatChes.ViewModels.Dialogs;

namespace PatChes.Views.Dialogs;

public partial class DictionaryDialog:UserControl
{
    public DictionaryDialog()
    {
        InitializeComponent();
    }

    private void OnFormSubmitted(object? sender, FormSubmittedEventArgs e)
    {
        if (DataContext is DictionaryViewModel viewModel && viewModel.ConfirmCommand.CanExecute(null))
            viewModel.ConfirmCommand.Execute(null);
    }
}
