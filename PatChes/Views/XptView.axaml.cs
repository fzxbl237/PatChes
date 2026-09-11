using System;
using System.ComponentModel;
using AsyncNavigation.Abstractions;
using Avalonia.Controls;
using Avalonia.Data;
using PatChes.ViewModels;
using TableViewColumn = PatChes.Controls.TableView.TableViewColumn;

namespace PatChes.Views;

public partial class XptView : UserControl, IView
{
    public XptView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (DataContext is XptViewModel viewModel)
        {
            viewModel.PropertyChanged += OnViewModelPropertyChanged;
            RebuildColumns(viewModel);
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(XptViewModel.Columns) && sender is XptViewModel viewModel)
            RebuildColumns(viewModel);
    }

    private void RebuildColumns(XptViewModel viewModel)
    {
        DataTable.Columns.Clear();
        for (var index = 0; index < viewModel.Columns.Count; index++)
        {
            var columnIndex = index;
            DataTable.Columns.Add(new TableViewColumn
            {
                Header = viewModel.Columns[index],
                Width = new GridLength(180),
                Binding = new Binding($"Values[{index}]"),
                FilterValueSelector = item => GetFilterValue(item, columnIndex)
            });
        }
    }

    private static string GetFilterValue(object? item, int columnIndex)
    {
        if (item is not XptDataRow row || columnIndex < 0 || columnIndex >= row.Values.Count)
            return string.Empty;

        return row.Values[columnIndex] ?? string.Empty;
    }
}
