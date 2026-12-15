using AsyncNavigation;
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
using Avalonia.Collections;
using Avalonia.Threading;
using PatChes.Constants;
using PatChes.Extensions;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Models.Enums;
using PatChes.Services;
using PatChes.Services.Interface;
using PatChes.Validations;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DynamicData;
using DynamicData.Binding;
using FluentValidation;
using LiteDB;
using Pinnacle21.Define.Parser;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;
using PatChes.ViewModels.Dialogs;
using NavigationContext = AsyncNavigation.NavigationContext;
using DataGridPreparingCellForEditEventArgs = PatChes.Controls.DataGrid.DataGridPreparingCellForEditEventArgs;

namespace PatChes.ViewModels.Defines;

public partial class ValueLevelsViewModel : ConfirmNavigationViewModelBase
{
    private readonly IMessageService _messageService;
    private readonly INotificationService _notificationService;
    private readonly ILiteDatabase _liteDatabase;
    private readonly IValueLevelService _valueLevelService;
    private readonly IVariableService _variableService;
    private readonly IDatasetService _datasetService;
    private readonly IDocumentService _documentService;
    private readonly ICommentService _commentService;
    private readonly IReferenceDeletionService _referenceDeletionService;
    private readonly ICodeListService _codeListService;
    private readonly IDictionaryService _dictionaryService;
    private readonly IMethodService _methodService;
    private readonly IDialogHostService _dialogHostService;
    private readonly PatChes.Services.IDialogService _dialogService;
    private readonly ICurrentProjectService _currentProjectService;
    private readonly ISdtmXptImportService _sdtmXptImportService;
    private readonly IValidator<ValueLevelDto> _validator;
    private readonly ILookupStore _lookupStore;
    private CancellationTokenSource? _valueLevelImportCancellationTokenSource;

    [ObservableProperty]
    private bool _hasChanges;

    private bool _suppressChangeTracking;

    [ObservableProperty]
    private string? _searchText;

    [ObservableProperty]
    private ValueLevelDto? _scrollTarget;

    [ObservableProperty]
    private bool _isErrorOnly;

    [ObservableProperty]
    private bool _isValueLevelImporting;

    [ObservableProperty]
    private int _valueLevelImportProgress;

    [ObservableProperty]
    private string? _valueLevelImportProgressText;

    public DatasetOptionsAsyncLoader DatasetOptionsLoader { get; }
    public VariableNameOptionsAsyncLoader VariableNameOptionsLoader { get; }
    public CodeListOptionsAsyncLoader CodeListOptionsLoader { get; }
    public MethodOptionsAsyncLoader MethodOptionsLoader { get; }
    public CommentOptionsAsyncLoader CommentOptionsLoader { get; }
    
    public AvaloniaList<string> DataTypeOptions { get; set; } = [.. ConstantOptions.DataTypes];
    public AvaloniaList<string> YesNoOptions { get; set; } = [.. ConstantOptions.YesNoOptions];
    public AvaloniaList<string> SourceOptions { get; set; } = [.. ConstantOptions.Sources];
    public AvaloniaList<string> OriginOptions { get; set; } = [];

    private int _nextTransientCacheKey = -1;
    private readonly SourceCache<ValueLevelDto, int> _sourceCache = new(o => o.CacheKey);
    private readonly DuplicateKeyTracker<ValueLevelDto, (string Dataset, string Variable, string WhereClause)> _whereClauseDuplicates = new(
        static valueLevel => (
            valueLevel.Dataset?.Trim() ?? string.Empty,
            valueLevel.Variable?.Trim() ?? string.Empty,
            valueLevel.WhereClause?.Trim() ?? string.Empty),
        static valueLevel => valueLevel.IsWhereClauseDuplicate,
        static (valueLevel, isDuplicate) =>
        {
            valueLevel.IsWhereClauseDuplicate = isDuplicate;
            foreach (var whereClause in valueLevel.WhereClauses ?? [])
                whereClause.IsDuplicate = isDuplicate;
        },
        static key => key.Dataset.Length > 0 && key.Variable.Length > 0 && key.WhereClause.Length > 0,
        DuplicateKeyComparers.TripleOrdinalIgnoreCase);
    private readonly ReadOnlyObservableCollection<ValueLevelDto> _valueLevels;
    private IDisposable? _activeProjectRefresh;
    public ReadOnlyObservableCollection<ValueLevelDto> ValueLevels => _valueLevels;

    public ValueLevelsViewModel(
        IMessageService messageService,
        INotificationService notificationService,
        ILiteDatabase liteDatabase,
        IValueLevelService valueLevelService,
        IDatasetService datasetService,
        IVariableService variableService,
        IDocumentService documentService,
        ICommentService commentService,
        IReferenceDeletionService referenceDeletionService,
        ICodeListService codeListService,
        IDictionaryService dictionaryService,
        IMethodService methodService,
        IDialogHostService dialogHostService,
        PatChes.Services.IDialogService dialogService,
        ICurrentProjectService currentProjectService,
        ISdtmXptImportService sdtmXptImportService,
        IValidator<ValueLevelDto> validator,
        ILookupStore lookupStore)
    {
        _messageService = messageService;
        _notificationService = notificationService;
        _liteDatabase = liteDatabase;
        _valueLevelService = valueLevelService;
        _datasetService = datasetService;
        _variableService = variableService;
        _documentService = documentService;
        _commentService = commentService;
        _referenceDeletionService = referenceDeletionService;
        _codeListService = codeListService;
        _dictionaryService = dictionaryService;
        _methodService = methodService;
        _dialogHostService = dialogHostService;
        _dialogService = dialogService;
        _currentProjectService = currentProjectService;
        _sdtmXptImportService = sdtmXptImportService;
        _validator = validator;
        _lookupStore = lookupStore;
        DatasetOptionsLoader = new DatasetOptionsAsyncLoader(datasetService);
        VariableNameOptionsLoader = new VariableNameOptionsAsyncLoader(variableService);
        CodeListOptionsLoader = CodeListOptionsAsyncLoader.ForValueLevel(codeListService, dictionaryService);
        MethodOptionsLoader = new MethodOptionsAsyncLoader(methodService);
        CommentOptionsLoader = CommentOptionsAsyncLoader.ForPlain(commentService);

        var filter = this.WhenValueChanged(t => t.SearchText)
            .Throttle(TimeSpan.FromMilliseconds(250))
            .Select(_ => BuildFilter());

        _sourceCache.Connect()
            .AutoRefresh(o => o.HasErrors)
            .Filter(filter)
            .ObserveOn(new SynchronizationContextScheduler(SynchronizationContext.Current!))
            .SortAndBind(out _valueLevels, SortExpressionComparer<ValueLevelDto>.Ascending(o => o.Dataset ?? string.Empty)
                .ThenByAscending(o => o.Variable ?? string.Empty)
                .ThenByAscending(o=>o.Order))
            .DisposeMany()
            .Subscribe();
    }

