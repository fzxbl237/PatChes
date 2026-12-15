using AsyncNavigation;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reactive.Concurrency;
using System.Reactive.Disposables;
using System.Reactive.Disposables.Fluent;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using AtomUI.Desktop.Controls;
using Avalonia.Collections;
using AtomUI.Controls;
using PatChes.Constants;
using PatChes.Controls.DataGrid;
using LiteDB;
using PatChes.Extensions;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Models.Enums;
using PatChes.Models.Settings;
using PatChes.Services;
using PatChes.Services.Interface;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DynamicData;
using DynamicData.Binding;
using FluentValidation;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;
using PatChes.Messages;
using PatChes.ViewModels.Dialogs;
using NavigationContext = AsyncNavigation.NavigationContext;
using ReactiveUI;
using ReactiveUI.Primitives.Disposables;

namespace PatChes.ViewModels.Defines;

public partial class VariablesViewModel : ConfirmNavigationViewModelBase
{
    private readonly IVariableService _variableService;
    private readonly IValueLevelService _valueLevelService;
    private readonly ICommentService _commentService;
    private readonly IMethodService _methodService;
    private readonly IReferenceDeletionService _referenceDeletionService;
    private readonly ICodeListService _codeListService;
    private readonly IDictionaryService _dictionaryService;
    private readonly IMessageService _messageService;
    private readonly INotificationService _notificationService;
    private readonly IDialogHostService _dialogHostService;
    private readonly PatChes.Services.IDialogService _dialogService;
    private readonly ICurrentProjectService _currentProjectService;
    private readonly IProjectConfigService _projectConfigService;
    private readonly IValidator<VariableDto> _validator;
    private readonly ILookupStore _lookupStore;
    private readonly ILiteDatabase _liteDatabase;
    private readonly ISdtmXptImportService _sdtmXptImportService;

    public AvaloniaList<string> YesNoOptions { get; set; } = [.. ConstantOptions.YesNoOptions];
    public AvaloniaList<string> DataTypeOptions { get; set; } = [.. ConstantOptions.DataTypes];
    public AvaloniaList<string> OriginOptions { get; set; } = [];
    public AvaloniaList<string> SourceOptions { get; set; } = [.. ConstantOptions.Sources];
    
    private readonly SourceCache<VariableDto, int> _sourceCache = new(o => o.Id);
    private readonly DuplicateKeyTracker<VariableDto, (string Dataset, string Name)> _variableDuplicates = new(
        static variable => (variable.DatasetName?.Trim() ?? string.Empty, variable.VariableName?.Trim() ?? string.Empty),
        static variable => variable.IsDuplicate,
        static (variable, isDuplicate) => variable.IsDuplicate = isDuplicate,
        static key => key.Dataset.Length > 0 && key.Name.Length > 0,
        DuplicateKeyComparers.PairOrdinalIgnoreCase);

    [ObservableProperty] private string? _searchText;
    [ObservableProperty] private VariableDto? _scrollTarget;
    [ObservableProperty] private bool _isErrorOnly;
    [ObservableProperty] private bool _hasChanges;
    [ObservableProperty] private bool _showLoading = true;
    [ObservableProperty] private string? _datasetFilter;
    [ObservableProperty] private string? _variableFilter;
    
    
    private IReadOnlyDictionary<TemplateVariableKey, TemplateVariableDefinition> _templateVariableDefinitions =
        new Dictionary<TemplateVariableKey, TemplateVariableDefinition>();
    
    public MethodOptionsAsyncLoader MethodOptionsLoader { get; }
    public CommentOptionsAsyncLoader CommentOptionsLoader { get; }
    public CodeListOptionsAsyncLoader CodeListOptionsLoader { get; }

    private readonly ReadOnlyObservableCollection<VariableDto> _variables;
    
    private readonly CompositeDisposable _disposables = new();
    private IDisposable? _activeProjectRefresh;
    private int? _projectWithStandardLabelsDisabled;
    public ReadOnlyObservableCollection<VariableDto> Variables => _variables;

    public VariablesViewModel(
        IVariableService variableService,
        IValueLevelService valueLevelService,
        ICommentService commentService,
        IMethodService methodService,
        IReferenceDeletionService referenceDeletionService,
        ICodeListService codeListService,
        IDictionaryService dictionaryService,
        IMessageService messageService,
        INotificationService notificationService,
        IDialogHostService dialogHostService,
        PatChes.Services.IDialogService dialogService,
        ICurrentProjectService currentProjectService,
        IValidator<VariableDto> validator,
        ILookupStore lookupStore,
        ILiteDatabase liteDatabase,
        ISdtmXptImportService sdtmXptImportService,
        IProjectConfigService projectConfigService)
    {
        _variableService = variableService;
        _valueLevelService = valueLevelService;
        _commentService = commentService;
        _methodService = methodService;
        _referenceDeletionService = referenceDeletionService;
        _codeListService = codeListService;
        _dictionaryService = dictionaryService;
        _messageService = messageService;
        _notificationService = notificationService;
        _dialogHostService = dialogHostService;
        _dialogService = dialogService;
        _currentProjectService = currentProjectService;
        _projectConfigService = projectConfigService;
        _validator = validator;
        _lookupStore = lookupStore;
        _liteDatabase = liteDatabase;
        _sdtmXptImportService = sdtmXptImportService;
        MethodOptionsLoader = new MethodOptionsAsyncLoader(methodService);
        CommentOptionsLoader = CommentOptionsAsyncLoader.ForPlain(commentService);
        CodeListOptionsLoader = CodeListOptionsAsyncLoader.ForVariables(codeListService, dictionaryService);

        var filter = Observable.Merge(
                this.WhenValueChanged(t => t.SearchText)
                    .Throttle(TimeSpan.FromMilliseconds(250)),
                this.WhenValueChanged(t => t.IsErrorOnly)
                    .Select(_ => SearchText))
            .Select(_ => BuildFilter());
        _sourceCache.Connect()
            .AutoRefresh(o => o.HasErrors)
            .Filter(filter)
            .ObserveOn(new SynchronizationContextScheduler(SynchronizationContext.Current!))
            .SortAndBind(out _variables, SortExpressionComparer<VariableDto>.Ascending(o => o.DatasetName??string.Empty).ThenByAscending(o => o.Order))
            .Subscribe()
            .DisposeWith(_disposables);

        // _sourceCache
        //     .Connect()
        //     .WhenAnyPropertyChanged()
        //     .Subscribe(variableDto =>
        //         {
        //             
        //             Observable.StartAsync(async () =>
        //             {
        //                 if (variableDto != null)
        //                 {
        //                     await _validator.ValidateDtoAsync(variableDto);
        //                     _sourceCache.AddOrUpdate(variableDto);
        //                 }
        //             });
        //             variableDto?.HasChanged = true;
        //             HasChanges = true;
        //         })
        //     .DisposeWith(_disposables);
        

    }

