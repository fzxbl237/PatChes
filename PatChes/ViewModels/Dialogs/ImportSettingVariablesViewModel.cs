using System.Threading.Tasks;
using System.Threading;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using AtomUI.Controls;
using AtomUI.Controls.Data;
using PatChes.Services;
using PatChes.Services.Interface;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;

namespace PatChes.ViewModels.Dialogs;

public partial class ImportSettingVariablesViewModel(IVariableService variableService) : DialogViewModelBase
{
    
    [ObservableProperty]
    private List<IListItemData> _variables = [];

    [ObservableProperty]
    private ObservableCollection<EntityKey> _targetKeys = [];

    public override async Task OnDialogOpenedAsync(IDialogParameters? parameters, CancellationToken cancellationToken)
    {
        parameters ??= new DialogParameters();
        EnsureTitle(parameters, UiText.Get(UiTextKey.ImportSettingVariablesTitle));
        var templates = await variableService.GetAvailableSettingVariableTemplatesAsync();
        Variables = templates
            .Select(template => (IListItemData)new ListItemData
            {
                ItemKey = template.Id.ToString(),
                Content = $"{template.DatasetName}.{template.VariableName} - {template.Label}"
            })
            .ToList();
        TargetKeys.Clear();
    }

    [RelayCommand]
    private void Save()
    {
        Close(new DialogHostResult
        {
            Result = DialogButtonResult.Yes,
            Parameters = new DialogParameters
            {
                {
                    "TemplateVariableIds",
                    TargetKeys
                        .Select(key => int.TryParse(key.Value, out var id) ? id : 0)
                        .Where(id => id > 0)
                        .ToList()
                }
            }
        });
    }

    [RelayCommand]
    private void Cancel()
    {
        Close(new DialogHostResult { Result = DialogButtonResult.Cancel });
    }
}
