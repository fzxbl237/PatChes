using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using PatChes.Extensions;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Models.Enums;
using PatChes.Models.Settings;
using PatChes.Services.Interface;
using SqlSugar;
using static PatChes.Services.DocumentService;
using static PatChes.Services.VariableService;

namespace PatChes.Services;

public class MethodService(ISqlSugarClient sqlSugar, IIssueService issueService, ICurrentProjectService currentProjectService, ILookupStore lookupStore, IVariableService variableService) : IMethodService
{
    private (int ProjectId, CdiscDataType DataType) GetCurrentProjectContext()
    {
        var projectId = currentProjectService.CurrentProject?.Id ?? 0;
        var dataType = currentProjectService.CdiscDataType;
        return (projectId, dataType);
    }

    public async Task<List<MethodDto>> GetAllMethodDtosAsync()
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        const string sql = $"""
            SELECT m.Id, m.UniqueId, m.Name, m.Type, m.Description, m.ExpressionContext,
                   m.ExpressionCode, m.Pages, m.DocumentId, m.DocumentUniqueId, m.HasErrors,
                   m.HasUniqueIdDuplicate, m.HasNameDuplicate, m.CdiscDataType, m.ProjectId,
                   {DocumentColumns}
            FROM [Method] AS m
            LEFT JOIN [Document] AS d ON d.Id = COALESCE(m.DocumentId, 0)
            WHERE m.ProjectId = @projectId AND m.CdiscDataType = @dataType
            ORDER BY m.Id
            """;
        var dtos = new List<MethodDto>();
        using (var reader = await OpenProjectMetadataReaderAsync(sqlSugar, sql, projectId, dataType))
        {
            var documents = new Dictionary<int, Document>();
            var documentColumn = reader.GetOrdinal("DocumentRowId");
            while (reader.Read())
            {
                dtos.Add(new MethodDto
                {
                    Id = reader.GetInt32(0),
                    UniqueId = GetStringOrNull(reader, 1),
                    Name = GetStringOrNull(reader, 2),
                    Type = GetStringOrNull(reader, 3),
                    Description = GetStringOrNull(reader, 4),
                    ExpressionContext = GetStringOrNull(reader, 5),
                    ExpressionCode = GetStringOrNull(reader, 6),
                    Pages = GetStringOrNull(reader, 7),
                    DocumentId = GetInt32OrNull(reader, 8) ?? 0,
                    DocumentUniqueId = GetStringOrNull(reader, 9),
                    HasErrors = GetBooleanOrDefault(reader, 10),
                    IsUniqueIdDuplicate = GetBooleanOrDefault(reader, 11),
                    HasNameDuplicate = GetBooleanOrDefault(reader, 12),
                    CdiscDataType = (CdiscDataType)reader.GetInt32(13),
                    ProjectId = reader.GetInt32(14),
                    Document = ReadRelated(reader, documentColumn, documents, ReadDocument)
                });
            }
        }
        await issueService.RestoreErrorsAsync(dtos, nameof(MethodDto), static dto => dto.Id);
        return dtos;
    }

    public async Task<List<MethodDto>> GetAllMethodDtosWithoutErrorAsync()
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        return await sqlSugar.Queryable<Method>()
            .Includes(o=>o.Document)
            .Where(x => x.ProjectId == projectId && x.CdiscDataType==dataType && !x.HasErrors)
            .Select(o => new MethodDto
            {
                Document = o.Document
            }, true)
            .ToListAsync();
    }

    public async Task<Dictionary<string, MethodDto>> GetAllMethodDtosWithoutErrorDictionaryAsync()
    {
        var methods = await GetAllMethodDtosWithoutErrorAsync();
        return methods.ToUniqueDictionary(o => o.UniqueId);
    }

    public async Task<List<Method>> GetAllMethodsWithoutErrorAsync()
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        return await sqlSugar.Queryable<Method>()
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == dataType && !x.HasErrors)
            .ToListAsync();
    }

    public async Task<bool> MethodExistsAsync(string methodUniqueId)
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        return await sqlSugar.Queryable<Method>().AnyAsync(x =>
            x.ProjectId == projectId && x.CdiscDataType == dataType && x.UniqueId == methodUniqueId);
    }

    public async Task<Dictionary<string, string>> ConfirmMethodReferenceAsync(MethodDto methodDto)
    {
        var references = new Dictionary<string, string>();
        var variables = await sqlSugar.Queryable<Variable>()
            .Where(x => x.ProjectId == methodDto.ProjectId && x.CdiscDataType == methodDto.CdiscDataType && x.MethodId == methodDto.Id)
            .Select(x => $"{x.DatasetName}.{x.VariableName}")
            .ToListAsync();
        var valueLevels = await sqlSugar.Queryable<ValueLevel>()
            .Where(x => x.ProjectId == methodDto.ProjectId && x.CdiscDataType == methodDto.CdiscDataType && x.MethodId == methodDto.Id)
            .Select(x => $"{x.Dataset}.{x.Variable}")
            .ToListAsync();

        if (variables.Count > 0) references.Add("Variables", string.Join(", ", variables));
        if (valueLevels.Count > 0) references.Add("ValueLevels", string.Join(", ", valueLevels));
        return references;
    }

    public async Task<HashSet<int>> GetReferencedMethodIdsAsync()
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        var variableMethodIds = await sqlSugar.Queryable<Variable>()
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == dataType && x.MethodId > 0)
            .Select(x => x.MethodId)
            .Distinct()
            .ToListAsync();
        var valueLevelMethodIds = await sqlSugar.Queryable<ValueLevel>()
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == dataType && x.MethodId > 0)
            .Select(x => x.MethodId)
            .Distinct()
            .ToListAsync();

        return variableMethodIds.Concat(valueLevelMethodIds).ToHashSet();
    }

    public async Task<int> DeleteMethodAsync(MethodDto methodDto, bool clearReferences = true)
    {
        var deleted = await DeleteMethodsCoreAsync([methodDto], new Dictionary<int, bool> { [methodDto.Id] = clearReferences });
        if (deleted > 0)
            lookupStore.RemoveMethod(methodDto.Id);
        return deleted;
    }

    public async Task<int> DeleteMethodsAsync(IReadOnlyList<MethodDto> methods, IReadOnlyDictionary<int, bool>? clearReferencesById = null)
    {
        var deleted = await DeleteMethodsCoreAsync(methods, clearReferencesById);
        if (deleted > 0)
            await lookupStore.RefreshAsync(LookupKind.Method);
        return deleted;
    }

    private async Task<int> DeleteMethodsCoreAsync(IReadOnlyList<MethodDto> methods, IReadOnlyDictionary<int, bool>? clearReferencesById)
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        var ids = ReferenceDeletionBatch.NormalizeIds(methods
            .Where(method => method.CdiscDataType == dataType && (method.ProjectId == 0 || method.ProjectId == projectId))
            .Select(method => method.Id));
        if (projectId <= 0 || ids.Count == 0)
            return 0;

        var deleted = await ReferenceDeletionBatch.ExecuteInProjectTransactionAsync(sqlSugar, async projectDb =>
        {
            var total = 0;
            foreach (var batch in ReferenceDeletionBatch.ChunkIds(ids))
            {
                var validIds = await projectDb.Queryable<Method>()
                    .Where(method => method.ProjectId == projectId && method.CdiscDataType == dataType && batch.Contains(method.Id))
                    .Select(method => method.Id)
                    .ToListAsync();
                if (validIds.Count == 0)
                    continue;

                var clearIds = validIds.Where(id => ReferenceDeletionBatch.ShouldClearReferences(clearReferencesById, id)).ToList();
                foreach (var referenceBatch in ReferenceDeletionBatch.ChunkIds(clearIds))
                {
                    if (referenceBatch.Count == 0)
                        continue;
                    await projectDb.Updateable<Variable>()
                        .SetColumns(variable => new Variable { MethodId = 0, MethodUniqueId = string.Empty })
                        .Where(variable => variable.ProjectId == projectId && variable.CdiscDataType == dataType &&
                                           referenceBatch.Contains(variable.MethodId))
                        .ExecuteCommandAsync();
                    await projectDb.Updateable<ValueLevel>()
                        .SetColumns(valueLevel => new ValueLevel { MethodId = 0, MethodUniqueId = string.Empty })
                        .Where(valueLevel => valueLevel.ProjectId == projectId && valueLevel.CdiscDataType == dataType &&
                                             referenceBatch.Contains(valueLevel.MethodId))
                        .ExecuteCommandAsync();
                }
                await projectDb.Deleteable<Issue>()
                    .Where(issue => issue.ProjectId == projectId && issue.CdiscDataType == dataType &&
                                    issue.EntityType == nameof(MethodDto) && validIds.Contains(issue.EntityId))
                    .ExecuteCommandAsync();
                total += await projectDb.Deleteable<Method>()
                    .Where(method => method.ProjectId == projectId && method.CdiscDataType == dataType && validIds.Contains(method.Id))
                    .ExecuteCommandAsync();
            }
            return total;
        });

        return deleted;
    }

    public async Task<int> UpdateMethodAsync(MethodDto methodDto)
    {
        var method = methodDto.ToEntity();
        var result = await sqlSugar.Updateable(method).ExecuteCommandAsync();
        lookupStore.UpsertMethod(method);
        return result;
    }

    public async Task<MethodDto> InsertMethodAsync(Method method)
    {
        var entity = await sqlSugar.Insertable(method).ExecuteReturnEntityAsync();
        lookupStore.UpsertMethod(entity);
        return entity.ToDto();
    }

    public async Task<MethodDto> InsertMethodAsync(MethodDto methodDto, bool linkMatchingVariables, string? variableMatchMode, string? variableMatchText)
    {
        var method = methodDto.ToEntity();
        var insertedMethod = await InsertMethodAsync(method);
        if (linkMatchingVariables &&
            !string.IsNullOrWhiteSpace(variableMatchMode) &&
            !string.IsNullOrWhiteSpace(variableMatchText))
        {
            await variableService.LinkMethodToMatchingVariablesAsync(
                insertedMethod.ToEntity(),
                variableMatchMode,
                variableMatchText);
        }

        return insertedMethod;
    }

    public async Task<int> InitializeTemplateMethodsAsync(IReadOnlyCollection<Variable> importedVariables, ISqlSugarClient? db = null)
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        if (projectId == 0 || importedVariables.Count == 0)
            return 0;

        var targetDb = db ?? sqlSugar;
        var projectDb = targetDb.AsTenant().GetConnection("project");
        var settingDb = targetDb.AsTenant().GetConnection("setting");

        var importedKeys = importedVariables
            .Where(variable => !string.IsNullOrWhiteSpace(variable.DatasetName) &&
                               !string.IsNullOrWhiteSpace(variable.VariableName))
            .Select(variable => $"{variable.DatasetName}\u001f{variable.VariableName}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var variableNames = importedVariables
            .Where(variable => !string.IsNullOrWhiteSpace(variable.VariableName))
            .Select(variable => variable.VariableName!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (importedKeys.Count == 0 || variableNames.Count == 0)
            return 0;

        var templates = await settingDb.Queryable<TemplateMethod>()
            .Where(template => template.CdiscDataType == dataType &&
                               template.UniqueId != null &&
                               variableNames.Contains(template.UniqueId))
            .ToListAsync();
        if (templates.Count == 0)
            return 0;

        var templateByUniqueId = templates
            .Where(template => !string.IsNullOrWhiteSpace(template.UniqueId))
            .GroupBy(template => template.UniqueId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var templateUniqueIds = templateByUniqueId.Keys.ToList();

        var variables = (await projectDb.Queryable<Variable>()
                .Where(variable => variable.ProjectId == projectId &&
                                   variable.CdiscDataType == dataType &&
                                   variable.MethodId == 0 &&
                                   variable.VariableName != null &&
                                   templateUniqueIds.Contains(variable.VariableName))
                .ToListAsync())
            .Where(variable => !string.IsNullOrWhiteSpace(variable.DatasetName) &&
                               !string.IsNullOrWhiteSpace(variable.VariableName) &&
                               importedKeys.Contains($"{variable.DatasetName}\u001f{variable.VariableName}"))
            .ToList();
        if (variables.Count == 0)
            return 0;

        var existingMethods = await projectDb.Queryable<Method>()
            .Where(method => method.ProjectId == projectId &&
                             method.CdiscDataType == dataType &&
                             method.UniqueId != null &&
                             templateUniqueIds.Contains(method.UniqueId))
            .ToListAsync();
        var methodsByUniqueId = existingMethods
            .Where(method => !string.IsNullOrWhiteSpace(method.UniqueId))
            .GroupBy(method => method.UniqueId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

        foreach (var template in templateByUniqueId.Values)
        {
            var uniqueId = template.UniqueId!;
            if (methodsByUniqueId.ContainsKey(uniqueId))
                continue;

            var method = await projectDb.Insertable(new Method
            {
                UniqueId = uniqueId,
                Name = template.Name,
                Type = template.Type,
                Description = template.Description,
                ExpressionContext = template.ExpressionContext,
                ExpressionCode = template.ExpressionCode,
                ProjectId = projectId,
                CdiscDataType = dataType
            }).ExecuteReturnEntityAsync();
            methodsByUniqueId[uniqueId] = method;
            lookupStore.UpsertMethod(method);
        }

        foreach (var variable in variables)
        {
            var method = methodsByUniqueId[variable.VariableName!];
            variable.MethodId = method.Id;
            variable.MethodUniqueId = method.UniqueId;
            variable.Method = method;
        }

        await projectDb.Utilities.PageEachAsync(variables, 200, async page =>
        {
            await projectDb.Updateable(page).ExecuteCommandAsync();
        });

        return variables.Count;
    }

    public async Task<int> SaveMethodsAsync(List<MethodDto> methods)
    {
        var columns = new[]
        {
            "UniqueId", "Name", "Type", "Description", "ExpressionContext", "ExpressionCode", "Pages",
            "DocumentId", "DocumentUniqueId", "HasErrors", "HasUniqueIdDuplicate", "HasNameDuplicate"
        };
        var saved = await SqliteMetadataBatchSave.SaveAsync(
            sqlSugar, currentProjectService, "Method", methods, columns,
            static row =>
            [
                row.UniqueId, row.Name, row.Type, row.Description, row.ExpressionContext, row.ExpressionCode,
                row.Pages, row.DocumentId, row.DocumentUniqueId, row.HasErrors, row.IsUniqueIdDuplicate,
                row.HasNameDuplicate
            ],
            issueService: issueService);
        if (saved > 0)
            await lookupStore.RefreshAsync(LookupKind.Method);
        return saved;
    }
}
