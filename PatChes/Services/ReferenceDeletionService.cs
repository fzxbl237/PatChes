using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using PatChes.Extensions;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Services.Interface;
using SqlSugar;
using AsyncNavigation.Abstractions;
using AsyncNavigation.Core;

namespace PatChes.Services;

internal static class ReferenceDeletionBatch
{
    internal const int BatchSize = 200;

    internal static List<int> NormalizeIds(IEnumerable<int> ids) => ids
        .Where(id => id > 0)
        .Distinct()
        .ToList();

    internal static IEnumerable<List<int>> ChunkIds(IReadOnlyList<int> ids)
    {
        for (var offset = 0; offset < ids.Count; offset += BatchSize)
            yield return ids.Skip(offset).Take(BatchSize).ToList();
    }

    internal static bool ShouldClearReferences(IReadOnlyDictionary<int, bool>? clearReferencesById, int id) =>
        clearReferencesById == null || !clearReferencesById.TryGetValue(id, out var clearReferences) || clearReferences;

    internal static async Task<T> ExecuteInProjectTransactionAsync<T>(
        ISqlSugarClient sqlSugar,
        Func<ISqlSugarClient, Task<T>> operation)
    {
        var projectScope = sqlSugar.AsTenant().GetConnectionScope("project");
        var connectionString = projectScope.CurrentConnectionConfig.ConnectionString ?? string.Empty;
        if (IsInMemoryConnectionString(connectionString))
            return await ExecuteTransactionAsync(projectScope, operation);

        using var isolatedClient = sqlSugar.CreateIsolatedClient();
        return await ExecuteTransactionAsync(isolatedClient.GetConnection("project"), operation);
    }

    private static bool IsInMemoryConnectionString(string connectionString) =>
        connectionString.Contains(":memory:", StringComparison.OrdinalIgnoreCase) ||
        connectionString.Contains("Mode=Memory", StringComparison.OrdinalIgnoreCase);

    private static async Task<T> ExecuteTransactionAsync<T>(
        ISqlSugarClient projectDb,
        Func<ISqlSugarClient, Task<T>> operation)
    {
        await projectDb.Ado.BeginTranAsync();
        try
        {
            var result = await operation(projectDb);
            await projectDb.Ado.CommitTranAsync();
            return result;
        }
        catch
        {
            await projectDb.Ado.RollbackTranAsync();
            throw;
        }
    }
}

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
