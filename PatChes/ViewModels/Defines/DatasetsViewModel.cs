using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reactive.Concurrency;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using AtomUI.Desktop.Controls;
using Avalonia.Collections;
using Avalonia.Threading;
using PatChes.Constants;
using PatChes.Extensions;
using PatChes.Models;
using PatChes.Models.AutoCompleteOption;
using PatChes.Models.Dto;
using PatChes.Models.Enums;
using PatChes.Services;
using PatChes.Services.Interface;
using PatChes.Validations;
using PatChes.ViewModels.Dialogs;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using DynamicData;
using DynamicData.Binding;
using FluentValidation;
using LiteDB;
using PatChes.Messages;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;
using NavigationContext = AsyncNavigation.NavigationContext;

namespace PatChes.ViewModels.Defines;

public partial class DatasetsViewModel : ConfirmNavigationViewModelBase
{
    private readonly IMessageService _messageService;
    private readonly INotificationService _notificationService;
    private readonly IDatasetService _datasetService;
    private readonly IVariableService _variableService;
    private readonly IValueLevelService _valueLevelService;
    private readonly ICommentService _commentService;
    private readonly IReferenceDeletionService _referenceDeletionService;
    private readonly IDialogHostService _dialogHostService;
    private readonly PatChes.Services.IDialogService _dialogService;
    private readonly ICurrentProjectService _currentProjectService;
    private readonly IProjectConfigService _projectConfigService;
    private readonly IValidator<DatasetDto> _validator;
    private readonly ILookupStore _lookupStore;
    private readonly ILiteDatabase _liteDatabase;
    private readonly ISdtmXptImportService _sdtmXptImportService;
    private readonly ISdtmDefineSpecImportService _sdtmDefineSpecImportService;
    public AvaloniaList<string> YesNoOptions { get; set; } = [.. ConstantOptions.YesNoOptions];
    public AvaloniaList<string> Classes { get; set; } = [];
    public AvaloniaList<string> Standards { get; set; } = [];
    public CommentOptionsAsyncLoader CommentOptionsLoader { get; }

    [ObservableProperty] private string? _searchText;
    [ObservableProperty] private DatasetDto? _scrollTarget;
    [ObservableProperty] private bool _isErrorOnly;
    [ObservableProperty] private bool _hasChanges;
    [ObservableProperty] private bool _showLoading = true;

    private readonly SourceCache<DatasetDto, int> _sourceCache = new(o => o.Id);
    private readonly DuplicateKeyTracker<DatasetDto, string> _nameDuplicates = new(
        static dataset => dataset.Name?.Trim() ?? string.Empty,
        static dataset => dataset.IsDuplicate,
        static (dataset, isDuplicate) => dataset.IsDuplicate = isDuplicate,
        static key => key.Length > 0,
        StringComparer.OrdinalIgnoreCase);
    private readonly ReadOnlyObservableCollection<DatasetDto> _datasets;
    private IDisposable? _activeProjectRefresh;
    private int? _projectWithStandardLabelsDisabled;
    private bool _checkEmptyStateAfterLoad;
    private bool _isPromptingEmptyState;
    public ReadOnlyObservableCollection<DatasetDto> Datasets => _datasets;

