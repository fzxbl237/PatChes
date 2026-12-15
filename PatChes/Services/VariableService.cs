using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using PatChes.Extensions;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Models.Enums;
using PatChes.Models.Settings;
using PatChes.Services.Interface;
using SqlSugar;

namespace PatChes.Services;

public class VariableService(ISqlSugarClient sqlSugar, ICurrentProjectService currentProjectService) : IVariableService
{
    private static readonly HashSet<string> ImportableCoreValues = new(StringComparer.Ordinal)
    {
        "Expected",
        "Required",
        "Permissible",
        "Model Permissible"
    };

    private (int ProjectId, CdiscDataType DataType) GetCurrentProjectContext()
    {
        var projectId = currentProjectService.CurrentProject?.Id ?? 0;
        var dataType = currentProjectService.CdiscDataType;
        return (projectId, dataType);
    }

    public Task<List<VariableDto>> GetAllVariableDtosAsync() => GetVariableDtosAsync(excludeErrors: false);

    public Task<List<VariableDto>> GetAllVariableDtosWithoutErrorAsync() => GetVariableDtosAsync(excludeErrors: true);

    private async Task<List<VariableDto>> GetVariableDtosAsync(bool excludeErrors)
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        // Keep the project connection and transaction, but bypass SqlSugar's reflection-heavy AOT binder.
        // Includes uses the related primary key and materializes nullable integer FKs as zero.
        var sql = """
            SELECT v.Id, v.ProjectId, v.CdiscDataType, v.DatasetId, v.[Order],
                   v.DatasetName, v.VariableName, v.Label, v.DataType, v.Length, v.SignificantDigits,
                   v.Format, v.Mandatory, v.AssignedValue, v.CodeListId, v.CodeListUniqueId,
                   v.Common, v.Origin, v.Source, v.Pages, v.MethodId, v.MethodUniqueId,
                   v.DictionaryId, v.DictionaryUniqueId, v.Predecessor, v.Role, v.HasNoData,
                   v.CommentId, v.CommentUniqueId, v.Core, v.DefaultCodeList, v.DeveloperNotes, v.HasErrors,
                   c.Id AS CommentRowId, c.UniqueId, c.Description, c.DocumentId, c.DocumentUniqueId,
                   c.Pages, c.HasErrors, c.CdiscDataType, c.ProjectId,
                   m.Id AS MethodRowId, m.UniqueId, m.Name, m.Type, m.Description, m.ExpressionContext,
                   m.ExpressionCode, m.Pages, m.DocumentId, m.DocumentUniqueId, m.HasErrors,
                   m.HasUniqueIdDuplicate, m.HasNameDuplicate, m.CdiscDataType, m.ProjectId,
                   l.Id AS CodeListRowId, l.UniqueId, l.CodeListRef, l.Name, l.Code, l.Type, l.Terminology,
                   l.CommentId, l.CommentUniqueId, l.DeveloperNotes, l.HasErrors, l.CdiscDataType, l.ProjectId,
                   d.Id AS DictionaryRowId, d.UniqueId, d.Name, d.DataType, d.DictionaryName, d.Version,
                   d.HasErrors, d.CdiscDataType, d.ProjectId
            FROM [Variable] AS v
            LEFT JOIN [Comment] AS c ON c.Id = COALESCE(v.CommentId, 0)
            LEFT JOIN [Method] AS m ON m.Id = COALESCE(v.MethodId, 0)
            LEFT JOIN [CodeList] AS l ON l.Id = COALESCE(v.CodeListId, 0)
            LEFT JOIN [Dictionary] AS d ON d.Id = COALESCE(v.DictionaryId, 0)
            WHERE v.ProjectId = @projectId AND v.CdiscDataType = @dataType
            """;
        if (excludeErrors)
            sql += " AND v.HasErrors = 0";

        using var reader = await sqlSugar.AsTenant().GetConnectionScope("project").Ado.GetDataReaderAsync(sql,
            new SugarParameter("@projectId", projectId), new SugarParameter("@dataType", (int)dataType));

        // Each related row starts at its aliased primary key; the reader methods follow the SELECT order.
        var commentColumn = reader.GetOrdinal("CommentRowId");
        var methodColumn = reader.GetOrdinal("MethodRowId");
        var codeListColumn = reader.GetOrdinal("CodeListRowId");
        var dictionaryColumn = reader.GetOrdinal("DictionaryRowId");

