using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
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

    public ObservableCollection<XptDataRow> Rows { get; } = [];

    public XptViewModel(
        ILiteDatabase liteDatabase,
        ISdtmXptImportService xptImportService,
        ICurrentProjectService currentProjectService)
    {
        _liteDatabase = liteDatabase;
        _xptImportService = xptImportService;
        _currentProjectService = currentProjectService;
        _currentProjectService.Changed += OnCurrentProjectServiceChanged;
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
        _isPageActive = true;
        CurrentProject = _currentProjectService.CurrentProject;
        LoadFiles();
        return Task.CompletedTask;
    }

    public override Task OnNavigatedFromAsync(NavigationContext navigationContext)
    {
        _isPageActive = false;
        _loadCancellationTokenSource?.Cancel();
        return Task.CompletedTask;
    }

    private void LoadFiles()
    {
        _loadCancellationTokenSource?.Cancel();
        Files.Clear();
        FilteredFiles.Clear();
        Rows.Clear();
        Columns = Array.Empty<string>();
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

    private async Task LoadSelectedFileAsync(ProjectFile? file)
    {
        _loadCancellationTokenSource?.Cancel();
        _loadCancellationTokenSource?.Dispose();
        _loadCancellationTokenSource = null;
        Rows.Clear();
        Columns = Array.Empty<string>();

        if (file == null)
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
            foreach (var row in result.Rows)
                Rows.Add(new XptDataRow(row));
            StatusText = $"{result.Rows.Count:N0} 行 · {result.Columns.Count:N0} 列";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            StatusText = $"读取失败：{exception.Message}";
        }
        finally
        {
            if (ReferenceEquals(_loadCancellationTokenSource, cancellationTokenSource))
            {
                IsLoading = false;
                _loadCancellationTokenSource = null;
            }
            cancellationTokenSource.Dispose();
        }
    }
}

public sealed class XptDataRow(IReadOnlyList<string?> values)
{
    public IReadOnlyList<string?> Values { get; } = values;
}
