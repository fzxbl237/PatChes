using System;
using AsyncNavigation.Abstractions;
using AtomUI.Desktop.Controls;
using Avalonia.Controls;
using PatChes.ViewModels;

namespace PatChes.Views;

public partial class FileView : UserControl, IView
{
    private FileViewModel? _viewModel;

    public FileView()
    {
        InitializeComponent();
        FilesGrid.SelectionChanged += OnFilesSelectionChanged;
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_viewModel is not null)
            _viewModel.GridSelectionResetRequested -= OnGridSelectionResetRequested;

        _viewModel = DataContext as FileViewModel;
        if (_viewModel is null)
            return;

        _viewModel.GridSelectionResetRequested += OnGridSelectionResetRequested;
        _viewModel.UpdateGridSelection(FilesGrid.Selection, FilesGrid.Query);
    }

    private void OnFilesSelectionChanged(object? sender, DataGridSelectionChangedEventArgs e)
    {
        _viewModel?.UpdateGridSelection(e.NewSelection, FilesGrid.Query);
    }

    private void OnGridSelectionResetRequested(object? sender, EventArgs e)
    {
        FilesGrid.Selection = DataGridSelectionState.Empty;
    }
}
