using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AtomUI.Controls.Utils;
using AtomUI.Desktop.Controls;
using PatChes.Models;
using PatChes.Models.AutoCompleteOption;
using PatChes.Services.Interface;

namespace PatChes.ViewModels.Dialogs;

internal static class AutoCompleteOptionFilter
{
    public static bool Matches(string? context, params string?[] values)
    {
        if (string.IsNullOrWhiteSpace(context))
            return true;

        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value)
                && value.Contains(context, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }
}

public sealed class CommentOptionsAsyncLoader : ICompleteOptionsAsyncLoader
{
    private readonly ICommentService _commentService;
    private readonly Func<Comment, IAutoCompleteOption> _map;
    private readonly bool _requireUniqueId;
    private readonly bool _requireNoErrors;

    private CommentOptionsAsyncLoader(
        ICommentService commentService,
        Func<Comment, IAutoCompleteOption> map,
        bool requireUniqueId,
        bool requireNoErrors)
    {
        _commentService = commentService;
        _map = map;
        _requireUniqueId = requireUniqueId;
        _requireNoErrors = requireNoErrors;
    }

    public static CommentOptionsAsyncLoader ForPlain(ICommentService commentService) =>
        new(commentService, comment => new AutoCompleteOption
        {
            Header = comment.Description,
            Content = comment.UniqueId
        }, requireUniqueId: false, requireNoErrors: false);

    public async Task<CompleteOptionsLoadResult> LoadAsync(string? context, CancellationToken token)
    {
        var comments = await _commentService.GetAllCommentsWithoutErrorAsync();
        List<IAutoCompleteOption> data = [];
        foreach (var comment in comments)
        {
            if (_requireUniqueId && string.IsNullOrWhiteSpace(comment.UniqueId))
                continue;
            if (_requireNoErrors && comment.HasErrors)
                continue;
            if (!AutoCompleteOptionFilter.Matches(context, comment.UniqueId, comment.Description))
                continue;
            data.Add(_map(comment));
        }

        return new CompleteOptionsLoadResult { Data = data };
    }
}

public sealed class DocumentOptionsAsyncLoader(IDocumentService documentService) : ICompleteOptionsAsyncLoader
{
    public async Task<CompleteOptionsLoadResult> LoadAsync(string? context, CancellationToken token)
    {
        var documents = await documentService.GetAllDocumentsWithoutErrorAsync();
        List<IAutoCompleteOption> data = [];
        foreach (var document in documents)
        {
            if (!AutoCompleteOptionFilter.Matches(context, document.UniqueId, document.Title))
                continue;
            data.Add(new AutoCompleteOption
            {
                Header = document.Title,
                Content = document.UniqueId
            });
        }

        return new CompleteOptionsLoadResult { Data = data };
    }
}

public sealed class CodeListOptionsAsyncLoader : ICompleteOptionsAsyncLoader
{
    private readonly ICodeListService _codeListService;
    private readonly IDictionaryService? _dictionaryService;
    private readonly Func<CodeList, IAutoCompleteOption> _map;

    private CodeListOptionsAsyncLoader(
        ICodeListService codeListService,
        IDictionaryService? dictionaryService,
        Func<CodeList, IAutoCompleteOption> map)
    {
        _codeListService = codeListService;
        _dictionaryService = dictionaryService;
        _map = map;
    }

    public static CodeListOptionsAsyncLoader ForTerm(ICodeListService codeListService) =>
        new(codeListService, null, codeList => new CodeListAutoCompleteOption
        {
            Header = codeList.Name,
            Content = codeList.UniqueId
        });

    public static CodeListOptionsAsyncLoader ForValueLevel(
        ICodeListService codeListService,
        IDictionaryService dictionaryService) =>
        new(codeListService, dictionaryService, codeList => new CodeListAutoCompleteOption
        {
            Header = codeList.Name,
            Content = codeList.UniqueId,
            Color = "warning",
            Tag = "CodeList"
        });

