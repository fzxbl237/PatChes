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
using MapsterMapper;
using Net.Pinnacle21.Define.Parser;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;
using PatChes.ViewModels.Dialogs;
using NavigationContext = AsyncNavigation.NavigationContext;
using DataGridPreparingCellForEditEventArgs = PatChes.Controls.DataGrid.DataGridPreparingCellForEditEventArgs;

namespace PatChes.ViewModels.Defines;

public partial class ValueLevelsViewModel : ConfirmNavigationViewModelBase
{
    private readonly IMessageService _messageService;
    private readonly ILiteDatabase _liteDatabase;
    private readonly IValueLevelService _valueLevelService;
    private readonly IVariableService _variableService;
    private readonly IDatasetService _datasetService;
    private readonly IDocumentService _documentService;
    private readonly ICommentService _commentService;
    private readonly IReferenceDeletionService _referenceDeletionService;
    private readonly ICodeListService _codeListService;
    private readonly IMethodService _methodService;
    private readonly IDialogHostService _dialogHostService;
    private readonly PatChes.Services.IDialogService _dialogService;
    private readonly ICurrentProjectService _currentProjectService;
    private readonly ISdtmXptImportService _sdtmXptImportService;
    private readonly IMapper _mapper;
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
    private readonly ReadOnlyObservableCollection<ValueLevelDto> _valueLevels;
    private IDisposable? _activeProjectRefresh;
    public ReadOnlyObservableCollection<ValueLevelDto> ValueLevels => _valueLevels;

