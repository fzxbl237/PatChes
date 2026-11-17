using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using PatChes.ViewModels.Dialogs;

namespace PatChes.Views.Dialogs;

public partial class BatchUpdateVariableDimensionsDialog : UserControl
{
    private BatchUpdateVariableDimensionsViewModel? _viewModel;

    public BatchUpdateVariableDimensionsDialog()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => AttachViewModel();
    }

    private void AttachViewModel()
    {
        if (_viewModel != null)
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;

        _viewModel = DataContext as BatchUpdateVariableDimensionsViewModel;
        if (_viewModel == null)
            return;

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        UpdateWhereClauseColumn();
        UpdateHasNoDataColumns();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(BatchUpdateVariableDimensionsViewModel.ShowWhereClause))
            UpdateWhereClauseColumn();
        else if (e.PropertyName is nameof(BatchUpdateVariableDimensionsViewModel.ShowHasNoData))
            UpdateHasNoDataColumns();
    }

    private void UpdateWhereClauseColumn()
    {
        var column = VariablesGrid.Columns.FirstOrDefault(item => item.Header == "Where Clause");
        if (column != null)
            column.IsVisible = _viewModel?.ShowWhereClause == true;
    }

    private void UpdateHasNoDataColumns()
    {
        var show = _viewModel?.ShowHasNoData == true;
        foreach (var column in VariablesGrid.Columns.Where(
                     item => item.Header is "Current Has No Data" or "XPT Has No Data"))
        {
            column.IsVisible = show;
        }
    }

    private void OnUpdateSelectedClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not BatchUpdateVariableDimensionsViewModel viewModel)
            return;

        var selectedItems = new HashSet<BatchUpdateVariableDimensionItem>();
        foreach (var item in VariablesGrid.SelectedItems.OfType<BatchUpdateVariableDimensionItem>())
            selectedItems.Add(item);

        var items = VariablesGrid.ItemsSource?.Cast<object>().ToList();
        if (items != null)
        {
            foreach (var cell in VariablesGrid.SelectedCells)
            {
                if (cell.RowIndex >= 0 &&
                    cell.RowIndex < items.Count &&
                    items[cell.RowIndex] is BatchUpdateVariableDimensionItem item)
                {
                    selectedItems.Add(item);
                }
            }
        }

        viewModel.Confirm(selectedItems);
    }
}
