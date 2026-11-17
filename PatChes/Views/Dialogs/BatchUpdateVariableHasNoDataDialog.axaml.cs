using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using PatChes.ViewModels.Dialogs;

namespace PatChes.Views.Dialogs;

public partial class BatchUpdateVariableHasNoDataDialog : UserControl
{
    public BatchUpdateVariableHasNoDataDialog()
    {
        InitializeComponent();
    }

    private void OnUpdateSelectedClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not BatchUpdateVariableHasNoDataViewModel viewModel)
            return;

        var selectedItems = new HashSet<BatchUpdateVariableHasNoDataItem>();
        foreach (var item in VariablesGrid.SelectedItems.OfType<BatchUpdateVariableHasNoDataItem>())
            selectedItems.Add(item);

        var items = VariablesGrid.ItemsSource?.Cast<object>().ToList();
        if (items != null)
        {
            foreach (var cell in VariablesGrid.SelectedCells)
            {
                if (cell.RowIndex >= 0 &&
                    cell.RowIndex < items.Count &&
                    items[cell.RowIndex] is BatchUpdateVariableHasNoDataItem item)
                {
                    selectedItems.Add(item);
                }
            }
        }

        viewModel.Confirm(selectedItems);
    }
}
