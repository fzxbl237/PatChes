using System.Threading.Tasks;
using PatChes.Models;
using PatChes.Models.Dto;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;

namespace PatChes.Services;

public sealed class DialogService(IDialogHostService dialogHostService)
    : IDialogService
{
    public Task<IDialogResult> ShowAddCommentModelAsync(string? defaultId = null)
    {
        var parameters = new DialogParameters
        {
            { "Title", UiText.Get(UiTextKey.AddCommentTitle) }
        };
        if (!string.IsNullOrWhiteSpace(defaultId))
            parameters.Add("DefaultId", defaultId);

        return dialogHostService.ShowDialogAsync("CommentDialog", parameters);
    }

    public Task<IDialogResult> ShowEditCommentModelAsync(CommentDto comment)
    {
        return dialogHostService.ShowDialogAsync("CommentDialog", new DialogParameters
        {
            { "Title", UiText.Get(UiTextKey.ModifyCommentTitle) },
            { "Model", comment }
        });
    }

    public Task<IDialogResult> ShowAddDocumentModelAsync(DocumentDto? document = null)
    {
        var parameters = new DialogParameters
        {
            { "Title", UiText.Get(UiTextKey.AddDocumentTitle) }
        };
        if (document is not null)
            parameters.Add("Model", document);

        return dialogHostService.ShowDialogAsync("DocumentDialog", parameters);
    }

    public Task<IDialogResult> ShowEditDocumentModelAsync(DocumentDto document)
    {
        return dialogHostService.ShowDialogAsync("DocumentDialog", new DialogParameters
        {
            { "Title", UiText.Get(UiTextKey.EditDocumentTitle) },
            { "Model", document }
        });
    }

    public Task<IDialogResult> ShowAddDictionaryModelAsync()
    {
        return dialogHostService.ShowDialogAsync("DictionaryDialog", new DialogParameters
        {
            { "Title", UiText.Get(UiTextKey.AddDictionary) }
        });
    }

    public Task<IDialogResult> ShowEditDictionaryModelAsync(DictionaryDto dictionary)
    {
        return dialogHostService.ShowDialogAsync("DictionaryDialog", new DialogParameters
        {
            { "Title", UiText.Get(UiTextKey.ModifyDictionaryTitle) },
            { "Model", dictionary }
        });
    }

    public Task<IDialogResult> ShowAddMethodModelAsync(MethodDto method)
    {
        return dialogHostService.ShowDialogAsync("MethodDialog", new DialogParameters
        {
            { "Title", UiText.Get(UiTextKey.AddMethodTitle) },
            { "Model", method }
        });
    }

    public Task<IDialogResult> ShowEditMethodModelAsync(MethodDto method)
    {
        return dialogHostService.ShowDialogAsync("MethodDialog", new DialogParameters
        {
            { "Title", UiText.Get(UiTextKey.EditMethodTitle) },
            { "Model", method }
        });
    }
}
