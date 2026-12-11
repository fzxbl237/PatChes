using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PatChes.Models;
using PatChes.Services;

namespace PatChes.ViewModels.Dialogs;

public sealed record BatchUpdateVariableHasNoData(
    string DatasetName,
    string VariableName,
    string CurrentHasNoData,
    string XptHasNoData);

public partial class BatchUpdateVariableHasNoDataItem : ObservableObject
{
    public BatchUpdateVariableHasNoDataItem(BatchUpdateVariableHasNoData difference)
    {
        DatasetName = difference.DatasetName;
        VariableName = difference.VariableName;
        CurrentHasNoData = difference.CurrentHasNoData;
        XptHasNoData = difference.XptHasNoData;
    }

    public string DatasetName { get; }
    public string VariableName { get; }
    public string CurrentHasNoData { get; }
    public string XptHasNoData { get; }

    [ObservableProperty]
    private bool _isSelected = true;
}

public partial class BatchUpdateVariableHasNoDataViewModel : DialogViewModelBase
{
    public string Message => UiText.Get(UiTextKey.BatchUpdateHasNoDataHint);

    [ObservableProperty]
    private ObservableCollection<BatchUpdateVariableHasNoDataItem> _variables = [];

    public override Task OnDialogOpenedAsync(
        IDialogParameters? parameters,
        CancellationToken cancellationToken)
    {
        parameters ??= new DialogParameters();
        EnsureTitle(parameters, UiText.Get(UiTextKey.BatchUpdateHasNoDataTitle));
        if (parameters.TryGetValue<List<BatchUpdateVariableHasNoData>>("Differences", out var differences))
        {
            Variables = new ObservableCollection<BatchUpdateVariableHasNoDataItem>(
                differences.Select(difference => new BatchUpdateVariableHasNoDataItem(difference)));
        }

        return Task.CompletedTask;
    }

    public void Confirm(IReadOnlyCollection<BatchUpdateVariableHasNoDataItem> selectedItems)
    {
        var selectedVariables = selectedItems
            .Select(variable => new BatchUpdateVariableKey(variable.DatasetName, variable.VariableName))
            .Distinct()
            .ToList();
        if (selectedVariables.Count == 0)
            return;

        Close(new DialogHostResult
        {
            Result = DialogButtonResult.Yes,
            Parameters = new DialogParameters { { "SelectedVariables", selectedVariables } }
        });
    }

    [RelayCommand]
    private void Cancel()
    {
        Close(new DialogHostResult { Result = DialogButtonResult.Cancel });
    }
}
