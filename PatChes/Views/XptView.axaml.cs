using System;
using System.Collections.Generic;
using System.ComponentModel;
using AsyncNavigation.Abstractions;
using Avalonia.Controls;
using Avalonia.Data;
using PatChes.ViewModels;
using XptTable = PatChes.Controls.TableView.TableView;
using TableViewColumn = PatChes.Controls.TableView.TableViewColumn;

namespace PatChes.Views;

public partial class XptView : UserControl, IView
{
    private XptViewModel? _subscribedViewModel;

    public XptView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_subscribedViewModel is not null)
        {
            _subscribedViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _subscribedViewModel = null;
        }

        if (DataContext is XptViewModel viewModel)
        {
            _subscribedViewModel = viewModel;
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
                Binding = CreateCellBinding(columnIndex),
                FilterValueSelector = item => GetCellValue(item, columnIndex)
            });
        }
    }

    internal static CompiledBinding CreateCellBinding(int columnIndex) =>
        XptTable.CreateTextBinding<IReadOnlyList<string?>>(row => GetCellValue(row, columnIndex));

    private static string GetCellValue(object? item, int columnIndex)
    {
        if (item is not IReadOnlyList<string?> row || columnIndex < 0 || columnIndex >= row.Count)
            return string.Empty;

        return row[columnIndex] ?? string.Empty;
    }
}