        // Like Includes, reuse related objects within a query, not across refreshes.
        var comments = new Dictionary<int, Comment>();
        var methods = new Dictionary<int, Method>();
        var codeLists = new Dictionary<int, CodeList>();
        var dictionaries = new Dictionary<int, Models.Dictionary>();
        var variables = new List<VariableDto>();
        while (reader.Read())
        {
            variables.Add(new VariableDto
            {
                Id = reader.GetInt32(0),
                ProjectId = reader.GetInt32(1),
                CdiscDataType = (CdiscDataType)reader.GetInt32(2),
                DatasetId = GetInt32OrNull(reader, 3) ?? 0,
                Order = GetInt32OrNull(reader, 4) ?? 0,
                DatasetName = GetStringOrNull(reader, 5),
                VariableName = GetStringOrNull(reader, 6),
                Label = GetStringOrNull(reader, 7),
                DataType = GetStringOrNull(reader, 8),
                Length = GetInt32OrNull(reader, 9),
                SignificantDigits = GetInt32OrNull(reader, 10),
                Format = GetStringOrNull(reader, 11),
                Mandatory = GetStringOrNull(reader, 12),
                AssignedValue = GetStringOrNull(reader, 13),
                CodeListId = GetInt32OrNull(reader, 14) ?? 0,
                CodeListUniqueId = GetStringOrNull(reader, 15),
                Common = GetStringOrNull(reader, 16),
                Origin = GetStringOrNull(reader, 17),
                Source = GetStringOrNull(reader, 18),
                Pages = GetStringOrNull(reader, 19),
                MethodId = GetInt32OrNull(reader, 20) ?? 0,
                MethodUniqueId = GetStringOrNull(reader, 21),
                DictionaryId = GetInt32OrNull(reader, 22) ?? 0,
                DictionaryUniqueId = GetStringOrNull(reader, 23),
                Predecessor = GetStringOrNull(reader, 24),
                Role = GetStringOrNull(reader, 25),
                HasNoData = GetStringOrNull(reader, 26),
                CommentId = GetInt32OrNull(reader, 27) ?? 0,
                CommentUniqueId = GetStringOrNull(reader, 28),
                Core = GetStringOrNull(reader, 29),
                DefaultCodeList = GetStringOrNull(reader, 30),
                DeveloperNotes = GetStringOrNull(reader, 31),
                HasErrors = GetBooleanOrDefault(reader, 32),
                Comment = ReadRelated(reader, commentColumn, comments, ReadComment),
                Method = ReadRelated(reader, methodColumn, methods, ReadMethod),
                CodeList = ReadRelated(reader, codeListColumn, codeLists, ReadCodeList),
                Dictionary = ReadRelated(reader, dictionaryColumn, dictionaries, ReadDictionary)
            });
        }

