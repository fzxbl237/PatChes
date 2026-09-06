using System.Collections.Generic;
using System.Threading.Tasks;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Services.Interface;
using MapsterMapper;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;

namespace PatChes.Services;

public sealed class ReferenceDeletionService(
    ICommentService commentService,
    IMethodService methodService,
    ICodeListService codeListService,
    IDictionaryService dictionaryService,
    IDialogHostService dialogHostService,
    IMapper mapper) : IReferenceDeletionService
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
            $"Delete comment {comment.UniqueId}?",
            "Comment",
            await commentService.ConfirmCommentRefenceAsync(comment));
        if (clearReferences == null)
            return false;

        await commentService.DeleteCommentAsync(comment, clearReferences.Value);
        return true;
    }

    public async Task<bool> ConfirmAndDeleteMethodAsync(Method method)
    {
        var methodDto = mapper.Map<MethodDto>(method);
        var clearReferences = await ConfirmReferenceDeletionAsync(
            $"Delete method {method.UniqueId}?",
            "Method",
            await methodService.ConfirmMethodReferenceAsync(methodDto));
        if (clearReferences == null)
            return false;

        await methodService.DeleteMethodAsync(methodDto, clearReferences.Value);
        return true;
    }

    public async Task<bool> ConfirmAndDeleteCodeListAsync(CodeList codeList)
    {
        var codeListDto = mapper.Map<CodeListDto>(codeList);
        var clearReferences = await ConfirmReferenceDeletionAsync(
            $"Delete code list {codeList.UniqueId}?",
            "Code list",
            await codeListService.ConfirmCodeListReferenceAsync(codeListDto));
        if (clearReferences == null)
            return false;

        await codeListService.DeleteCodeListAsync(codeListDto, clearReferences.Value);
        return true;
    }

    public async Task<bool> ConfirmAndDeleteDictionaryAsync(Dictionary dictionary)
    {
        var dictionaryDto = mapper.Map<DictionaryDto>(dictionary);
        var clearReferences = await ConfirmReferenceDeletionAsync(
            $"Delete dictionary {dictionary.UniqueId}?",
            "Dictionary",
            await dictionaryService.ConfirmDictionaryReferenceAsync(dictionaryDto));
        if (clearReferences == null)
            return false;

        await dictionaryService.DeleteDictionaryAsync(dictionaryDto, clearReferences.Value);
        return true;
    }
}
