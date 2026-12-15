using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using AtomUI.Controls.Utils;
using AtomUI.Desktop.Controls;
using Avalonia.Collections;
using PatChes.Controls.DataGrid;
using PatChes.Extensions;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Models.SelectOption;
using PatChes.Models.Enums;
using PatChes.Models.Settings;
using PatChes.Services;
using PatChes.Services.Interface;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FluentValidation;
using LiteDB;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;
using SqlSugar;

namespace PatChes.ViewModels.Dialogs;

public partial class EditTermsViewModel : DialogViewModelBase
{
    private readonly ICodeListService _codeListService;
    private readonly ITermService _termService;
    private readonly IVariableService _variableService;
    private readonly ICurrentProjectService _currentProjectService;
    private readonly IMessageService _messageService;
    private readonly INotificationService _notificationService;
    private readonly IValidator<TermDto> _validator;
    private readonly ISqlSugarClient _sqlSugar;
    private readonly ILiteDatabase _liteDatabase;
    private readonly ILiteCollection<ProjectFile> _projectFiles;
    private readonly ISdtmXptImportService _sdtmXptImportService;
    private CodeListDto _codeList = new();
    private readonly Dictionary<TermDto, Task> _pendingTermUpdates = new();

    public AvaloniaList<TermDto> Terms { get; } = [];
    public AvaloniaList<VariableOption> Variables { get; } = [];

    [ObservableProperty] private string _title = UiText.Get(UiTextKey.EditTerms);
    [ObservableProperty] private VariableOption? _selectedVariable;
    [ObservableProperty] private TermOptionsAsyncLoader _termOptionsAsyncLoader;

    public EditTermsViewModel(
        ICodeListService codeListService,
        ITermService termService,
        IVariableService variableService,
        ICurrentProjectService currentProjectService,
        IMessageService messageService,
        INotificationService notificationService,
        IValidator<TermDto> validator,
        ISqlSugarClient sqlSugar,
        ILiteDatabase liteDatabase,
        ISdtmXptImportService sdtmXptImportService)
    {
        _codeListService = codeListService;
        _termService = termService;
        _variableService = variableService;
        _currentProjectService = currentProjectService;
        _messageService = messageService;
        _notificationService = notificationService;
        _validator = validator;
        _sqlSugar = sqlSugar;
        _liteDatabase = liteDatabase;
        _projectFiles = liteDatabase.GetCollection<ProjectFile>("project_files");
        _sdtmXptImportService = sdtmXptImportService;
        TermOptionsAsyncLoader = new TermOptionsAsyncLoader(_codeListService);
        Terms.CollectionChanged += OnTermsCollectionChanged;
    }

    public override async Task OnDialogOpenedAsync(IDialogParameters? parameters, CancellationToken cancellationToken)
    {
        if (parameters?.TryGetValue<CodeListDto>("Model", out var model) != true || model == null)
        {
            Close(new DialogHostResult(DialogButtonResult.Cancel));
            return;
        }

        _codeList = model;
        Title = string.Format(UiText.Get(UiTextKey.EditTermsDialogTitle), _codeList.UniqueId);
        EnsureTitle(parameters, Title);

        TermOptionsAsyncLoader = TermOptionsAsyncLoader.ForCodeList(
            _codeListService, _codeList.Code, _codeList.CodeListRef, _codeList.Terminology);

        var terms = await _termService.GetTermDtosByCodeListIdAsync(_codeList.Id) ?? [];
        Terms.AddRange(terms);

        UpdateTermsDuplicate();
        UpdateDecodedValueConsistent();
        await ValidateTermsAsync();
        await LoadVariablesAsync();
    }

