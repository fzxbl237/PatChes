using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AtomUI.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;
using PatChes.Models;
using PatChes.Services;

namespace PatChes.ViewModels.Dialogs;

public sealed record BatchUpdateVariableKey(
    string DatasetName,
    string VariableName,
    string? ItemKey = null);

public sealed record BatchUpdateVariableDimension(
    string DatasetName,
    string VariableName,
    int? CurrentLength,
    int? XptLength,
    int? CurrentSignificantDigits,
    int? XptSignificantDigits,
    string? WhereClause = null,
    string? ItemKey = null,
    string? DataType = null,
    string? CurrentHasNoData = null,
    string? XptHasNoData = null);

public partial class BatchUpdateVariableDimensionItem : ObservableObject
{
    public BatchUpdateVariableDimensionItem(BatchUpdateVariableDimension dimension)
    {
        DatasetName = dimension.DatasetName;
        VariableName = dimension.VariableName;
        CurrentLength = dimension.CurrentLength;
        XptLength = dimension.XptLength;
        CurrentSignificantDigits = dimension.CurrentSignificantDigits;
        XptSignificantDigits = dimension.XptSignificantDigits;
        WhereClause = dimension.WhereClause;
        ItemKey = dimension.ItemKey;
        CurrentHasNoData = dimension.CurrentHasNoData;
        XptHasNoData = dimension.XptHasNoData;
    }

    public string DatasetName { get; }
    public string VariableName { get; }
    public int? CurrentLength { get; }
    public int? XptLength { get; }
    public int? CurrentSignificantDigits { get; }
    public int? XptSignificantDigits { get; }
    public string? WhereClause { get; }
    public string? ItemKey { get; }
    public string? CurrentHasNoData { get; }
    public string? XptHasNoData { get; }

    [ObservableProperty]
    private bool _isSelected = true;
}

public partial class BatchUpdateVariableDimensionsViewModel : DialogViewModelBase
{
    [ObservableProperty]
    private string _datasetName = string.Empty;

    [ObservableProperty]
    private string _message = "Select variables to update using Length and decimal places from XPT:";

    [ObservableProperty]
    private bool _showWhereClause;

    [ObservableProperty]
    private bool _showHasNoData;

    [ObservableProperty]
    private ObservableCollection<BatchUpdateVariableDimensionItem> _variables = [];

    public override Task OnDialogOpenedAsync(
        IDialogParameters? parameters,
        CancellationToken cancellationToken)
    {
        parameters ??= new DialogParameters();
        EnsureTitle(parameters, "Batch Update Length and Significant Digits");

        if (parameters.TryGetValue<string>("DatasetName", out var datasetName) &&
            !string.IsNullOrWhiteSpace(datasetName))
        {
            DatasetName = datasetName;
        }
        else
        {
            DatasetName = "All Datasets";
        }

        Message = parameters.TryGetValue<string>("Message", out var message) &&
                  !string.IsNullOrWhiteSpace(message)
            ? message
            : $"Dataset: {DatasetName}. Select variables to update using Length and decimal places from XPT:";
        ShowWhereClause = parameters.TryGetValue<bool>("ShowWhereClause", out var showWhereClause) &&
                          showWhereClause;
        ShowHasNoData = parameters.TryGetValue<bool>("ShowHasNoData", out var showHasNoData) &&
                        showHasNoData;

        if (parameters.TryGetValue<List<BatchUpdateVariableDimension>>("Differences", out var differences))
        {
            Variables = new ObservableCollection<BatchUpdateVariableDimensionItem>(
                differences.Select(dimension => new BatchUpdateVariableDimensionItem(dimension)));
        }

        return Task.CompletedTask;
    }

    public void Confirm(IReadOnlyCollection<BatchUpdateVariableDimensionItem> selectedItems)
    {
        var selectedVariables = selectedItems
            .Select(variable => new BatchUpdateVariableKey(
                variable.DatasetName,
                variable.VariableName,
                variable.ItemKey))
            .Distinct()
            .ToList();
        if (selectedVariables.Count == 0)
            return;

        Close(new DialogHostResult
        {
            Result = DialogButtonResult.Yes,
            Parameters = new DialogParameters
            {
                { "SelectedVariables", selectedVariables }
            }
        });
    }

    [RelayCommand]
    private void Cancel()
    {
        Close(new DialogHostResult { Result = DialogButtonResult.Cancel });
    }
}
