using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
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
using PatChes.Controls.TableView;
using PatChes.Services;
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

    public override Task OnNavigatedFromAsync(NavigationContext navigationContext) => Deactivate();

    public override Task OnUnloadAsync(CancellationToken cancellationToken) => Deactivate();

    private Task Deactivate()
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
        pendingLoad?.Dispose();
    }

    private void ClearData()
    {
        (Rows as XptPreviewRows)?.ReleasePages();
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
        var token = cancellationTokenSource.Token;
        _loadCancellationTokenSource = cancellationTokenSource;
        IsLoading = true;
        StatusText = $"正在读取 {file.FileName}…";
        try
        {
            SdtmXptDataResult? result;
            if (_xptImportService is IXptPreviewReader reader)
            {
                var preview = await reader.OpenPreviewAsync(file, token);
                token.ThrowIfCancellationRequested();
                result = preview == null ? null : new SdtmXptDataResult(preview.Columns,
                    new XptPreviewRows(preview, token, error => StatusText = $"读取失败：{error.Message}"));
            }
            else
            {
                // Compatibility with readers that only provide in-memory datasets.
                result = await _xptImportService.ReadDataAsync(file, token);
            }
            if (token.IsCancellationRequested)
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
            if (!token.IsCancellationRequested)
                StatusText = $"读取失败：{exception.Message}";
        }
        finally
        {
            // Keep the token alive for page reads and filter scans until the selection changes.
            if (ReferenceEquals(_loadCancellationTokenSource, cancellationTokenSource))
                IsLoading = false;
        }
    }
}

// Avalonia needs non-generic IList for indexed access; an IEnumerable alone is copied in full.
internal sealed class XptPreviewRows(XptPreview preview, CancellationToken lifetime, Action<Exception> onError,
    List<int>? indices = null) : IReadOnlyList<IReadOnlyList<string?>>, IVirtualTableRows
{
    internal const int PageSize = 128;
    internal const int PageLimit = 8;
    private readonly Dictionary<int, Page> _pages = [];
    private long _clock;
    internal int CachedPageCount => _pages.Count;
    internal int LoadedRowCount => _pages.Values.Sum(page => page.Rows.Count(row => row.Loaded));
    public int SourceCount => preview.Count;
    public int Count => indices?.Count ?? SourceCount;
    public int GetSourceIndex(int index) => (uint)index < Count ? indices?[index] ?? index : -1;

    public int IndexOfSource(int sourceIndex)
    {
        if ((uint)sourceIndex >= SourceCount)
            return -1;
        var index = indices?.BinarySearch(sourceIndex) ?? sourceIndex;
        return index >= 0 ? index : -1;
    }

    public IReadOnlyList<string?> this[int index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Count);
            if (lifetime.IsCancellationRequested)
                return Array.Empty<string?>();
            var start = index / PageSize * PageSize;
            if (!_pages.TryGetValue(start, out var page))
            {
                if (_pages.Count == PageLimit)
                {
                    var oldest = _pages.MinBy(pair => pair.Value.LastUse);
                    _pages.Remove(oldest.Key);
                    oldest.Value.Pending?.Cancel();
                }
                var rows = new Row[Math.Min(PageSize, Count - start)];
                for (var i = 0; i < rows.Length; i++)
                    rows[i] = new Row(this, start + i, preview.Columns.Count);
                page = new Page(rows);
                _pages.Add(start, page);
                _ = LoadPageAsync(start, page);
            }
            page.LastUse = ++_clock;
            return page.Rows[index - start];
        }
    }

    private async Task LoadPageAsync(int start, Page page)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        page.Pending = request;
        try
        {
            var values = await preview.ReadPageAsync(start, page.Rows.Length, indices, request.Token);
            for (var index = 0; index < values.Length && !request.IsCancellationRequested; index++)
                page.Rows[index].SetValues(values[index]);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!request.IsCancellationRequested)
                ReportError(error);
        }
        finally
        {
            page.Pending = null;
        }
    }

    public async Task<IVirtualTableRows> FilterAsync(IReadOnlyDictionary<int, IReadOnlySet<string>> filters,
        CancellationToken token)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime, token);
        var hits = await preview.FilterAsync(filters, request.Token);
        request.Token.ThrowIfCancellationRequested();
        return new XptPreviewRows(preview, lifetime, onError, hits);
    }

    public async Task<IReadOnlyList<string>> GetFilterValuesAsync(int columnIndex,
        IReadOnlyDictionary<int, IReadOnlySet<string>> filters, CancellationToken token)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime, token);
        var values = await preview.GetFilterValuesAsync(columnIndex, filters, request.Token);
        request.Token.ThrowIfCancellationRequested();
        return values;
    }

    public void ReleasePages()
    {
        foreach (var page in _pages.Values)
            page.Pending?.Cancel();
        _pages.Clear();
    }

    public void ReportError(Exception error)
    {
        if (!lifetime.IsCancellationRequested)
            onError(error);
    }

    private sealed class Page(Row[] rows)
    {
        public Row[] Rows => rows;
        public long LastUse { get; set; }
        public CancellationTokenSource? Pending { get; set; }
    }

    // The existing compiled cell binding listens for "CellValue". Update only realized cells,
    // without resetting the collection or moving the scroll offset when a page arrives.
    private sealed class Row(XptPreviewRows owner, int index, int count) : IReadOnlyList<string?>, INotifyPropertyChanged
    {
        private string?[]? _values;
        public bool Loaded => _values != null;
        public int Count => count;
        public string? this[int column] => _values?[column];
        public int IndexIn(XptPreviewRows source) => ReferenceEquals(owner, source) ? index : -1;
        public event PropertyChangedEventHandler? PropertyChanged;
        public void SetValues(string?[] values)
        {
            _values = values;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("CellValue"));
        }
        public IEnumerator<string?> GetEnumerator()
        {
            for (var i = 0; i < Count; i++)
                yield return this[i];
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public IEnumerator<IReadOnlyList<string?>> GetEnumerator()
    {
        for (var i = 0; i < Count; i++)
            yield return this[i];
    }
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    object? IList.this[int index] { get => this[index]; set => throw new NotSupportedException(); }
    int IList.IndexOf(object? value) => value is Row row ? row.IndexIn(this) : -1;
    bool IList.Contains(object? value) => ((IList)this).IndexOf(value) >= 0;
    bool IList.IsReadOnly => true;
    bool IList.IsFixedSize => true;
    bool ICollection.IsSynchronized => false;
    object ICollection.SyncRoot => this;
    void ICollection.CopyTo(Array array, int index)
    {
        foreach (var row in this)
            array.SetValue(row, index++);
    }
    int IList.Add(object? value) => throw new NotSupportedException();
    void IList.Clear() => throw new NotSupportedException();
    void IList.Insert(int index, object? value) => throw new NotSupportedException();
    void IList.Remove(object? value) => throw new NotSupportedException();
    void IList.RemoveAt(int index) => throw new NotSupportedException();
}
