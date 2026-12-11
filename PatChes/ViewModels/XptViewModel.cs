using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Collections;
using Avalonia.Threading;
using AsyncNavigation;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using LiteDB;
using PatChes.Models;
using PatChes.Models.Enums;
using PatChes.Services.Interface;

namespace PatChes.ViewModels;

public partial class XptViewModel : ViewModelBase
{
    private readonly ILiteDatabase _liteDatabase;
    private readonly ISdtmXptImportService _xptImportService;
    private readonly ICurrentProjectService _currentProjectService;
    private CancellationTokenSource? _loadCancellationTokenSource;
    private bool _isPageActive;

    [ObservableProperty]
    private Project? _currentProject;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private ProjectFile? _selectedFile;

    [ObservableProperty]
    private IReadOnlyList<string> _columns = Array.Empty<string>();

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string? _statusText;

    public AvaloniaList<ProjectFile> Files { get; } = [];

    public AvaloniaList<ProjectFile> FilteredFiles { get; } = [];

    [ObservableProperty]
    private IReadOnlyList<IReadOnlyList<string?>> _rows = Array.Empty<IReadOnlyList<string?>>();

    public XptViewModel(
        ILiteDatabase liteDatabase,
        ISdtmXptImportService xptImportService,
        ICurrentProjectService currentProjectService)
    {
        _liteDatabase = liteDatabase;
        _xptImportService = xptImportService;
        _currentProjectService = currentProjectService;
    }

    private void OnCurrentProjectServiceChanged()
    {
        if (!_isPageActive ||
            _currentProjectService.CurrentProject?.Id == CurrentProject?.Id)
        {
            return;
        }

        if (Dispatcher.UIThread.CheckAccess())
        {
            RefreshForCurrentProject();
            return;
        }

        Dispatcher.UIThread.Post(RefreshForCurrentProject);
    }

    private void RefreshForCurrentProject()
    {
        if (!_isPageActive ||
            _currentProjectService.CurrentProject?.Id == CurrentProject?.Id)
        {
            return;
        }

        CurrentProject = _currentProjectService.CurrentProject;
        LoadFiles();
    }

    partial void OnSearchTextChanged(string value)
    {
        RefreshFilteredFiles();
    }

    partial void OnSelectedFileChanged(ProjectFile? value)
    {
        _ = LoadSelectedFileAsync(value);
    }

    public override Task OnNavigatedToAsync(NavigationContext navigationContext)
    {
        if (!_isPageActive)
            _currentProjectService.Changed += OnCurrentProjectServiceChanged;
        _isPageActive = true;
        CurrentProject = _currentProjectService.CurrentProject;
        LoadFiles();
        return Task.CompletedTask;
    }

    public override Task OnNavigatedFromAsync(NavigationContext navigationContext)
    {
        _isPageActive = false;
        _currentProjectService.Changed -= OnCurrentProjectServiceChanged;
        CancelLoad();
        ClearData();
        IsLoading = false;
        return Task.CompletedTask;
    }

    private void LoadFiles()
    {
        CancelLoad();
        Files.Clear();
        FilteredFiles.Clear();
        ClearData();
        SelectedFile = null;
        StatusText = null;

        if (CurrentProject == null)
        {
            StatusText = "请先选择项目";
            return;
        }

        var files = _liteDatabase
            .GetCollection<ProjectFile>("project_files")
            .Query()
            .Where(file => file.ProjectId == CurrentProject.Id &&
                           (file.FileType == ProjectFileType.Sdtm || file.FileType == ProjectFileType.Adam))
            .OrderByDescending(file => file.UploadedAt)
            .ToList();

        Files.AddRange(files);
        RefreshFilteredFiles();
        if (FilteredFiles.Count > 0)
            SelectedFile = FilteredFiles[0];
        else
            StatusText = "当前项目暂无 XPT 文件";
    }

    private void RefreshFilteredFiles()
    {
        var keyword = SearchText.Trim();
        var files = string.IsNullOrWhiteSpace(keyword)
            ? Files.Cast<ProjectFile>()
            : Files.Where(file => file.FileName.Contains(keyword, StringComparison.OrdinalIgnoreCase));

        FilteredFiles.Clear();
        FilteredFiles.AddRange(files);

        if (SelectedFile != null && !FilteredFiles.Contains(SelectedFile))
            SelectedFile = FilteredFiles.Count > 0 ? FilteredFiles[0] : null;
    }

    private void CancelLoad()
    {
        var pendingLoad = _loadCancellationTokenSource;
        _loadCancellationTokenSource = null;
        pendingLoad?.Cancel();
    }

    private void ClearData()
    {
        Rows = Array.Empty<IReadOnlyList<string?>>();
        Columns = Array.Empty<string>();
    }

    private async Task LoadSelectedFileAsync(ProjectFile? file)
    {
        CancelLoad();
        ClearData();

        if (file == null || !_isPageActive)
        {
            IsLoading = false;
            return;
        }

        var cancellationTokenSource = new CancellationTokenSource();
        _loadCancellationTokenSource = cancellationTokenSource;
        IsLoading = true;
        StatusText = $"正在读取 {file.FileName}…";
        try
        {
            var result = await _xptImportService.ReadDataAsync(file, cancellationTokenSource.Token);
            if (cancellationTokenSource.IsCancellationRequested)
                return;

            if (result == null)
            {
                StatusText = "无法读取 XPT 文件";
                return;
            }

            Columns = result.Columns;
            Rows = result.Rows;
            StatusText = $"{result.Rows.Count:N0} 行 · {result.Columns.Count:N0} 列";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            if (!cancellationTokenSource.IsCancellationRequested)
                StatusText = $"读取失败：{exception.Message}";
        }
        finally
        {
            if (ReferenceEquals(_loadCancellationTokenSource, cancellationTokenSource))
            {
                _loadCancellationTokenSource = null;
                IsLoading = false;
            }
            cancellationTokenSource.Dispose();
        }
    }
}
