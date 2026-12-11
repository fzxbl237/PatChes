using System;
using AsyncNavigation.Abstractions;
using AtomUI.Controls;
using AtomUI.Desktop.Controls;
using Avalonia;
using Avalonia.Controls;
using PatChes.ViewModels;

namespace PatChes.Views;

public partial class ProjectView : UserControl, IView
{
    private bool _syncingPagination;

    public ProjectView()
    {
        InitializeComponent();
        ProjectsGrid.PropertyChanged += OnGridPropertyChanged;
        ProjectsPagination.CurrentPageChanged += OnPaginationChanged;
    }

    private void OnGridPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == DataGrid.PageRequestProperty || e.Property == DataGrid.TotalItemCountProperty)
            SyncPaginationFromGrid();
    }

    private void OnPaginationChanged(object? sender, PageChangedEventArgs e)
    {
        if (_syncingPagination)
            return;

        var pageSize = Math.Max(1, e.PageSize);
        var dataStartIndex = (long)Math.Max(0, e.PageIndex - 1) * pageSize;
        ProjectsGrid.PageRequest = new DataGridPageRequest(dataStartIndex, pageSize);
    }

    private void SyncPaginationFromGrid()
    {
        _syncingPagination = true;
        try
        {
            ProjectsPagination.Total = (int)Math.Min(ProjectsGrid.TotalItemCount, int.MaxValue);
            if (ProjectsGrid.PageRequest is { } pageRequest)
            {
                ProjectsPagination.PageSize = pageRequest.DataCount;
                ProjectsPagination.CurrentPage = (int)(pageRequest.DataStartIndex / pageRequest.DataCount) + 1;
            }
        }
        finally
        {
            _syncingPagination = false;
        }
    }
}