    private void OnTermsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems != null)
            foreach (TermDto term in e.OldItems)
                DetachTerm(term);
        if (e.NewItems != null)
            foreach (TermDto term in e.NewItems)
                AttachTerm(term);

        UpdateTermsOrder();
        UpdateTermsDuplicate();
        UpdateDecodedValueConsistent();
        foreach (var term in Terms)
            ValidateTermDtoAsync(term).AwaitWithOpt();
    }

    private async Task LoadVariablesAsync()
    {
        var variables = await _variableService.GetAllVariableDtosAsync();
        Variables.Clear();
        Variables.AddRange(variables
            .Where(variable => !string.IsNullOrWhiteSpace(variable.DatasetName)
                               && !string.IsNullOrWhiteSpace(variable.VariableName))
            .OrderBy(variable => variable.DatasetName)
            .ThenBy(variable => variable.VariableName)
            .Select(variable => new VariableOption
            {
                Header = $"{variable.DatasetName}.{variable.VariableName}",
                Content = $"{variable.DatasetName}.{variable.VariableName} {variable.Label}",
                Variable = variable
            }));
        SelectedVariable = null;
    }

    [RelayCommand]
    private async Task AddTermsFromXptAsync()
    {
        var variable = SelectedVariable?.Variable;
        if (variable == null)
        {
            _messageService.Warning("Please select a variable first.");
            return;
        }

        var datasetName = variable.DatasetName;
        var variableName = variable.VariableName;
        if (string.IsNullOrWhiteSpace(datasetName) || string.IsNullOrWhiteSpace(variableName))
            return;

        var projectId = _currentProjectService.CurrentProject?.Id ?? 0;
        var normalizedDatasetName = Path.GetFileNameWithoutExtension(datasetName.Trim());
        var projectFile = _projectFiles.Query()
            .Where(file => file.ProjectId == projectId && file.FileType == ProjectFileType.Sdtm)
            .ToList()
            .FirstOrDefault(file => string.Equals(
                Path.GetFileNameWithoutExtension(file.FileName.Trim()),
                normalizedDatasetName,
                StringComparison.OrdinalIgnoreCase));
        if (projectFile == null)
        {
            _notificationService.Error($"SDTM XPT file for {normalizedDatasetName} was not found in the current project.");
            return;
        }

        if (!_liteDatabase.FileStorage.Exists(projectFile.StorageId.ToString()))
        {
            _notificationService.Error($"SDTM XPT file {projectFile.FileName} is registered but its stored content is missing.");
            return;
        }

        var decodedValueVariableName = GetDecodedValueVariableName(variableName);
        var valuesWithDecodedValues = await _sdtmXptImportService.ReadDistinctValuesWithDecodedValuesAsync(
            projectFile,
            variableName,
            decodedValueVariableName);
        if (valuesWithDecodedValues.Count == 0)
        {
            _notificationService.Warning($"No non-empty values were found for {datasetName}.{variableName}.");
            return;
        }

        var standardTermsByValue = (await TermOptionsAsyncLoader.LoadTermDefaultsAsync(CancellationToken.None))
            .Where(term => !string.IsNullOrWhiteSpace(term.CodeValue))
            .GroupBy(term => term.CodeValue!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var combinedTerms = Terms.ToList();
        combinedTerms.AddRange(valuesWithDecodedValues.Select(pair =>
        {
            var value = pair.Key;
            standardTermsByValue.TryGetValue(value, out var standardTerm);
            return new TermDto
            {
                Name = value,
                Code = standardTerm?.Code ?? string.Empty,
                DecodedValue = string.IsNullOrWhiteSpace(pair.Value)
                    ? standardTerm?.DecodedValue ?? string.Empty
                    : pair.Value!,
                CodeListId = _codeList.Id,
                CodeListUniqueId = _codeList.UniqueId,
                CodeList = _codeList.ToEntity()
            };
        }));

        var mergedTerms = combinedTerms
            .GroupBy(term => (term.Name ?? string.Empty, term.Code ?? string.Empty))
            .Select(group => group.First())
            .ToList();
        var addedCount = mergedTerms.Count - Terms.Count;
        var removedDuplicateCount = combinedTerms.Count - mergedTerms.Count;

        SetTerms(mergedTerms);
        UpdateTermsOrder();
        UpdateTermsDuplicate();
        UpdateDecodedValueConsistent();
        await ValidateTermsAsync();
        _notificationService.Success(
            $"Loaded {valuesWithDecodedValues.Count} distinct value(s); added {Math.Max(0, addedCount)} term(s) and removed {removedDuplicateCount} duplicate(s).");
    }

    private static string GetDecodedValueVariableName(string variableName)
    {
        // XXTESTCD 的解码值取自同一数据集中的 XXTEST。
        return variableName.EndsWith("TESTCD", StringComparison.OrdinalIgnoreCase)
            ? variableName[..^2]
            : variableName;
    }

    private void AttachTerm(TermDto term) => term.PropertyChanged += TermOnPropertyChanged;
    private void DetachTerm(TermDto term)
    {
        term.PropertyChanged -= TermOnPropertyChanged;
        _pendingTermUpdates.Remove(term);
    }

    private void TermOnPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not TermDto term || string.IsNullOrWhiteSpace(e.PropertyName))
            return;

        if (e.PropertyName == nameof(TermDto.Name))
        {
            var update = UpdateStandardTermAsync(term, term.Name, TermOptionsAsyncLoader);
            _pendingTermUpdates[term] = update;
            update.AwaitWithOpt();
            return;
        }

        if (e.PropertyName is not (
                nameof(TermDto.DecodedValue) or
                nameof(TermDto.Order) or
                nameof(TermDto.CodeListUniqueId) or 
                nameof(TermDto.DecodedValueConsistent)))
        {
            return;
        }

        ValidateEditedTermPropertyAsync(term, e.PropertyName).AwaitWithOpt();
    }

    private Task ValidateEditedTermPropertyAsync(TermDto term, string propertyName)
    {
        switch (propertyName)
        {
            case nameof(TermDto.DecodedValue):
                UpdateDecodedValueConsistent();
                return _validator.ValidateDtoAsync(term, nameof(TermDto.DecodedValue));
            case nameof(TermDto.Order):
                return _validator.ValidateDtoAsync(term, nameof(TermDto.Order));
            case nameof(TermDto.CodeListUniqueId):
                return _validator.ValidateDtoAsync(term, nameof(TermDto.CodeListUniqueId));
            case nameof(TermDto.DecodedValueConsistent):
                return _validator.ValidateDtoAsync(term, nameof(TermDto.DecodedValue));
            default:
                return Task.CompletedTask;
        }
    }

    private async Task UpdateStandardTermAsync(TermDto term, string? name, TermOptionsAsyncLoader loader)
    {
        var previousDecode = term.DecodedValue;
        var standardTerm = string.IsNullOrWhiteSpace(name) ? null :
            (await loader.LoadTermDefaultsAsync(CancellationToken.None)).FirstOrDefault(option => option.CodeValue == name);
        if (term.Name != name || !ReferenceEquals(loader, TermOptionsAsyncLoader) || !Terms.Contains(term))
            return;

        term.Code = standardTerm?.Code ?? string.Empty;
        if (term.DecodedValue == previousDecode)
            term.DecodedValue = standardTerm?.DecodedValue ?? string.Empty;
        var changed = UpdateTermsDuplicate();
        await _validator.ValidateDtoAsync(term, nameof(TermDto.Name));
        foreach (var affected in changed)
        {
            if (!ReferenceEquals(affected, term))
                await _validator.ValidateDtoAsync(affected, nameof(TermDto.Name));
        }
    }

    [RelayCommand]
    private async Task AddTerm()
    {
        var term = CreateTerm();
        Terms.Add(term);
        await ValidateTermDtoAsync(term);
    }

    [RelayCommand]
    private async Task InsertTermAbove(TermDto? term)
    {
        var index = term == null ? -1 : Terms.IndexOf(term);
        if (index < 0)
            return;

        var newTerm = CreateTerm();
        Terms.Insert(index, newTerm);
        await ValidateTermDtoAsync(newTerm);
    }

    [RelayCommand]
    private async Task InsertTermBelow(TermDto? term)
    {
        var index = term == null ? -1 : Terms.IndexOf(term);
        if (index < 0)
            return;

        var newTerm = CreateTerm();
        Terms.Insert(index + 1, newTerm);
        await ValidateTermDtoAsync(newTerm);
    }

    [RelayCommand]
    private void Delete(TermDto? term)
    {
        if (term != null)
            Terms.Remove(term);
    }

    [RelayCommand]
    private void DeleteSelected(IReadOnlyList<object>? selectedItems)
    {
        var selectedTerms = selectedItems?.OfType<TermDto>().ToList() ?? [];
        if (selectedTerms.Count == 0)
        {
            _messageService.Info("Please select at least one term to delete.");
            return;
        }
        Terms.RemoveAll(selectedTerms);
    }

    [RelayCommand]
    private async Task Save()
    {
        await Task.WhenAll(_pendingTermUpdates.Values);
        await ValidateTermsAsync();
        _codeList.Terms = Terms.Select(static dto => dto.ToEntity()).ToList();
        Close(new DialogHostResult(DialogButtonResult.Yes, new DialogParameters
        {
            { "Model", _codeList }
        }));
    }

    [RelayCommand]
    private void Cancel() => Close(new DialogHostResult(DialogButtonResult.Cancel));

    private async Task ValidateTermDtoAsync(TermDto term)
    {
        await _validator.ValidateDtoAsync(term);
    }

    private Task ValidateTermsAsync()
    {
        return Task.WhenAll(Terms.Select(ValidateTermDtoAsync));
    }

    private TermDto CreateTerm() => new()
    {
        CodeListId = _codeList.Id,
        CodeListUniqueId = _codeList.UniqueId,
        CodeList = _codeList.ToEntity()
    };

    private void SetTerms(IEnumerable<TermDto> terms)
    {
        foreach (var term in Terms.ToList())
            DetachTerm(term);
        Terms.Clear();
        Terms.AddRange(terms);
    }

    private void UpdateTermsOrder()
    {
        for (var index = 0; index < Terms.Count; index++)
            Terms[index].Order = index + 1;
    }

    private List<TermDto> UpdateTermsDuplicate()
    {
        return Terms.SyncDuplicates(
            term => term.Name?.Trim() ?? string.Empty,
            term => term.IsNameDuplicate,
            (term, isDuplicate) => term.IsNameDuplicate = isDuplicate,
            name => name.Length > 0,
            StringComparer.OrdinalIgnoreCase);
    }

    private void UpdateDecodedValueConsistent()
    {
        var populatedCount = Terms.Count(term => !string.IsNullOrWhiteSpace(term.DecodedValue));
        var consistent = populatedCount == 0 || populatedCount == Terms.Count;
        foreach (var term in Terms)
            term.DecodedValueConsistent = consistent;
    }
}