    partial void OnIsErrorOnlyChanged(bool value) => _sourceCache.Refresh();

    private Func<VariableDto, bool> BuildFilter()
    {
        var searchText = SearchText;
        if (string.IsNullOrEmpty(searchText)) return o => !IsErrorOnly || o.HasErrors;
        return o => (!IsErrorOnly || o.HasErrors) && (Contains(searchText, o.DatasetName)
                    || Contains(searchText, o.VariableName)
                    || Contains(searchText, o.Label)
                    || Contains(searchText, o.DataType)
                    || Contains(searchText, o.Origin)
                    || Contains(searchText, o.Source)
                    || Contains(searchText, o.Core));
    }

    private static readonly string[] DateDataTypes =
    [
        "date",
        "datetime",
        "time",
        "partialDate",
        "partialTime",
        "partialDateTime",
        "partialDatetime",
        "incompleteDatetime",
        "durationDatetime",
        "intervalDatetime"
    ];

    private static bool IsDateDataType(string? dataType)
    {
        return !string.IsNullOrWhiteSpace(dataType) &&
               DateDataTypes.Contains(dataType, StringComparer.OrdinalIgnoreCase);
    }

    private static bool Contains(string? searchText, string? value)
    {
        return (!string.IsNullOrWhiteSpace(value) && value.Contains(searchText!, StringComparison.OrdinalIgnoreCase));
    }
    
    protected override void OnDefineDataChanged(DefineDataChangedMessage message)
    {
        base.OnDefineDataChanged(message);
        if (!IsPageActive)
            return;
        ShowLoading = true;
    }