        return variables;
    }

    // Shared by Define navigation readers. Use the scoped connection so reads see any active transaction.
    internal static async Task<IDataReader> OpenProjectMetadataReaderAsync(ISqlSugarClient client, string sql,
        int projectId, CdiscDataType dataType) =>
        await client.AsTenant().GetConnectionScope("project").Ado.GetDataReaderAsync(sql,
            new SugarParameter("@projectId", projectId), new SugarParameter("@dataType", (int)dataType));

    internal const string CommentColumns = """
        c.Id AS CommentRowId, c.UniqueId, c.Description, c.DocumentId, c.DocumentUniqueId,
        c.Pages, c.HasErrors, c.CdiscDataType, c.ProjectId
        """;

    internal const string CodeListColumns = """
        l.Id AS CodeListRowId, l.UniqueId, l.CodeListRef, l.Name, l.Code, l.Type, l.Terminology,
        l.CommentId, l.CommentUniqueId, l.DeveloperNotes, l.HasErrors, l.CdiscDataType, l.ProjectId
        """;

    // Like Includes, reuse related objects within a query, not across refreshes.
    internal static T? ReadRelated<T>(IDataRecord row, int start, Dictionary<int, T> items,
        Func<IDataRecord, int, int, T> map) where T : class
    {
        if (row.IsDBNull(start))
            return null;

        var id = row.GetInt32(start);
        if (!items.TryGetValue(id, out var item))
            items.Add(id, item = map(row, start, id));
        return item;
    }

    internal static string? GetStringOrNull(IDataRecord row, int index) => row.IsDBNull(index) ? null : row.GetString(index);
    internal static int? GetInt32OrNull(IDataRecord row, int index) => row.IsDBNull(index) ? null : row.GetInt32(index);
    internal static bool GetBooleanOrDefault(IDataRecord row, int index) => !row.IsDBNull(index) && row.GetBoolean(index);

    internal static Comment ReadComment(IDataRecord row, int start, int id) => new()
    {
        Id = id,
        UniqueId = GetStringOrNull(row, start + 1),
        Description = GetStringOrNull(row, start + 2),
        DocumentId = GetInt32OrNull(row, start + 3) ?? 0,
        DocumentUniqueId = GetStringOrNull(row, start + 4),
        Pages = GetStringOrNull(row, start + 5),
        HasErrors = GetBooleanOrDefault(row, start + 6),
        CdiscDataType = (CdiscDataType)(GetInt32OrNull(row, start + 7) ?? 0),
        ProjectId = GetInt32OrNull(row, start + 8) ?? 0
    };

    internal static Method ReadMethod(IDataRecord row, int start, int id) => new()
    {
        Id = id,
        UniqueId = GetStringOrNull(row, start + 1),
        Name = GetStringOrNull(row, start + 2),
        Type = GetStringOrNull(row, start + 3),
        Description = GetStringOrNull(row, start + 4),
        ExpressionContext = GetStringOrNull(row, start + 5),
        ExpressionCode = GetStringOrNull(row, start + 6),
        Pages = GetStringOrNull(row, start + 7),
        DocumentId = GetInt32OrNull(row, start + 8) ?? 0,
        DocumentUniqueId = GetStringOrNull(row, start + 9),
        HasErrors = GetBooleanOrDefault(row, start + 10),
        IsUniqueIdDuplicate = GetBooleanOrDefault(row, start + 11),
        HasNameDuplicate = GetBooleanOrDefault(row, start + 12),
        CdiscDataType = (CdiscDataType)(GetInt32OrNull(row, start + 13) ?? 0),
        ProjectId = GetInt32OrNull(row, start + 14) ?? 0
    };

    internal static CodeList ReadCodeList(IDataRecord row, int start, int id) => new()
    {
        Id = id,
        UniqueId = GetStringOrNull(row, start + 1),
        CodeListRef = GetStringOrNull(row, start + 2),
        Name = GetStringOrNull(row, start + 3),
        Code = GetStringOrNull(row, start + 4),
        Type = GetStringOrNull(row, start + 5),
        Terminology = GetStringOrNull(row, start + 6),
        CommentId = GetInt32OrNull(row, start + 7) ?? 0,
        CommentUniqueId = GetStringOrNull(row, start + 8),
        DeveloperNotes = GetStringOrNull(row, start + 9),
        HasErrors = GetBooleanOrDefault(row, start + 10),
        CdiscDataType = (CdiscDataType)(GetInt32OrNull(row, start + 11) ?? 0),
        ProjectId = GetInt32OrNull(row, start + 12) ?? 0
    };

    internal static Models.Dictionary ReadDictionary(IDataRecord row, int start, int id) => new()
    {
        Id = id,
        UniqueId = GetStringOrNull(row, start + 1),
        Name = GetStringOrNull(row, start + 2),
        DataType = GetStringOrNull(row, start + 3),
        DictionaryName = GetStringOrNull(row, start + 4),
        Version = GetStringOrNull(row, start + 5),
        HasErrors = GetBooleanOrDefault(row, start + 6),
        CdiscDataType = (CdiscDataType)(GetInt32OrNull(row, start + 7) ?? 0),
        ProjectId = GetInt32OrNull(row, start + 8) ?? 0
    };

    public async Task<List<Variable>> GetAllVariablesWithoutErrorAsync()
    {
        var (currentProjectId, currentDataType) = GetCurrentProjectContext();
        return await sqlSugar.Queryable<Variable>()
            .Includes(o=>o.Comment)
            .Includes(o=>o.Method)
            .Includes(o=>o.CodeList)
            .Includes(o=>o.Dictionary)
            .Where(x => x.ProjectId == currentProjectId && x.CdiscDataType == currentDataType && !x.HasErrors).ToListAsync();
    }

    public async Task<List<Variable>> GetAllVariablesByDatasetIdAsync(int datasetId)
    {
        var (currentProjectId, currentDataType) = GetCurrentProjectContext();
        return await sqlSugar.Queryable<Variable>()
            .Includes(o=>o.Comment)
            .Includes(o=>o.Method)
            .Includes(o=>o.CodeList)
            .Includes(o=>o.Dictionary)
            .Where(x => x.ProjectId == currentProjectId && x.CdiscDataType == currentDataType && x.DatasetId == datasetId)
            .ToListAsync();
    }

    public async Task<List<Variable>> GetAllVariablesByDatasetIdWithoutErrorAsync(int datasetId)
    {
        var (currentProjectId, currentDataType) = GetCurrentProjectContext();
        return await sqlSugar.Queryable<Variable>()
            .Includes(o=>o.Comment)
            .Includes(o=>o.Method)
            .Includes(o=>o.CodeList)
            .Includes(o=>o.Dictionary)
            .Where(x => x.ProjectId == currentProjectId && x.CdiscDataType == currentDataType && x.DatasetId == datasetId && !x.HasErrors).ToListAsync();
    }
    
    public async Task<Variable?> GetVariableByDatasetIdAndVariableNameWithoutError(int datasetId, string? variableName)
    {
        var (currentProjectId, currentDataType) = GetCurrentProjectContext();
        return await sqlSugar.Queryable<Variable>()
            .Includes(o=>o.Comment)
            .Includes(o=>o.Method)
            .Includes(o=>o.CodeList,cl=>cl.Terms)
            .Includes(o=>o.Dictionary)
            .Where(x => x.ProjectId == currentProjectId && x.CdiscDataType == currentDataType && x.DatasetId == datasetId && x.VariableName == variableName && !x.HasErrors)
            .FirstAsync();
    }

    public async Task<Variable?> GetStandardVariableByDatasetAndVariableNameAsync(string? datasetName, string? variableName, CdiscDataType cdiscDataType)
    {
        if (string.IsNullOrWhiteSpace(datasetName) || string.IsNullOrWhiteSpace(variableName))
            return null;

        var standardDatasetName = ResolveStandardDatasetName(datasetName);
        return await sqlSugar.AsTenant().QueryableWithAttr<VariableTemplate>()
            .Where(x =>
                        x.CdiscDataType == cdiscDataType &&
                        x.DatasetName == standardDatasetName &&
                        x.VariableName == variableName)
            .Select<Variable>()
            .FirstAsync();
    }

    public async Task<List<VariableDto>> GetAvailableVariablesAsync(string? datasetName)
    {
        if (string.IsNullOrWhiteSpace(datasetName)) return [];

        var projectId = currentProjectService.CurrentProject?.Id ?? 0;
        var dataType = currentProjectService.CdiscDataType;
        var standardDatasetName = ResolveStandardDatasetName(datasetName);

        var existingVariableNames = await sqlSugar.Queryable<Variable>()
            .Where(o => o.ProjectId == projectId &&
                        o.CdiscDataType == dataType &&
                        o.DatasetName == datasetName &&
                        !string.IsNullOrWhiteSpace(o.VariableName))
            .Select(o => o.VariableName)
            .ToListAsync();

        var list = await sqlSugar.AsTenant().QueryableWithAttr<VariableTemplate>()
            .Where(o => o.CdiscDataType == dataType &&
                        o.DatasetName == standardDatasetName &&
                        !string.IsNullOrWhiteSpace(o.VariableName) &&
                        !existingVariableNames.Contains(o.VariableName))
            .Select<VariableDto>()
            .ToListAsync();

        return list;
    }

    private static string ResolveStandardDatasetName(string datasetName) =>
        datasetName.StartsWith("SUPP", StringComparison.OrdinalIgnoreCase)
            ? "SUPPQUAL"
            : datasetName;

    public async Task<IReadOnlyDictionary<TemplateVariableKey, TemplateVariableDefinition>>
        GetTemplateVariableDefinitionsAsync(CdiscDataType cdiscDataType)
    {
        const string sql = """
            SELECT DatasetName, VariableName, Label, Core
            FROM [template_variable]
            WHERE CdiscDataType = @dataType AND DatasetName IS NOT NULL AND VariableName IS NOT NULL
            """;
        var templates = new List<(string DatasetName, string VariableName, string? Label, string? Core)>();
        using (var reader = await sqlSugar.AsTenant().GetConnectionScope("setting").Ado.GetDataReaderAsync(sql,
                   new SugarParameter("@dataType", (int)cdiscDataType)))
        {
            while (reader.Read())
                templates.Add((reader.GetString(0), reader.GetString(1), GetStringOrNull(reader, 2), GetStringOrNull(reader, 3)));
        }

        return templates
            .Where(template =>
                !string.IsNullOrWhiteSpace(template.DatasetName) &&
                !string.IsNullOrWhiteSpace(template.VariableName))
            .GroupBy(template => new TemplateVariableKey(
                template.DatasetName.Trim().ToUpperInvariant(),
                template.VariableName.Trim().ToUpperInvariant()))
            .ToDictionary(
                group => group.Key,
                group => new TemplateVariableDefinition(
                    group.Select(template => template.Label?.Trim())
                        .Where(label => !string.IsNullOrWhiteSpace(label))
                        .OrderBy(label => label, StringComparer.Ordinal)
                        .FirstOrDefault(),
                    group.Select(template => template.Core?.Trim() ?? string.Empty)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(core => core, StringComparer.OrdinalIgnoreCase)
                        .ToArray()));
    }

    public async Task<List<VariableTemplate>> GetAvailableSettingVariableTemplatesAsync()
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        if (projectId == 0)
            return [];

        var datasets = await sqlSugar.Queryable<Dataset>()
            .Where(dataset => dataset.ProjectId == projectId && dataset.CdiscDataType == dataType)
            .Select(dataset => new { dataset.Id, dataset.Name })
            .ToListAsync();
        var datasetIdsByName = datasets
            .Where(dataset => !string.IsNullOrWhiteSpace(dataset.Name))
            .ToDictionary(dataset => dataset.Name!, dataset => dataset.Id);
        if (datasetIdsByName.Count == 0)
            return [];

        var existingKeys = (await sqlSugar.Queryable<Variable>()
                .Where(variable => variable.ProjectId == projectId && variable.CdiscDataType == dataType)
                .Select(variable => new { variable.DatasetName, variable.VariableName })
                .ToListAsync())
            .Where(variable => !string.IsNullOrWhiteSpace(variable.DatasetName) && !string.IsNullOrWhiteSpace(variable.VariableName))
            .Select(variable => $"{variable.DatasetName}\u001f{variable.VariableName}")
            .ToHashSet();

        var templates = await sqlSugar.AsTenant().QueryableWithAttr<VariableTemplate>()
            .Where(template => template.CdiscDataType == dataType &&
                               template.DatasetName != null &&
                               datasetIdsByName.Keys.Contains(template.DatasetName) &&
                               template.VariableName != null)
            .ToListAsync();

        return templates
            .Where(template => ImportableCoreValues.Contains(template.Core ?? string.Empty) &&
                               !existingKeys.Contains($"{template.DatasetName}\u001f{template.VariableName}"))
            .OrderBy(template => template.DatasetName)
            .ThenBy(template => template.Order)
            .ThenBy(template => template.VariableName)
            .ToList();
    }

    public async Task<int> ImportSettingVariablesAsync(IReadOnlyList<int> templateVariableIds)
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        var templateIds = templateVariableIds.Distinct().Where(id => id > 0).ToList();
        if (projectId == 0 || templateIds.Count == 0)
            return 0;

        var datasets = await sqlSugar.Queryable<Dataset>()
            .Where(dataset => dataset.ProjectId == projectId && dataset.CdiscDataType == dataType)
            .Select(dataset => new { dataset.Id, dataset.Name })
            .ToListAsync();
        var datasetIdsByName = datasets
            .Where(dataset => !string.IsNullOrWhiteSpace(dataset.Name))
            .ToDictionary(dataset => dataset.Name!, dataset => dataset.Id);

        var existingKeys = (await sqlSugar.Queryable<Variable>()
                .Where(variable => variable.ProjectId == projectId && variable.CdiscDataType == dataType)
                .Select(variable => new { variable.DatasetName, variable.VariableName })
                .ToListAsync())
            .Where(variable => !string.IsNullOrWhiteSpace(variable.DatasetName) && !string.IsNullOrWhiteSpace(variable.VariableName))
            .Select(variable => $"{variable.DatasetName}\u001f{variable.VariableName}")
            .ToHashSet();

        var templates = await sqlSugar.AsTenant().QueryableWithAttr<VariableTemplate>()
            .Where(template => templateIds.Contains(template.Id) && template.CdiscDataType == dataType)
            .ToListAsync();
        var variables = templates
            .Where(template => ImportableCoreValues.Contains(template.Core ?? string.Empty) &&
                               !string.IsNullOrWhiteSpace(template.DatasetName) &&
                               !string.IsNullOrWhiteSpace(template.VariableName) &&
                               datasetIdsByName.ContainsKey(template.DatasetName) &&
                               !existingKeys.Contains($"{template.DatasetName}\u001f{template.VariableName}"))
            .Select(template => new Variable
            {
                Order = template.Order,
                DatasetName = template.DatasetName,
                DatasetId = datasetIdsByName[template.DatasetName!],
                VariableName = template.VariableName,
                Label = template.Label,
                DataType = template.DataType,
                Mandatory = template.Mandatory,
                Role = template.Role,
                Core = template.Core,
                ProjectId = projectId,
                CdiscDataType = dataType
            })
            .ToList();
        if (variables.Count == 0)
            return 0;

        return await sqlSugar.Insertable(variables).ExecuteCommandAsync();
    }

    public async Task<List<Variable>> LinkMethodToMatchingVariablesAsync(Method method, string matchMode, string matchText)
    {
        if (method.Id == 0 || string.IsNullOrWhiteSpace(method.UniqueId) || string.IsNullOrWhiteSpace(matchText))
            return [];

        var (projectId, dataType) = GetCurrentProjectContext();
        var variables = await sqlSugar.Queryable<Variable>()
            .Where(variable => variable.ProjectId == projectId &&
                               variable.CdiscDataType == dataType &&
                               variable.MethodId == 0 &&
                               !string.IsNullOrWhiteSpace(variable.VariableName))
            .ToListAsync();

        var comparison = StringComparison.OrdinalIgnoreCase;
        var matchedVariables = variables.Where(variable => matchMode switch
        {
            "Start With" => variable.VariableName!.StartsWith(matchText, comparison),
            "End With" => variable.VariableName!.EndsWith(matchText, comparison),
            "Equal" => string.Equals(variable.VariableName, matchText, comparison),
            _ => variable.VariableName!.Contains(matchText, comparison)
        }).ToList();

        foreach (var variable in matchedVariables)
        {
            variable.MethodId = method.Id;
            variable.MethodUniqueId = method.UniqueId;
            variable.Method = method;
        }

        if (matchedVariables.Count > 0)
        {
            await sqlSugar.Utilities.PageEachAsync(matchedVariables, 200, async page =>
            {
                await sqlSugar.Updateable(page).ExecuteCommandAsync();
            });
        }

        return matchedVariables;
    }

    public async Task<int> AssignMethodToVariablesAsync(int methodId, string methodUniqueId, IReadOnlyList<int> variableIds)
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        var ids = variableIds.Distinct().Where(id => id > 0).ToList();
        if (methodId == 0 || string.IsNullOrWhiteSpace(methodUniqueId) || projectId == 0 || ids.Count == 0)
            return 0;

        return await sqlSugar.Updateable<Variable>()
            .SetColumns(variable => new Variable
            {
                MethodId = methodId,
                MethodUniqueId = methodUniqueId
            })
            .Where(variable => ids.Contains(variable.Id) &&
                               variable.ProjectId == projectId &&
                               variable.CdiscDataType == dataType &&
                               variable.MethodId == 0)
            .ExecuteCommandAsync();
    }

    public async Task<int> AssignCommentToVariablesAsync(int commentId, string commentUniqueId, IReadOnlyList<int> variableIds)
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        var ids = variableIds.Distinct().Where(id => id > 0).ToList();
        if (commentId == 0 || string.IsNullOrWhiteSpace(commentUniqueId) || projectId == 0 || ids.Count == 0)
            return 0;

        return await sqlSugar.Updateable<Variable>()
            .SetColumns(variable => new Variable
            {
                CommentId = commentId,
                CommentUniqueId = commentUniqueId
            })
            .Where(variable => ids.Contains(variable.Id) &&
                               variable.ProjectId == projectId &&
                               variable.CdiscDataType == dataType &&
                               variable.CommentId == 0)
            .ExecuteCommandAsync();
    }

    public async Task<VariableDto> InsertVariableAsync(VariableDto variableDto)
    {
        var variable = variableDto.ToEntity();
        var entity = await sqlSugar.Insertable(variable).ExecuteReturnEntityAsync();
        return entity.ToDto();
    }

    public async Task<int> UpdateVariableAsync(VariableDto variableDto)
    {
        var variable = variableDto.ToEntity();
        return await sqlSugar.Updateable(variable).ExecuteCommandAsync();
    }

    public async Task<int> SaveVariablesAsync(IReadOnlyList<VariableDto> variableDtos)
    {
        if (variableDtos.Count == 0)
            return 1;

        var columns = new[]
        {
            "Order", "DatasetId", "DatasetName", "VariableName", "Label", "DataType", "Length",
            "SignificantDigits", "Format", "Mandatory", "AssignedValue", "CodeListId", "CodeListUniqueId",
            "Common", "Origin", "Source", "Pages", "MethodId", "MethodUniqueId", "DictionaryId",
            "DictionaryUniqueId", "Predecessor", "Role", "HasNoData", "CommentId", "CommentUniqueId",
            "Core", "DefaultCodeList", "DeveloperNotes", "HasErrors"
        };
        await SqliteMetadataBatchSave.SaveAsync(
            sqlSugar, currentProjectService, "Variable", variableDtos, columns,
            static row =>
            [
                row.Order, row.DatasetId, row.DatasetName, row.VariableName, row.Label, row.DataType, row.Length,
                row.SignificantDigits, row.Format, row.Mandatory, row.AssignedValue, row.CodeListId,
                row.CodeListUniqueId, row.Common, row.Origin, row.Source, row.Pages, row.MethodId,
                row.MethodUniqueId, row.DictionaryId, row.DictionaryUniqueId, row.Predecessor, row.Role,
                row.HasNoData, row.CommentId, row.CommentUniqueId, row.Core, row.DefaultCodeList,
                row.DeveloperNotes, row.HasErrors
            ]);
        return 1;
    }

    public async Task<int> DeleteVariableAsync(VariableDto variable)
    {
        return await DeleteVariablesAsync([variable]);
    }

    public async Task<int> DeleteVariablesAsync(IReadOnlyList<VariableDto> variables)
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        var ids = ReferenceDeletionBatch.NormalizeIds(variables
            .Where(variable => variable.CdiscDataType == dataType &&
                               (variable.ProjectId == 0 || variable.ProjectId == projectId))
            .Select(variable => variable.Id));
        if (projectId <= 0 || ids.Count == 0)
            return 0;

        return await ReferenceDeletionBatch.ExecuteInProjectTransactionAsync(sqlSugar, async projectDb =>
        {
            var deleted = 0;
            foreach (var batch in ReferenceDeletionBatch.ChunkIds(ids))
            {
                var validIds = await projectDb.Queryable<Variable>()
                    .Where(variable => variable.ProjectId == projectId && variable.CdiscDataType == dataType &&
                                       batch.Contains(variable.Id))
                    .Select(variable => variable.Id)
                    .ToListAsync();
                if (validIds.Count == 0)
                    continue;

                await projectDb.Deleteable<Issue>()
                    .Where(issue => issue.ProjectId == projectId && issue.CdiscDataType == dataType &&
                                    (issue.EntityType == nameof(VariableDto) || issue.EntityType == nameof(Variable)) &&
                                    validIds.Contains(issue.EntityId))
                    .ExecuteCommandAsync();
                deleted += await projectDb.Deleteable<Variable>()
                    .Where(variable => variable.ProjectId == projectId && variable.CdiscDataType == dataType &&
                                       validIds.Contains(variable.Id))
                    .ExecuteCommandAsync();
            }
            return deleted;
        });
    }
}