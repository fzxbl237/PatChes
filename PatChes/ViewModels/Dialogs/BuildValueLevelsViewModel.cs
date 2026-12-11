using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AtomUI.Desktop.Controls;
using Avalonia.Collections;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PatChes.Models.Dto;
using PatChes.Models.SelectOption;
using PatChes.Services;
using PatChes.Services.Interface;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;

namespace PatChes.ViewModels.Dialogs;

public partial class BuildValueLevelsViewModel(IVariableService variableService) : DialogViewModelBase
{
    
    public AvaloniaList<VariableOption> Variables { get; } = [];
    public AvaloniaList<VariableOption> WhereClauseVariables { get; } = [];

    [ObservableProperty]
    private VariableOption? _selectedVariable;

    [ObservableProperty]
    private VariableOption? _selectedWhereClauseVariable;

    public override async Task OnDialogOpenedAsync(IDialogParameters? parameters, CancellationToken cancellationToken)
    {
        parameters ??= new DialogParameters();
        EnsureTitle(parameters, UiText.Get(UiTextKey.BuildValueLevelsTitle));
        var variables = await variableService.GetAllVariableDtosAsync();
        var options = variables
            .Where(variable => !string.IsNullOrWhiteSpace(variable.DatasetName)
                               && !string.IsNullOrWhiteSpace(variable.VariableName))
            .OrderBy(variable => variable.DatasetName)
            .ThenBy(variable => variable.VariableName)
            .Select(CreateOption)
            .ToList();

        Variables.Clear();
        Variables.AddRange(options);
        WhereClauseVariables.Clear();
        WhereClauseVariables.AddRange(options.Where(option => option.Variable.CodeList != null));
        SelectedVariable = null;
        SelectedWhereClauseVariable = null;
    }

    private static VariableOption CreateOption(VariableDto variable) => new()
    {
        Header = $"{variable.DatasetName}.{variable.VariableName}",
        Content = $"{variable.DatasetName}.{variable.VariableName} {variable.Label}",
        Variable = variable
    };

    [RelayCommand]
    private void Confirm()
    {
        var variable = SelectedVariable?.Variable;
        var whereClauseVariable = SelectedWhereClauseVariable?.Variable;
        if (variable == null || whereClauseVariable == null)
            return;

        Close(new DialogHostResult
        {
            Result = DialogButtonResult.Yes,
            Parameters = new DialogParameters
            {
                { "Variable", variable },
                { "WhereClauseVariable", whereClauseVariable }
            }
        });
    }

    [RelayCommand]
    private void Cancel()
    {
        Close(new DialogHostResult
        {
            Result = DialogButtonResult.Cancel
        });
    }
}
