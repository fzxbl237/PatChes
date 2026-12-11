using System.Collections.Generic;
using System.Threading.Tasks;
using PatChes.Extensions;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Services.Interface;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;

namespace PatChes.Services;

public sealed class ReferenceDeletionService(
    ICommentService commentService,
    IMethodService methodService,
    ICodeListService codeListService,
    IDictionaryService dictionaryService,
    IDialogHostService dialogHostService) : IReferenceDeletionService
{
    public async Task<bool?> ConfirmReferenceDeletionAsync(string title, string entityType, System.Collections.Generic.Dictionary<string, string> references)
    {
        var result = await dialogHostService.ShowDialogAsync("DeleteConfirmedDialog", new DialogParameters
        {
            { "Title", title },
            { "EntityType", entityType },
            { "References", references }
        });

        return result.Result switch
        {
            DialogButtonResult.Yes => false,
            DialogButtonResult.OK => true,
            _ => null
        };
    }

    public async Task<bool> ConfirmAndDeleteCommentAsync(Comment comment)
    {
        var clearReferences = await ConfirmReferenceDeletionAsync(
            string.Format(UiText.Get(UiTextKey.DeleteCommentTitle), comment.UniqueId),
            UiText.Get(UiTextKey.CommentEntityLabel),
            await commentService.ConfirmCommentRefenceAsync(comment));
        if (clearReferences == null)
            return false;

        await commentService.DeleteCommentAsync(comment, clearReferences.Value);
        return true;
    }

    public async Task<bool> ConfirmAndDeleteMethodAsync(Method method)
    {
        var methodDto = method.ToDto();
        var clearReferences = await ConfirmReferenceDeletionAsync(
            string.Format(UiText.Get(UiTextKey.DeleteMethodTitle), method.UniqueId),
            UiText.Get(UiTextKey.MethodEntityLabel),
            await methodService.ConfirmMethodReferenceAsync(methodDto));
        if (clearReferences == null)
            return false;

        await methodService.DeleteMethodAsync(methodDto, clearReferences.Value);
        return true;
    }

    public async Task<bool> ConfirmAndDeleteCodeListAsync(CodeList codeList)
    {
        var codeListDto = codeList.ToDto();
        var clearReferences = await ConfirmReferenceDeletionAsync(
            string.Format(UiText.Get(UiTextKey.DeleteCodeListTitle), codeList.UniqueId),
            UiText.Get(UiTextKey.CodeListEntityLabel),
            await codeListService.ConfirmCodeListReferenceAsync(codeListDto));
        if (clearReferences == null)
            return false;

        await codeListService.DeleteCodeListAsync(codeListDto, clearReferences.Value);
        return true;
    }

    public async Task<bool> ConfirmAndDeleteDictionaryAsync(Dictionary dictionary)
    {
        var dictionaryDto = dictionary.ToDto();
        var clearReferences = await ConfirmReferenceDeletionAsync(
            string.Format(UiText.Get(UiTextKey.DeleteDictionaryTitle), dictionary.UniqueId),
            UiText.Get(UiTextKey.DictionaryEntityLabel),
            await dictionaryService.ConfirmDictionaryReferenceAsync(dictionaryDto));
        if (clearReferences == null)
            return false;

        await dictionaryService.DeleteDictionaryAsync(dictionaryDto, clearReferences.Value);
        return true;
    }
}