    private async Task RefreshForCurrentProjectAsync(CancellationToken cancellationToken)
    {
        await ExecuteLoadingAsync(async () =>
        {
            ShowLoading = true;
            try
            {
                await LoadVariablesAsync(cancellationToken);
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
    }

    public Task LoadVariablesAsync() => LoadVariablesAsync(CancellationToken.None);

    public async Task LoadVariablesAsync(CancellationToken cancellationToken)
    {
        var cdiscDataType = _currentProjectService.CdiscDataType;

        // SQLite 的 async API 实际同步执行，查询与逐行校验必须离开 UI 线程，否则切换 Project 时界面会冻结。
        // 此处的 DTO 尚未进入 _sourceCache，也未订阅 PropertyChanged，因此后台线程上校验不会触碰任何 UI 绑定。
        var (list, duplicateSnapshot, templateDefinitions, projectWithStandardLabelsDisabled) = await Task.Run(async () =>
        {
            var variableTask = _variableService.GetAllVariableDtosAsync();
            var templateDefinitionsTask = _variableService.GetTemplateVariableDefinitionsAsync(cdiscDataType);
            await Task.WhenAll(variableTask, templateDefinitionsTask);
            cancellationToken.ThrowIfCancellationRequested();

            var variables = await variableTask;
            var templates = await templateDefinitionsTask;
            var config = variables.Count == 0 ? null : await _projectConfigService.GetByProjectIdAsync(variables[0].ProjectId);
            var validateStandardLabels = config?.ValidateStandardLabels ?? true;
            var snapshot = _variableDuplicates.BuildSnapshot(variables);

            foreach (var variableDto in variables)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await _validator.ValidateMetadataDtoAsync(variableDto, validateStandardLabels, templates);
            }

            return (variables, snapshot, templates, validateStandardLabels ? null : config?.ProjectId);
        }, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        CancelPendingPropertyValidations();

        foreach (var variableDto in _sourceCache.Items)
            UnregisterVariableDtoPropertyChanged(variableDto);

        _templateVariableDefinitions = templateDefinitions;
        _projectWithStandardLabelsDisabled = projectWithStandardLabelsDisabled;
        _variableDuplicates.Adopt(duplicateSnapshot);
        foreach (var variableDto in list)
            RegisterVariableDtoPropertyChanged(variableDto);

        _sourceCache.Edit(o =>
        {
            o.Clear();
            o.AddOrUpdate(list);
        });
        HasChanges = false;
    }

    private Task ValidateVariableAsync(VariableDto variable, params string[] propertyNames) =>
        ValidateVariableAsync(variable, CancellationToken.None, propertyNames);

    private Task ValidateVariableAsync(VariableDto variable, CancellationToken cancellationToken, params string[] propertyNames) =>
        _validator.ValidateMetadataDtoAsync(variable, variable.ProjectId != _projectWithStandardLabelsDisabled, _templateVariableDefinitions, cancellationToken, propertyNames);

    private void RegisterVariableDtoPropertyChanged(VariableDto variableDto)
    {
        variableDto.PropertyChanged += VariableDtoOnPropertyChanged;
    }

    private void UnregisterVariableDtoPropertyChanged(VariableDto variableDto)
    {
        variableDto.PropertyChanged -= VariableDtoOnPropertyChanged;
    }

    private void VariableDtoOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not VariableDto variableDto || string.IsNullOrWhiteSpace(e.PropertyName) ||
            e.PropertyName == nameof(VariableDto.HasChanged))
        {
            return;
        }

        if (e.PropertyName is not (
                nameof(VariableDto.Order) or
                nameof(VariableDto.DatasetName) or
                nameof(VariableDto.VariableName) or
                nameof(VariableDto.Label) or
                nameof(VariableDto.DataType) or
                nameof(VariableDto.Length) or
                nameof(VariableDto.SignificantDigits) or
                nameof(VariableDto.Format) or
                nameof(VariableDto.Mandatory) or
                nameof(VariableDto.CodeListUniqueId) or
                nameof(VariableDto.Origin) or
                nameof(VariableDto.Source) or
                nameof(VariableDto.Pages) or
                nameof(VariableDto.MethodUniqueId) or
                nameof(VariableDto.Predecessor) or
                nameof(VariableDto.Role) or
                nameof(VariableDto.HasNoData) or
                nameof(VariableDto.CommentUniqueId) or
                nameof(VariableDto.DeveloperNotes)))
        {
            return;
        }

        var propertyName = e.PropertyName!;
        List<VariableDto>? changedDuplicateRows = null;
        if (propertyName is nameof(VariableDto.DatasetName) or nameof(VariableDto.VariableName))
        {
            changedDuplicateRows = _variableDuplicates.Update(variableDto);
            MarkValidationDirtySiblings(changedDuplicateRows, variableDto);
        }

        SchedulePropertyValidation(variableDto, propertyName, async ct =>
        {
            switch (propertyName)
            {
                case nameof(VariableDto.DatasetName):
                case nameof(VariableDto.VariableName):
                {
                    await ValidateVariableAsync(
                        variableDto,
                        ct,
                        nameof(VariableDto.DatasetName),
                        nameof(VariableDto.VariableName),
                        nameof(VariableDto.Label),
                        nameof(VariableDto.Origin),
                        nameof(VariableDto.CodeListUniqueId));
                    if (changedDuplicateRows != null)
                    {
                        foreach (var affected in changedDuplicateRows)
                        {
                            ct.ThrowIfCancellationRequested();
                            if (!ReferenceEquals(affected, variableDto))
                                await ValidateVariableAsync(affected, ct, nameof(VariableDto.VariableName));
                        }
                    }
                    break;
                }
                case nameof(VariableDto.Label):
                    await ValidateVariableAsync(
                        variableDto,
                        ct,
                        nameof(VariableDto.VariableName),
                        nameof(VariableDto.Label));
                    break;
                case nameof(VariableDto.DataType):
                    await _validator.ValidateDtoAsync(variableDto, ct, nameof(VariableDto.DataType), nameof(VariableDto.Length), nameof(VariableDto.SignificantDigits));
                    break;
                case nameof(VariableDto.Origin):
                    await _validator.ValidateDtoAsync(variableDto, ct, nameof(VariableDto.Origin), nameof(VariableDto.MethodUniqueId), nameof(VariableDto.Predecessor), nameof(VariableDto.Pages));
                    break;
                case nameof(VariableDto.Source):
                    await _validator.ValidateDtoAsync(variableDto, ct, nameof(VariableDto.Source), nameof(VariableDto.Pages));
                    break;
                case nameof(VariableDto.MethodUniqueId):
                    ApplyMethod(variableDto, variableDto.MethodUniqueId);
                    await _validator.ValidateDtoAsync(variableDto, ct, nameof(VariableDto.MethodUniqueId));
                    break;
                case nameof(VariableDto.CodeListUniqueId):
                    ApplyCodeList(variableDto, variableDto.CodeListUniqueId);
                    await _validator.ValidateDtoAsync(variableDto, ct, nameof(VariableDto.CodeListUniqueId));
                    break;
                case nameof(VariableDto.HasNoData):
                    await _validator.ValidateDtoAsync(
                        variableDto,
                        ct,
                        nameof(VariableDto.HasNoData),
                        nameof(VariableDto.CommentUniqueId));
                    break;
                case nameof(VariableDto.CommentUniqueId):
                    ApplyComment(variableDto, variableDto.CommentUniqueId);
                    await _validator.ValidateDtoAsync(variableDto, ct, nameof(VariableDto.CommentUniqueId));
                    break;
                default:
                    await _validator.ValidateDtoAsync(variableDto, ct, propertyName);
                    break;
            }
            _sourceCache.AddOrUpdate(variableDto);
        });

        variableDto.HasChanged = true;
        HasChanges = true;
    }

    private void ApplyMethod(VariableDto variableDto, string? methodUniqueId)
    {
        if (methodUniqueId == variableDto.Method?.UniqueId)
            return;

        if (string.IsNullOrWhiteSpace(methodUniqueId) ||
            !_lookupStore.MethodsByUniqueId.TryGetValue(methodUniqueId, out var method))
        {
            variableDto.Method = null;
            variableDto.MethodId = 0;
            return;
        }

        variableDto.Method = method;
        variableDto.MethodId = method.Id;
        variableDto.MethodUniqueId = method.UniqueId;
    }

    private void ApplyCodeList(VariableDto variableDto, string? codeListUniqueId)
    {
        if (codeListUniqueId == variableDto.CodeList?.UniqueId || codeListUniqueId == variableDto.Dictionary?.UniqueId)
            return;

        if (!string.IsNullOrWhiteSpace(codeListUniqueId) &&
            _lookupStore.DictionariesByUniqueId.TryGetValue(codeListUniqueId, out var dictionary))
        {
            variableDto.Dictionary = dictionary;
            variableDto.DictionaryId = dictionary.Id;
            variableDto.DictionaryUniqueId = dictionary.UniqueId;
            variableDto.CodeList = null;
            variableDto.CodeListId = 0;
            variableDto.CodeListUniqueId = dictionary.UniqueId;
            return;
        }

        if (!string.IsNullOrWhiteSpace(codeListUniqueId) &&
            _lookupStore.CodeListsByUniqueId.TryGetValue(codeListUniqueId, out var codeList))
        {
            variableDto.CodeList = codeList;
            variableDto.CodeListId = codeList.Id;
            variableDto.CodeListUniqueId = codeList.UniqueId;
            variableDto.Dictionary = null;
            variableDto.DictionaryId = 0;
            variableDto.DictionaryUniqueId = string.Empty;
            return;
        }

        variableDto.CodeList = null;
        variableDto.CodeListId = 0;
        variableDto.Dictionary = null;
        variableDto.DictionaryId = 0;
        variableDto.DictionaryUniqueId = string.Empty;
    }

    private void ApplyComment(VariableDto variableDto, string? commentUniqueId)
    {
        if (commentUniqueId == variableDto.Comment?.UniqueId)
            return;

        if (string.IsNullOrWhiteSpace(commentUniqueId) ||
            !_lookupStore.CommentsByUniqueId.TryGetValue(commentUniqueId, out var comment))
        {
            variableDto.Comment = null;
            variableDto.CommentId = 0;
            return;
        }

        variableDto.Comment = comment;
        variableDto.CommentId = comment.Id;
        variableDto.CommentUniqueId = comment.UniqueId;
    }


    [RelayCommand]
    private async Task DeleteAsync(VariableDto variable)
    {
        var result = await _dialogHostService.ShowDialogAsync("ConfirmDialog", new DialogParameters
        {
            { "Title", UiText.Get(UiTextKey.DeleteVariableTitle) },
            { "Message", string.Format(UiText.Get(UiTextKey.DeleteVariableMessage), variable.VariableName) }
        });
        if (result.Result != DialogButtonResult.OK)
            return;

        UnregisterVariableDtoPropertyChanged(variable);
        await _variableService.DeleteVariableAsync(variable);
        _sourceCache.Edit(o =>
        {
            o.Remove(variable);
        });
        await RevalidateAndPersistDeletedDuplicatesAsync(_variableDuplicates.Remove(variable));
        HasChanges = _sourceCache.Items.Any(item => item.HasChanged);
        _messageService.Success("Variable deleted successfully.");
    }

    [RelayCommand]
    private async Task DeleteSelectedAsync(IReadOnlyList<object>? selectedItems)
    {
        var selectedVariables = selectedItems?.OfType<VariableDto>().ToList() ?? [];
        if (selectedVariables.Count == 0)
        {
            _messageService.Info("Please select at least one variable to delete.");
            return;
        }

        var result = await _dialogHostService.ShowDialogAsync("ConfirmDialog", new DialogParameters
        {
            { "Title", UiText.Get(UiTextKey.DeleteSelectedVariablesTitle) },
            { "Message", string.Format(UiText.Get(UiTextKey.DeleteSelectedVariablesMessage), selectedVariables.Count) }
        });
        if (result.Result != DialogButtonResult.OK)
            return;

        await _variableService.DeleteVariablesAsync(selectedVariables);
        foreach (var variable in selectedVariables)
            UnregisterVariableDtoPropertyChanged(variable);

        _sourceCache.Remove(selectedVariables);
        await RevalidateAndPersistDeletedDuplicatesAsync(_variableDuplicates.RemoveRange(selectedVariables));
        HasChanges = _sourceCache.Items.Any(item => item.HasChanged);
        _notificationService.Success($"{selectedVariables.Count} variable(s) deleted successfully.");
    }

    private async Task RevalidateAndPersistDeletedDuplicatesAsync(List<VariableDto> changedDuplicateRows)
    {
        if (changedDuplicateRows.Count == 0)
            return;

        foreach (var affected in changedDuplicateRows)
            await ValidateVariableAsync(affected, nameof(VariableDto.VariableName));

        await PersistUnaffectedValidationSiblingsAsync(changedDuplicateRows, _variableService.SaveVariablesAsync);
    }
    
    [RelayCommand]
    private async Task ImportSettingVariablesAsync()
    {
        if (_currentProjectService.CurrentProject == null) return;

        var result = await _dialogHostService.ShowDialogAsync("ImportSettingVariablesDialog", null);
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<List<int>>("TemplateVariableIds", out var templateVariableIds))
        {
            return;
        }

        var importedCount = await _variableService.ImportSettingVariablesAsync(templateVariableIds);
        if (importedCount == 0)
        {
            _messageService.Info("No selected variables are available for import.");
            return;
        }

        await LoadVariablesAsync();
        _notificationService.Success($"{importedCount} variable(s) imported from settings successfully.");
    }

