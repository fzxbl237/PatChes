using System.Threading.Tasks;
using System.Threading;
using PatChes.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;

namespace PatChes.ViewModels.Dialogs;

public partial class UnsavedChangesViewModel : DialogViewModelBase
{
    
    [ObservableProperty]
    private string _title = UiText.Get(UiTextKey.UnsavedChangesTitle);

    [ObservableProperty]
    private string _message = UiText.Get(UiTextKey.UnsavedChangesMessage);

    public override async Task OnDialogOpenedAsync(IDialogParameters? parameters, CancellationToken cancellationToken)
    {
        parameters ??= new DialogParameters();
        if (parameters.TryGetValue("Title", out string title) && !string.IsNullOrWhiteSpace(title))
        {
            Title = title;
        }

        if (parameters.TryGetValue("Message", out string message) && !string.IsNullOrWhiteSpace(message))
        {
            Message = message;
        }
    }

    [RelayCommand]
    private void Save()
    {
        Close(new DialogHostResult(DialogButtonResult.OK));
    }

    [RelayCommand]
    private void Discard()
    {
        Close(new DialogHostResult(DialogButtonResult.No));
    }

    [RelayCommand]
    private void Cancel()
    {
        Close(new DialogHostResult(DialogButtonResult.Cancel));
    }
}
