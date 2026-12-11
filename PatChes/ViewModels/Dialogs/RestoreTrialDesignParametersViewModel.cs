using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;
using AtomUI.Controls;
using AtomUI.Controls.Data;
using AtomUI.Controls.Utils;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PatChes.Services;

namespace PatChes.ViewModels.Dialogs;

public partial class RestoreTrialDesignParametersViewModel : DialogViewModelBase
{
    public DefaultFilterValueSelector ParameterFilterValueSelector { get; } = data =>
        (data as IListItemData)?.Content;

    [ObservableProperty]
    private List<IListItemData> _parameters = [];

    [ObservableProperty]
    private ObservableCollection<EntityKey> _targetKeys = [];

    public RestoreTrialDesignParametersViewModel()
    {
        _targetKeys.CollectionChanged += OnTargetKeysCollectionChanged;
    }

    partial void OnTargetKeysChanging(ObservableCollection<EntityKey>? oldValue, ObservableCollection<EntityKey> newValue)
    {
        if (oldValue != null)
            oldValue.CollectionChanged -= OnTargetKeysCollectionChanged;
        if (newValue != null)
            newValue.CollectionChanged += OnTargetKeysCollectionChanged;
    }

    partial void OnTargetKeysChanged(ObservableCollection<EntityKey> value)
    {
        ConfirmCommand.NotifyCanExecuteChanged();
    }

    private void OnTargetKeysCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        ConfirmCommand.NotifyCanExecuteChanged();
    }

    public override Task OnDialogOpenedAsync(IDialogParameters? parameters, CancellationToken cancellationToken)
    {
        parameters ??= new DialogParameters();
        EnsureTitle(parameters, UiText.Get(UiTextKey.TrialAddParametersTitle));

        var items = parameters.TryGetValue<IReadOnlyList<TrialDesignParameter>>("Items", out var provided) && provided != null
            ? provided
            : [];

        Parameters = items
            .Where(item => !string.IsNullOrWhiteSpace(item.Code))
            .OrderBy(item => item.Code, TrialDesignCatalog.IgnoreCase)
            .Select(item => (IListItemData)new ListItemData
            {
                ItemKey = item.Code,
                Content = string.IsNullOrWhiteSpace(item.Name) ||
                          string.Equals(item.Name, item.Code, StringComparison.OrdinalIgnoreCase)
                    ? item.Code
                    : $"{item.Code} - {item.Name}"
            })
            .ToList();

        TargetKeys.Clear();
        ConfirmCommand.NotifyCanExecuteChanged();
        return Task.CompletedTask;
    }

    private bool CanConfirm() => TargetKeys.Count > 0;

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm()
    {
        var codes = TargetKeys
            .Select(key => key.Value)
            .Where(code => !string.IsNullOrWhiteSpace(code))
            .Distinct(TrialDesignCatalog.IgnoreCase)
            .ToList();

        Close(new DialogHostResult
        {
            Result = DialogButtonResult.Yes,
            Parameters = new DialogParameters
            {
                { "ParameterCodes", codes }
            }
        });
    }

    [RelayCommand]
    private void AddBlankRow()
    {
        Close(new DialogHostResult
        {
            Result = DialogButtonResult.Yes,
            Parameters = new DialogParameters
            {
                { "AddBlankRow", true }
            }
        });
    }

    [RelayCommand]
    private void Cancel()
    {
        Close(new DialogHostResult { Result = DialogButtonResult.Cancel });
    }
}