    public DatasetsViewModel(
        IMessageService messageService,
        INotificationService notificationService,
        IDatasetService datasetService,
        IVariableService variableService,
        IValueLevelService valueLevelService,
        ICommentService commentService,
        IReferenceDeletionService referenceDeletionService,
        ICurrentProjectService currentProjectService,
        IDialogHostService dialogHostService,
        PatChes.Services.IDialogService dialogService,
        IValidator<DatasetDto> validator,
        ILookupStore lookupStore,
        ILiteDatabase liteDatabase,
        ISdtmXptImportService sdtmXptImportService,
        ISdtmDefineSpecImportService sdtmDefineSpecImportService,
        IProjectConfigService projectConfigService)
    {
        _messageService = messageService;
        _notificationService = notificationService;
        _datasetService = datasetService;
        _variableService = variableService;
        _valueLevelService = valueLevelService;
        _commentService = commentService;
        _referenceDeletionService = referenceDeletionService;
        _currentProjectService = currentProjectService;
        _projectConfigService = projectConfigService;
        _dialogHostService = dialogHostService;
        _dialogService = dialogService;
        _validator = validator;
        _lookupStore = lookupStore;
        _liteDatabase = liteDatabase;
        _sdtmXptImportService = sdtmXptImportService;
        _sdtmDefineSpecImportService = sdtmDefineSpecImportService;
        CommentOptionsLoader = CommentOptionsAsyncLoader.ForPlain(commentService);

        var errorFilter = this.WhenValueChanged(viewModel => viewModel.IsErrorOnly)
            .StartWith(IsErrorOnly)
            .Select(isErrorOnly => (Func<DatasetDto, bool>)(dataset => !isErrorOnly || dataset.HasErrors));
        _sourceCache.Connect()
            .AutoRefresh(o => o.HasErrors)
            .Filter(errorFilter)
            .ObserveOn(new SynchronizationContextScheduler(SynchronizationContext.Current!))
            .SortAndBind(out _datasets, SortExpressionComparer<DatasetDto>.Ascending(o => o.Name ?? string.Empty))
            .DisposeMany()
            .Subscribe();
    }

    protected override void OnDefineDataChanged(DefineDataChangedMessage message)
    {
        base.OnDefineDataChanged(message);
        if (!IsPageActive)
            return;
        ShowLoading = true;
    }

    internal enum EmptyDatasetsNavigationAction
    {
        None,
        PromptUploadSdtmXpts,
        PromptGenerateDefineSpec
    }

    internal static EmptyDatasetsNavigationAction DetermineEmptyDatasetsAction(
        int datasetCount,
        CdiscDataType dataType,
        int projectId,
        int uploadedSdtmFileCount)
    {
        if (datasetCount > 0 || dataType != CdiscDataType.Sdtm || projectId <= 0)
            return EmptyDatasetsNavigationAction.None;

        return uploadedSdtmFileCount > 0
            ? EmptyDatasetsNavigationAction.PromptGenerateDefineSpec
            : EmptyDatasetsNavigationAction.PromptUploadSdtmXpts;
    }

    private async Task RefreshForCurrentProjectAsync(CancellationToken cancellationToken)
    {
        var shouldCheckEmptyState = false;
        await ExecuteLoadingAsync(async () =>
        {
            ShowLoading = true;
            try
            {
                await LoadDatasetsAsync(cancellationToken);
                if (!cancellationToken.IsCancellationRequested && _checkEmptyStateAfterLoad)
                {
                    _checkEmptyStateAfterLoad = false;
                    shouldCheckEmptyState = IsPageActive &&
                                            _sourceCache.Count == 0 &&
                                            _currentProjectService.CdiscDataType == CdiscDataType.Sdtm &&
                                            _currentProjectService.CurrentProject is { Id: > 0 };
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                ShowLoading = false;
                throw;
            }
            finally
            {
                if (!cancellationToken.IsCancellationRequested)
                    ShowLoading = false;
            }
        });

        if (shouldCheckEmptyState &&
            !cancellationToken.IsCancellationRequested &&
            _currentProjectService.CurrentProject is { Id: > 0 } currentProject)
        {
            var projectId = currentProject.Id;
            Dispatcher.UIThread.Post(
                () => HandleEmptyDatasetsOnNavigationAsync(projectId).AwaitWithOpt(),
                DispatcherPriority.Background);
        }
    }

    private bool IsDefineGenerationBusy =>
        _sdtmDefineSpecImportService.IsImporting || _sdtmDefineSpecImportService.IsClearingProject;

    private async Task HandleEmptyDatasetsOnNavigationAsync(int projectId)
    {
        if (_isPromptingEmptyState ||
            IsDefineGenerationBusy ||
            !IsPageActive ||
            _sourceCache.Count > 0 ||
            _currentProjectService.CdiscDataType != CdiscDataType.Sdtm ||
            _currentProjectService.CurrentProject?.Id != projectId)
        {
            return;
        }

        _isPromptingEmptyState = true;
        try
        {
            var sdtmFiles = await Task.Run(() =>
                _liteDatabase.GetCollection<ProjectFile>("project_files")
                    .Query()
                    .Where(file => file.ProjectId == projectId && file.FileType == ProjectFileType.Sdtm)
                    .OrderByDescending(file => file.UploadedAt)
                    .ToList());

            if (!IsPageActive ||
                IsDefineGenerationBusy ||
                _sourceCache.Count > 0 ||
                _currentProjectService.CdiscDataType != CdiscDataType.Sdtm ||
                _currentProjectService.CurrentProject?.Id != projectId)
            {
                return;
            }

            var action = DetermineEmptyDatasetsAction(
                _sourceCache.Count,
                _currentProjectService.CdiscDataType,
                projectId,
                sdtmFiles.Count);

            if (action == EmptyDatasetsNavigationAction.PromptUploadSdtmXpts)
            {
                var goToFiles = await UiDialog.ConfirmAsync(
                    UiText.Get(UiTextKey.EmptyDatasetsNoSdtmPrompt),
                    UiText.Get(UiTextKey.EmptyDatasetsNoSdtmTitle));
                if (goToFiles)
                {
                    WeakReferenceMessenger.Default.Send(new NavigateToFilesMessage(ProjectFileType.Sdtm));
                }

                return;
            }

            if (action == EmptyDatasetsNavigationAction.PromptGenerateDefineSpec)
            {
                var generateSpec = await UiDialog.ConfirmAsync(
                    string.Format(UiText.Get(UiTextKey.EmptyDatasetsGenerateSpecPrompt), sdtmFiles.Count),
                    UiText.Get(UiTextKey.EmptyDatasetsGenerateSpecTitle));
                if (!generateSpec ||
                    _currentProjectService.CurrentProject?.Id != projectId ||
                    IsDefineGenerationBusy)
                {
                    return;
                }

                ShowLoading = true;
                try
                {
                    var importedCount = await _sdtmDefineSpecImportService.ImportAsync(projectId, sdtmFiles);
                    if (importedCount == 0)
                        ShowLoading = false;
                }
                catch (Exception exception)
                {
                    ShowLoading = false;
                    _notificationService.Error($"Generate Define Spec failed: {exception.Message}");
                }
            }
        }
        finally
        {
            _isPromptingEmptyState = false;
        }
    }

    private void DatasetDtoOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not DatasetDto datasetDto)
            return;

