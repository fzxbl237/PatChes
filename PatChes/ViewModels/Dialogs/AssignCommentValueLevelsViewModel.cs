using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using AtomUI.Controls;
using AtomUI.Controls.Data;
using AtomUI.Controls.Utils;
using PatChes.Services;
using PatChes.Services.Interface;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;

namespace PatChes.ViewModels.Dialogs;

public partial class AssignCommentValueLevelsViewModel(IValueLevelService valueLevelService) : DialogViewModelBase
{
    public DefaultFilterValueSelector ValueLevelFilterValueSelector { get; } = data =>
        (data as IListItemData)?.Content;

    [ObservableProperty]
    private List<IListItemData> _valueLevels = [];

    [ObservableProperty]
    private ObservableCollection<EntityKey> _targetKeys = [];

    public override async Task OnDialogOpenedAsync(IDialogParameters? parameters, CancellationToken cancellationToken)
    {
        parameters ??= new DialogParameters();
        EnsureTitle(parameters, UiText.Get(UiTextKey.AssignValueLevelsTitle));
        var valueLevels = await valueLevelService.GetAllValueLevelDtosAsync();
        ValueLevels = valueLevels
            .Where(valueLevel => valueLevel.CommentId == 0)
            .OrderBy(valueLevel => valueLevel.Dataset)
            .ThenBy(valueLevel => valueLevel.Variable)
            .ThenBy(valueLevel => valueLevel.Order)
            .Select(valueLevel => (IListItemData)new ListItemData
            {
                ItemKey = valueLevel.Id.ToString(),
                Content = FormatValueLevel(valueLevel)
            })
            .ToList();
        TargetKeys.Clear();
    }

    [RelayCommand]
    private void Confirm()
    {
        var valueLevelIds = TargetKeys
            .Select(key => int.TryParse(key.Value, out var id) ? id : 0)
            .Where(id => id > 0)
            .ToList();
        Close(new DialogHostResult
        {
            Result = DialogButtonResult.Yes,
            Parameters = new DialogParameters { { "ValueLevelIds", valueLevelIds } }
        });
    }

    [RelayCommand]
    private void Cancel()
    {
        Close(new DialogHostResult { Result = DialogButtonResult.Cancel });
    }

    private static string FormatValueLevel(Models.Dto.ValueLevelDto valueLevel)
    {
        var name = $"{valueLevel.Dataset}.{valueLevel.Variable}";
        if (!string.IsNullOrWhiteSpace(valueLevel.WhereClause))
            name += $" [{valueLevel.WhereClause}]";
        if (!string.IsNullOrWhiteSpace(valueLevel.Label))
            name += $" - {valueLevel.Label}";
        return name;
    }
}
