using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ClosedXML.Excel;
using PatChes.Models;
using PatChes.Models.Enums;
using PatChes.Services.Interface;
using SqlSugar;

namespace PatChes.Services;

/// <summary>
/// 导入 Define Excel（导出模板的 Datasets / Variables / ValueLevel / Codelists /
/// Dictionaries / Methods / Comments / Documents 工作表）。
/// 只写入 define 相关数据，已有 define 数据的项目需要先清空项目数据。
/// </summary>
public sealed class DefineExcelImportService(
    SqlSugarScope sqlSugar,
    ICurrentProjectService currentProjectService,
    ILookupStore lookupStore) : IDefineExcelImportService
{
    private const string DatasetsSheet = "Datasets";
    private const string VariablesSheet = "Variables";
    private const string ValueLevelSheet = "ValueLevel";
    private const string CodeListsSheet = "Codelists";
    private const string DictionariesSheet = "Dictionaries";
    private const string MethodsSheet = "Methods";
    private const string CommentsSheet = "Comments";
    private const string DocumentsSheet = "Documents";

    private static readonly string[] RequiredSheets =
    [
        DatasetsSheet, VariablesSheet, ValueLevelSheet, CodeListsSheet,
        DictionariesSheet, MethodsSheet, CommentsSheet, DocumentsSheet
    ];

    private static readonly string[] DataTypesWithLength = ["integer", "float", "text"];

    private static readonly Regex FormatPattern =
        new(@"^(?:\$\d*|BEST(?:\d+(?:\.\d+)?)?)\.?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public async Task<bool> HasDefineDataAsync(CancellationToken cancellationToken = default)
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        if (projectId == 0)
            return false;

        cancellationToken.ThrowIfCancellationRequested();
        return await HasDefineDataAsync(sqlSugar, projectId, dataType);
    }

    public Task<DefineExcelImportResult> ImportAsync(Stream inputStream, CancellationToken cancellationToken = default)
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        return ImportAsync(inputStream, projectId, dataType, cancellationToken);
    }

    public async Task<DefineExcelImportResult> ImportAsync(Stream inputStream, int projectId, CdiscDataType dataType,
        CancellationToken cancellationToken = default)
    {
        if (projectId == 0)
            throw new InvalidOperationException("Please select a project before importing.");

        var result = await Task.Run(
            () => ImportWorkbookAsync(inputStream, projectId, dataType, cancellationToken), cancellationToken);

        // The global lookups belong to the selected scope, not to an import the user has left.
        if (GetCurrentProjectContext() == (projectId, dataType))
            await lookupStore.RefreshAllAsync();

        return result;
    }

    private static Task<bool> HasDefineDataAsync(ISqlSugarClient db, int projectId, CdiscDataType dataType) =>
        db.Queryable<Dataset>().AnyAsync(dataset => dataset.ProjectId == projectId && dataset.CdiscDataType == dataType);

    private static async Task EnsureEmptyAsync(ISqlSugarClient db, int projectId, CdiscDataType dataType)
    {
        if (await HasDefineDataAsync(db, projectId, dataType))
            throw new InvalidOperationException(
                "The current project already contains define data. Clear the project data before importing.");
    }

    private async Task<DefineExcelImportResult> ImportWorkbookAsync(Stream inputStream, int projectId,
        CdiscDataType dataType, CancellationToken cancellationToken)
    {
        using var isolatedClient = sqlSugar.CreateIsolatedClient();
        var projectDb = isolatedClient.GetConnection("project");
        await EnsureEmptyAsync(projectDb, projectId, dataType);
        cancellationToken.ThrowIfCancellationRequested();

        var warnings = new List<string>();
        var workbookData = ReadWorkbook(inputStream, projectId, dataType, warnings);
        cancellationToken.ThrowIfCancellationRequested();
        ClearUnresolvedReferences(
            workbookData.Comments, workbookData.Documents, workbookData.Methods, workbookData.CodeLists,
            workbookData.Dictionaries, workbookData.Datasets, workbookData.Variables, workbookData.ValueLevels,
            warnings);

        cancellationToken.ThrowIfCancellationRequested();
        await SaveAsync(projectDb, projectId, dataType, workbookData.Comments, workbookData.Documents,
            workbookData.Dictionaries, workbookData.Methods, workbookData.CodeLists,
            workbookData.Datasets, workbookData.Variables, workbookData.ValueLevels);

        return new DefineExcelImportResult(
            workbookData.Datasets.Count,
            workbookData.Variables.Count,
            workbookData.ValueLevels.Count,
            workbookData.CodeLists.Count,
            workbookData.CodeLists.Sum(codeList => codeList.Terms?.Count ?? 0),
            workbookData.Methods.Count,
            workbookData.Comments.Count,
            workbookData.Documents.Count,
            workbookData.Dictionaries.Count,
            warnings);
    }

    private static DefineWorkbookData ReadWorkbook(
        Stream inputStream,
        int projectId,
        CdiscDataType dataType,
        List<string> warnings)
    {
        using var workbook = new XLWorkbook(inputStream);
        EnsureSheets(workbook);

        return new DefineWorkbookData
        {
            Documents = ReadDocuments(workbook.Worksheet(DocumentsSheet), projectId, dataType, warnings),
            Comments = ReadComments(workbook.Worksheet(CommentsSheet), projectId, dataType, warnings),
            Dictionaries = ReadDictionaries(workbook.Worksheet(DictionariesSheet), projectId, dataType, warnings),
            Methods = ReadMethods(workbook.Worksheet(MethodsSheet), projectId, dataType, warnings),
            CodeLists = ReadCodeLists(workbook.Worksheet(CodeListsSheet), projectId, dataType, warnings),
            Datasets = ReadDatasets(workbook.Worksheet(DatasetsSheet), projectId, dataType),
            Variables = ReadVariables(workbook.Worksheet(VariablesSheet), projectId, dataType, warnings),
            ValueLevels = ReadValueLevels(workbook.Worksheet(ValueLevelSheet), projectId, dataType, warnings)
        };
    }

    private sealed class DefineWorkbookData
    {
        public List<Document> Documents { get; init; } = [];

        public List<Comment> Comments { get; init; } = [];

        public List<Models.Dictionary> Dictionaries { get; init; } = [];

        public List<Method> Methods { get; init; } = [];

        public List<CodeList> CodeLists { get; init; } = [];

        public List<Dataset> Datasets { get; init; } = [];

        public List<Variable> Variables { get; init; } = [];

        public List<ValueLevel> ValueLevels { get; init; } = [];
    }

    private (int ProjectId, CdiscDataType DataType) GetCurrentProjectContext()
    {
        var projectId = currentProjectService.CurrentProject?.Id ?? 0;
        var dataType = currentProjectService.CdiscDataType;
        return (projectId, dataType);
    }

    private static void EnsureSheets(XLWorkbook workbook)
    {
        var missingSheets = RequiredSheets
            .Where(sheet => !workbook.Worksheets.TryGetWorksheet(sheet, out _))
            .ToList();
        if (missingSheets.Count > 0)
            throw new InvalidOperationException(
                $"The workbook is not a Define Excel export. Missing sheet(s): {string.Join(", ", missingSheets)}.");
    }

    private static List<Document> ReadDocuments(
        IXLWorksheet worksheet,
        int projectId,
        CdiscDataType dataType,
        List<string> warnings)
    {
        List<Document> documents = [];
        foreach (var row in DataRows(worksheet, 3))
        {
            var uniqueId = row.Text(0);
            if (string.IsNullOrWhiteSpace(uniqueId))
                continue;

            documents.Add(new Document
            {
                UniqueId = uniqueId,
                Title = row.Text(1),
                Href = row.Text(2),
                ProjectId = projectId,
                CdiscDataType = dataType
            });
        }

        AppendDuplicateWarnings(warnings, documents, document => document.UniqueId, "Documents", "ID");
        return documents;
    }

    private static List<Comment> ReadComments(
        IXLWorksheet worksheet,
        int projectId,
        CdiscDataType dataType,
        List<string> warnings)
    {
        List<Comment> comments = [];
        foreach (var row in DataRows(worksheet, 4))
        {
            var uniqueId = row.Text(0);
            if (string.IsNullOrWhiteSpace(uniqueId))
                continue;

            comments.Add(new Comment
            {
                UniqueId = uniqueId,
                Description = row.Text(1),
                DocumentUniqueId = row.Text(2),
                Pages = row.Text(3),
                ProjectId = projectId,
                CdiscDataType = dataType
            });
        }

        AppendDuplicateWarnings(warnings, comments, comment => comment.UniqueId, "Comments", "ID");
        return comments;
    }

    private static List<Models.Dictionary> ReadDictionaries(
        IXLWorksheet worksheet,
        int projectId,
        CdiscDataType dataType,
        List<string> warnings)
    {
        List<Models.Dictionary> dictionaries = [];
        foreach (var row in DataRows(worksheet, 5))
        {
            var uniqueId = row.Text(0);
            if (string.IsNullOrWhiteSpace(uniqueId))
                continue;

            dictionaries.Add(new Dictionary
            {
                UniqueId = uniqueId,
                Name = row.Text(1),
                DataType = row.Text(2),
                DictionaryName = row.Text(3),
                Version = row.Text(4),
                ProjectId = projectId,
                CdiscDataType = dataType
            });
        }

        AppendDuplicateWarnings(warnings, dictionaries, dictionary => dictionary.UniqueId, "Dictionaries", "ID");
        return dictionaries;
    }

    private static List<Method> ReadMethods(
        IXLWorksheet worksheet,
        int projectId,
        CdiscDataType dataType,
        List<string> warnings)
    {
        List<Method> methods = [];
        foreach (var row in DataRows(worksheet, 8))
        {
            var uniqueId = row.Text(0);
            if (string.IsNullOrWhiteSpace(uniqueId))
                continue;

            methods.Add(new Method
            {
                UniqueId = uniqueId,
                Name = row.Text(1),
                Type = row.Text(2),
                Description = row.Text(3),
                ExpressionContext = row.Text(4),
                ExpressionCode = row.Text(5),
                DocumentUniqueId = row.Text(6),
                Pages = row.Text(7),
                ProjectId = projectId,
                CdiscDataType = dataType
            });
        }

        AppendDuplicateWarnings(warnings, methods, method => method.UniqueId, "Methods", "ID");
        return methods;
    }

    private static List<CodeList> ReadCodeLists(
        IXLWorksheet worksheet,
        int projectId,
        CdiscDataType dataType,
        List<string> warnings)
    {
        List<CodeList> codeLists = [];
        var codeListByUniqueId = new Dictionary<string, CodeList>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in DataRows(worksheet, 11))
        {
            var uniqueId = row.Text(0);
            if (string.IsNullOrWhiteSpace(uniqueId))
                continue;

            if (!codeListByUniqueId.TryGetValue(uniqueId, out var codeList))
            {
                codeList = new CodeList
                {
                    UniqueId = uniqueId,
                    Name = row.Text(1),
                    Code = row.Text(2),
                    Type = row.Text(3),
                    Terminology = row.Text(4),
                    CommentUniqueId = row.Text(5),
                    ProjectId = projectId,
                    CdiscDataType = dataType
                };
                codeListByUniqueId[uniqueId] = codeList;
                codeLists.Add(codeList);
            }

            var termName = row.Text(7);
            var code = row.Text(8);
            var decodedValue = row.Text(9);
            if (string.IsNullOrWhiteSpace(termName) && string.IsNullOrWhiteSpace(code)
                && string.IsNullOrWhiteSpace(decodedValue))
                continue;

            codeList.Terms ??= [];
            codeList.Terms.Add(new Term
            {
                Name = termName,
                Code = code,
                DecodedValue = decodedValue,
                Order = row.Number(6) ?? codeList.Terms.Count + 1,
                CodeListUniqueId = uniqueId,
                ProjectId = projectId,
                CdiscDataType = dataType
            });
        }

        var codeListsWithDuplicateTerms = codeLists
            .Where(codeList => codeList.Terms != null &&
                               codeList.Terms.Select(term => term.Name ?? string.Empty)
                                   .Distinct(StringComparer.Ordinal).Count() != codeList.Terms.Count)
            .Select(codeList => codeList.UniqueId)
            .ToList();
        if (codeListsWithDuplicateTerms.Count > 0)
            warnings.Add($"Duplicated term(s) found in codelist(s): {string.Join(", ", codeListsWithDuplicateTerms!)}.");

        return codeLists;
    }

    private static List<Dataset> ReadDatasets(
        IXLWorksheet worksheet,
        int projectId,
        CdiscDataType dataType)
    {
        List<Dataset> datasets = [];
        foreach (var row in DataRows(worksheet, 12))
        {
            var name = row.Text(0);
            if (string.IsNullOrWhiteSpace(name))
                continue;

            datasets.Add(new Dataset
            {
                Name = name,
                Label = row.Text(1),
                Class = row.Text(2),
                SubClass = row.Text(3),
                Structure = row.Text(4),
                KeyVariables = row.Text(5),
                Standard = row.Text(6),
                HasNoData = row.Text(7),
                Repeating = row.Text(8),
                ReferenceData = row.Text(9),
                CommentUniqueId = row.Text(10),
                DeveloperNotes = row.Text(11),
                ProjectId = projectId,
                CdiscDataType = dataType
            });
        }

        return datasets;
    }

    private static List<Variable> ReadVariables(
        IXLWorksheet worksheet,
        int projectId,
        CdiscDataType dataType,
        List<string> warnings)
    {
        List<Variable> variables = [];
        var skippedRows = 0;
        var order = 0;
        foreach (var row in DataRows(worksheet, 21))
        {
            var datasetName = row.Text(1);
            var variableName = row.Text(2);
            if (string.IsNullOrWhiteSpace(datasetName) && string.IsNullOrWhiteSpace(variableName))
                continue;

            order++;
            if (string.IsNullOrWhiteSpace(datasetName) || string.IsNullOrWhiteSpace(variableName))
            {
                skippedRows++;
                continue;
            }

            var variableDataType = row.Text(4);
            variables.Add(new Variable
            {
                Order = row.Number(0) ?? order,
                DatasetName = datasetName,
                VariableName = variableName,
                Label = row.Text(3),
                DataType = variableDataType,
                Length = NormalizeLength(variableDataType, row.Number(5)),
                SignificantDigits = NormalizeSignificantDigits(variableDataType, row.Number(6)),
                Format = NormalizeFormat(row.Text(7)),
                Mandatory = row.Text(8),
                AssignedValue = row.Text(9),
                CodeListUniqueId = row.Text(10),
                Common = row.Text(11),
                Origin = row.Text(12),
                Source = row.Text(13),
                Pages = row.Text(14),
                MethodUniqueId = row.Text(15),
                Predecessor = row.Text(16),
                Role = row.Text(17),
                HasNoData = row.Text(18),
                CommentUniqueId = row.Text(19),
                DeveloperNotes = row.Text(20),
                ProjectId = projectId,
                CdiscDataType = dataType
            });
        }

        if (skippedRows > 0)
            warnings.Add($"{skippedRows} variable row(s) were skipped because Dataset or Variable is empty.");

        AppendDuplicateWarnings(warnings, variables, variable => $"{variable.DatasetName}.{variable.VariableName}",
            "Variables", "Dataset.Variable");
        return variables;
    }

    private static List<ValueLevel> ReadValueLevels(
        IXLWorksheet worksheet,
        int projectId,
        CdiscDataType dataType,
        List<string> warnings)
    {
        List<ValueLevel> valueLevels = [];
        var skippedRows = 0;
        var order = 0;
        foreach (var row in DataRows(worksheet, 19))
        {
            var datasetName = row.Text(1);
            var variableName = row.Text(2);
            if (string.IsNullOrWhiteSpace(datasetName) && string.IsNullOrWhiteSpace(variableName))
                continue;

            order++;
            if (string.IsNullOrWhiteSpace(datasetName) || string.IsNullOrWhiteSpace(variableName))
            {
                skippedRows++;
                continue;
            }

            var whereClause = row.Text(3);
            if (string.IsNullOrWhiteSpace(whereClause))
            {
                warnings.Add($"Value level {datasetName}.{variableName} has no Where Clause and was skipped.");
                continue;
            }

            var type = row.Text(5);
            valueLevels.Add(new ValueLevel
            {
                Order = row.Number(0) ?? order,
                Dataset = datasetName,
                Variable = variableName,
                WhereClause = whereClause,
                Label = row.Text(4),
                Type = type,
                Length = NormalizeLength(type, row.Number(6)),
                Digits = NormalizeSignificantDigits(type, row.Number(7)),
                Format = NormalizeFormat(row.Text(8)),
                Mandatory = row.Text(9),
                CodeListUniqueId = row.Text(11),
                Origin = row.Text(12),
                Source = row.Text(13),
                Pages = row.Text(14),
                MethodUniqueId = row.Text(15),
                Predecessor = row.Text(16),
                CommentUniqueId = row.Text(17),
                DeveloperNotes = row.Text(18),
                ProjectId = projectId,
                CdiscDataType = dataType
            });
        }

        if (skippedRows > 0)
            warnings.Add($"{skippedRows} value level row(s) were skipped because Dataset or Variable is empty.");

        return valueLevels;
    }

    /// <summary>
    /// 校验表间引用，并把指向不存在对象的引用清空，避免写入悬挂引用。
    /// </summary>
    private static void ClearUnresolvedReferences(
        List<Comment> comments,
        List<Document> documents,
        List<Method> methods,
        List<CodeList> codeLists,
        List<Models.Dictionary> dictionaries,
        List<Dataset> datasets,
        List<Variable> variables,
        List<ValueLevel> valueLevels,
        List<string> warnings)
    {
        var documentUniqueIds = ToUniqueIdSet(documents, document => document.UniqueId);
        var commentUniqueIds = ToUniqueIdSet(comments, comment => comment.UniqueId);
        var methodUniqueIds = ToUniqueIdSet(methods, method => method.UniqueId);
        var codeListUniqueIds = ToUniqueIdSet(codeLists, codeList => codeList.UniqueId);
        var dictionaryUniqueIds = ToUniqueIdSet(dictionaries, dictionary => dictionary.UniqueId);
        var datasetNames = ToUniqueIdSet(datasets, dataset => dataset.Name);
        var variableKeys = variables
            .Where(variable => !string.IsNullOrWhiteSpace(variable.DatasetName) &&
                               !string.IsNullOrWhiteSpace(variable.VariableName))
            .Select(variable => $"{variable.DatasetName}\u001f{variable.VariableName}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        HashSet<string> unresolved = new(StringComparer.OrdinalIgnoreCase);
        foreach (var comment in comments)
            comment.DocumentUniqueId = Keep(comment.DocumentUniqueId, documentUniqueIds, unresolved, "document");

        foreach (var method in methods)
            method.DocumentUniqueId = Keep(method.DocumentUniqueId, documentUniqueIds, unresolved, "document");

        foreach (var codeList in codeLists)
            codeList.CommentUniqueId = Keep(codeList.CommentUniqueId, commentUniqueIds, unresolved, "comment");

        foreach (var dataset in datasets)
            dataset.CommentUniqueId = Keep(dataset.CommentUniqueId, commentUniqueIds, unresolved, "comment");

        foreach (var variable in variables)
        {
            variable.MethodUniqueId = Keep(variable.MethodUniqueId, methodUniqueIds, unresolved, "method");
            variable.CommentUniqueId = Keep(variable.CommentUniqueId, commentUniqueIds, unresolved, "comment");

            // Codelist 列既可能指向 codelist，也可能指向 dictionary（dictionary 引用同时也写入 CodeListUniqueId）。
            var referenceUniqueId = variable.CodeListUniqueId;
            if (!string.IsNullOrWhiteSpace(referenceUniqueId))
            {
                if (dictionaryUniqueIds.Contains(referenceUniqueId) && codeListUniqueIds.Contains(referenceUniqueId))
                    warnings.Add(
                        $"Variable {variable.DatasetName}.{variable.VariableName} references {referenceUniqueId}, which is both a codelist and a dictionary; the dictionary was used.");

                if (!codeListUniqueIds.Contains(referenceUniqueId) && !dictionaryUniqueIds.Contains(referenceUniqueId))
                {
                    unresolved.Add($"codelist or dictionary {referenceUniqueId}");
                    variable.CodeListUniqueId = null;
                }
            }

            if (!datasetNames.Contains(variable.DatasetName ?? string.Empty))
                unresolved.Add($"dataset {variable.DatasetName} (referenced by variable {variable.VariableName})");
        }

        foreach (var valueLevel in valueLevels)
        {
            valueLevel.MethodUniqueId = Keep(valueLevel.MethodUniqueId, methodUniqueIds, unresolved, "method");
            valueLevel.CommentUniqueId = Keep(valueLevel.CommentUniqueId, commentUniqueIds, unresolved, "comment");

            // Codelist 列既可能指向 codelist，也可能指向 dictionary（dictionary 引用同时也写入 CodeListUniqueId）。
            var referenceUniqueId = valueLevel.CodeListUniqueId;
            if (!string.IsNullOrWhiteSpace(referenceUniqueId))
            {
                if (dictionaryUniqueIds.Contains(referenceUniqueId) && codeListUniqueIds.Contains(referenceUniqueId))
                    warnings.Add(
                        $"Value level {valueLevel.Dataset}.{valueLevel.Variable} references {referenceUniqueId}, which is both a codelist and a dictionary; the dictionary was used.");

                if (!codeListUniqueIds.Contains(referenceUniqueId) && !dictionaryUniqueIds.Contains(referenceUniqueId))
                {
                    unresolved.Add($"codelist or dictionary {referenceUniqueId}");
                    valueLevel.CodeListUniqueId = null;
                }
            }

            if (!datasetNames.Contains(valueLevel.Dataset ?? string.Empty))
                unresolved.Add($"dataset {valueLevel.Dataset} (referenced by value level {valueLevel.Variable})");

            if (!variableKeys.Contains($"{valueLevel.Dataset}\u001f{valueLevel.Variable}"))
                unresolved.Add($"variable {valueLevel.Dataset}.{valueLevel.Variable} (referenced by a value level)");
        }

        if (unresolved.Count > 0)
            warnings.Add(
                $"Unresolved reference(s) were cleared: {string.Join(", ", unresolved.OrderBy(item => item, StringComparer.OrdinalIgnoreCase))}.");
    }

    private static HashSet<string> ToUniqueIdSet<T>(IEnumerable<T> items, Func<T, string?> keySelector) =>
        items.Select(keySelector)
            .Where(key => !string.IsNullOrWhiteSpace(key))
            .Select(key => key!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static string? Keep(
        string? uniqueId,
        IReadOnlySet<string> available,
        HashSet<string> unresolved,
        string referenceKind)
    {
        if (string.IsNullOrWhiteSpace(uniqueId))
            return null;

        if (available.Contains(uniqueId))
            return uniqueId;

        unresolved.Add($"{referenceKind} {uniqueId}");
        return null;
    }

    private static async Task SaveAsync(
        ISqlSugarClient projectDb,
        int projectId,
        CdiscDataType dataType,
        List<Comment> comments,
        List<Document> documents,
        List<Models.Dictionary> dictionaries,
        List<Method> methods,
        List<CodeList> codeLists,
        List<Dataset> datasets,
        List<Variable> variables,
        List<ValueLevel> valueLevels)
    {
        await projectDb.Ado.BeginTranAsync();
        try
        {
            // Workbook parsing leaves time for another operation to populate the same scope.
            await EnsureEmptyAsync(projectDb, projectId, dataType);
            await InsertIfAnyAsync(projectDb, documents);
            await InsertIfAnyAsync(projectDb, comments);
            await InsertIfAnyAsync(projectDb, dictionaries);
            await InsertIfAnyAsync(projectDb, methods);
            await InsertIfAnyAsync(projectDb, codeLists);

            var documentIdByUniqueId = await LoadIdByUniqueIdAsync(projectDb.Queryable<Document>()
                .Where(document => document.ProjectId == projectId && document.CdiscDataType == dataType)
                .Select(document => new IdKeyRow { Id = document.Id, UniqueId = document.UniqueId }));
            var commentIdByUniqueId = await LoadIdByUniqueIdAsync(projectDb.Queryable<Comment>()
                .Where(comment => comment.ProjectId == projectId && comment.CdiscDataType == dataType)
                .Select(comment => new IdKeyRow { Id = comment.Id, UniqueId = comment.UniqueId }));
            var methodIdByUniqueId = await LoadIdByUniqueIdAsync(projectDb.Queryable<Method>()
                .Where(method => method.ProjectId == projectId && method.CdiscDataType == dataType)
                .Select(method => new IdKeyRow { Id = method.Id, UniqueId = method.UniqueId }));
            var codeListIdByUniqueId = await LoadIdByUniqueIdAsync(projectDb.Queryable<CodeList>()
                .Where(codeList => codeList.ProjectId == projectId && codeList.CdiscDataType == dataType)
                .Select(codeList => new IdKeyRow { Id = codeList.Id, UniqueId = codeList.UniqueId }));
            var dictionaryIdByUniqueId = await LoadIdByUniqueIdAsync(projectDb.Queryable<Models.Dictionary>()
                .Where(dictionary => dictionary.ProjectId == projectId && dictionary.CdiscDataType == dataType)
                .Select(dictionary => new IdKeyRow { Id = dictionary.Id, UniqueId = dictionary.UniqueId }));

            var terms = codeLists.SelectMany(codeList => codeList.Terms ?? []).ToList();
            foreach (var term in terms)
                term.CodeListId = codeListIdByUniqueId.GetValueOrDefault(term.CodeListUniqueId ?? string.Empty, 0);
            await InsertIfAnyAsync(projectDb, terms);

            foreach (var method in methods)
                method.DocumentId = documentIdByUniqueId.GetValueOrDefault(method.DocumentUniqueId ?? string.Empty, 0);
            foreach (var codeList in codeLists)
                codeList.CommentId = commentIdByUniqueId.GetValueOrDefault(codeList.CommentUniqueId ?? string.Empty, 0);
            foreach (var dataset in datasets)
                dataset.CommentId = commentIdByUniqueId.GetValueOrDefault(dataset.CommentUniqueId ?? string.Empty, 0);

            await InsertIfAnyAsync(projectDb, datasets);
            var datasetIdByName = await LoadIdByUniqueIdAsync(projectDb.Queryable<Dataset>()
                .Where(dataset => dataset.ProjectId == projectId && dataset.CdiscDataType == dataType)
                .Select(dataset => new IdKeyRow { Id = dataset.Id, UniqueId = dataset.Name }));

            foreach (var variable in variables)
            {
                variable.DatasetId = datasetIdByName.GetValueOrDefault(variable.DatasetName ?? string.Empty, 0);
                variable.MethodId = methodIdByUniqueId.GetValueOrDefault(variable.MethodUniqueId ?? string.Empty, 0);
                variable.CommentId = commentIdByUniqueId.GetValueOrDefault(variable.CommentUniqueId ?? string.Empty, 0);

                // Codelist 列的内容可能是 codelist，也可能是 dictionary（与 VariablesViewModel.ApplyCodeList 的优先级一致，dictionary 优先）。
                var referenceUniqueId = variable.CodeListUniqueId ?? string.Empty;
                if (dictionaryIdByUniqueId.TryGetValue(referenceUniqueId, out var dictionaryId))
                {
                    variable.CodeListId = 0;
                    variable.DictionaryId = dictionaryId;
                    variable.DictionaryUniqueId = referenceUniqueId;
                }
                else if (codeListIdByUniqueId.TryGetValue(referenceUniqueId, out var codeListId))
                {
                    variable.CodeListId = codeListId;
                    variable.DictionaryId = 0;
                    variable.DictionaryUniqueId = null;
                }
                else
                {
                    variable.CodeListId = 0;
                    variable.DictionaryId = 0;
                    variable.DictionaryUniqueId = null;
                }
            }

            await InsertIfAnyAsync(projectDb, variables);
            var variableIdByKey = await LoadVariableIdsAsync(projectDb, projectId, dataType);

            foreach (var valueLevel in valueLevels)
            {
                valueLevel.DatasetId = datasetIdByName.GetValueOrDefault(valueLevel.Dataset ?? string.Empty, 0);
                valueLevel.VariableId = GetVariableId(variableIdByKey, valueLevel.Dataset, valueLevel.Variable);
                valueLevel.MethodId = methodIdByUniqueId.GetValueOrDefault(valueLevel.MethodUniqueId ?? string.Empty, 0);
                valueLevel.CommentId = commentIdByUniqueId.GetValueOrDefault(valueLevel.CommentUniqueId ?? string.Empty, 0);

                // 与 variables 一致：Codelist 列的内容可能是 codelist，也可能是 dictionary（dictionary 优先）。
                var referenceUniqueId = valueLevel.CodeListUniqueId ?? string.Empty;
                if (dictionaryIdByUniqueId.TryGetValue(referenceUniqueId, out var dictionaryId))
                {
                    valueLevel.CodeListId = 0;
                    valueLevel.DictionaryId = dictionaryId;
                    valueLevel.DictionaryUniqueId = referenceUniqueId;
                }
                else if (codeListIdByUniqueId.TryGetValue(referenceUniqueId, out var codeListId))
                {
                    valueLevel.CodeListId = codeListId;
                    valueLevel.DictionaryId = 0;
                    valueLevel.DictionaryUniqueId = null;
                }
                else
                {
                    valueLevel.CodeListId = 0;
                    valueLevel.DictionaryId = 0;
                    valueLevel.DictionaryUniqueId = null;
                }

                valueLevel.WhereClauses = BuildWhereClauses(valueLevel, variableIdByKey);
            }

            if (valueLevels.Count > 0)
                await projectDb.InsertNav(valueLevels)
                    .Include(valueLevel => valueLevel.WhereClauses)
                    .ExecuteCommandAsync();

            await projectDb.Ado.CommitTranAsync();
        }
        catch
        {
            await projectDb.Ado.RollbackTranAsync();
            throw;
        }
    }

    private static async Task<Dictionary<string, int>> LoadIdByUniqueIdAsync(ISugarQueryable<IdKeyRow> query)
    {
        var rows = await query.ToListAsync();
        return rows
            .Where(row => !string.IsNullOrWhiteSpace(row.UniqueId) && row.Id > 0)
            .GroupBy(row => row.UniqueId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Id, StringComparer.OrdinalIgnoreCase);
    }

    private sealed class IdKeyRow
    {
        public int Id { get; set; }

        public string? UniqueId { get; set; }
    }

    private static async Task<Dictionary<string, int>> LoadVariableIdsAsync(
        ISqlSugarClient projectDb,
        int projectId,
        CdiscDataType dataType)
    {
        var variables = await projectDb.Queryable<Variable>()
            .Where(variable => variable.ProjectId == projectId && variable.CdiscDataType == dataType)
            .Select(variable => new VariableKeyRow
            {
                Id = variable.Id,
                DatasetName = variable.DatasetName,
                VariableName = variable.VariableName
            })
            .ToListAsync();

        return variables
            .Where(variable => !string.IsNullOrWhiteSpace(variable.DatasetName) &&
                               !string.IsNullOrWhiteSpace(variable.VariableName))
            .GroupBy(variable => $"{variable.DatasetName}\u001f{variable.VariableName}", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Id, StringComparer.OrdinalIgnoreCase);
    }

    private static List<WhereClause> BuildWhereClauses(ValueLevel valueLevel, IReadOnlyDictionary<string, int> variableIdByKey)
    {
        var clauses = ParseWhereClause(valueLevel.WhereClause);
        if (clauses.Count == 0)
            return [];

        foreach (var clause in clauses)
        {
            clause.ValueLevelId = valueLevel.Id;
            clause.VariableId = GetVariableId(variableIdByKey, valueLevel.Dataset, clause.Variable);
        }

        return clauses;
    }

    private sealed class VariableKeyRow
    {
        public int Id { get; set; }

        public string? DatasetName { get; set; }

        public string? VariableName { get; set; }
    }

    private static int GetVariableId(
        IReadOnlyDictionary<string, int> variableIdByKey,
        string? datasetName,
        string? variableName) =>
        variableIdByKey.GetValueOrDefault($"{datasetName}\u001f{variableName}", 0);

    private static List<WhereClause> ParseWhereClause(string? expression)
    {
        if (string.IsNullOrWhiteSpace(expression))
            return [];

        List<WhereClause> clauses = [];
        foreach (var part in Regex.Split(expression.Trim(), @"\s+AND\s+", RegexOptions.IgnoreCase))
        {
            var match = Regex.Match(part.Trim(),
                @"^(?<variable>(?:[A-Za-z_][A-Za-z0-9_]*\.)?[A-Za-z_][A-Za-z0-9_]*)\s+(?<comparator>EQ|NE|LT|LE|GT|GE|IN|NOT\s*IN|IS\s+NOT\s+NULL|IS\s+NULL|=|!=|<=|<|>=|>)\s*(?<values>.*)$",
                RegexOptions.IgnoreCase);
            if (!match.Success)
                continue;

            clauses.Add(new WhereClause
            {
                Variable = match.Groups["variable"].Value.Split('.').Last(),
                Comparator = match.Groups["comparator"].Value,
                Values = UnwrapOuterParentheses(match.Groups["values"].Value.Trim())
            });
        }

        return clauses;
    }

    private static string UnwrapOuterParentheses(string value) =>
        value.Length >= 2 && value[0] == '(' && value[^1] == ')' ? value[1..^1].Trim() : value;

    private static async Task InsertIfAnyAsync<T>(ISqlSugarClient projectDb, List<T> entities)
        where T : class, new()
    {
        if (entities.Count == 0)
            return;

        await projectDb.Insertable(entities).ExecuteCommandAsync();
    }

    private static void AppendDuplicateWarnings<T>(
        List<string> warnings,
        IReadOnlyList<T> items,
        Func<T, string?> keySelector,
        string sheetName,
        string columnName)
    {
        var duplicates = items
            .Select(keySelector)
            .Where(key => !string.IsNullOrWhiteSpace(key))
            .GroupBy(key => key!, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToList();
        if (duplicates.Count > 0)
            warnings.Add($"Duplicated {columnName} found in the {sheetName} sheet: {string.Join(", ", duplicates)}.");
    }

    private static int? NormalizeLength(string? dataType, int? length)
    {
        if (!DataTypesWithLength.Contains(NormalizeDataType(dataType)))
            return null;

        return length;
    }

    private static int? NormalizeSignificantDigits(string? dataType, int? digits) =>
        NormalizeDataType(dataType) == "float" ? digits : null;

    private static string? NormalizeFormat(string? format)
    {
        if (string.IsNullOrWhiteSpace(format))
            return null;

        var normalized = format.Trim();
        return FormatPattern.IsMatch(normalized) ? null : format;
    }

    private static string NormalizeDataType(string? dataType) =>
        string.IsNullOrWhiteSpace(dataType)
            ? string.Empty
            : dataType.Trim().ToLowerInvariant().Replace(" ", string.Empty);

    private static IEnumerable<ExcelRow> DataRows(IXLWorksheet worksheet, int columnCount)
    {
        var lastRow = worksheet.LastRowUsed()?.RowNumber() ?? 1;
        for (var rowNumber = 2; rowNumber <= lastRow; rowNumber++)
        {
            var row = worksheet.Row(rowNumber);
            if (row.IsEmpty())
                continue;

            yield return new ExcelRow(row, columnCount);
        }
    }

    private readonly struct ExcelRow(IXLRow row, int columnCount)
    {
        public string? Text(int columnIndex) =>
            columnIndex >= columnCount ? null : Trimmed(row.Cell(columnIndex + 1).GetFormattedString());

        public int? Number(int columnIndex)
        {
            if (columnIndex >= columnCount)
                return null;

            var cell = row.Cell(columnIndex + 1);
            if (cell.IsEmpty())
                return null;

            if (cell.DataType == XLDataType.Number)
                return (int)Math.Round(cell.GetDouble());

            return int.TryParse(cell.GetFormattedString().Trim(), out var value) ? value : null;
        }

        private static string? Trimmed(string value) =>
            string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
