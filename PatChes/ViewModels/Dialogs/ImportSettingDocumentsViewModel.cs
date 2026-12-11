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

public partial class ImportSettingDocumentsViewModel(IDocumentService documentService) : DialogViewModelBase
{
    
    [ObservableProperty]
    private List<IListItemData> _documents = [];

    [ObservableProperty]
    private ObservableCollection<EntityKey> _targetKeys = [];

    public override async Task OnDialogOpenedAsync(IDialogParameters? parameters, CancellationToken cancellationToken)
    {
        parameters ??= new DialogParameters();
        EnsureTitle(parameters, UiText.Get(UiTextKey.ImportSettingDocumentsTitle));
        var documents = await documentService.GetAvailableSettingDocumentsAsync();
        Documents = documents
            .OrderBy(document => document.UniqueId)
            .Select(document => (IListItemData)new ListItemData
            {
                ItemKey = document.Id.ToString(),
                Content = $"{document.UniqueId} - {document.Title} ({document.Href})"
            })
            .ToList();
        TargetKeys.Clear();
    }

    [RelayCommand]
    private void Save()
    {
        var result = new DialogHostResult
        {
            Result = DialogButtonResult.Yes,
            Parameters = new DialogParameters
            {
                {
                    "TemplateDocumentIds",
                    TargetKeys
                        .Select(key => int.TryParse(key.Value, out var id) ? id : 0)
                        .Where(id => id > 0)
                        .ToList()
                }
            }
        };
        Close(result);
    }

    [RelayCommand]
    private void Cancel()
    {
        Close(new DialogHostResult { Result = DialogButtonResult.Cancel });
    }
}