    [RelayCommand]
    private Task BatchUpdateLengthAndSignificantDigitsAsync(string? datasetName)
        => BatchUpdateVariableDimensionsAsync(datasetName, updateAllDatasets: false);

    [RelayCommand]
    private Task BatchUpdateAllLengthAndSignificantDigitsAsync(string? scope)
    {
        if (!string.Equals(scope, "*", StringComparison.Ordinal))
        {
            _notificationService.Warning("The global update command requires the all-datasets scope.");
            return Task.CompletedTask;
        }

        return BatchUpdateVariableDimensionsAsync(null, updateAllDatasets: true);
    }

    [RelayCommand]
    private Task BatchUpdateAllHasNoDataAsync() => BatchUpdateHasNoDataAsync();

    private async Task BatchUpdateHasNoDataAsync()
    {
        var differences = new List<BatchUpdateVariableHasNoData>();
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
            .GroupBy(
                file => Path.GetFileNameWithoutExtension(file.FileName),
                StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(file => file.UploadedAt).First())
            .ToList();

        if (projectFiles.Count == 0)
        {
            _notificationService.Error("No SDTM XPT files were found in the current project.");
            return;
        }

        var variablesByDataset = _sourceCache.Items
            .Where(variable => !string.IsNullOrWhiteSpace(variable.DatasetName))
            .GroupBy(variable => variable.DatasetName!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.OrdinalIgnoreCase);

        var storedFilesMissing = new List<string>();
        var readFailures = new List<string>();
        foreach (var projectFile in projectFiles)
        {
            var datasetName = Path.GetFileNameWithoutExtension(projectFile.FileName);
            if (!variablesByDataset.TryGetValue(datasetName, out var currentVariables))
                continue;

            if (!_liteDatabase.FileStorage.Exists(projectFile.StorageId.ToString()))
            {
                storedFilesMissing.Add(projectFile.FileName);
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
                readFailures.Add(projectFile.FileName);
                continue;
            }

            if (xptResult == null)
            {
                readFailures.Add(projectFile.FileName);
                continue;
            }

            foreach (var variable in currentVariables)
            {
                if (string.IsNullOrWhiteSpace(variable.VariableName) ||
                    !xptResult.Variables.TryGetValue(variable.VariableName, out var xptVariable))
                {
                    continue;
                }

                var currentHasNoData = NormalizeHasNoData(variable.HasNoData);
                var xptHasNoData = NormalizeHasNoData(xptVariable.HasValue ? "No" : "Yes");
                if (string.Equals(currentHasNoData, xptHasNoData, StringComparison.Ordinal))
                    continue;

                differences.Add(new BatchUpdateVariableHasNoData(
                    variable.DatasetName ?? datasetName,
                    variable.VariableName,
                    currentHasNoData,
                    xptHasNoData));
            }
        }

        if (storedFilesMissing.Count > 0 || readFailures.Count > 0)
        {
            var failedFileNames = storedFilesMissing.Concat(readFailures);
            _notificationService.Warning(
                $"Skipped {failedFileNames.Count()} SDTM XPT file(s) that could not be read: {string.Join(", ", failedFileNames)}");
        }

        if (differences.Count == 0)
        {
            _notificationService.Info("No Has No Data differences were found for any dataset.");
            return;
        }

        var result = await _dialogHostService.ShowDialogAsync(
            "BatchUpdateVariableHasNoDataDialog",
            new DialogParameters
            {
                { "Differences", differences }
            });
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<List<BatchUpdateVariableKey>>("SelectedVariables", out var selectedVariables))
        {
            return;
        }