    public ValueLevelsViewModel(
        IMessageService messageService,
        ILiteDatabase liteDatabase,
        IValueLevelService valueLevelService,
        IDatasetService datasetService,
        IVariableService variableService,
        IDocumentService documentService,
        ICommentService commentService,
        IReferenceDeletionService referenceDeletionService,
        ICodeListService codeListService,
        IMethodService methodService,
        IDialogHostService dialogHostService,
        PatChes.Services.IDialogService dialogService,
        ICurrentProjectService currentProjectService,
        ISdtmXptImportService sdtmXptImportService,
        IMapper mapper,
        IValidator<ValueLevelDto> validator,
        ILookupStore lookupStore)
    {
        _messageService = messageService;
        _liteDatabase = liteDatabase;
        _valueLevelService = valueLevelService;
        _datasetService = datasetService;
        _variableService = variableService;
        _documentService = documentService;
        _commentService = commentService;
        _referenceDeletionService = referenceDeletionService;
        _codeListService = codeListService;
        _methodService = methodService;
        _dialogHostService = dialogHostService;
        _dialogService = dialogService;
        _currentProjectService = currentProjectService;
        _sdtmXptImportService = sdtmXptImportService;
        _mapper = mapper;
        _validator = validator;
        _lookupStore = lookupStore;
        DatasetOptionsLoader = new DatasetOptionsAsyncLoader(datasetService);
        VariableNameOptionsLoader = new VariableNameOptionsAsyncLoader(variableService);
        CodeListOptionsLoader = CodeListOptionsAsyncLoader.ForValueLevel(codeListService);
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

        if (e.PropertyName is nameof(ValueLevelDto.HasChanged) or nameof(ValueLevelDto.IsSelected))
            return;

        Observable.StartAsync(async () =>
        {
            switch (e.PropertyName)
            {
                case nameof(ValueLevelDto.WhereClause):
                {
                    valueLevelDto = await UpdateWhereClausesAsync(valueLevelDto);
                    valueLevelDto.IsWhereClauseEffective = valueLevelDto.WhereClauses?
                        .All(whereClauseDto => whereClauseDto.VariableEntity != null) ?? true;
                    await _validator.ValidateDtoAsync(valueLevelDto, nameof(ValueLevelDto.WhereClause));
                    MarkDuplicates();
                    await ValidateWhereClauseDuplicatesAsync();
                    break;
                }
                case nameof(ValueLevelDto.Type):
                    valueLevelDto = await UpdateWhereClausesAsync(valueLevelDto);
                    await _validator.ValidateDtoAsync(valueLevelDto, nameof(ValueLevelDto.Type));
                    await _validator.ValidateDtoAsync(valueLevelDto, nameof(ValueLevelDto.Length));
                    await _validator.ValidateDtoAsync(valueLevelDto, nameof(ValueLevelDto.Digits));
                    break;
                case nameof(ValueLevelDto.Dataset):
                {
                    var datasetEntity = await _datasetService.GetDatasetByName(valueLevelDto.Dataset);
                    valueLevelDto.DatasetEntity = datasetEntity;
                    valueLevelDto.DatasetId = datasetEntity?.Id ?? 0;
                    await _validator.ValidateDtoAsync(valueLevelDto, nameof(ValueLevelDto.Dataset));
                    MarkDuplicates();
                    await ValidateWhereClauseDuplicatesAsync();
                    break;
                }
                case nameof(ValueLevelDto.Variable):
                {
                    var variableEntity = await _variableService.GetVariableByDatasetIdAndVariableNameWithoutError(
                        valueLevelDto.DatasetId, valueLevelDto.Variable);
                    valueLevelDto.VariableEntity = variableEntity;
                    valueLevelDto.VariableId = variableEntity?.Id ?? 0;
                    await _validator.ValidateDtoAsync(valueLevelDto, nameof(ValueLevelDto.Variable));
                    MarkDuplicates();
                    await ValidateWhereClauseDuplicatesAsync();
                    break;
                }
                case nameof(ValueLevelDto.WhereClauses):
                    MarkDuplicates();
                    await ValidateWhereClauseDuplicatesAsync();
                    break;
                case nameof(ValueLevelDto.IsWhereClauseDuplicate):
                    await _validator.ValidateDtoAsync(valueLevelDto, nameof(ValueLevelDto.WhereClause));
                    break;
                case nameof(ValueLevelDto.Label):
                    await _validator.ValidateDtoAsync(valueLevelDto, nameof(ValueLevelDto.Label));
                    break;
                case nameof(ValueLevelDto.Origin):
                    await _validator.ValidateDtoAsync(valueLevelDto, nameof(ValueLevelDto.Pages));
                    await _validator.ValidateDtoAsync(valueLevelDto, nameof(ValueLevelDto.MethodUniqueId));
                    break;
                case nameof(ValueLevelDto.Pages):
                case nameof(ValueLevelDto.Source):
                    await _validator.ValidateDtoAsync(valueLevelDto, nameof(ValueLevelDto.Pages));
                    break;
                case nameof(ValueLevelDto.Format):
                    await _validator.ValidateDtoAsync(valueLevelDto, nameof(ValueLevelDto.Format));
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
                    await _validator.ValidateDtoAsync(valueLevelDto, nameof(ValueLevelDto.MethodUniqueId));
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
                    await _validator.ValidateDtoAsync(valueLevelDto, nameof(ValueLevelDto.CommentUniqueId));
                    break;
                }
                case nameof(ValueLevelDto.Length):
                    await _validator.ValidateDtoAsync(valueLevelDto, nameof(ValueLevelDto.Length));
                    break;
                case nameof(ValueLevelDto.Digits):
                    await _validator.ValidateDtoAsync(valueLevelDto, nameof(ValueLevelDto.Digits));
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

    private void MarkDuplicates()
    {
        foreach (var valueLevel in _sourceCache.Items)
        {
            valueLevel.IsWhereClauseDuplicate = false;
            foreach (var whereClause in valueLevel.WhereClauses ?? [])
                whereClause.IsDuplicate = false;
        }

        _sourceCache.Items.MarkDuplicates(
            valueLevel => (
                valueLevel.Dataset ?? string.Empty,
                valueLevel.Variable ?? string.Empty,
                valueLevel.WhereClause ?? string.Empty),
            (valueLevel, isDuplicate) =>
            {
                valueLevel.IsWhereClauseDuplicate = isDuplicate;
                foreach (var whereClause in valueLevel.WhereClauses ?? [])
                    whereClause.IsDuplicate = isDuplicate;
            },
            key => !string.IsNullOrWhiteSpace(key.Item1)
                   && !string.IsNullOrWhiteSpace(key.Item2)
                   && !string.IsNullOrWhiteSpace(key.Item3));
    }

    private async Task ValidateWhereClauseDuplicatesAsync()
    {
        foreach (var valueLevel in _sourceCache.Items)
            await _validator.ValidateDtoAsync(valueLevel, nameof(ValueLevelDto.WhereClause));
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
            _messageService.Error($"SDTM XPT file for {variable.DatasetName} was not found in the current project.");
            return;
        }

        if (!_liteDatabase.FileStorage.Exists(projectFile.StorageId.ToString()))
        {
            _messageService.Error($"SDTM XPT file {projectFile.FileName} is registered but its stored content is missing.");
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
            MarkDuplicates();
            HasChanges = false;
            ValueLevelImportProgress = 100;
            ValueLevelImportProgressText = "Value level import completed";
            _messageService.Success($"Built and saved {entities.Count} value level(s).");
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
        await _validator.ValidateDtoAsync(valueLevel);
        _sourceCache.AddOrUpdate(valueLevel);
        ScrollTarget = valueLevel;
        //MarkDuplicates();
        HasChanges = true;
    }
    
    [RelayCommand]
    private async Task DeleteAsync(ValueLevelDto valueLevelDto)
    {
        var result = await _dialogHostService.ShowDialogAsync("ConfirmDialog", new DialogParameters
        {
            { "Title", "Delete Value Level" },
            { "Message", $"Are you sure you want to delete value level {valueLevelDto.Dataset}/{valueLevelDto.Variable}?" }
        });
        if (result.Result != DialogButtonResult.OK)
            return;

        await _valueLevelService.DeleteValueLevelAsync(valueLevelDto);
        UnregisterValueLevelDtoPropertyChanged(valueLevelDto);
        _sourceCache.Remove(valueLevelDto);
        MarkDuplicates();
        HasChanges = true;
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
            { "Title", "Delete Selected Value Levels" },
            { "Message", $"Are you sure you want to delete {selectedValueLevels.Count} selected value level(s)?" }
        });
        if (result.Result != DialogButtonResult.OK)
            return;

        foreach (var valueLevel in selectedValueLevels)
        {
            await _valueLevelService.DeleteValueLevelAsync(valueLevel);
            UnregisterValueLevelDtoPropertyChanged(valueLevel);
        }

        _sourceCache.Remove(selectedValueLevels);
        MarkDuplicates();
        HasChanges = true;
        _messageService.Success($"{selectedValueLevels.Count} value level(s) deleted successfully.");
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
            { "Title", "WhereClause Editor" },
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
        MarkDuplicates();
        await ValidateWhereClauseDuplicatesAsync();
        HasChanges = true;
    }

    [RelayCommand]
    private async Task DeleteWhereClauseAsync(ValueLevelDto valueLevel)
    {
        valueLevel.WhereClause = string.Empty;
        valueLevel.WhereClauseExist = false;
        valueLevel.WhereClauses = null;
        MarkDuplicates();
        await ValidateWhereClauseDuplicatesAsync();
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
        valueLevel.CodeList = _mapper.Map<CodeList>(entity);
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

        var codeListDto = (await _codeListService.GetAllCodeListDtosAsync())
            .FirstOrDefault(o => o.Id == valueLevel.CodeList.Id);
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

        codeListDto = _mapper.Map<CodeListDto>(codeList);
        await _codeListService.UpdateCodeListWithTermsAsync(codeListDto);
        var updatedCodeList = _mapper.Map<CodeList>(codeListDto);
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

        var codeListDto = _mapper.Map<CodeListDto>(valueLevel.CodeList);
        var result = await _dialogHostService.ShowDialogAsync("EditTermsDialog", new DialogParameters
        {
            { "Model", codeListDto }
        });
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<CodeListDto>("Model", out var updatedCodeList))
            return;

        await _codeListService.UpdateCodeListWithTermsAsync(updatedCodeList);
        var updatedCodeListEntity = _mapper.Map<CodeList>(updatedCodeList);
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
    private async Task AddCommentAsync(ValueLevelDto valueLevel)
    {
        var defaultId = string.Join(".", new[] { "COM", valueLevel.Dataset, valueLevel.Variable }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
        var result = await _dialogService.ShowAddCommentModelAsync(defaultId);
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<CommentDto>("Model", out var comment))
            return;

        var entity = await _commentService.InsertCommentAsync(comment);
        valueLevel.Comment = _mapper.Map<Comment>(entity);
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

        var result = await _dialogService.ShowEditCommentModelAsync(_mapper.Map<CommentDto>(valueLevel.Comment));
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
        _messageService.Success($"Assigned comment to {assignedCount} variable(s).");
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

        var methodDto = await _methodService.InsertMethodAsync(_mapper.Map<Method>(method));
        valueLevel.Method = _mapper.Map<Method>(methodDto);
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

        var result = await _dialogService.ShowEditMethodModelAsync(_mapper.Map<MethodDto>(valueLevel.Method));
        if (result.Result != DialogButtonResult.Yes ||
            !result.Parameters.TryGetValue<MethodDto>("Model", out var method) ||
            method == null)
            return;

        await _methodService.UpdateMethodAsync(method);
        valueLevel.Method = _mapper.Map<Method>(method);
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
        _messageService.Success($"Assigned method to {assignedCount} variable(s).");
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
    private async Task SaveAsync()
    {
        MarkDuplicates();
        await ValidateWhereClauseDuplicatesAsync();

        var changedValueLevels = ValueLevels.Where(valueLevel => valueLevel.HasChanged).ToList();
        if (changedValueLevels.Count == 0)
            return;

        foreach (var valueLevel in changedValueLevels)
        {
            valueLevel.ProjectId = _currentProjectService.CurrentProject?.Id ?? valueLevel.ProjectId;
            valueLevel.CdiscDataType = _currentProjectService.CdiscDataType;
            valueLevel.WhereClauseExist = !string.IsNullOrWhiteSpace(valueLevel.WhereClause);
        }

        await _valueLevelService.SaveValueLevelsAsync(changedValueLevels);
        HasChanges = false;
        _messageService.Success("Value levels saved successfully.");
        if (_currentProjectService.CurrentProject != null)
            await LoadValueLevelsAsync();
    }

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

        if (!ProjectDataLoadCompleted)
        {
            Dispatcher.UIThread.Post(() => RefreshForCurrentProjectAsync(CancellationToken.None).AwaitWithOpt());
            return;
        }

        foreach (var valueLevelDto in _sourceCache.Items)
        {
            UnregisterValueLevelDtoPropertyChanged(valueLevelDto);
            RegisterValueLevelDtoPropertyChanged(valueLevelDto);
        }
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
        _activeProjectRefresh?.Dispose();
        _activeProjectRefresh = null;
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
        var dtoList = await Task.Run(async () =>
        {
            var valueLevels = await _valueLevelService.GetAllValueLevelDtosAsync();
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var dto in valueLevels)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await _validator.ValidateDtoAsync(dto);
            }

            return valueLevels;
        }, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();

        foreach (var valueLevelDto in _sourceCache.Items)
            UnregisterValueLevelDtoPropertyChanged(valueLevelDto);

        foreach (var dto in dtoList)
            RegisterValueLevelDtoPropertyChanged(dto);

        _sourceCache.Edit(cache =>
        {
            cache.Clear();
            cache.AddOrUpdate(dtoList);
        });

        MarkDuplicates();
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
