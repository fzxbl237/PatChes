using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CancellationToken = System.Threading.CancellationToken;
using CancellationTokenSource = System.Threading.CancellationTokenSource;
using AtomUI.Desktop.Controls;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using PatChes.Controls.Toggles;
using PatChes.Models;
using PatChes.Models.Enums;
using PatChes.Services;
using PatChes.Services.Interface;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiteDB;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;
using AsyncNavigation;
using Window = AtomUI.Desktop.Controls.Window;

namespace PatChes.ViewModels;

public partial class FileViewModel : ViewModelBase
{
    public const string FileTypeParameterKey = "FileType";

    private readonly ILiteDatabase _liteDatabase;
    private readonly IMessageService _messageService;
    private readonly INotificationService _notificationService;
    private readonly ICurrentProjectService _currentProjectService;
    private readonly IDialogHostService _dialogHostService;
    private readonly ISdtmDefineSpecImportService _sdtmDefineSpecImportService;
    private readonly ILiteCollection<ProjectFile> _files;
    private CancellationTokenSource? _sdtmImportCancellationTokenSource;
    private bool _isPageActive;

    [ObservableProperty]
    private Project? _currentProject;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSdtmFileType))]
    private ProjectFileType _selectedFileType = ProjectFileType.Protocol;

    public AvaloniaList<SegmentedOption> FileTypeSegments { get; } =
    [
        new(ProjectFileType.Protocol, "Protocol"),
        new(ProjectFileType.Acrf, "aCRF"),
        new(ProjectFileType.Sdtm, "SDTM"),
        new(ProjectFileType.Adam, "ADaM")
    ];

    [ObservableProperty]
    private SegmentedOption? _selectedFileTypeSegment;

    public bool IsSdtmFileType => SelectedFileType == ProjectFileType.Sdtm;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LoadStandardSdtmDatasetsCommand))]
    [NotifyCanExecuteChangedFor(nameof(ImportSdtmFileCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteSelectedFilesCommand))]
    private bool _isSdtmImporting;

    [ObservableProperty]
    private int _sdtmImportProgress;

    [ObservableProperty]
    private string? _sdtmImportProgressText;

    partial void OnSelectedFileTypeSegmentChanged(SegmentedOption? value)
    {
        if (value?.Value is ProjectFileType fileType && SelectedFileType != fileType)
        {
            SelectedFileType = fileType;
        }
    }

    partial void OnSelectedFileTypeChanged(ProjectFileType value)
    {
        var matchingSegment = FileTypeSegments.FirstOrDefault(option =>
            option.Value is ProjectFileType fileType && fileType == value);
        if (matchingSegment != null && !ReferenceEquals(SelectedFileTypeSegment, matchingSegment))
        {
            SelectedFileTypeSegment = matchingSegment;
        }

        LoadFiles();
    }

    public AvaloniaList<ProjectFile> Files { get; } = [];

    [ObservableProperty]
    private IDataGridSource? _dataGridSource;

    [ObservableProperty]
    private DataGridQuery _query = DataGridQuery.Empty;

    private DataGridSelectionState _gridSelection = DataGridSelectionState.Empty;
    private DataGridQuery _gridQuery = DataGridQuery.Empty;

    public bool HasSelectedFiles => !_gridSelection.IsEmpty;

    public event EventHandler? GridSelectionResetRequested;

    public void UpdateGridSelection(DataGridSelectionState selection, DataGridQuery query)
    {
        _gridSelection = selection;
        _gridQuery = query;
        OnPropertyChanged(nameof(HasSelectedFiles));
        DeleteSelectedFilesCommand.NotifyCanExecuteChanged();
    }

    private void ResetGridSelection()
    {
        _gridSelection = DataGridSelectionState.Empty;
        OnPropertyChanged(nameof(HasSelectedFiles));
        DeleteSelectedFilesCommand.NotifyCanExecuteChanged();
        GridSelectionResetRequested?.Invoke(this, EventArgs.Empty);
    }

    private static readonly DataGridLocalSourceDescriptor<ProjectFile> DataGridSourceDescriptor =
        DataGridLocalSourceDescriptor.For<ProjectFile>(static file => DataGridRowKey.FromString(file.Id.ToString()))
            .Field(ProjectFileGridFields.FileName, static file => file.FileName, StringComparer.Ordinal)
            .Field(ProjectFileGridFields.FileType, static file => (int)file.FileType)
            .Field(ProjectFileGridFields.Size, static file => file.Size)
            .Field(ProjectFileGridFields.UploadedAt, static file => new DateTimeOffset(file.UploadedAt));

    public ProjectFileType[] FileTypes { get; } = Enum.GetValues<ProjectFileType>();

    public FileViewModel(
        ILiteDatabase liteDatabase,
        IMessageService messageService,
        INotificationService notificationService,
        ICurrentProjectService currentProjectService,
        IDialogHostService dialogHostService,
        ISdtmDefineSpecImportService sdtmDefineSpecImportService)
    {
        _liteDatabase = liteDatabase;
        _messageService = messageService;
        _notificationService = notificationService;
        _currentProjectService = currentProjectService;
        _dialogHostService = dialogHostService;
        _sdtmDefineSpecImportService = sdtmDefineSpecImportService;
        _files = _liteDatabase.GetCollection<ProjectFile>("project_files");
        _files.EnsureIndex(x => x.ProjectId);
        _files.EnsureIndex(x => x.FileType);
        DataGridSource = DataGridLocalSource.Create(Files, DataGridSourceDescriptor);
        _selectedFileTypeSegment = FileTypeSegments[0];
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

    [RelayCommand]
    private async Task Upload()
    {
        if (CurrentProject == null || CurrentProject.Id == 0)
        {
            _messageService.Error("Please select a project before uploading files");
            return;
        }

        var topLevel = TopLevel.GetTopLevel(Window.GetMainWindow());
        if (topLevel == null)
            return;

        var storageFiles = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select Project Files",
            AllowMultiple = SelectedFileType is ProjectFileType.Sdtm or ProjectFileType.Adam,
            FileTypeFilter = SelectedFileType switch
            {
                ProjectFileType.Protocol or ProjectFileType.Acrf =>
                    [new FilePickerFileType("PDF Files") { Patterns = ["*.pdf"] }],
                ProjectFileType.Sdtm or ProjectFileType.Adam =>
                    [new FilePickerFileType("XPT Files") { Patterns = ["*.xpt"] }],
                _ => []
            }
        });

        if (!storageFiles.Any())
            return;

        var projectId = CurrentProject.Id;
        var fileType = SelectedFileType;
        var uploadItems = new List<(string FileName, string? LocalPath, Stream? FallbackStream)>(storageFiles.Count);
        try
        {
            var existingFiles = await Task.Run(() => _files.Query()
                .Where(x => x.ProjectId == projectId && x.FileType == fileType)
                .ToList());

            var shouldReplaceExisting = false;
            if (fileType is ProjectFileType.Protocol or ProjectFileType.Acrf && existingFiles.Count > 0)
            {
                var replaceResult = await _dialogHostService.ShowDialogAsync(
                    "ConfirmDialog",
                    new DialogParameters
                    {
                        { "Title", "Replace existing files" },
                        { "Message", $"{fileType} already exists in current project. Do you want to replace the existing file(s)?" }
                    });

                if (replaceResult.Result != DialogButtonResult.OK)
                    return;

                shouldReplaceExisting = true;
            }

            foreach (var storageFile in storageFiles)
            {
                var localPath = storageFile.TryGetLocalPath();
                if (!string.IsNullOrWhiteSpace(localPath) && File.Exists(localPath))
                {
                    uploadItems.Add((storageFile.Name, localPath, null));
                }
                else
                {
                    uploadItems.Add((storageFile.Name, null, await storageFile.OpenReadAsync()));
                }
            }

            await Task.Run(() =>
            {
                var startedTransaction = _liteDatabase.BeginTrans();
                try
                {
                    if (shouldReplaceExisting)
                    {
                        foreach (var existingFile in existingFiles)
                        {
                            _liteDatabase.FileStorage.Delete(existingFile.StorageId.ToString());
                            _files.Delete(existingFile.Id);
                        }
                    }

                    foreach (var item in uploadItems)
                    {
                        Stream? ownedStream = null;
                        try
                        {
                            var stream = item.LocalPath is not null
                                ? ownedStream = new FileStream(
                                    item.LocalPath,
                                    FileMode.Open,
                                    FileAccess.Read,
                                    FileShare.Read,
                                    bufferSize: LiteDbFileStorage.MaxChunkSize,
                                    FileOptions.SequentialScan)
                                : item.FallbackStream!;

                            var storageId = ObjectId.NewObjectId();
                            _liteDatabase.FileStorage.Upload(storageId.ToString(), item.FileName, stream);
                            var projectFile = new ProjectFile
                            {
                                ProjectId = projectId,
                                FileType = fileType,
                                FileName = item.FileName,
                                Size = stream.Length,
                                UploadedAt = DateTime.Now,
                                StorageId = storageId
                            };

                            _files.Insert(projectFile);
                        }
                        finally
                        {
                            ownedStream?.Dispose();
                        }
                    }

                    if (startedTransaction)
                        _liteDatabase.Commit();
                }
                catch
                {
                    if (startedTransaction)
                        _liteDatabase.Rollback();
                    throw;
                }
            });

            LoadFiles();
            _notificationService.Success($"{uploadItems.Count} file(s) uploaded successfully");
        }
        finally
        {
            foreach (var item in uploadItems)
                item.FallbackStream?.Dispose();

            foreach (var storageFile in storageFiles)
                storageFile.Dispose();
        }
    }

    private bool CanModifySdtmData() => !IsSdtmImporting;

    [RelayCommand(CanExecute = nameof(CanModifySdtmData))]
    private async Task Delete(ProjectFile? file)
    {
        if (file == null || IsSdtmImporting)
            return;

        file.IsProcessing = true;
        try
        {
            var result = await _dialogHostService.ShowDialogAsync("ConfirmDialog", new DialogParameters
            {
                { "Title", "Delete File" },
                { "Message", $"Are you sure you want to delete {file.FileName}?" }
            });
            if (result.Result != DialogButtonResult.OK)
                return;

            await Task.Run(() =>
            {
                var startedTransaction = _liteDatabase.BeginTrans();
                try
                {
                    _liteDatabase.FileStorage.Delete(file.StorageId.ToString());
                    _files.Delete(file.Id);
                    if (startedTransaction)
                        _liteDatabase.Commit();
                }
                catch
                {
                    if (startedTransaction)
                        _liteDatabase.Rollback();
                    throw;
                }
            });
            Files.Remove(file);
        }
        finally
        {
            file.IsProcessing = false;
        }
    }

    private bool CanDeleteSelectedFiles() => CanModifySdtmData() && !_gridSelection.IsEmpty;

    [RelayCommand(CanExecute = nameof(CanDeleteSelectedFiles))]
    private async Task DeleteSelectedFiles()
    {
        var selectedFiles = await ResolveSelectedFilesAsync();
        if (selectedFiles.Count == 0)
        {
            ResetGridSelection();
            return;
        }

        var result = await _dialogHostService.ShowDialogAsync("ConfirmDialog", new DialogParameters
        {
            { "Title", "Delete Selected Files" },
            { "Message", $"Are you sure you want to delete {selectedFiles.Count} selected file(s)?" }
        });
        if (result.Result != DialogButtonResult.OK)
            return;

        await Task.Run(() =>
        {
            var startedTransaction = _liteDatabase.BeginTrans();
            try
            {
                foreach (var file in selectedFiles)
                {
                    _liteDatabase.FileStorage.Delete(file.StorageId.ToString());
                    _files.Delete(file.Id);
                }

                if (startedTransaction)
                    _liteDatabase.Commit();
            }
            catch
            {
                if (startedTransaction)
                    _liteDatabase.Rollback();
                throw;
            }
        });

        foreach (var file in selectedFiles)
            Files.Remove(file);

        ResetGridSelection();
        _notificationService.Success($"{selectedFiles.Count} file(s) deleted successfully");
    }

    private async Task<List<ProjectFile>> ResolveSelectedFilesAsync()
    {
        if (_gridSelection.IsEmpty || DataGridSource is not { } source)
            return [];

        var selected = new List<ProjectFile>();
        var maximumRangeSize = source.Schema.MaximumRangeSize;
        var start = 0;
        var totalEntryCount = 0;
        do
        {
            var result = await source.FetchAsync(
                new DataGridFetchRequest(
                    _gridQuery,
                    null,
                    DataGridGroupExpansion.AllExpanded,
                    new DataGridRange(start, maximumRangeSize),
                    null,
                    0,
                    0),
                CancellationToken.None);

            var scope = new DataGridSelectionScope(source, _gridQuery, result.Snapshot);
            totalEntryCount = result.TotalEntryCount;
            foreach (var entry in result.Entries)
            {
                if (entry.Kind == DataGridSourceEntryKind.Data &&
                    entry.Item is ProjectFile file &&
                    _gridSelection.Contains(entry.RowKey, entry.DataIndex, scope))
                {
                    selected.Add(file);
                }
            }

            if (result.Entries.Length == 0)
                break;
            start += result.Entries.Length;
        } while (start < totalEntryCount);

        return selected;
    }

    [RelayCommand]
    private void CancelSdtmImport()
    {
        _sdtmImportCancellationTokenSource?.Cancel();
    }

    [RelayCommand(CanExecute = nameof(CanModifySdtmData))]
    private async Task LoadStandardSdtmDatasets()
    {
        if (CurrentProject == null || CurrentProject.Id == 0)
        {
            _messageService.Error("Please select a project first");
            return;
        }

        if (SelectedFileType != ProjectFileType.Sdtm)
        {
            _messageService.Error("Please switch to SDTM file type first");
            return;
        }

        await ImportSdtmDatasetsAsync(CurrentProject.Id, Files.ToList());
    }

    [RelayCommand(CanExecute = nameof(CanModifySdtmData))]
    private async Task ImportSdtmFile(ProjectFile? file)
    {
        if (CurrentProject == null || CurrentProject.Id == 0)
        {
            _messageService.Error("Please select a project first");
            return;
        }

        if (file == null || file.FileType != ProjectFileType.Sdtm)
            return;

        if (file.ProjectId != CurrentProject.Id)
        {
            _messageService.Error("请选择当前项目的 SDTM XPT 文件。");
            return;
        }

        file.IsProcessing = true;
        try
        {
            await ImportSdtmDatasetsAsync(CurrentProject.Id, [file], requireNewDomain: true);
        }
        finally
        {
            file.IsProcessing = false;
        }
    }

    private async Task ImportSdtmDatasetsAsync(int projectId, List<ProjectFile> files, bool requireNewDomain = false)
    {
        if (IsSdtmImporting || _sdtmDefineSpecImportService.IsImporting)
            return;

        if (_sdtmDefineSpecImportService.IsClearingProject)
        {
            _notificationService.Warning(UiText.Get(UiTextKey.ProjectClearInProgress));
            return;
        }

        if (files.Count == 0)
        {
            _messageService.Info("当前项目没有可导入的 SDTM XPT 文件。");
            return;
        }

        _sdtmImportCancellationTokenSource?.Dispose();
        _sdtmImportCancellationTokenSource = new CancellationTokenSource();
        var cancellationTokenSource = _sdtmImportCancellationTokenSource;
        IsSdtmImporting = true;
        try
        {
            var progress = new Progress<SdtmDefineSpecImportProgress>(value =>
            {
                SdtmImportProgress = value.Percentage;
                SdtmImportProgressText = value.Text;
            });

            await _sdtmDefineSpecImportService.ImportAsync(
                projectId,
                files,
                requireNewDomain,
                progress,
                cancellationTokenSource.Token);
        }
        catch (Exception exception)
        {
            _notificationService.Error($"Import SDTM failed: {exception.Message}");
        }
        finally
        {
            IsSdtmImporting = false;
            cancellationTokenSource.Dispose();
            if (ReferenceEquals(_sdtmImportCancellationTokenSource, cancellationTokenSource))
                _sdtmImportCancellationTokenSource = null;
        }
    }

    public override Task OnNavigatedToAsync(NavigationContext navigationContext)
    {
        _isPageActive = true;
        CurrentProject = _currentProjectService.CurrentProject;
        if (navigationContext.Parameters is { } parameters &&
            parameters.TryGetValue<ProjectFileType>(FileTypeParameterKey, out var requestedFileType) &&
            SelectedFileType != requestedFileType)
        {
            SelectedFileType = requestedFileType;
            return Task.CompletedTask;
        }

        LoadFiles();
        return Task.CompletedTask;
    }

    public override Task<bool> IsNavigationTargetAsync(NavigationContext navigationContext)
    {
        return Task.FromResult(true);
    }

    public override Task OnNavigatedFromAsync(NavigationContext navigationContext)
    {
        _isPageActive = false;
        return Task.CompletedTask;
    }

    private void LoadFiles()
    {
        ResetGridSelection();
        Files.Clear();
        if (CurrentProject == null)
            return;

        var files = _files.Query()
            .Where(x => x.ProjectId == CurrentProject.Id && x.FileType == SelectedFileType)
            .OrderByDescending(x => x.UploadedAt)
            .ToList();

        foreach (var file in files)
            Files.Add(file);
    }
}

public static class ProjectFileGridFields
{
    public static DataGridFieldId FileName { get; } = new("fileName");
    public static DataGridFieldId FileType { get; } = new("fileType");
    public static DataGridFieldId Size { get; } = new("size");
    public static DataGridFieldId UploadedAt { get; } = new("uploadedAt");
}
