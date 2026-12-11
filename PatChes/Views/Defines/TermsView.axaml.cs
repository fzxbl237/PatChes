using AsyncNavigation.Abstractions;
using Avalonia.Controls;
using PatChes.Controls.DataGrid;
using PatChes.ViewModels.Defines;
using ReactiveUI;

namespace PatChes.Views.Defines;

public partial class TermsView : UserControl, IActivatableView, IView
{
    public TermsView()
    {
        InitializeComponent();
    }

    private void OnPreparingCellForEdit(object? sender, DataGridPreparingCellForEditEventArgs e)
    {
        if (DataContext is TermsViewModel viewModel && viewModel.PreparingCellForEditCommand.CanExecute(e))
            viewModel.PreparingCellForEditCommand.Execute(e);
    }
}