        var isEditable = IsEditableProperty(e.PropertyName);
        if (!isEditable)
            return;

        var propertyName = e.PropertyName!;
        List<DatasetDto>? changedDuplicateRows = null;
        if (propertyName == nameof(DatasetDto.Name))
        {
            changedDuplicateRows = _nameDuplicates.Update(datasetDto);
            MarkValidationDirtySiblings(changedDuplicateRows, datasetDto);
        }

        SchedulePropertyValidation(
            datasetDto,
            propertyName,
            ct => HandleDatasetDtoPropertyChangedAsync(datasetDto, propertyName, changedDuplicateRows, ct));
        datasetDto.HasChanged = true;
        HasChanges = true;
    }

    private static bool IsEditableProperty(string? propertyName)
    {
        return propertyName is nameof(DatasetDto.Name)
            or nameof(DatasetDto.Label)
            or nameof(DatasetDto.Class)
            or nameof(DatasetDto.SubClass)
            or nameof(DatasetDto.Structure)
            or nameof(DatasetDto.KeyVariables)
            or nameof(DatasetDto.Standard)
            or nameof(DatasetDto.HasNoData)
            or nameof(DatasetDto.Repeating)
            or nameof(DatasetDto.ReferenceData)
            or nameof(DatasetDto.CommentUniqueId)
            or nameof(DatasetDto.DeveloperNotes);
    }

    private async Task HandleDatasetDtoPropertyChangedAsync(
        DatasetDto datasetDto,
        string? propertyName,
        List<DatasetDto>? changedDuplicateRows,
        CancellationToken cancellationToken)
    {
        switch (propertyName)
        {
            case nameof(DatasetDto.Name):
            {
                await ValidateDatasetAsync(datasetDto, cancellationToken, nameof(DatasetDto.Name), nameof(DatasetDto.Standard), nameof(DatasetDto.Label));
                if (changedDuplicateRows != null)
                {
                    foreach (var affected in changedDuplicateRows)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!ReferenceEquals(affected, datasetDto))
                            await ValidateDatasetAsync(affected, cancellationToken, nameof(DatasetDto.Name));
                    }
                }
                break;
            }
            case nameof(DatasetDto.Standard):
                await ValidateDatasetAsync(datasetDto, cancellationToken, nameof(DatasetDto.Name));
                break;
            case nameof(DatasetDto.Label):
                await ValidateDatasetAsync(datasetDto, cancellationToken, nameof(DatasetDto.Label));
                break;
            case nameof(DatasetDto.Class):
                await ValidateDatasetAsync(datasetDto, cancellationToken, nameof(DatasetDto.Class));
                break;
            case nameof(DatasetDto.SubClass):
                await ValidateDatasetAsync(datasetDto, cancellationToken, nameof(DatasetDto.SubClass));
                break;
            case nameof(DatasetDto.Repeating):
                await ValidateDatasetAsync(datasetDto, cancellationToken, nameof(DatasetDto.Repeating));
                break;
            case nameof(DatasetDto.HasNoData):
                await ValidateDatasetAsync(
                    datasetDto,
                    cancellationToken,
                    nameof(DatasetDto.HasNoData),
                    nameof(DatasetDto.CommentUniqueId));
                break;
            case nameof(DatasetDto.CommentUniqueId):
                HandleCommentUniqueIdChanged(datasetDto);
                await ValidateDatasetAsync(datasetDto, cancellationToken, nameof(DatasetDto.CommentUniqueId));
                break;
        }
    }

    private Task ValidateDatasetAsync(DatasetDto dataset, params string[] propertyNames) =>
        ValidateDatasetAsync(dataset, CancellationToken.None, propertyNames);

    private Task ValidateDatasetAsync(DatasetDto dataset, CancellationToken cancellationToken, params string[] propertyNames) =>
        _validator.ValidateMetadataDtoAsync(dataset, dataset.ProjectId != _projectWithStandardLabelsDisabled, null, cancellationToken, propertyNames);

    private void HandleCommentUniqueIdChanged(DatasetDto datasetDto)
    {
        if (datasetDto.CommentUniqueId == datasetDto.Comment?.UniqueId) return;
        if (_lookupStore.CommentsByUniqueId.TryGetValue(datasetDto.CommentUniqueId ?? string.Empty, out var comment))
        {
            datasetDto.Comment = comment;
            datasetDto.CommentId = comment.Id;
        }
        else
        {
            datasetDto.Comment = null;
            datasetDto.CommentId = 0;
        }
    }

    private void RegisterDatasetDtoPropertyChanged(DatasetDto datasetDto)
    {
        datasetDto.PropertyChanged += DatasetDtoOnPropertyChanged;
    }

    private void UnregisterDatasetDtoPropertyChanged(DatasetDto datasetDto)
    {
        datasetDto.PropertyChanged -= DatasetDtoOnPropertyChanged;
    }

    private async Task RevalidateAndPersistDeletedDuplicatesAsync(List<DatasetDto> changedDuplicateRows)
    {
        if (changedDuplicateRows.Count == 0)
            return;

        foreach (var affected in changedDuplicateRows)
            await ValidateDatasetAsync(affected, nameof(DatasetDto.Name));

        await PersistUnaffectedValidationSiblingsAsync(changedDuplicateRows, _datasetService.SaveDatasetsAsync);
    }

    public Task LoadDatasetsAsync() => LoadDatasetsAsync(CancellationToken.None);

    public async Task LoadDatasetsAsync(CancellationToken cancellationToken)
    {
        // SQLite 的 async API 实际同步执行，查询与逐行校验必须离开 UI 线程，否则切换 Project 时界面会冻结。
        // 此处的 DTO 尚未进入 _sourceCache，也未订阅 PropertyChanged，因此后台线程上校验不会触碰任何 UI 绑定。
        var (list, duplicateSnapshot, projectWithStandardLabelsDisabled) = await Task.Run(async () =>
        {
            var datasets = await _datasetService.GetAllDatasetsAsync();
            cancellationToken.ThrowIfCancellationRequested();
            var config = datasets.Count == 0 ? null : await _projectConfigService.GetByProjectIdAsync(datasets[0].ProjectId);
            var validateStandardLabels = config?.ValidateStandardLabels ?? true;
            var snapshot = _nameDuplicates.BuildSnapshot(datasets);
            if (_validator is DatasetValidator datasetValidator)
            {
                await datasetValidator.ValidateNavigationRowsAsync(datasets, cancellationToken, validateStandardLabels);
            }
            else
            {
                foreach (var datasetDto in datasets)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await _validator.ValidateMetadataDtoAsync(datasetDto, validateStandardLabels, null);
                }
            }

            return (datasets, snapshot, validateStandardLabels ? null : config?.ProjectId);
        }, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        CancelPendingPropertyValidations();
        _projectWithStandardLabelsDisabled = projectWithStandardLabelsDisabled;
        _nameDuplicates.Adopt(duplicateSnapshot);

        foreach (var datasetDto in _sourceCache.Items)
            UnregisterDatasetDtoPropertyChanged(datasetDto);

        foreach (var datasetDto in list)
            RegisterDatasetDtoPropertyChanged(datasetDto);

        _sourceCache.Edit(cache =>
        {
            cache.Clear();
            cache.AddOrUpdate(list);
        });
        HasChanges = false;
        var cacheCount = _sourceCache.Count;
    }

    [RelayCommand]
    private async Task GenerateSuppAsync(DatasetDto dataset)
    {
        if (_currentProjectService.CurrentProject == null || !dataset.CanGenerateSupp)
            return;

        var suppName = $"SUPP{dataset.Name}";
        
        if (await _datasetService.GetDatasetByName(suppName) != null)
        {
            _notificationService.Error($"Dataset {suppName} already exists.");
            return;
        }

        var suppDataset = await _datasetService.GetSettingDatasetWithVariablesByNameAsync("SUPPQUAL");
        if (suppDataset == null)
        {
            _messageService.Error("SUPPQUAL template was not found in settings.");
            return;
        }

        var suppLabel = $"{suppDataset.Label} of {dataset.Name}";

        var projectId = _currentProjectService.CurrentProject.Id;
        suppDataset.Id = 0;
        suppDataset.Name = suppName;
        suppDataset.Label = suppLabel;
        suppDataset.ProjectId = projectId;
        suppDataset.CdiscDataType = _currentProjectService.CdiscDataType;
        suppDataset.Variables = suppDataset.Variables?
            .Where(variable => variable.Core is "Required" or "Expected" or "Permissible")
            .ToList() ?? [];

        foreach (var variable in suppDataset.Variables)
        {
            variable.Id = 0;
            variable.DatasetId = 0;
            variable.DatasetName = suppName;
            variable.ProjectId = projectId;
            variable.CdiscDataType = _currentProjectService.CdiscDataType;
        }

        await _datasetService.InsertDatasetsWithVariablesAsync([suppDataset]);
        await LoadDatasetsAsync();
        ScrollTarget = Datasets.FirstOrDefault(item => string.Equals(item.Name, suppName, StringComparison.OrdinalIgnoreCase));
        _notificationService.Success($"Dataset {suppName} generated successfully.");
    }

    [RelayCommand]
    private async Task DeleteAsync(DatasetDto dataset)
    {
        var result = await _dialogHostService.ShowDialogAsync("ConfirmDialog", new DialogParameters
        {
            { "Title", UiText.Get(UiTextKey.DeleteDatasetTitle) },
            { "Message", string.Format(UiText.Get(UiTextKey.DeleteDatasetMessage), dataset.Name) }
        });
        if (result.Result != DialogButtonResult.OK)
            return;

        UnregisterDatasetDtoPropertyChanged(dataset);
        await _datasetService.DeleteDatasetAsync(dataset);
        _sourceCache.Remove(dataset);
        await RevalidateAndPersistDeletedDuplicatesAsync(_nameDuplicates.Remove(dataset));
        HasChanges = _sourceCache.Items.Any(item => item.HasChanged);
        _messageService.Success("Dataset deleted successfully.");
    }

    [RelayCommand]
    private async Task DeleteSelectedAsync(IReadOnlyList<object>? selectedItems)
    {
        var selectedDatasets = selectedItems?.OfType<DatasetDto>().ToList() ?? [];
        if (selectedDatasets.Count == 0)
        {
            _messageService.Info("Please select at least one dataset to delete.");
            return;
        }

        var result = await _dialogHostService.ShowDialogAsync("ConfirmDialog", new DialogParameters
        {
            { "Title", UiText.Get(UiTextKey.DeleteSelectedDatasetsTitle) },
            { "Message", string.Format(UiText.Get(UiTextKey.DeleteSelectedDatasetsMessage), selectedDatasets.Count) }
        });
        if (result.Result != DialogButtonResult.OK)
            return;

        await _datasetService.DeleteDatasetsAsync(selectedDatasets);
        foreach (var dataset in selectedDatasets)
            UnregisterDatasetDtoPropertyChanged(dataset);

        _sourceCache.Remove(selectedDatasets);
        await RevalidateAndPersistDeletedDuplicatesAsync(_nameDuplicates.RemoveRange(selectedDatasets));
        HasChanges = _sourceCache.Items.Any(item => item.HasChanged);
        _notificationService.Success($"{selectedDatasets.Count} dataset(s) deleted successfully.");
    }

    [RelayCommand]
    private Task SaveAsync() => ExecuteSaveAsync(async () =>
    {
        var projectId = _currentProjectService.CurrentProject?.Id;
        var dataType = _currentProjectService.CdiscDataType;
        if (projectId is null)
            return;

        var snapshots = CaptureDirtySnapshots(_sourceCache.Items);
        if (snapshots.Count == 0)
        {
            HasChanges = false;
            return;
        }

        await _datasetService.SaveDatasetsAsync(snapshots.Select(static s => s.Dto).ToList());
        if (_currentProjectService.CurrentProject?.Id == projectId && _currentProjectService.CdiscDataType == dataType)
            HasChanges = CommitSavedSnapshots(snapshots, _sourceCache.Items, _sourceCache);

        _messageService.Success("Datasets saved successfully.");
    });

    [RelayCommand]
    private async Task DiscardAsync()
    {
        if (!HasChanges || _currentProjectService.CurrentProject == null) return;

        ShowLoading = true;
        try
        {
            await LoadDatasetsAsync();
            await Task.Delay(250);
        }
        finally
        {
            ShowLoading = false;
        }
    }

    [RelayCommand]
    private async Task EditKeyVariablesAsync(DatasetDto dataset)
    {
        var dialogParameters = new DialogParameters { { "DatasetDto", dataset } };
        var result = await _dialogHostService.ShowDialogAsync("EditKeyVariables", dialogParameters);
        if (result.Parameters.TryGetValue<string>("KeyVariables", out string? keyVariables))
        {
            dataset.KeyVariables = keyVariables;
        }
    }

    [RelayCommand]
    private async Task ReorderKeyVariablesAsync(DatasetDto dataset)
    {
        var result = await _dialogHostService.ShowDialogAsync(
            "ReorderKeyVariables",
            new DialogParameters { { "DatasetDto", dataset } });
        if (result.Result == DialogButtonResult.Yes &&
            result.Parameters?.TryGetValue<string>("KeyVariables", out var keyVariables) == true)
        {
            dataset.KeyVariables = keyVariables;
        }
    }

    [RelayCommand]
    private async Task AddCommentAsync(DatasetDto dataset)
    {
        var result = await _dialogService.ShowAddCommentModelAsync($"COM.{dataset.Name}");
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<CommentDto>("Model", out var comment))
            return;

        var entity = await _commentService.InsertCommentAsync(comment);
        dataset.Comment = entity.ToEntity();
        dataset.CommentId = entity.Id;
        dataset.CommentUniqueId = entity.UniqueId;
        await _datasetService.UpdateDatasetAsync(dataset);
        _messageService.Success("Comment added successfully.");
    }

    [RelayCommand]
    private async Task EditCommentAsync(DatasetDto dataset)
    {
        if (dataset.Comment == null)
            return;

        var result = await _dialogService.ShowEditCommentModelAsync(dataset.Comment.ToDto());
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<CommentDto>("Model", out var model))
            return;

        var entity = await _commentService.UpdateCommentAsync(model);
        dataset.Comment = entity;
        dataset.CommentId = entity.Id;
        dataset.CommentUniqueId = entity.UniqueId;
        await _datasetService.UpdateDatasetAsync(dataset);
        _messageService.Success("Comment updated successfully.");
    }

    [RelayCommand]
    private async Task AssignCommentVariablesAsync(DatasetDto dataset)
    {
        if (dataset.Comment == null || dataset.CommentId == 0 || string.IsNullOrWhiteSpace(dataset.CommentUniqueId))
            return;

        var result = await _dialogHostService.ShowDialogAsync("AssignCommentVariablesDialog", new DialogParameters
        {
            { "CommentId", dataset.CommentId },
            { "CommentUniqueId", dataset.CommentUniqueId }
        });
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<List<int>>("VariableIds", out var variableIds))
            return;

        var assignedCount = await _variableService.AssignCommentToVariablesAsync(
            dataset.CommentId,
            dataset.CommentUniqueId,
            variableIds);
        _notificationService.Success($"Assigned comment to {assignedCount} variable(s).");
    }

    [RelayCommand]
    private async Task AssignCommentValueLevelsAsync(DatasetDto dataset)
    {
        if (dataset.Comment == null || dataset.CommentId == 0 || string.IsNullOrWhiteSpace(dataset.CommentUniqueId))
            return;

        var result = await _dialogHostService.ShowDialogAsync("AssignCommentValueLevelsDialog", new DialogParameters
        {
            { "CommentId", dataset.CommentId },
            { "CommentUniqueId", dataset.CommentUniqueId }
        });
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<List<int>>("ValueLevelIds", out var valueLevelIds))
            return;

        var assignedCount = await _valueLevelService.AssignCommentToValueLevelsAsync(
            dataset.CommentId,
            dataset.CommentUniqueId,
            valueLevelIds);
        _notificationService.Success($"Assigned comment to {assignedCount} value level(s).");
    }

    [RelayCommand]
    private async Task DeleteCommentAsync(DatasetDto dataset)
    {
        if (dataset.Comment == null || !await _referenceDeletionService.ConfirmAndDeleteCommentAsync(dataset.Comment))
            return;

        var affectedDatasets = _sourceCache.Items
            .Where(item => item.CommentId == dataset.Comment.Id)
            .ToList();
        foreach (var affectedDataset in affectedDatasets)
        {
            affectedDataset.Comment = null;
            affectedDataset.CommentId = 0;
            affectedDataset.CommentUniqueId = string.Empty;
        }
        _sourceCache.Edit(cache => cache.AddOrUpdate(affectedDatasets));
        _messageService.Success("Comment deleted successfully.");
    }

    [RelayCommand]
    private async Task UpdateHasNoDataAsync()
    {
        var projectId = _currentProjectService.CurrentProject?.Id ?? 0;
        if (projectId == 0)
        {
            _notificationService.Warning("Please select a project first.");
            return;
        }

        var projectFiles = _liteDatabase.GetCollection<ProjectFile>("project_files")
            .Query()
            .Where(file => file.ProjectId == projectId && file.FileType == ProjectFileType.Sdtm)
            .ToList()
            .GroupBy(file => Path.GetFileNameWithoutExtension(file.FileName), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => group.OrderByDescending(file => file.UploadedAt).First(),
                StringComparer.OrdinalIgnoreCase);
        var skippedDatasets = new List<string>();
        var updatedCount = 0;

        foreach (var dataset in _sourceCache.Items.ToList())
        {
            if (_currentProjectService.CurrentProject?.Id != projectId)
                return;

            if (string.IsNullOrWhiteSpace(dataset.Name) ||
                !projectFiles.TryGetValue(dataset.Name, out var projectFile))
            {
                skippedDatasets.Add(dataset.Name ?? "<Unnamed>");
                continue;
            }

            SdtmXptImportResult? xptResult;
            try
            {
                xptResult = await _sdtmXptImportService.ImportAsync(
                    projectFile,
                    new SdtmXptImportOptions());
            }
            catch (Exception)
            {
                skippedDatasets.Add(dataset.Name);
                continue;
            }

            if (_currentProjectService.CurrentProject?.Id != projectId)
                return;

            var currentDataset = _sourceCache.Lookup(dataset.Id);
            if (!currentDataset.HasValue || !ReferenceEquals(currentDataset.Value, dataset))
                return;

            if (xptResult == null)
            {
                skippedDatasets.Add(dataset.Name);
                continue;
            }

            var xptHasNoData = xptResult.RecordCount == 0 ? "Yes" : "No";
            if (string.Equals(dataset.HasNoData, xptHasNoData, StringComparison.Ordinal))
                continue;

            dataset.HasNoData = xptHasNoData;
            dataset.HasChanged = true;
            _sourceCache.AddOrUpdate(dataset);
            HasChanges = true;
            updatedCount++;
        }

        if (skippedDatasets.Count > 0)
        {
            _notificationService.Warning(
                $"Skipped datasets with missing or unreadable SDTM XPT files: {string.Join(", ", skippedDatasets)}.");
        }

        if (updatedCount > 0)
        {
            _notificationService.Success(
                $"Updated Has No Data for {updatedCount} dataset(s). Save the datasets to persist the changes.");
        }
        else if (skippedDatasets.Count == 0)
        {
            _notificationService.Info("Has No Data is already up to date for all datasets.");
        }
    }

    [RelayCommand]
    private async Task ImportSettingDatasetsAsync()
    {
        if (_currentProjectService.CurrentProject == null)
            return;

        var result = await _dialogHostService.ShowDialogAsync("ImportSettingDatasetsDialog", null);
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<List<string>>("DatasetNames", out var selectedNames))
            return;

        var existingNames = (await _datasetService.GetDatasetNamesAsync())
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var datasets = (await _datasetService.GetSettingDatasetsWithVariablesByNamesAsync(selectedNames))
            .Where(dataset => !string.IsNullOrWhiteSpace(dataset.Name) && !existingNames.Contains(dataset.Name))
            .ToList();
        if (datasets.Count == 0)
        {
            _messageService.Error("The selected datasets already exist in the current project.");
            return;
        }

        var projectId = _currentProjectService.CurrentProject.Id;
        foreach (var dataset in datasets)
        {
            dataset.Id = 0;
            dataset.ProjectId = projectId;
            dataset.CdiscDataType = _currentProjectService.CdiscDataType;
            dataset.Variables = dataset.Variables?
                .Where(variable => variable.Core is "Required" or "Expected" or "Permissible")
                .ToList() ?? [];

            foreach (var variable in dataset.Variables)
            {
                variable.Id = 0;
                variable.DatasetId = 0;
                variable.DatasetName = dataset.Name;
                variable.ProjectId = projectId;
                variable.CdiscDataType = _currentProjectService.CdiscDataType;
            }
        }

        await _datasetService.InsertDatasetsWithVariablesAsync(datasets);
        await LoadDatasetsAsync();
        var importedNames = datasets.Select(dataset => dataset.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        ScrollTarget = Datasets.LastOrDefault(dataset => importedNames.Contains(dataset.Name));
        _notificationService.Success($"{datasets.Count} dataset(s) imported successfully.");
    }

    public override async Task OnNavigatedFromAsync(NavigationContext navigationContext)
    {
        _checkEmptyStateAfterLoad = false;
        await base.OnNavigatedFromAsync(navigationContext);

        foreach (var datasetDto in _sourceCache.Items)
            UnregisterDatasetDtoPropertyChanged(datasetDto);
    }

    public override async Task OnNavigatedToAsync(NavigationContext navigationContext)
    {
        await base.OnNavigatedToAsync(navigationContext);
        _checkEmptyStateAfterLoad = true;
        _activeProjectRefresh?.Dispose();
        _activeProjectRefresh = null;

        _activeProjectRefresh = RegisterActiveProjectRefresh(RefreshForCurrentProjectAsync);

        if (_currentProjectService.CdiscDataType == CdiscDataType.Sdtm)
        {
            if (!Classes.SequenceEqual(ConstantOptions.Classes))
            {
                Classes.Clear();
                Classes.AddRange([.. ConstantOptions.Classes]);
            }

            if (!Standards.SequenceEqual(ConstantOptions.SdtmStandards))
            {
                Standards.Clear();
                Standards.AddRange([.. ConstantOptions.SdtmStandards]);
            }
        }
        // return Task.CompletedTask;
    }

    public override void ConfirmNavigationRequest(NavigationContext navigationContext, Action<bool> continuationCallback)
    {
        ContinueNavigationAfterUnsavedChanges(
            navigationContext,
            continuationCallback,
            _dialogHostService,
            HasChanges,
            () => SaveCommand.ExecuteAsync(null),
            () => DiscardCommand.ExecuteAsync(null));
    }
}
