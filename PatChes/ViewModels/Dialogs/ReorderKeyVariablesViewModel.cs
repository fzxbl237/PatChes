using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PatChes.Controls.Arc;
using PatChes.Models.Dto;
using PatChes.Services;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;

namespace PatChes.ViewModels.Dialogs;

public partial class ReorderKeyVariablesViewModel : DialogViewModelBase
{
    private string[] _originalOrder = [];

    [ObservableProperty]
    private ObservableCollection<ReorderableListEntry> _entries = [];

    public override Task OnDialogOpenedAsync(IDialogParameters? parameters, CancellationToken cancellationToken)
    {
        parameters ??= new DialogParameters();
        EnsureTitle(parameters, UiText.Get(UiTextKey.ReorderKeyVariablesTitle));
        _originalOrder = parameters.TryGetValue<DatasetDto>("DatasetDto", out var dataset)
            ? (dataset.KeyVariables ?? string.Empty)
                .Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : [];
        Entries = new ObservableCollection<ReorderableListEntry>(
            _originalOrder.Select(name => new ReorderableListEntry(name, name)));
        return Task.CompletedTask;
    }

    [RelayCommand]
    private void Save()
    {
        var order = Entries.Select(entry => entry.Title).ToArray();
        var parameters = new DialogParameters();
        if (!order.SequenceEqual(_originalOrder))
            parameters.Add("KeyVariables", string.Join(", ", order));
        Close(new DialogHostResult(DialogButtonResult.Yes, parameters));
    }

    [RelayCommand]
    private void Cancel() => Close(new DialogHostResult { Result = DialogButtonResult.Cancel });
}