    private void ValueLevelDtoOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not ValueLevelDto valueLevelDto || string.IsNullOrWhiteSpace(e.PropertyName))
            return;

        if (e.PropertyName is nameof(ValueLevelDto.Id) or
            nameof(ValueLevelDto.HasChanged) or
            nameof(ValueLevelDto.IsSelected) or
            nameof(ValueLevelDto.IsWhereClauseDuplicate) or
            nameof(ValueLevelDto.IsWhereClauseEffective) or
            nameof(ValueLevelDto.WhereClauseExist) or
            nameof(ValueLevelDto.VariableExist) or
            nameof(ValueLevelDto.HasErrors))
            return;

        var propertyName = e.PropertyName!;
        SchedulePropertyValidation(valueLevelDto, propertyName, async ct =>
        {
            switch (propertyName)
            {
                case nameof(ValueLevelDto.WhereClause):
                {
                    valueLevelDto = await UpdateWhereClausesAsync(valueLevelDto);
                    ct.ThrowIfCancellationRequested();
                    valueLevelDto.IsWhereClauseEffective = valueLevelDto.WhereClauses?
                        .All(whereClauseDto => whereClauseDto.VariableEntity != null) ?? true;
                    var changed = _whereClauseDuplicates.Update(valueLevelDto);
                    MarkValidationDirtySiblings(changed, valueLevelDto);
                    await _validator.ValidateDtoAsync(valueLevelDto, ct, nameof(ValueLevelDto.WhereClause));
                    await RevalidateWhereClauseDuplicatesAsync(changed, valueLevelDto, ct);
                    break;
                }
                case nameof(ValueLevelDto.Type):
                    valueLevelDto = await UpdateWhereClausesAsync(valueLevelDto);
                    ct.ThrowIfCancellationRequested();
                    await _validator.ValidateDtoAsync(valueLevelDto, ct, nameof(ValueLevelDto.Type), nameof(ValueLevelDto.Length), nameof(ValueLevelDto.Digits));
                    break;
                case nameof(ValueLevelDto.Dataset):
                {
                    var datasetEntity = await _datasetService.GetDatasetByName(valueLevelDto.Dataset);
                    ct.ThrowIfCancellationRequested();
                    valueLevelDto.DatasetEntity = datasetEntity;
                    valueLevelDto.DatasetId = datasetEntity?.Id ?? 0;
                    var changed = _whereClauseDuplicates.Update(valueLevelDto);
                    MarkValidationDirtySiblings(changed, valueLevelDto);
                    await _validator.ValidateDtoAsync(valueLevelDto, ct, nameof(ValueLevelDto.Dataset), nameof(ValueLevelDto.WhereClause));
                    await RevalidateWhereClauseDuplicatesAsync(changed, valueLevelDto, ct);
                    break;
                }
                case nameof(ValueLevelDto.Variable):
                {
                    var variableEntity = await _variableService.GetVariableByDatasetIdAndVariableNameWithoutError(
                        valueLevelDto.DatasetId, valueLevelDto.Variable);
                    ct.ThrowIfCancellationRequested();
                    valueLevelDto.VariableEntity = variableEntity;
                    valueLevelDto.VariableId = variableEntity?.Id ?? 0;
                    var changed = _whereClauseDuplicates.Update(valueLevelDto);
                    MarkValidationDirtySiblings(changed, valueLevelDto);
                    await _validator.ValidateDtoAsync(valueLevelDto, ct, nameof(ValueLevelDto.Variable), nameof(ValueLevelDto.WhereClause));
                    await RevalidateWhereClauseDuplicatesAsync(changed, valueLevelDto, ct);
                    break;
                }
                case nameof(ValueLevelDto.WhereClauses):
                {
                    var changed = _whereClauseDuplicates.Update(valueLevelDto);
                    MarkValidationDirtySiblings(changed, valueLevelDto);
                    await _validator.ValidateDtoAsync(valueLevelDto, ct, nameof(ValueLevelDto.WhereClause));
                    await RevalidateWhereClauseDuplicatesAsync(changed, valueLevelDto, ct);
                    break;
                }
                case nameof(ValueLevelDto.Label):
                    await _validator.ValidateDtoAsync(valueLevelDto, ct, nameof(ValueLevelDto.Label));
                    break;
                case nameof(ValueLevelDto.Origin):
                    await _validator.ValidateDtoAsync(valueLevelDto, ct, nameof(ValueLevelDto.Pages), nameof(ValueLevelDto.MethodUniqueId));
                    break;
                case nameof(ValueLevelDto.Pages):
                case nameof(ValueLevelDto.Source):
                    await _validator.ValidateDtoAsync(valueLevelDto, ct, nameof(ValueLevelDto.Pages));
                    break;
                case nameof(ValueLevelDto.Format):
                    await _validator.ValidateDtoAsync(valueLevelDto, ct, nameof(ValueLevelDto.Format));
                    break;
                case nameof(ValueLevelDto.MethodUniqueId):
                {
                    if (string.IsNullOrWhiteSpace(valueLevelDto.MethodUniqueId) ||
                        !_lookupStore.MethodsByUniqueId.TryGetValue(valueLevelDto.MethodUniqueId, out var method))
                    {
                        valueLevelDto.Method = null;
                        valueLevelDto.MethodId = 0;
                    }
                    else
                    {
                        valueLevelDto.Method = method;
                        valueLevelDto.MethodId = method.Id;
                        valueLevelDto.MethodUniqueId = method.UniqueId;
                    }
                    await _validator.ValidateDtoAsync(valueLevelDto, ct, nameof(ValueLevelDto.MethodUniqueId));
                    break;
                }
                case nameof(ValueLevelDto.CommentUniqueId):
                {
                    if (string.IsNullOrWhiteSpace(valueLevelDto.CommentUniqueId) ||
                        !_lookupStore.CommentsByUniqueId.TryGetValue(valueLevelDto.CommentUniqueId, out var comment))
                    {
                        valueLevelDto.Comment = null;
                        valueLevelDto.CommentId = 0;
                    }
                    else
                    {
                        valueLevelDto.Comment = comment;
                        valueLevelDto.CommentId = comment.Id;
                        valueLevelDto.CommentUniqueId = comment.UniqueId;
                    }
                    await _validator.ValidateDtoAsync(valueLevelDto, ct, nameof(ValueLevelDto.CommentUniqueId));
                    break;
                }
                case nameof(ValueLevelDto.Length):
                    await _validator.ValidateDtoAsync(valueLevelDto, ct, nameof(ValueLevelDto.Length));
                    break;
                case nameof(ValueLevelDto.Digits):
                    await _validator.ValidateDtoAsync(valueLevelDto, ct, nameof(ValueLevelDto.Digits));
                    break;
                default:
                    return;
            }

            _sourceCache.AddOrUpdate(valueLevelDto);
        });

        if (!_suppressChangeTracking)
        {
            valueLevelDto.HasChanged = true;
            HasChanges = true;
        }
    }

    /// <summary>
    /// Codelist 列既可能指向 codelist，也可能指向 dictionary（与 VariablesViewModel.ApplyCodeList 一致，dictionary 优先）。
    /// </summary>
    private void ApplyCodeList(ValueLevelDto valueLevelDto, string? codeListUniqueId)
    {
        if (codeListUniqueId == valueLevelDto.CodeList?.UniqueId || codeListUniqueId == valueLevelDto.Dictionary?.UniqueId)
            return;

        if (!string.IsNullOrWhiteSpace(codeListUniqueId) &&
            _lookupStore.DictionariesByUniqueId.TryGetValue(codeListUniqueId, out var dictionary))
        {
            valueLevelDto.Dictionary = dictionary;
            valueLevelDto.DictionaryId = dictionary.Id;
            valueLevelDto.DictionaryUniqueId = dictionary.UniqueId;
            valueLevelDto.CodeList = null;
            valueLevelDto.CodeListId = 0;
            valueLevelDto.CodeListUniqueId = dictionary.UniqueId;
            return;
        }

        if (!string.IsNullOrWhiteSpace(codeListUniqueId) &&
            _lookupStore.CodeListsByUniqueId.TryGetValue(codeListUniqueId, out var codeList))
        {
            valueLevelDto.CodeList = codeList;
            valueLevelDto.CodeListId = codeList.Id;
            valueLevelDto.CodeListUniqueId = codeList.UniqueId;
            valueLevelDto.Dictionary = null;
            valueLevelDto.DictionaryId = 0;
            valueLevelDto.DictionaryUniqueId = string.Empty;
            return;
        }

        valueLevelDto.CodeList = null;
        valueLevelDto.CodeListId = 0;
        valueLevelDto.Dictionary = null;
        valueLevelDto.DictionaryId = 0;
        valueLevelDto.DictionaryUniqueId = string.Empty;
    }

    private void EnsureCacheKey(ValueLevelDto valueLevelDto)
    {
        if (valueLevelDto.CacheKey != 0)
            return;

        valueLevelDto.CacheKey = valueLevelDto.Id > 0
            ? valueLevelDto.Id
            : _nextTransientCacheKey--;
    }

    private void RegisterValueLevelDtoPropertyChanged(ValueLevelDto valueLevelDto)
    {
       EnsureCacheKey(valueLevelDto);
       valueLevelDto.PropertyChanged += ValueLevelDtoOnPropertyChanged;
    }

    private void UnregisterValueLevelDtoPropertyChanged(ValueLevelDto valueLevelDto)
    {
        valueLevelDto.PropertyChanged -= ValueLevelDtoOnPropertyChanged;
    }

    private async Task RevalidateWhereClauseDuplicatesAsync(
        List<ValueLevelDto> changed,
        ValueLevelDto? exclude = null,
        CancellationToken cancellationToken = default)
    {
        foreach (var valueLevel in changed)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ReferenceEquals(valueLevel, exclude))
                continue;
            await _validator.ValidateDtoAsync(valueLevel, cancellationToken, nameof(ValueLevelDto.WhereClause));
        }
    }

    private async Task RevalidateAndPersistWhereClauseDuplicatesAsync(List<ValueLevelDto> changed)
    {
        if (changed.Count == 0)
            return;

        await RevalidateWhereClauseDuplicatesAsync(changed);
        await PersistUnaffectedValidationSiblingsAsync(changed, _valueLevelService.SaveValueLevelsAsync);
    }
    
    private async Task<ValueLevelDto> UpdateWhereClausesAsync(ValueLevelDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.WhereClause))
            return dto;

        var whereClauseParser = new WhereClauseParser();
        var orConjunction = whereClauseParser.Parse(dto.WhereClause);
        if (orConjunction.Conjunctions.Count != 1)
        {
            _messageService.Warning("Where clauses with multiple OR branches cannot be edited in the current editor.");
            return dto;
        }

        var andConjunction = orConjunction.Conjunctions.FirstOrDefault();
        AvaloniaList<WhereClauseDto> whereClauses = [];
        var datasetEntity = await _datasetService.GetDatasetByName(dto.Dataset);
        dto.DatasetEntity = datasetEntity;
        dto.DatasetId = datasetEntity?.Id ?? 0;

        if (andConjunction != null)
        {
            foreach (var andConjunctionComparison in andConjunction.Comparisons)
            {
                var identifier = andConjunctionComparison.Identifier;
                var variableEntity = datasetEntity == null
                    ? null
                    : await _variableService.GetVariableByDatasetIdAndVariableNameWithoutError(
                        datasetEntity.Id, identifier);

                whereClauses.Add(new WhereClauseDto
                {
                    Values = string.Join(", ", andConjunctionComparison.Values),
                    Comparator = andConjunctionComparison.Comparator.GetLiteral(),
                    Variable = identifier,
                    VariableEntity = variableEntity,
                    VariableId = variableEntity?.Id ?? 0
                });
            }
        }

        dto.WhereClauses = whereClauses;
        return dto;
    }

    [RelayCommand]
    private void CancelValueLevelImport()
    {
        _valueLevelImportCancellationTokenSource?.Cancel();
    }

    [RelayCommand]
    private async Task BuildValueLevelsAsync()
    {
        var result = await _dialogHostService.ShowDialogAsync("BuildValueLevelsDialog", new DialogParameters());
        if (result.Result != DialogButtonResult.Yes
            || !result.Parameters.TryGetValue<VariableDto>("Variable", out var variable)
            || !result.Parameters.TryGetValue<VariableDto>("WhereClauseVariable", out var whereClauseVariable)
            || variable == null
            || whereClauseVariable == null)
        {
            return;
        }

        if (variable.DatasetId == 0 || whereClauseVariable.DatasetId == 0
            || variable.DatasetId != whereClauseVariable.DatasetId)
        {
            _messageService.Error("Variable and where clause variable must belong to the same Dataset.");
            return;
        }

        var projectId = _currentProjectService.CurrentProject?.Id ?? 0;
        if (projectId == 0)
            return;

        var projectFile = _liteDatabase.GetCollection<ProjectFile>("project_files")
            .Query()
            .Where(file => file.ProjectId == projectId && file.FileType == ProjectFileType.Sdtm)
            .ToList()
            .FirstOrDefault(file => string.Equals(
                Path.GetFileNameWithoutExtension(file.FileName),
                Path.GetFileNameWithoutExtension(variable.DatasetName),
                StringComparison.OrdinalIgnoreCase));
        if (projectFile == null)
        {
            _notificationService.Error($"SDTM XPT file for {variable.DatasetName} was not found in the current project.");
            return;
        }

        if (!_liteDatabase.FileStorage.Exists(projectFile.StorageId.ToString()))
        {
            _notificationService.Error($"SDTM XPT file {projectFile.FileName} is registered but its stored content is missing.");
            return;
        }

        _valueLevelImportCancellationTokenSource?.Dispose();
        _valueLevelImportCancellationTokenSource = new CancellationTokenSource();
        var cancellationToken = _valueLevelImportCancellationTokenSource.Token;
        IsValueLevelImporting = true;
        ValueLevelImportProgress = 0;
        ValueLevelImportProgressText = "Preparing XPT import";
        try
        {
            var variableNames = new[] { variable.VariableName, whereClauseVariable.VariableName }
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Select(name => name!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var progress = new Progress<SdtmXptImportProgress>(value =>
            {
                ValueLevelImportProgress = value.Percentage;
                ValueLevelImportProgressText =
                    $"{value.FileName}: {value.RecordsProcessed:N0} records ({value.Percentage}%)";
            });
            var xptData = await _sdtmXptImportService.ImportAsync(
                projectFile,
                new SdtmXptImportOptions(DistinctVariableNames: variableNames),
                progress,
                cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (xptData == null
                || !xptData.Variables.TryGetValue(variable.VariableName ?? string.Empty, out var targetData)
                || !xptData.Variables.TryGetValue(whereClauseVariable.VariableName ?? string.Empty,
                    out var whereClauseData))
            {
                _messageService.Error("The selected variable was not found in the Dataset XPT file.");
                return;
            }

            var whereClauseEntity = await _variableService.GetVariableByDatasetIdAndVariableNameWithoutError(
                whereClauseVariable.DatasetId,
                whereClauseVariable.VariableName);
            var terms = whereClauseData.DistinctValues.ToList();
            if (terms.Count == 0)
            {
                _messageService.Warning("No terms were found for the selected where clause variable.");
                return;
            }

            var dataset = await _datasetService.GetDatasetByName(variable.DatasetName);
            var targetEntity = await _variableService.GetVariableByDatasetIdAndVariableNameWithoutError(
                variable.DatasetId,
                variable.VariableName);
            cancellationToken.ThrowIfCancellationRequested();
            if (dataset == null || targetEntity == null)
            {
                _messageService.Error("The selected Dataset or variable could not be resolved.");
                return;
            }

            var existing = _sourceCache.Items
                .Where(item => string.Equals(item.Dataset, dataset.Name, StringComparison.OrdinalIgnoreCase)
                               && string.Equals(item.Variable, targetEntity.VariableName,
                                   StringComparison.OrdinalIgnoreCase))
                .Select(item => item.WhereClause ?? string.Empty)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var nextOrder = GetNextOrder();
            var dataType = targetData.DataType ?? targetEntity.DataType;
            var isDateTimeDataType = IsDateTimeDataType(dataType);
            var generated = new List<ValueLevelDto>();
            foreach (var term in terms)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var whereClause = $"{whereClauseEntity?.VariableName ?? whereClauseVariable.VariableName} EQ {term}";
                if (!existing.Add(whereClause))
                    continue;

                var valueLevel = new ValueLevelDto
                {
                    ProjectId = projectId,
                    CdiscDataType = _currentProjectService.CdiscDataType,
                    Order = nextOrder++,
                    Dataset = dataset.Name,
                    DatasetId = dataset.Id,
                    DatasetEntity = dataset,
                    Variable = targetEntity.VariableName,
                    VariableId = targetEntity.Id,
                    VariableEntity = targetEntity,
                    WhereClause = whereClause,
                    Label = targetData.Label ?? targetEntity.Label,
                    Type = dataType,
                    Length = isDateTimeDataType ? null : targetData.Length ?? targetEntity.Length,
                    Digits = targetData.SignificantDigits ?? targetEntity.SignificantDigits,
                    Format = isDateTimeDataType ? null : targetData.Format ?? targetEntity.Format,
                    Mandatory = targetEntity.Mandatory ?? "No",
                    CodeListId = targetEntity.CodeListId,
                    CodeList = targetEntity.CodeList,
                    CodeListUniqueId = targetEntity.CodeListUniqueId,
                    DictionaryId = targetEntity.DictionaryId,
                    Dictionary = targetEntity.Dictionary,
                    DictionaryUniqueId = targetEntity.DictionaryUniqueId,
                    Origin = targetEntity.Origin,
                    Source = targetEntity.Source,
                    WhereClauseExist = true,
                    IsSelected = true
                };

                generated.Add(valueLevel);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (generated.Count == 0)
            {
                _messageService.Info("No new value levels were generated.");
                return;
            }

            var entities = new List<ValueLevelDto>(generated.Count);
            foreach (var valueLevel in generated)
            {
                    var entity = await _valueLevelService.InsertValueLevelAsync(valueLevel);
                RegisterValueLevelDtoPropertyChanged(entity);
                entities.Add(entity);
            }

            _sourceCache.AddOrUpdate(entities);
            await RevalidateAndPersistWhereClauseDuplicatesAsync(_whereClauseDuplicates.AddRange(entities));
            HasChanges = _sourceCache.Items.Any(item => item.HasChanged);
            ValueLevelImportProgress = 100;
            ValueLevelImportProgressText = "Value level import completed";
            _notificationService.Success($"Built and saved {entities.Count} value level(s).");
        }
        catch (OperationCanceledException)
        {
            ValueLevelImportProgressText = "Value level import cancelled";
            _messageService.Info("Value level import was cancelled.");
        }
        finally
        {
            IsValueLevelImporting = false;
            _valueLevelImportCancellationTokenSource.Dispose();
            _valueLevelImportCancellationTokenSource = null;
        }
    }

    [RelayCommand]
    private async Task AddValueLevelAsync()
    {
        var currentProject = _currentProjectService.CurrentProject;
        if (currentProject == null)
            return;

        var valueLevel = new ValueLevelDto
        {
            ProjectId = currentProject.Id,
            CdiscDataType = _currentProjectService.CdiscDataType,
            Order = 1
        };

        RegisterValueLevelDtoPropertyChanged(valueLevel);
        _whereClauseDuplicates.Add(valueLevel);
        await _validator.ValidateDtoAsync(valueLevel);
        valueLevel.HasChanged = true;
        _sourceCache.AddOrUpdate(valueLevel);
        ScrollTarget = valueLevel;
        //MarkDuplicates();
        HasChanges = true;
    }
    
    [RelayCommand]
    private async Task BatchUpdateAllLengthAndSignificantDigitsAsync()
    {
        var projectId = _currentProjectService.CurrentProject?.Id ?? 0;
        if (projectId == 0)
        {
            _notificationService.Warning("Please select a project first.");
            return;
        }

        var valueLevels = _sourceCache.Items
            .Where(valueLevel => !string.IsNullOrWhiteSpace(valueLevel.Dataset) &&
                                 !string.IsNullOrWhiteSpace(valueLevel.Variable) &&
                                 !IsDateTimeDataType(valueLevel.Type) &&
                                 !string.Equals(valueLevel.Type, "intervalDatetime", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (valueLevels.Count == 0)
        {
            _notificationService.Info("No value levels are available for a Length and decimal places update.");
            return;
        }

        var projectFiles = _liteDatabase.GetCollection<ProjectFile>("project_files")
            .Query()
            .Where(file => file.ProjectId == projectId && file.FileType == ProjectFileType.Sdtm)
            .ToList()
            .GroupBy(file => Path.GetFileNameWithoutExtension(file.FileName), StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(file => file.UploadedAt).First())
            .ToDictionary(
                file => Path.GetFileNameWithoutExtension(file.FileName),
                file => file,
                StringComparer.OrdinalIgnoreCase);
        if (projectFiles.Count == 0)
        {
            _notificationService.Error("No SDTM XPT files were found in the current project.");
            return;
        }

        var requestsByDataset = new Dictionary<string, List<SdtmXptValueLevelDimensionRequest>>(StringComparer.OrdinalIgnoreCase);
        var valueLevelsByKey = new Dictionary<string, ValueLevelDto>(StringComparer.Ordinal);
        var unparsedWhereClauses = new List<string>();
        foreach (var valueLevel in valueLevels)
        {
            var orGroups = ParseValueLevelWhereClause(valueLevel.WhereClause);
            if (orGroups == null)
            {
                unparsedWhereClauses.Add($"{valueLevel.Dataset}.{valueLevel.Variable}");
                continue;
            }

            var key = valueLevel.CacheKey.ToString();
            valueLevelsByKey[key] = valueLevel;
            if (!requestsByDataset.TryGetValue(valueLevel.Dataset!, out var requests))
            {
                requests = [];
                requestsByDataset[valueLevel.Dataset!] = requests;
            }

            requests.Add(new SdtmXptValueLevelDimensionRequest(key, valueLevel.Variable!, orGroups));
        }

        var differences = new List<BatchUpdateVariableDimension>();
        var missingDatasets = new List<string>();
        var readFailures = new List<string>();
        foreach (var (datasetName, requests) in requestsByDataset)
        {
            if (!projectFiles.TryGetValue(datasetName, out var projectFile))
            {
                missingDatasets.Add(datasetName);
                continue;
            }

            if (!_liteDatabase.FileStorage.Exists(projectFile.StorageId.ToString()))
            {
                readFailures.Add(projectFile.FileName);
                continue;
            }

            IReadOnlyDictionary<string, SdtmXptValueLevelDimension>? dimensions;
            try
            {
                dimensions = await _sdtmXptImportService.ReadValueLevelDimensionsAsync(projectFile, requests);
            }
            catch (Exception)
            {
                readFailures.Add(projectFile.FileName);
                continue;
            }

            if (dimensions == null)
            {
                readFailures.Add(projectFile.FileName);
                continue;
            }

            foreach (var request in requests)
            {
                if (!valueLevelsByKey.TryGetValue(request.Key, out var valueLevel) ||
                    !dimensions.TryGetValue(request.Key, out var dimension) ||
                    IsDateTimeDataType(dimension.DataType) ||
                    string.Equals(dimension.DataType, "intervalDatetime", StringComparison.OrdinalIgnoreCase) ||
                    (valueLevel.Length == dimension.Length && valueLevel.Digits == dimension.SignificantDigits))
                {
                    continue;
                }

                differences.Add(new BatchUpdateVariableDimension(
                    valueLevel.Dataset ?? datasetName,
                    valueLevel.Variable ?? request.VariableName,
                    valueLevel.Length,
                    dimension.Length,
                    valueLevel.Digits,
                    dimension.SignificantDigits,
                    valueLevel.WhereClause,
                    request.Key,
                    dimension.DataType));
            }
        }

        if (unparsedWhereClauses.Count > 0 || missingDatasets.Count > 0 || readFailures.Count > 0)
        {
            var messages = new List<string>();
            if (unparsedWhereClauses.Count > 0)
                messages.Add($"{unparsedWhereClauses.Count} value level(s) had a WHERE clause that could not be parsed");
            if (missingDatasets.Count > 0)
                messages.Add($"no SDTM XPT file for {string.Join(", ", missingDatasets.Distinct(StringComparer.OrdinalIgnoreCase))}");
            if (readFailures.Count > 0)
                messages.Add($"could not read {string.Join(", ", readFailures)}");
            _notificationService.Warning(string.Join("; ", messages) + ".");
        }

        if (differences.Count == 0)
        {
            _notificationService.Info("No Length or decimal places differences were found for value levels.");
            return;
        }

        var result = await _dialogHostService.ShowDialogAsync(
            "BatchUpdateVariableDimensionsDialog",
            new DialogParameters
            {
                { "DatasetName", UiText.Get(UiTextKey.AllValueLevels) },
                { "Message", UiText.Get(UiTextKey.BatchUpdateValueLevelsHint) },
                { "ShowWhereClause", true },
                { "Differences", differences }
            });
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<List<BatchUpdateVariableKey>>("SelectedVariables", out var selectedVariables))
        {
            return;
        }

        var selectedKeys = selectedVariables
            .Select(key => key.ItemKey)
            .Where(key => !string.IsNullOrWhiteSpace(key))
            .ToHashSet(StringComparer.Ordinal);
        var dimensionsByKey = differences.ToDictionary(
            dimension => dimension.ItemKey ?? string.Empty,
            StringComparer.Ordinal);
        var updatedCount = 0;
        foreach (var valueLevel in _sourceCache.Items)
        {
            var key = valueLevel.CacheKey.ToString();
            if (!selectedKeys.Contains(key) || !dimensionsByKey.TryGetValue(key, out var dimension))
                continue;

            UnregisterValueLevelDtoPropertyChanged(valueLevel);
            var dataType = InferValueLevelDataType(valueLevel.Type, dimension);
            if (!string.IsNullOrWhiteSpace(dataType) &&
                !string.Equals(valueLevel.Type, dataType, StringComparison.OrdinalIgnoreCase))
            {
                valueLevel.Type = dataType;
            }

            valueLevel.Length = dimension.XptLength;
            valueLevel.Digits = dimension.XptSignificantDigits;
            RegisterValueLevelDtoPropertyChanged(valueLevel);
            await _validator.ValidateDtoAsync(
                valueLevel,
                nameof(ValueLevelDto.Type),
                nameof(ValueLevelDto.Length),
                nameof(ValueLevelDto.Digits));
            valueLevel.HasChanged = true;
            _sourceCache.AddOrUpdate(valueLevel);
            updatedCount++;
        }

        if (updatedCount > 0)
        {
            HasChanges = true;
            _notificationService.Success(
                $"Updated Length and decimal places for {updatedCount} value level(s). Save the value levels to persist the changes.");
        }
    }

    private static string? InferValueLevelDataType(string? currentType, BatchUpdateVariableDimension dimension)
    {
        if (dimension.DataType is "integer" or "float" or "text")
            return dimension.DataType;

        return currentType;
    }

    private static List<List<SdtmXptWhereClauseComparison>>? ParseValueLevelWhereClause(string? whereClause)
    {
        if (string.IsNullOrWhiteSpace(whereClause))
            return null;

        try
        {
            var parsed = new WhereClauseParser().Parse(whereClause);
            if (parsed.Conjunctions.Count == 0)
                return null;

            return parsed.Conjunctions
                .Select(group => group.Comparisons
                    .Select(comparison => new SdtmXptWhereClauseComparison(
                        comparison.Identifier,
                        comparison.Comparator.GetLiteral(),
                        comparison.Values.ToList()))
                    .ToList())
                .ToList();
        }
        catch (SyntaxException)
        {
            return null;
        }
    }

    [RelayCommand]
    private async Task DeleteAsync(ValueLevelDto valueLevelDto)
    {
        var result = await _dialogHostService.ShowDialogAsync("ConfirmDialog", new DialogParameters
        {
            { "Title", UiText.Get(UiTextKey.DeleteValueLevelTitle) },
            { "Message", string.Format(UiText.Get(UiTextKey.DeleteValueLevelMessage), valueLevelDto.Dataset, valueLevelDto.Variable) }
        });
        if (result.Result != DialogButtonResult.OK)
            return;

        await _valueLevelService.DeleteValueLevelAsync(valueLevelDto);
        UnregisterValueLevelDtoPropertyChanged(valueLevelDto);
        _sourceCache.Remove(valueLevelDto);
        await RevalidateAndPersistWhereClauseDuplicatesAsync(_whereClauseDuplicates.Remove(valueLevelDto));
        HasChanges = _sourceCache.Items.Any(item => item.HasChanged);
        _messageService.Success("Value level deleted successfully.");
    }

    [RelayCommand]
    private async Task DeleteSelectedAsync(IReadOnlyList<object>? selectedItems)
    {
        var selectedValueLevels = selectedItems?.OfType<ValueLevelDto>().ToList() ?? [];
        if (selectedValueLevels.Count == 0)
        {
            _messageService.Info("Please select at least one value level to delete.");
            return;
        }

        var result = await _dialogHostService.ShowDialogAsync("ConfirmDialog", new DialogParameters
        {
            { "Title", UiText.Get(UiTextKey.DeleteSelectedValueLevelsTitle) },
            { "Message", string.Format(UiText.Get(UiTextKey.DeleteSelectedValueLevelsMessage), selectedValueLevels.Count) }
        });
        if (result.Result != DialogButtonResult.OK)
            return;

        await _valueLevelService.DeleteValueLevelsAsync(selectedValueLevels);
        foreach (var valueLevel in selectedValueLevels)
            UnregisterValueLevelDtoPropertyChanged(valueLevel);

        _sourceCache.Remove(selectedValueLevels);
        await RevalidateAndPersistWhereClauseDuplicatesAsync(_whereClauseDuplicates.RemoveRange(selectedValueLevels));
        HasChanges = _sourceCache.Items.Any(item => item.HasChanged);
        _notificationService.Success($"{selectedValueLevels.Count} value level(s) deleted successfully.");
    }

    private int GetNextOrder()
    {
        return _sourceCache.Items.Any() ? _sourceCache.Items.Max(x => x.Order) + 1 : 1;
    }

    private static bool IsDateTimeDataType(string? dataType)
    {
        return dataType is not null && dataType.Equals("datetime", StringComparison.OrdinalIgnoreCase)
               || dataType is not null && dataType.Equals("date", StringComparison.OrdinalIgnoreCase)
               || dataType is not null && dataType.Equals("time", StringComparison.OrdinalIgnoreCase)
               || dataType is not null && dataType.Equals("partialDate", StringComparison.OrdinalIgnoreCase)
               || dataType is not null && dataType.Equals("partialTime", StringComparison.OrdinalIgnoreCase)
               || dataType is not null && dataType.Equals("partialDatetime", StringComparison.OrdinalIgnoreCase)
               || dataType is not null && dataType.Equals("partialDateTime", StringComparison.OrdinalIgnoreCase)
               || dataType is not null && dataType.Equals("incompleteDatetime", StringComparison.OrdinalIgnoreCase)
               || dataType is not null && dataType.Equals("durationDatetime", StringComparison.OrdinalIgnoreCase);
    }

    // [RelayCommand]
    // private void AddWhereClause(ValueLevelDto valueLevel)
    // {
    // }

    [RelayCommand]
    private async Task OpenWhereClauseEditorAsync(ValueLevelDto valueLevel)
    {
        if (string.IsNullOrWhiteSpace(valueLevel.Dataset))
        {
            _messageService.Error("Dataset name is required before editing the WHERE clause.");
            return;
        }

        if (string.IsNullOrWhiteSpace(valueLevel.Variable))
        {
            _messageService.Error("Variable name is required before editing the WHERE clause.");
            return;
        }
        
        ValueLevelDto dto;
        _suppressChangeTracking = true;
        try
        {
            dto = await UpdateWhereClausesAsync(valueLevel);
        }
        finally
        {
            _suppressChangeTracking = false;
        }

        var dialogParameters = new DialogParameters
        {
            { "Title", UiText.Get(UiTextKey.WhereClauseEditorTitle) },
            { "ValueLevel", dto },
            { "ValueLevelId", dto.Id },
            { "WhereClauses", dto.WhereClauses?.ToList() ?? [new WhereClauseDto()] }
        };

        var result = await _dialogHostService.ShowDialogAsync("WhereClauseEditorDialog", dialogParameters);
        if (result.Result != DialogButtonResult.Yes)
            return;

        if (result.Parameters.TryGetValue<List<WhereClauseDto>>("WhereClauses", out var whereClauses))
        {
            valueLevel.WhereClauses = new AvaloniaList<WhereClauseDto>(whereClauses);
        }

        if (result.Parameters.TryGetValue<string>("ExpressionPreview", out var expressionPreview))
        {
            valueLevel.WhereClause = expressionPreview;
        }

        valueLevel.WhereClauseExist = !string.IsNullOrWhiteSpace(valueLevel.WhereClause);
        _sourceCache.AddOrUpdate(valueLevel);
        var editChanged = _whereClauseDuplicates.Update(valueLevel);
        MarkValidationDirtySiblings(editChanged, valueLevel);
        await _validator.ValidateDtoAsync(valueLevel, nameof(ValueLevelDto.WhereClause));
        await RevalidateWhereClauseDuplicatesAsync(editChanged, valueLevel);
        HasChanges = true;
    }

    [RelayCommand]
    private async Task DeleteWhereClauseAsync(ValueLevelDto valueLevel)
    {
        valueLevel.WhereClause = string.Empty;
        valueLevel.WhereClauseExist = false;
        valueLevel.WhereClauses = null;
        var deleteChanged = _whereClauseDuplicates.Update(valueLevel);
        MarkValidationDirtySiblings(deleteChanged, valueLevel);
        await _validator.ValidateDtoAsync(valueLevel, nameof(ValueLevelDto.WhereClause));
        await RevalidateWhereClauseDuplicatesAsync(deleteChanged, valueLevel);
        HasChanges = true;
    }
    
    [RelayCommand]
    private void PreparingCellForEdit(DataGridPreparingCellForEditEventArgs e)
    {
        if (!string.Equals(e.Column.Header?.ToString(), "Variable", StringComparison.Ordinal))
            return;
        if (e.Row.DataContext is not ValueLevelDto valueLevelDto)
            return;

        VariableNameOptionsLoader.DatasetId = valueLevelDto.DatasetId;
    }

    [RelayCommand]
    private async Task AddCodeListAsync(ValueLevelDto valueLevel)
    {
        if (_currentProjectService.CurrentProject == null)
            return;

        var result = await _dialogHostService.ShowDialogAsync("CodeListDialog", new DialogParameters
        {
            { "SelectVariable", false }
        });
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<CodeList>("CodeList", out var codeList) ||
            codeList == null)
            return;

        var entity = await _codeListService.InsertCodeListAsync(codeList);
        valueLevel.CodeList = entity.ToEntity();
        valueLevel.CodeListId = entity.Id;
        valueLevel.CodeListUniqueId = entity.UniqueId;
        await _valueLevelService.UpdateValueLevelAsync(valueLevel);
        _sourceCache.AddOrUpdate(valueLevel);
        _messageService.Success("Code list created and linked to the value level successfully.");
    }

    [RelayCommand]
    private async Task EditCodeListAsync(ValueLevelDto valueLevel)
    {
        if (valueLevel.CodeList == null)
            return;

        var codeListDto = await _codeListService.GetCodeListDtoAsync(valueLevel.CodeList.Id);
        if (codeListDto == null)
            return;

        var result = await _dialogHostService.ShowDialogAsync("CodeListDialog", new DialogParameters
        {
            { "Model", codeListDto }
        });
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<CodeList>("CodeList", out var codeList) ||
            codeList == null)
            return;

        codeListDto = codeList.ToDto();
        await _codeListService.UpdateCodeListWithTermsAsync(codeListDto);
        var updatedCodeList = codeListDto.ToEntity();
        foreach (var item in _sourceCache.Items.Where(o => o.CodeListId == codeListDto.Id).ToList())
        {
            item.CodeList = updatedCodeList;
            item.CodeListId = codeListDto.Id;
            item.CodeListUniqueId = codeListDto.UniqueId;
            await _valueLevelService.UpdateValueLevelAsync(item);
            _sourceCache.AddOrUpdate(item);
        }
        _messageService.Success("Code list updated successfully.");
    }

    [RelayCommand]
    private async Task EditTermsAsync(ValueLevelDto valueLevel)
    {
        if (valueLevel.CodeList == null)
            return;

        var codeListDto = valueLevel.CodeList.ToDto();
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
    private async Task DeleteCodeListAsync(ValueLevelDto valueLevel)
    {
        if (valueLevel.CodeList == null || !await _referenceDeletionService.ConfirmAndDeleteCodeListAsync(valueLevel.CodeList))
            return;

        var affectedValueLevels = _sourceCache.Items
            .Where(item => item.CodeListId == valueLevel.CodeList.Id)
            .ToList();
        foreach (var affectedValueLevel in affectedValueLevels)
        {
            affectedValueLevel.CodeList = null;
            affectedValueLevel.CodeListId = 0;
            affectedValueLevel.CodeListUniqueId = string.Empty;
        }
        _sourceCache.Edit(cache => cache.AddOrUpdate(affectedValueLevels));
        _messageService.Success("Code list deleted successfully.");
    }

    [RelayCommand]
    private async Task AddDictionaryAsync(ValueLevelDto valueLevel)
    {
        if (_currentProjectService.CurrentProject == null)
            return;

        var result = await _dialogService.ShowAddDictionaryModelAsync();
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<DictionaryDto>("Model", out var dictionary))
            return;

        var entity = await _dictionaryService.InsertDictionaryAsync(dictionary);
        await LinkDictionaryAsync(valueLevel, entity);
        _messageService.Success("Dictionary created and linked to the value level successfully.");
    }

    [RelayCommand]
    private async Task EditDictionaryAsync(ValueLevelDto valueLevel)
    {
        if (valueLevel.Dictionary == null)
            return;

        var result = await _dialogService.ShowEditDictionaryModelAsync(valueLevel.Dictionary.ToDto());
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
            await _valueLevelService.UpdateValueLevelAsync(item);
            _sourceCache.AddOrUpdate(item);
        }
        _messageService.Success("Dictionary updated successfully.");
    }

    [RelayCommand]
    private async Task DeleteDictionaryAsync(ValueLevelDto valueLevel)
    {
        if (valueLevel.Dictionary == null || !await _referenceDeletionService.ConfirmAndDeleteDictionaryAsync(valueLevel.Dictionary))
            return;

        var affectedValueLevels = _sourceCache.Items
            .Where(item => item.DictionaryId == valueLevel.Dictionary.Id)
            .ToList();
        foreach (var affectedValueLevel in affectedValueLevels)
        {
            affectedValueLevel.Dictionary = null;
            affectedValueLevel.DictionaryId = 0;
            affectedValueLevel.DictionaryUniqueId = string.Empty;
            affectedValueLevel.CodeListUniqueId = string.Empty;
        }
        _sourceCache.Edit(cache => cache.AddOrUpdate(affectedValueLevels));
        _messageService.Success("Dictionary deleted successfully.");
    }

    private async Task LinkDictionaryAsync(ValueLevelDto valueLevel, Dictionary dictionary)
    {
        valueLevel.Dictionary = dictionary;
        valueLevel.DictionaryId = dictionary.Id;
        valueLevel.DictionaryUniqueId = dictionary.UniqueId;
        valueLevel.CodeList = null;
        valueLevel.CodeListId = 0;
        valueLevel.CodeListUniqueId = dictionary.UniqueId;
        await _valueLevelService.UpdateValueLevelAsync(valueLevel);
        _sourceCache.AddOrUpdate(valueLevel);
    }

    [RelayCommand]
    private async Task AddCommentAsync(ValueLevelDto valueLevel)
    {
        var defaultId = string.Join(".", new[] { "COM", valueLevel.Dataset, valueLevel.Variable }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
        var result = await _dialogService.ShowAddCommentModelAsync(defaultId);
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<CommentDto>("Model", out var comment))
            return;

        var entity = await _commentService.InsertCommentAsync(comment);
        valueLevel.Comment = entity.ToEntity();
        valueLevel.CommentId = entity.Id;
        valueLevel.CommentUniqueId = entity.UniqueId;
        _sourceCache.AddOrUpdate(valueLevel);
        await _valueLevelService.UpdateValueLevelAsync(valueLevel);
        _messageService.Success("Comment added successfully.");
    }

    [RelayCommand]
    private async Task EditCommentAsync(ValueLevelDto valueLevel)
    {
        if (valueLevel.Comment is null)
            return;

        var result = await _dialogService.ShowEditCommentModelAsync(valueLevel.Comment.ToDto());
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<CommentDto>("Model", out var comment))
            return;

        var entity = await _commentService.UpdateCommentAsync(comment);
        valueLevel.Comment = entity;
        valueLevel.CommentId = entity.Id;
        valueLevel.CommentUniqueId = entity.UniqueId;
        _sourceCache.AddOrUpdate(valueLevel);
        await _valueLevelService.UpdateValueLevelAsync(valueLevel);
        _messageService.Success("Comment updated successfully.");
    }

    [RelayCommand]
    private async Task AssignCommentVariablesAsync(ValueLevelDto valueLevel)
    {
        if (valueLevel.Comment == null || valueLevel.CommentId == 0 || string.IsNullOrWhiteSpace(valueLevel.CommentUniqueId))
            return;

        var result = await _dialogHostService.ShowDialogAsync("AssignCommentVariablesDialog", new DialogParameters
        {
            { "CommentId", valueLevel.CommentId },
            { "CommentUniqueId", valueLevel.CommentUniqueId }
        });
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<List<int>>("VariableIds", out var variableIds))
            return;

        var assignedCount = await _variableService.AssignCommentToVariablesAsync(
            valueLevel.CommentId,
            valueLevel.CommentUniqueId,
            variableIds);
        _notificationService.Success($"Assigned comment to {assignedCount} variable(s).");
    }

    [RelayCommand]
    private async Task AssignCommentValueLevelsAsync(ValueLevelDto valueLevel)
    {
        if (valueLevel.Comment == null || valueLevel.CommentId == 0 || string.IsNullOrWhiteSpace(valueLevel.CommentUniqueId))
            return;

        var result = await _dialogHostService.ShowDialogAsync("AssignCommentValueLevelsDialog", new DialogParameters
        {
            { "CommentId", valueLevel.CommentId },
            { "CommentUniqueId", valueLevel.CommentUniqueId }
        });
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<List<int>>("ValueLevelIds", out var valueLevelIds))
            return;

        var assignedCount = await _valueLevelService.AssignCommentToValueLevelsAsync(
            valueLevel.CommentId,
            valueLevel.CommentUniqueId,
            valueLevelIds);
        _notificationService.Success($"Assigned comment to {assignedCount} value level(s).");
    }

    [RelayCommand]
    private async Task DeleteCommentAsync(ValueLevelDto valueLevel)
    {
        if (valueLevel.Comment == null || !await _referenceDeletionService.ConfirmAndDeleteCommentAsync(valueLevel.Comment))
            return;

        var affectedValueLevels = _sourceCache.Items
            .Where(item => item.CommentId == valueLevel.Comment.Id)
            .ToList();
        foreach (var affectedValueLevel in affectedValueLevels)
        {
            affectedValueLevel.Comment = null;
            affectedValueLevel.CommentId = 0;
            affectedValueLevel.CommentUniqueId = string.Empty;
        }
        _sourceCache.Edit(cache => cache.AddOrUpdate(affectedValueLevels));
        _messageService.Success("Comment deleted successfully.");
    }

    [RelayCommand]
    private async Task AddMethodAsync(ValueLevelDto valueLevel)
    {
        if (_currentProjectService.CurrentProject == null)
            return;

        var result = await _dialogService.ShowAddMethodModelAsync(new MethodDto
        {
            ProjectId = _currentProjectService.CurrentProject.Id,
            CdiscDataType = _currentProjectService.CdiscDataType,
            UniqueId = $"{valueLevel.Dataset}.{valueLevel.Variable}",
            Name = $"Algorithm to derive {valueLevel.Dataset}.{valueLevel.Variable}",
            Type = "Computation"
        });
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<MethodDto>("Model", out var method) ||
            method == null)
            return;

        var methodDto = await _methodService.InsertMethodAsync(method.ToEntity());
        valueLevel.Method = methodDto.ToEntity();
        valueLevel.MethodId = methodDto.Id;
        valueLevel.MethodUniqueId = methodDto.UniqueId;
        _sourceCache.AddOrUpdate(valueLevel);
        await _valueLevelService.UpdateValueLevelAsync(valueLevel);
        _messageService.Success("Method added and linked to the value level successfully.");
    }

    [RelayCommand]
    private async Task EditMethodAsync(ValueLevelDto valueLevel)
    {
        if (valueLevel.Method == null)
            return;

        var result = await _dialogService.ShowEditMethodModelAsync(valueLevel.Method.ToDto());
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<MethodDto>("Model", out var method) ||
            method == null)
            return;

        await _methodService.UpdateMethodAsync(method);
        valueLevel.Method = method.ToEntity();
        valueLevel.MethodId = method.Id;
        valueLevel.MethodUniqueId = method.UniqueId;
        _sourceCache.AddOrUpdate(valueLevel);
        await _valueLevelService.UpdateValueLevelAsync(valueLevel);
        _messageService.Success("Method updated successfully.");
    }

    [RelayCommand]
    private async Task AssignMethodVariablesAsync(ValueLevelDto valueLevel)
    {
        if (valueLevel.Method == null || valueLevel.MethodId == 0 || string.IsNullOrWhiteSpace(valueLevel.MethodUniqueId))
            return;

        var result = await _dialogHostService.ShowDialogAsync("AssignVariablesDialog", new DialogParameters());
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<List<int>>("VariableIds", out var variableIds))
            return;

        var assignedCount = await _variableService.AssignMethodToVariablesAsync(
            valueLevel.MethodId,
            valueLevel.MethodUniqueId,
            variableIds);
        _notificationService.Success($"Assigned method to {assignedCount} variable(s).");
    }

    [RelayCommand]
    private async Task AssignMethodValueLevelsAsync(ValueLevelDto valueLevel)
    {
        if (valueLevel.Method == null || valueLevel.MethodId == 0 || string.IsNullOrWhiteSpace(valueLevel.MethodUniqueId))
            return;

        var result = await _dialogHostService.ShowDialogAsync("AssignValueLevelsDialog", new DialogParameters());
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<List<int>>("ValueLevelIds", out var valueLevelIds))
            return;

        var assignedCount = await _valueLevelService.AssignMethodToValueLevelsAsync(
            valueLevel.MethodId,
            valueLevel.MethodUniqueId,
            valueLevelIds);
        _notificationService.Success($"Assigned method to {assignedCount} value level(s).");
    }

    [RelayCommand]
    private async Task DeleteMethodAsync(ValueLevelDto valueLevel)
    {
        if (valueLevel.Method == null || !await _referenceDeletionService.ConfirmAndDeleteMethodAsync(valueLevel.Method))
            return;

        var affectedValueLevels = _sourceCache.Items
            .Where(item => item.MethodId == valueLevel.Method.Id)
            .ToList();
        foreach (var affectedValueLevel in affectedValueLevels)
        {
            affectedValueLevel.Method = null;
            affectedValueLevel.MethodId = 0;
            affectedValueLevel.MethodUniqueId = string.Empty;
        }
        _sourceCache.Edit(cache => cache.AddOrUpdate(affectedValueLevels));
        _messageService.Success("Method deleted successfully.");
    }

    [RelayCommand]
    private Task SaveAsync() => ExecuteSaveAsync(async () =>
    {
        var projectId = _currentProjectService.CurrentProject?.Id;
        var dataType = _currentProjectService.CdiscDataType;
        if (projectId is null)
            return;

        var changedValueLevels = _sourceCache.Items
            .Where(valueLevel => valueLevel.HasChanged || valueLevel.Id == 0 || (valueLevel.HasValidationDirty && valueLevel.Id > 0))
            .ToList();
        if (changedValueLevels.Count == 0)
        {
            HasChanges = false;
            return;
        }

        foreach (var valueLevel in changedValueLevels)
        {
            valueLevel.ProjectId = projectId.Value;
            valueLevel.CdiscDataType = dataType;
            valueLevel.WhereClauseExist = !string.IsNullOrWhiteSpace(valueLevel.WhereClause);
        }

        var snapshots = changedValueLevels
            .Select(static dto => new DirtySnapshot<ValueLevelDto>(dto, dto.DirtyVersion, dto.ValidationDirtyVersion, dto.Id))
            .ToList();

        await _valueLevelService.SaveValueLevelsAsync(changedValueLevels);
        if (_currentProjectService.CurrentProject?.Id == projectId && _currentProjectService.CdiscDataType == dataType)
            HasChanges = CommitSavedSnapshots(snapshots, _sourceCache.Items);

        _messageService.Success("Value levels saved successfully.");
    });

    [RelayCommand]
    private async Task DiscardAsync()
    {
        if (!HasChanges || _currentProjectService.CurrentProject == null)
            return;

        await LoadValueLevelsAsync();
    }

    public override async Task OnNavigatedToAsync(NavigationContext navigationContext)
    {
        await base.OnNavigatedToAsync(navigationContext);
        _activeProjectRefresh?.Dispose();
        _activeProjectRefresh = RegisterActiveProjectRefresh(RefreshForCurrentProjectAsync);
        FillOriginOptions();

    }

    private void FillOriginOptions()
    {
        OriginOptions.Clear();
        var origins = _currentProjectService.CdiscDataType == CdiscDataType.Sdtm
            ? ConstantOptions.SdtmOrigins
            : ConstantOptions.AdamOrigins;
        OriginOptions.AddRange(origins.Distinct(StringComparer.OrdinalIgnoreCase));
    }

    private Task RefreshForCurrentProjectAsync(CancellationToken cancellationToken)
    {
        FillOriginOptions();
        return RefreshProjectDataAsync(LoadDataAsync, cancellationToken);
    }

    public Task LoadDataAsync() => LoadDataAsync(CancellationToken.None);

    public async Task LoadDataAsync(CancellationToken cancellationToken)
    {
        if (_currentProjectService.CurrentProject == null)
            return;
        await LoadValueLevelsAsync(cancellationToken);
    }

    public override Task OnNavigatedFromAsync(NavigationContext navigationContext)
    {
        foreach (var valueLevelDto in _sourceCache.Items)
            UnregisterValueLevelDtoPropertyChanged(valueLevelDto);

        return base.OnNavigatedFromAsync(navigationContext);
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

    public Task LoadValueLevelsAsync() => LoadValueLevelsAsync(CancellationToken.None);

    public async Task LoadValueLevelsAsync(CancellationToken cancellationToken)
    {
        var (dtoList, duplicateSnapshot) = await Task.Run(async () =>
        {
            var valueLevels = await _valueLevelService.GetAllValueLevelDtosAsync();
            cancellationToken.ThrowIfCancellationRequested();
            var snapshot = _whereClauseDuplicates.BuildSnapshot(valueLevels);
            foreach (var dto in valueLevels)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await _validator.ValidateDtoAsync(dto);
            }

            return (valueLevels, snapshot);
        }, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        CancelPendingPropertyValidations();
        _whereClauseDuplicates.Adopt(duplicateSnapshot);

        foreach (var valueLevelDto in _sourceCache.Items)
            UnregisterValueLevelDtoPropertyChanged(valueLevelDto);

        foreach (var dto in dtoList)
            RegisterValueLevelDtoPropertyChanged(dto);

        _sourceCache.Edit(cache =>
        {
            cache.Clear();
            cache.AddOrUpdate(dtoList);
        });

        HasChanges = false;
    }

    partial void OnIsErrorOnlyChanged(bool value) => _sourceCache.Refresh();

    private Func<ValueLevelDto, bool> BuildFilter()
    {
        var searchFilter = SearchFilterExtensions.BuildSearchFilter<ValueLevelDto>(
            SearchText,
            x => x.Dataset,
            x => x.Variable,
            x => x.Label,
            x => x.Type,
            x => x.WhereClause,
            x => x.Pages,
            x => x.MethodUniqueId);
        return valueLevel => (!IsErrorOnly || valueLevel.HasErrors) && searchFilter(valueLevel);
    }

}