        var selectedKeys = selectedVariables
            .Select(key => $"{key.DatasetName}\\0{key.VariableName}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hasNoDataByKey = differences.ToDictionary(
            difference => $"{difference.DatasetName}\\0{difference.VariableName}",
            StringComparer.OrdinalIgnoreCase);

        var updatedCount = 0;
        foreach (var variable in _sourceCache.Items.Where(variable =>
                     !string.IsNullOrWhiteSpace(variable.DatasetName) &&
                     !string.IsNullOrWhiteSpace(variable.VariableName) &&
                     selectedKeys.Contains($"{variable.DatasetName}\\0{variable.VariableName}")))
        {
            if (!hasNoDataByKey.TryGetValue(
                    $"{variable.DatasetName}\\0{variable.VariableName}",
                    out var difference) ||
                string.IsNullOrEmpty(difference.XptHasNoData) ||
                string.Equals(
                    NormalizeHasNoData(variable.HasNoData),
                    difference.XptHasNoData,
                    StringComparison.Ordinal))
            {
                continue;
            }

            variable.HasNoData = difference.XptHasNoData;
            variable.HasChanged = true;
            _sourceCache.AddOrUpdate(variable);
            updatedCount++;
        }

        if (updatedCount > 0)
        {
            HasChanges = true;
            _notificationService.Success(
                $"Updated Has No Data for {updatedCount} variable(s). Save the variables to persist the changes.");
        }
    }

    private static string NormalizeHasNoData(string? value)
        => string.Equals(value?.Trim(), "Yes", StringComparison.OrdinalIgnoreCase) ? "Yes" : "No";

    private async Task BatchUpdateVariableDimensionsAsync(
        string? requestedDatasetName,
        bool updateAllDatasets)
    {
        if (!updateAllDatasets && string.IsNullOrWhiteSpace(requestedDatasetName))
        {
            _notificationService.Warning("The dataset name is empty.");
            return;
        }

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
            .GroupBy(
                file => Path.GetFileNameWithoutExtension(file.FileName),
                StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(file => file.UploadedAt).First())
            .Where(file => updateAllDatasets ||
                           string.Equals(
                               Path.GetFileNameWithoutExtension(file.FileName),
                               Path.GetFileNameWithoutExtension(requestedDatasetName!),
                               StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (projectFiles.Count == 0)
        {
            _notificationService.Error(string.IsNullOrWhiteSpace(requestedDatasetName)
                ? "No SDTM XPT files were found in the current project."
                : $"SDTM XPT file for {requestedDatasetName} was not found in the current project.");
            return;
        }

        var variablesByDataset = _sourceCache.Items
            .Where(variable => !string.IsNullOrWhiteSpace(variable.DatasetName) &&
                               (updateAllDatasets ||
                                string.Equals(
                                    variable.DatasetName,
                                    requestedDatasetName,
                                    StringComparison.OrdinalIgnoreCase)))
            .GroupBy(variable => variable.DatasetName!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.OrdinalIgnoreCase);

        var differences = new List<BatchUpdateVariableDimension>();
        var storedFilesMissing = new List<string>();
        var readFailures = new List<string>();
        foreach (var projectFile in projectFiles)
        {
            var datasetName = Path.GetFileNameWithoutExtension(projectFile.FileName);
            if (!variablesByDataset.TryGetValue(datasetName, out var currentVariables))
                continue;

            if (!_liteDatabase.FileStorage.Exists(projectFile.StorageId.ToString()))
            {
                storedFilesMissing.Add(projectFile.FileName);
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
                readFailures.Add(projectFile.FileName);
                continue;
            }

            if (xptResult == null)
            {
                readFailures.Add(projectFile.FileName);
                continue;
            }

            foreach (var variable in currentVariables)
            {
                if (string.IsNullOrWhiteSpace(variable.VariableName) ||
                    !xptResult.Variables.TryGetValue(variable.VariableName, out var xptVariable) ||
                    IsDateDataType(variable.DataType) ||
                    IsDateDataType(xptVariable.DataType) ||
                    (variable.Length == xptVariable.Length &&
                     variable.SignificantDigits == xptVariable.SignificantDigits))
                {
                    continue;
                }

                differences.Add(new BatchUpdateVariableDimension(
                    variable.DatasetName ?? datasetName,
                    variable.VariableName,
                    variable.Length,
                    xptVariable.Length,
                    variable.SignificantDigits,
                    xptVariable.SignificantDigits));
            }
        }

        if (storedFilesMissing.Count > 0 || readFailures.Count > 0)
        {
            var failedFileNames = storedFilesMissing.Concat(readFailures);
            _notificationService.Warning(
                $"Skipped {failedFileNames.Count()} SDTM XPT file(s) that could not be read: {string.Join(", ", failedFileNames)}");
        }

        if (differences.Count == 0)
        {
            _notificationService.Info(string.IsNullOrWhiteSpace(requestedDatasetName)
                ? "No Length or Significant Digits differences were found for any dataset."
                : $"No Length or Significant Digits differences were found for dataset {requestedDatasetName}.");
            return;
        }

        var result = await _dialogHostService.ShowDialogAsync(
            "BatchUpdateVariableDimensionsDialog",
            new DialogParameters
            {
                { "DatasetName", requestedDatasetName ?? string.Empty },
                { "Differences", differences }
            });
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<List<BatchUpdateVariableKey>>("SelectedVariables", out var selectedVariables))
        {
            return;
        }

        var selectedKeys = selectedVariables
            .Select(key => $"{key.DatasetName}\\0{key.VariableName}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var dimensionsByKey = differences.ToDictionary(
            dimension => $"{dimension.DatasetName}\\0{dimension.VariableName}",
            StringComparer.OrdinalIgnoreCase);

        var updatedCount = 0;
        foreach (var variable in _sourceCache.Items.Where(variable =>
                     !string.IsNullOrWhiteSpace(variable.DatasetName) &&
                     !string.IsNullOrWhiteSpace(variable.VariableName) &&
                     selectedKeys.Contains($"{variable.DatasetName}\\0{variable.VariableName}")))
        {
            if (!dimensionsByKey.TryGetValue(
                    $"{variable.DatasetName}\\0{variable.VariableName}",
                    out var dimension))
            {
                continue;
            }

            variable.Length = dimension.XptLength;
            variable.SignificantDigits = dimension.XptSignificantDigits;
            variable.HasChanged = true;
            _sourceCache.AddOrUpdate(variable);
            updatedCount++;
        }

        if (updatedCount > 0)
        {
            HasChanges = true;
            _notificationService.Success(
                $"Updated Length and Significant Digits for {updatedCount} variable(s). Save the variables to persist the changes.");
        }
    }

    [RelayCommand]
    private async Task AddCodeListAsync(VariableDto variable)
    {
        if (_currentProjectService.CurrentProject == null)
            return;

        var result = await _dialogHostService.ShowDialogAsync("CodeListDialog", new DialogParameters
        {
            { "Variable", variable }
        });
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<CodeList>("CodeList", out var codeList))
            return;

        var entity = await _codeListService.InsertCodeListAsync(codeList);
        if (!result.Parameters.TryGetValue<VariableDto>("Variable", out var selectedVariable) || selectedVariable == null)
            return;
        await LinkCodeListAsync(selectedVariable, entity);
        _messageService.Success("Code list created and linked to the variable successfully.");
    }

    [RelayCommand]
    private async Task EditCodeListAsync(VariableDto variable)
    {
        if (variable.CodeList == null)
            return;

        var codeListDto = await _codeListService.GetCodeListDtoAsync(variable.CodeList.Id);
        if (codeListDto == null)
            return;

        var result = await _dialogHostService.ShowDialogAsync("CodeListDialog", new DialogParameters
        {
            { "Model", codeListDto }
        });
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<CodeList>("CodeList", out var codeList))
            return;

        codeListDto = codeList.ToDto();
        await _codeListService.UpdateCodeListWithTermsAsync(codeListDto);
        var updatedCodeList = codeListDto.ToEntity();
        foreach (var item in _sourceCache.Items.Where(o => o.CodeListId == codeListDto.Id).ToList())
        {
            item.CodeList = updatedCodeList;
            item.CodeListId = codeListDto.Id;
            item.CodeListUniqueId = codeListDto.UniqueId;
            await _variableService.UpdateVariableAsync(item);
            _sourceCache.AddOrUpdate(item);
        }
        _messageService.Success("Code list updated successfully.");
    }

    [RelayCommand]
    private async Task EditTermsAsync(VariableDto variable)
    {
        if (variable.CodeList == null)
            return;

        var codeListDto = variable.CodeList.ToDto();
        var result = await _dialogHostService.ShowDialogAsync("EditTermsDialog", new DialogParameters
        {
            { "Model", codeListDto }
        });
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<CodeListDto>("Model", out var updatedCodeList))
            return;

        await _codeListService.UpdateCodeListWithTermsAsync(updatedCodeList);
        var updatedCodeListEntity = updatedCodeList.ToEntity();
        foreach (var item in _sourceCache.Items.Where(o => o.CodeListId == updatedCodeList.Id).ToList())
        {
            item.CodeList = updatedCodeListEntity;
            _sourceCache.AddOrUpdate(item);
        }
        _messageService.Success("Terms updated successfully.");
    }

    [RelayCommand]
    private async Task DeleteCodeListAsync(VariableDto variable)
    {
        if (variable.CodeList == null || !await _referenceDeletionService.ConfirmAndDeleteCodeListAsync(variable.CodeList))
            return;

        var affectedVariables = _sourceCache.Items
            .Where(item => item.CodeListId == variable.CodeList.Id)
            .ToList();
        foreach (var affectedVariable in affectedVariables)
        {
            affectedVariable.CodeList = null;
            affectedVariable.CodeListId = 0;
            affectedVariable.CodeListUniqueId = string.Empty;
        }
        _sourceCache.Edit(cache => cache.AddOrUpdate(affectedVariables));
        _messageService.Success("Code list deleted successfully.");
    }

    [RelayCommand]
    private async Task AddDictionaryAsync(VariableDto variable)
    {
        if (_currentProjectService.CurrentProject == null)
            return;

        var result = await _dialogService.ShowAddDictionaryModelAsync();
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<DictionaryDto>("Model", out var dictionary))
            return;

        var entity = await _dictionaryService.InsertDictionaryAsync(dictionary);
        await LinkDictionaryAsync(variable, entity);
        _messageService.Success("Dictionary created and linked to the variable successfully.");
    }

    [RelayCommand]
    private async Task EditDictionaryAsync(VariableDto variable)
    {
        if (variable.Dictionary == null)
            return;

        var result = await _dialogService.ShowEditDictionaryModelAsync(variable.Dictionary.ToDto());
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<DictionaryDto>("Model", out var dictionary))
            return;

        var entity = await _dictionaryService.UpdateDictionaryAsync(dictionary);
        foreach (var item in _sourceCache.Items.Where(o => o.DictionaryId == dictionary.Id).ToList())
        {
            item.Dictionary = entity;
            item.DictionaryId = entity.Id;
            item.DictionaryUniqueId = entity.UniqueId;
            item.CodeListUniqueId = entity.UniqueId;
            await _variableService.UpdateVariableAsync(item);
            _sourceCache.AddOrUpdate(item);
        }
        _messageService.Success("Dictionary updated successfully.");
    }

    [RelayCommand]
    private async Task DeleteDictionaryAsync(VariableDto variable)
    {
        if (variable.Dictionary == null || !await _referenceDeletionService.ConfirmAndDeleteDictionaryAsync(variable.Dictionary))
            return;

        var affectedVariables = _sourceCache.Items
            .Where(item => item.DictionaryId == variable.Dictionary.Id)
            .ToList();
        foreach (var affectedVariable in affectedVariables)
        {
            affectedVariable.Dictionary = null;
            affectedVariable.DictionaryId = 0;
            affectedVariable.DictionaryUniqueId = string.Empty;
            affectedVariable.CodeListUniqueId = string.Empty;
        }
        _sourceCache.Edit(cache => cache.AddOrUpdate(affectedVariables));
        _messageService.Success("Dictionary deleted successfully.");
    }

    private async Task LinkCodeListAsync(VariableDto variable, CodeListDto codeList)
    {
        variable.CodeList = codeList.ToEntity();
        variable.CodeListId = codeList.Id;
        variable.CodeListUniqueId = codeList.UniqueId;
        variable.Dictionary = null;
        variable.DictionaryId = 0;
        variable.DictionaryUniqueId = string.Empty;
        await _variableService.UpdateVariableAsync(variable);
        _sourceCache.AddOrUpdate(variable);
    }

    private async Task LinkDictionaryAsync(VariableDto variable, Dictionary dictionary)
    {
        variable.Dictionary = dictionary;
        variable.DictionaryId = dictionary.Id;
        variable.DictionaryUniqueId = dictionary.UniqueId;
        variable.CodeList = null;
        variable.CodeListId = 0;
        variable.CodeListUniqueId = dictionary.UniqueId;
        await _variableService.UpdateVariableAsync(variable);
        _sourceCache.AddOrUpdate(variable);
    }

    [RelayCommand]
    private async Task CreateCodeList(VariableDto? variable)
    {
        if (variable == null || _currentProjectService.CurrentProject == null)
            return;

        var dialogParameters = new DialogParameters
        {
            { "Variable", variable }
        };
        var result = await _dialogHostService.ShowDialogAsync("CodeListDialog", dialogParameters);
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<CodeList?>("CodeList", out var codeList) ||
            codeList == null)
        {
            return;
        }

        var entity = await _codeListService.InsertCodeListAsync(codeList);
        if (!result.Parameters.TryGetValue<VariableDto>("Variable", out var selectedVariable) || selectedVariable == null)
            return;

        selectedVariable.CodeListId = entity.Id;
        selectedVariable.CodeListUniqueId = entity.UniqueId;
        selectedVariable.CodeList = entity.ToEntity();
        selectedVariable.Dictionary = null;
        selectedVariable.DictionaryId = 0;
        selectedVariable.DictionaryUniqueId = string.Empty;
        await _variableService.UpdateVariableAsync(selectedVariable);
        _sourceCache.Edit(o => o.AddOrUpdate(selectedVariable));
        _messageService.Success("Code list created and linked to the variable successfully.");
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

        await _variableService.SaveVariablesAsync(snapshots.Select(static s => s.Dto).ToList());
        if (_currentProjectService.CurrentProject?.Id == projectId && _currentProjectService.CdiscDataType == dataType)
            HasChanges = CommitSavedSnapshots(snapshots, _sourceCache.Items, _sourceCache);

        _messageService.Success("Variables saved successfully.");
    });
    
    [RelayCommand]
    private async Task DiscardAsync()
    {
        if (!HasChanges || _currentProjectService.CurrentProject == null) return;
        await LoadVariablesAsync();
    }
    
    [RelayCommand]
    private async Task AddCommentAsync(VariableDto variable)
    {
        var result = await _dialogService.ShowAddCommentModelAsync($"COM.{variable.VariableName}");
        if (result.Result == DialogButtonResult.Yes &&
            result.Parameters.TryGetValue<CommentDto>("Model", out var comment))
        {
            var commentDto = await _commentService.InsertCommentAsync(comment);
            var entity = commentDto.ToEntity();
            variable.Comment = entity;
            variable.CommentId = entity.Id;
            variable.CommentUniqueId = entity.UniqueId;
            await ValidateVariableAsync(variable);
            _sourceCache.Edit(o=>o.AddOrUpdate(variable));
            await _variableService.UpdateVariableAsync(variable);
            _messageService.Success("Comment added successfully.");
        }
    }
    
    [RelayCommand]
    private async Task EditCommentAsync(VariableDto variable)
    {
        if(variable.Comment==null) return;
        var commentDto = variable.Comment.ToDto();
        var result = await _dialogService.ShowEditCommentModelAsync(commentDto);
        if (result.Result == DialogButtonResult.Yes &&
            result.Parameters.TryGetValue<CommentDto>("Model", out var model))
        {
            var entity = await _commentService.UpdateCommentAsync(model);
            variable.Comment = entity;
            variable.CommentId = entity.Id;
            variable.CommentUniqueId = entity.UniqueId;
            _sourceCache.Edit(o=>o.AddOrUpdate(variable));
            await _variableService.UpdateVariableAsync(variable);
            _messageService.Success("Comment updated successfully.");
        }
    }

    [RelayCommand]
    private async Task AssignCommentVariablesAsync(VariableDto variable)
    {
        if (variable.CommentId == 0 || string.IsNullOrWhiteSpace(variable.CommentUniqueId))
        {
            _messageService.Error("Please save the comment before assigning variables.");
            return;
        }

        var result = await _dialogHostService.ShowDialogAsync("AssignCommentVariablesDialog", new DialogParameters());
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<List<int>>("VariableIds", out var variableIds))
            return;

        var assignedCount = await _variableService.AssignCommentToVariablesAsync(
            variable.CommentId,
            variable.CommentUniqueId,
            variableIds);
        _notificationService.Success($"Assigned comment to {assignedCount} variable(s).");
    }

    [RelayCommand]
    private async Task AssignCommentValueLevelsAsync(VariableDto variable)
    {
        if (variable.CommentId == 0 || string.IsNullOrWhiteSpace(variable.CommentUniqueId))
        {
            _messageService.Error("Please save the comment before assigning value levels.");
            return;
        }

        var result = await _dialogHostService.ShowDialogAsync("AssignCommentValueLevelsDialog", new DialogParameters());
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<List<int>>("ValueLevelIds", out var valueLevelIds))
            return;

        var assignedCount = await _valueLevelService.AssignCommentToValueLevelsAsync(
            variable.CommentId,
            variable.CommentUniqueId,
            valueLevelIds);
        _notificationService.Success($"Assigned comment to {assignedCount} value level(s).");
    }

    [RelayCommand]
    private async Task AssignMethodVariablesAsync(VariableDto variable)
    {
        if (variable.MethodId == 0 || string.IsNullOrWhiteSpace(variable.MethodUniqueId))
        {
            _messageService.Error("Please save the method before assigning variables.");
            return;
        }

        var result = await _dialogHostService.ShowDialogAsync("AssignVariablesDialog", new DialogParameters { { "Title", UiText.Get(UiTextKey.AssignVariablesTitle) } });
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<List<int>>("VariableIds", out var variableIds))
            return;

        var assignedCount = await _variableService.AssignMethodToVariablesAsync(
            variable.MethodId,
            variable.MethodUniqueId,
            variableIds);
        _notificationService.Success($"Assigned method to {assignedCount} variable(s).");
    }

    [RelayCommand]
    private async Task AssignMethodValueLevelsAsync(VariableDto variable)
    {
        if (variable.MethodId == 0 || string.IsNullOrWhiteSpace(variable.MethodUniqueId))
        {
            _messageService.Error("Please save the method before assigning value levels.");
            return;
        }

        var result = await _dialogHostService.ShowDialogAsync("AssignValueLevelsDialog", new DialogParameters());
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<List<int>>("ValueLevelIds", out var valueLevelIds))
            return;

        var assignedCount = await _valueLevelService.AssignMethodToValueLevelsAsync(
            variable.MethodId,
            variable.MethodUniqueId,
            valueLevelIds);
        _notificationService.Success($"Assigned method to {assignedCount} value level(s).");
    }

    [RelayCommand]
    private async Task DeleteCommentAsync(VariableDto variable)
    {
        if (variable.Comment == null || !await _referenceDeletionService.ConfirmAndDeleteCommentAsync(variable.Comment))
            return;

        var affectedVariables = _sourceCache.Items
            .Where(item => item.CommentId == variable.Comment.Id)
            .ToList();
        foreach (var affectedVariable in affectedVariables)
        {
            affectedVariable.Comment = null;
            affectedVariable.CommentId = 0;
            affectedVariable.CommentUniqueId = string.Empty;
        }
        _sourceCache.Edit(cache => cache.AddOrUpdate(affectedVariables));
        _messageService.Success("Comment deleted successfully.");
    }

    [RelayCommand]
    private async Task AddMethodAsync(VariableDto variable)
    {
        if (_currentProjectService.CurrentProject == null)
            return;

        var result = await _dialogService.ShowAddMethodModelAsync(new MethodDto
        {
            ProjectId = _currentProjectService.CurrentProject.Id,
            CdiscDataType = _currentProjectService.CdiscDataType,
            UniqueId = $"{variable.DatasetName}.{variable.VariableName}",
            Name = $"Algorithm to derive {variable.DatasetName}.{variable.VariableName}",
            Type = "Computation"
        });
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<MethodDto>("Model", out var method))
        {
            return;
        }

        var methodDto = await _methodService.InsertMethodAsync(method.ToEntity());
        var methodEntity = methodDto.ToEntity();
        variable.Method = methodEntity;
        variable.MethodId = methodDto.Id;
        variable.MethodUniqueId = methodDto.UniqueId;
        _sourceCache.Edit(o => o.AddOrUpdate(variable));
        await _variableService.UpdateVariableAsync(variable);

        _messageService.Success("Method added and linked to the variable successfully.");
    }

    [RelayCommand]
    private async Task EditMethodAsync(VariableDto variable)
    {
        if (variable.Method == null)
            return;

        var result = await _dialogService.ShowEditMethodModelAsync(variable.Method.ToDto());
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<MethodDto>("Model", out var method))
        {
            return;
        }

        await _methodService.UpdateMethodAsync(method);
        variable.Method = method.ToEntity();
        variable.MethodId = method.Id;
        variable.MethodUniqueId = method.UniqueId;
        _sourceCache.Edit(o => o.AddOrUpdate(variable));
        await _variableService.UpdateVariableAsync(variable);
        _messageService.Success("Method updated successfully.");
    }

    [RelayCommand]
    private async Task DeleteMethodAsync(VariableDto variable)
    {
        if (variable.Method == null || !await _referenceDeletionService.ConfirmAndDeleteMethodAsync(variable.Method))
            return;

        var affectedVariables = _sourceCache.Items
            .Where(item => item.MethodId == variable.Method.Id)
            .ToList();
        foreach (var affectedVariable in affectedVariables)
        {
            affectedVariable.Method = null;
            affectedVariable.MethodId = 0;
            affectedVariable.MethodUniqueId = string.Empty;
        }
        _sourceCache.Edit(cache => cache.AddOrUpdate(affectedVariables));
        _messageService.Success("Method deleted successfully.");
    }

    public override async Task OnNavigatedFromAsync(NavigationContext navigationContext)
    {
        await base.OnNavigatedFromAsync(navigationContext);
        foreach (var variableDto in _sourceCache.Items)
            UnregisterVariableDtoPropertyChanged(variableDto);
    }

    public override async Task OnNavigatedToAsync(NavigationContext navigationContext)
    {
        await base.OnNavigatedToAsync(navigationContext);
        _activeProjectRefresh?.Dispose();
        _activeProjectRefresh = null;
        var cdiscDataType = _currentProjectService.CdiscDataType;
        OriginOptions.Clear();
        var origins = cdiscDataType == CdiscDataType.Sdtm
            ? ConstantOptions.SdtmOrigins
            : ConstantOptions.AdamOrigins;
        OriginOptions.AddRange(origins.Distinct(StringComparer.OrdinalIgnoreCase));

        _activeProjectRefresh = RegisterActiveProjectRefresh(RefreshForCurrentProjectAsync);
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