    public static CodeListOptionsAsyncLoader ForVariables(
        ICodeListService codeListService,
        IDictionaryService dictionaryService) =>
        new(codeListService, dictionaryService, codeList => new CodeListAutoCompleteOption
        {
            Header = codeList.Name,
            Content = codeList.UniqueId,
            Color = "warning",
            Tag = "CodeList"
        });

    public async Task<CompleteOptionsLoadResult> LoadAsync(string? context, CancellationToken token)
    {
        List<IAutoCompleteOption> data = [];
        if (_dictionaryService is not null)
        {
            var dictionaries = await _dictionaryService.GetAllDictionariesWithoutErrorAsync();
            foreach (var dictionary in dictionaries)
            {
                if (string.IsNullOrWhiteSpace(dictionary.UniqueId))
                    continue;
                if (!AutoCompleteOptionFilter.Matches(context, dictionary.UniqueId, dictionary.Name))
                    continue;
                data.Add(new CodeListAutoCompleteOption
                {
                    Header = dictionary.Name,
                    Content = dictionary.UniqueId,
                    Color = "success",
                    Tag = "Dictionary"
                });
            }
        }

        var codeLists = await _codeListService.GetAllCodeListsWithoutErrorAsync();
        foreach (var codeList in codeLists)
        {
            if (!AutoCompleteOptionFilter.Matches(context, codeList.UniqueId, codeList.Name))
                continue;
            data.Add(_map(codeList));
        }

        return new CompleteOptionsLoadResult { Data = data };
    }
}

public sealed class MethodOptionsAsyncLoader(IMethodService methodService) : ICompleteOptionsAsyncLoader
{
    public async Task<CompleteOptionsLoadResult> LoadAsync(string? context, CancellationToken token)
    {
        var methods = await methodService.GetAllMethodsWithoutErrorAsync();
        List<IAutoCompleteOption> data = [];
        foreach (var method in methods)
        {
            if (string.IsNullOrWhiteSpace(method.UniqueId))
                continue;
            if (!AutoCompleteOptionFilter.Matches(context, method.UniqueId, method.Name))
                continue;
            data.Add(new AutoCompleteOption()
            {
                Header = method.Name,
                Content = method.UniqueId,
            });
        }

        return new CompleteOptionsLoadResult { Data = data };
    }
}

public sealed class DatasetOptionsAsyncLoader(IDatasetService datasetService) : ICompleteOptionsAsyncLoader
{
    public async Task<CompleteOptionsLoadResult> LoadAsync(string? context, CancellationToken token)
    {
        var datasets = await datasetService.GetAllDatasetsWithoutErrorAsync();
        List<IAutoCompleteOption> data = [];
        foreach (var dataset in datasets)
        {
            if (string.IsNullOrWhiteSpace(dataset.Name))
                continue;
            if (!AutoCompleteOptionFilter.Matches(context, dataset.Name, dataset.Label))
                continue;
            data.Add(new AutoCompleteOption()
            {
                Header = dataset.Label,
                Content = dataset.Name,
            });
        }

        return new CompleteOptionsLoadResult { Data = data };
    }
}

public sealed class VariableNameOptionsAsyncLoader(IVariableService variableService) : ICompleteOptionsAsyncLoader
{
    public int DatasetId { get; set; }

    public async Task<CompleteOptionsLoadResult> LoadAsync(string? context, CancellationToken token)
    {
        var variables = DatasetId > 0
            ? await variableService.GetAllVariablesByDatasetIdWithoutErrorAsync(DatasetId)
            : [];

        List<IAutoCompleteOption> data = [];
        foreach (var variable in variables)
        {
            if (string.IsNullOrWhiteSpace(variable.VariableName))
                continue;
            if (!AutoCompleteOptionFilter.Matches(context, variable.VariableName, variable.Label))
                continue;
            data.Add(new ValueLevelAutoCompleteOption
            {
                Header = $"{variable.VariableName} {variable.Label}",
                Content = variable.VariableName,
                Variable = variable
            });
        }

        return new CompleteOptionsLoadResult { Data = data };
    }
}

