using System.Threading.Tasks;
using System.Threading;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using PatChes.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;

namespace PatChes.ViewModels.Dialogs;

public partial class DeleteConfirmedViewModel : DialogViewModelBase
{
    
    [ObservableProperty]
    private string _title = UiText.Get(UiTextKey.DeleteReferencedItemTitle);

    [ObservableProperty]
    private string _confirmText = UiText.Get(UiTextKey.DeleteDataClearReferences);

    [ObservableProperty]
    private string _preserveReferencesText = UiText.Get(UiTextKey.DeleteDataKeepReferences);

    [ObservableProperty]
    private ObservableCollection<ReferenceGroup> _referenceGroups = [];

    public bool HasReferences => ReferenceGroups.Count > 0;

    public override async Task OnDialogOpenedAsync(IDialogParameters? parameters, CancellationToken cancellationToken)
    {
        parameters ??= new DialogParameters();
        parameters.TryGetValue("Title", out string? title);
        parameters.TryGetValue("EntityType", out string? entityType);
        parameters.TryGetValue("References", out Dictionary<string, string>? references);

        Title = title ?? Title;
        ConfirmText = UiText.Get(UiTextKey.DeleteModelClearReferences);
        PreserveReferencesText = UiText.Get(UiTextKey.DeleteModelKeepReferences);
        ReferenceGroups = new ObservableCollection<ReferenceGroup>(
            (references ?? [])
            .Where(reference => !string.IsNullOrWhiteSpace(reference.Value))
            .Select(reference => new ReferenceGroup(reference.Key, reference.Value)));
        OnPropertyChanged(nameof(HasReferences));
    }

    [RelayCommand]
    private void PreserveReferences()
    {
        Close(new DialogHostResult(DialogButtonResult.Yes));
    }

    [RelayCommand]
    private void Save()
    {
        Close(new DialogHostResult(DialogButtonResult.OK));
    }

    [RelayCommand]
    private void Cancel()
    {
        Close(new DialogHostResult { Result = DialogButtonResult.Cancel });
    }
}

public sealed record ReferenceGroup(string Name, string Value);
