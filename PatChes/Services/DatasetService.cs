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
using static PatChes.Services.VariableService;

namespace PatChes.Services;

public class DatasetService(
    SqlSugarScope sqlSugar,
    IIssueService issueService,
    ICurrentProjectService currentProjectService,
    ILookupStore lookupStore) : IDatasetService
{

    public Task<List<DatasetDto>> GetAllDatasetsAsync() => GetDatasetDtosAsync(excludeErrors: false);

    public Task<List<DatasetDto>> GetAllDatasetDtosWithoutErrorAsync() => GetDatasetDtosAsync(excludeErrors: true);

    private async Task<List<DatasetDto>> GetDatasetDtosAsync(bool excludeErrors)
    {
        var sql = $"""
            SELECT a.Id, a.Name, a.Label, a.Class, a.SubClass, a.Structure, a.KeyVariables,
                   a.Standard, a.HasNoData, a.Repeating, a.ReferenceData, a.CommentId, a.CommentUniqueId,
                   a.DeveloperNotes, a.Language, a.IsTemplate, a.HasErrors, a.ProjectId, a.CdiscDataType,
                   {CommentColumns}
            FROM [Dataset] AS a
            LEFT JOIN [Comment] AS c ON c.Id = COALESCE(a.CommentId, 0)
            WHERE a.ProjectId = @projectId AND a.CdiscDataType = @dataType
            """;
        if (excludeErrors)
            sql += " AND a.HasErrors = 0";
        sql += " ORDER BY a.Id";

        var projectId = currentProjectService.CurrentProject?.Id ?? 0;
        var dataType = currentProjectService.CdiscDataType;
        using var reader = await OpenProjectMetadataReaderAsync(sqlSugar, sql, projectId, dataType);
        var comments = new Dictionary<int, Comment>();
        var commentColumn = reader.GetOrdinal("CommentRowId");
        var datasets = new List<DatasetDto>();
        while (reader.Read())
        {
            datasets.Add(new DatasetDto
            {
                Id = reader.GetInt32(0),
                Name = GetStringOrNull(reader, 1),
                Label = GetStringOrNull(reader, 2),
                Class = GetStringOrNull(reader, 3),
                SubClass = GetStringOrNull(reader, 4),
                Structure = GetStringOrNull(reader, 5),
                KeyVariables = GetStringOrNull(reader, 6),
                Standard = GetStringOrNull(reader, 7),
                HasNoData = GetStringOrNull(reader, 8),
                Repeating = GetStringOrNull(reader, 9),
                ReferenceData = GetStringOrNull(reader, 10),
                CommentId = GetInt32OrNull(reader, 11) ?? 0,
                CommentUniqueId = GetStringOrNull(reader, 12),
                DeveloperNotes = GetStringOrNull(reader, 13),
                Language = (Language)(GetInt32OrNull(reader, 14) ?? 0),
                IsTemplate = GetBooleanOrDefault(reader, 15),
                HasErrors = GetBooleanOrDefault(reader, 16),
                ProjectId = reader.GetInt32(17),
                CdiscDataType = (CdiscDataType)reader.GetInt32(18),
                Comment = ReadRelated(reader, commentColumn, comments, ReadComment)
            });
        }
        return datasets;
    }

    public Task<List<Dataset>> GetAllDatasetsWithoutErrorAsync() => GetDatasetsAsync(excludeErrors: true);

    private async Task<List<Dataset>> GetDatasetsAsync(bool excludeErrors)
    {
        var projectId = currentProjectService.CurrentProject?.Id ?? 0;
        var dataType = currentProjectService.CdiscDataType;

        return await sqlSugar.Queryable<Dataset>()
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == dataType)
            .WhereIF(excludeErrors, x => !x.HasErrors)
            .ToListAsync();
    }

    public async Task<List<string?>> GetDatasetNamesAsync()
    {
        var projectId = currentProjectService.CurrentProject?.Id ?? 0;
        var dataType = currentProjectService.CdiscDataType;

        return await sqlSugar.Queryable<Dataset>()
            .Where(o => o.ProjectId == projectId &&
                        o.CdiscDataType == dataType &&
                        !string.IsNullOrWhiteSpace(o.Name))
            .Select(o => o.Name)
            .ToListAsync();
    }

    public async Task<List<Dataset>> GetStandardDatasetsAsync()
    {
        var dataType = currentProjectService.CdiscDataType;
        return await sqlSugar.AsTenant().QueryableWithAttr<DatasetTemplate>()
            .Where(o => o.CdiscDataType == dataType)
            .Select(o => new Dataset
            {
                Name = o.Name,
                Label = o.Label
            })
            .ToListAsync();
    }

    public async Task<List<string?>> GetAvailableDatasetNamesAsync()
    {
        var projectId = currentProjectService.CurrentProject?.Id ?? 0;
        var dataType = currentProjectService.CdiscDataType;

        var existingDatasetNames = await sqlSugar.Queryable<Dataset>()
            .Where(o => o.ProjectId == projectId &&
                        o.CdiscDataType == dataType &&
                        !string.IsNullOrWhiteSpace(o.Name))
            .Select(o => o.Name)
            .ToListAsync();

        return await sqlSugar.AsTenant().QueryableWithAttr<DatasetTemplate>()
            .Where(o => o.CdiscDataType == dataType &&
                        !string.IsNullOrWhiteSpace(o.Name) &&
                        !existingDatasetNames.Contains(o.Name))
            .Select(o => o.Name)
            .ToListAsync();
    }

    public async Task<List<Dataset>> GetAvailableSettingDatasetsAsync()
    {
        var projectId = currentProjectService.CurrentProject?.Id ?? 0;
        var dataType = currentProjectService.CdiscDataType;
        var existingNames = await sqlSugar.Queryable<Dataset>()
            .Where(o => o.ProjectId == projectId && o.CdiscDataType == dataType && !string.IsNullOrWhiteSpace(o.Name))
            .Select(o => o.Name)
            .ToListAsync();

        var templates = await sqlSugar.AsTenant().QueryableWithAttr<DatasetTemplate>()
            .Where(o => !string.IsNullOrWhiteSpace(o.Name) && !existingNames.Contains(o.Name))
            .ToListAsync();
        return templates.Select(MapSettingDataset).ToList();
    }

    public async Task<List<Dataset>> GetSettingDatasetsWithVariablesByNamesAsync(IReadOnlyList<string> names)
    {
        var nameList = names.Where(name => !string.IsNullOrWhiteSpace(name)).Distinct().ToList();
        if (nameList.Count == 0) return [];

        var templates = await sqlSugar.AsTenant().QueryableWithAttr<DatasetTemplate>()
            .Includes(o => o.Variables)
            .Where(o => o.Name != null && nameList.Contains(o.Name))
            .ToListAsync();
        return templates.Select(MapSettingDataset).ToList();
    }

    public async Task<Dataset?> GetSettingDatasetWithVariablesByNameAsync(string datasetName)
    {
        var templates = await GetSettingDatasetsWithVariablesByNamesAsync([datasetName]);
        return templates.FirstOrDefault();
    }

    private static Dataset MapSettingDataset(DatasetTemplate template)
    {
        return new Dataset
        {
            Name = template.Name,
            Label = template.Label,
            Class = template.Class,
            SubClass = template.SubClass,
            Structure = template.Structure,
            KeyVariables = template.KeyVariables,
            Standard = template.Standard,
            HasNoData = template.HasNoData,
            Repeating = template.Repeating,
            ReferenceData = template.ReferenceData,
            Language = template.Language,
            Variables = template.Variables?.Select(variable => new Variable
            {
                Order = variable.Order,
                DatasetName = variable.DatasetName,
                VariableName = variable.VariableName,
                Label = variable.Label,
                DataType = variable.DataType,
                Mandatory = variable.Mandatory,
                Role = variable.Role,
                Core = variable.Core
            }).ToList()
        };
    }

    public async Task<Dataset?> GetDatasetByName(string? datasetName)
    {
        if (string.IsNullOrWhiteSpace(datasetName))
            return null;

        var projectId = currentProjectService.CurrentProject?.Id ?? 0;
        var dataType = currentProjectService.CdiscDataType;

        return await sqlSugar.Queryable<Dataset>()
            .Includes(o => o.Comment)
            .FirstAsync(x => x.ProjectId == projectId && x.CdiscDataType == dataType && x.Name == datasetName);
    }

    public async Task<Dataset?> GetStandardSdtmDatasetByNameAsync(string? datasetName)
    {
        if (string.IsNullOrWhiteSpace(datasetName))
            return null;

        return await sqlSugar.AsTenant().QueryableWithAttr<DatasetTemplate>()
                .Select<Dataset>()
                .FirstAsync(x => x.CdiscDataType == CdiscDataType.Sdtm 
                                 && x.Name == datasetName) ;
    }

    public async Task<DatasetDto> InsertDatasetAsync(DatasetDto datasetDto)
    {
        var dataset = datasetDto.ToEntity();
        var entity = await sqlSugar.Insertable(dataset).ExecuteReturnEntityAsync();
        await lookupStore.RefreshAsync(LookupKind.Dataset);
        return entity.ToDto();
    }

    public async Task<bool> InsertDatasetsAsync(List<Dataset> datasets, ISqlSugarClient? projectDb = null)
    {
        if (datasets.Count == 0)
            return true;

        // Avoid SqlSugar's reflection-heavy multi-level InsertNav under NativeAOT,
        // avoid SqlSugarScopeProvider (which falls back to ThreadLocal under NativeAOT),
        // and avoid refreshing LookupStore inside an uncommitted transaction.
        projectDb ??= sqlSugar.AsTenant().GetConnection("project");
        var insertedCodeLists = new HashSet<CodeList>(ReferenceEqualityComparer.Instance);
        var termsToInsert = new List<Term>();

        foreach (var dataset in datasets)
        {
            if (dataset.Variables == null)
                continue;

            foreach (var variable in dataset.Variables)
            {
                if (variable.CodeList is not { } codeList)
                    continue;

                if (codeList.Id == 0 && insertedCodeLists.Add(codeList))
                {
                    codeList.Id = await projectDb.Insertable(codeList).ExecuteReturnIdentityAsync();
                    if (codeList.Terms is { Count: > 0 })
                    {
                        foreach (var term in codeList.Terms)
                        {
                            term.CodeListId = codeList.Id;
                            termsToInsert.Add(term);
                        }
                    }
                }

                if (codeList.Id > 0)
                    variable.CodeListId = codeList.Id;
            }
        }

        if (termsToInsert.Count > 0)
        {
            await projectDb.Utilities.PageEachAsync(termsToInsert, 500, async page =>
            {
                await projectDb.Insertable(page).ExecuteCommandAsync();
            });
        }

        var variablesToInsert = new List<Variable>();
        foreach (var dataset in datasets)
        {
            dataset.Id = await projectDb.Insertable(dataset).ExecuteReturnIdentityAsync();
            if (dataset.Variables == null)
                continue;

            foreach (var variable in dataset.Variables)
            {
                variable.DatasetId = dataset.Id;
                if (variable.CodeList is { Id: > 0 } codeList)
                    variable.CodeListId = codeList.Id;
                variablesToInsert.Add(variable);
            }
        }

        if (variablesToInsert.Count > 0)
        {
            await projectDb.Utilities.PageEachAsync(variablesToInsert, 500, async page =>
            {
                await projectDb.Insertable(page).ExecuteCommandAsync();
            });
        }

        return true;
    }

    public async Task<int> UpdateDatasetAsync(DatasetDto datasetDto)
    {
        var result = await sqlSugar.Updateable(datasetDto.ToEntity()).ExecuteCommandAsync();
        await lookupStore.RefreshAsync(LookupKind.Dataset);
        return result;
    }

    public async Task<int> SaveDatasetsAsync(IReadOnlyList<DatasetDto> datasetDtos)
    {
        var columns = new[]
        {
            "Name", "Label", "Class", "SubClass", "Structure", "KeyVariables", "Standard", "HasNoData",
            "Repeating", "ReferenceData", "CommentId", "CommentUniqueId", "DeveloperNotes", "Language",
            "IsTemplate", "HasErrors"
        };
        var saved = await SqliteMetadataBatchSave.SaveAsync(
            sqlSugar, currentProjectService, "Dataset", datasetDtos, columns,
            static row =>
            [
                row.Name, row.Label, row.Class, row.SubClass, row.Structure, row.KeyVariables, row.Standard,
                row.HasNoData, row.Repeating, row.ReferenceData, row.CommentId, row.CommentUniqueId,
                row.DeveloperNotes, (int)row.Language, row.IsTemplate, row.HasErrors
            ]);
        if (saved > 0)
            await lookupStore.RefreshAsync(LookupKind.Dataset);
        return 1;
    }

    public async Task<int> DeleteDatasetsAsync(IReadOnlyList<DatasetDto> datasets)
    {
        var projectId = currentProjectService.CurrentProject?.Id ?? 0;
        var dataType = currentProjectService.CdiscDataType;
        var ids = ReferenceDeletionBatch.NormalizeIds(datasets
            .Where(dataset => dataset.CdiscDataType == dataType &&
                              (dataset.ProjectId == 0 || dataset.ProjectId == projectId))
            .Select(dataset => dataset.Id));
        if (projectId <= 0 || ids.Count == 0)
            return 0;

        var deleted = await ReferenceDeletionBatch.ExecuteInProjectTransactionAsync(sqlSugar, async projectDb =>
        {
            var total = 0;
            foreach (var batch in ReferenceDeletionBatch.ChunkIds(ids))
            {
                var validIds = await projectDb.Queryable<Dataset>()
                    .Where(dataset => dataset.ProjectId == projectId && dataset.CdiscDataType == dataType && batch.Contains(dataset.Id))
                    .Select(dataset => dataset.Id)
                    .ToListAsync();
                if (validIds.Count == 0)
                    continue;

                var valueLevelIds = await projectDb.Queryable<ValueLevel>()
                    .Where(valueLevel => valueLevel.ProjectId == projectId && valueLevel.CdiscDataType == dataType &&
                                         validIds.Contains(valueLevel.DatasetId))
                    .Select(valueLevel => valueLevel.Id)
                    .ToListAsync();
                foreach (var valueLevelBatch in ReferenceDeletionBatch.ChunkIds(valueLevelIds))
                {
                    await projectDb.Deleteable<Issue>()
                        .Where(issue => issue.ProjectId == projectId && issue.CdiscDataType == dataType &&
                                        (issue.EntityType == nameof(ValueLevelDto) || issue.EntityType == nameof(ValueLevel)) &&
                                        valueLevelBatch.Contains(issue.EntityId))
                        .ExecuteCommandAsync();
                    await projectDb.Deleteable<WhereClause>()
                        .Where(whereClause => valueLevelBatch.Contains(whereClause.ValueLevelId))
                        .ExecuteCommandAsync();
                    await projectDb.Deleteable<ValueLevel>()
                        .Where(valueLevel => valueLevel.ProjectId == projectId && valueLevel.CdiscDataType == dataType &&
                                             valueLevelBatch.Contains(valueLevel.Id))
                        .ExecuteCommandAsync();
                }

                var variableIds = await projectDb.Queryable<Variable>()
                    .Where(variable => variable.ProjectId == projectId && variable.CdiscDataType == dataType &&
                                       validIds.Contains(variable.DatasetId))
                    .Select(variable => variable.Id)
                    .ToListAsync();
                foreach (var variableBatch in ReferenceDeletionBatch.ChunkIds(variableIds))
                {
                    await projectDb.Deleteable<Issue>()
                        .Where(issue => issue.ProjectId == projectId && issue.CdiscDataType == dataType &&
                                        (issue.EntityType == nameof(VariableDto) || issue.EntityType == nameof(Variable)) &&
                                        variableBatch.Contains(issue.EntityId))
                        .ExecuteCommandAsync();
                    await projectDb.Deleteable<Variable>()
                        .Where(variable => variable.ProjectId == projectId && variable.CdiscDataType == dataType &&
                                           variableBatch.Contains(variable.Id))
                        .ExecuteCommandAsync();
                }

                await projectDb.Deleteable<Issue>()
                    .Where(issue => issue.ProjectId == projectId && issue.CdiscDataType == dataType &&
                                    issue.EntityType == nameof(DatasetDto) && validIds.Contains(issue.EntityId))
                    .ExecuteCommandAsync();
                total += await projectDb.Deleteable<Dataset>()
                    .Where(dataset => dataset.ProjectId == projectId && dataset.CdiscDataType == dataType &&
                                      validIds.Contains(dataset.Id))
                    .ExecuteCommandAsync();
            }
            return total;
        });

        if (deleted > 0)
            await lookupStore.RefreshAsync(LookupKind.Dataset);
        return deleted;
    }

    public async Task<bool> DeleteDatasetAsync(DatasetDto datasetDto)
    {
        var deleted = await DeleteDatasetsAsync([datasetDto]);
        return deleted > 0;
    }

    public Task<bool> DeleteDatasetsByProjectIdAsync(int projectId, ISqlSugarClient? projectDb = null)
    {
        if (projectDb != null)
            return DeleteDatasetsByProjectIdCoreAsync(projectId, projectDb, ownsTransaction: false);

        return Task.Run(async () =>
        {
            using var isolatedClient = sqlSugar.CreateIsolatedClient();
            var db = isolatedClient.GetConnection("project");
            return await DeleteDatasetsByProjectIdCoreAsync(projectId, db, ownsTransaction: true);
        });
    }

    private async Task<bool> DeleteDatasetsByProjectIdCoreAsync(int projectId, ISqlSugarClient projectDb, bool ownsTransaction)
    {
        if (ownsTransaction)
            await projectDb.Ado.BeginTranAsync();
        try
        {
            await projectDb.Ado.ExecuteCommandAsync(
                """
                DELETE FROM [WhereClause] WHERE [ValueLevelId] IN (SELECT [Id] FROM [ValueLevel] WHERE [ProjectId] = @projectId);
                DELETE FROM [Issue] WHERE [ProjectId] = @projectId;
                DELETE FROM [ValueLevel] WHERE [ProjectId] = @projectId;
                DELETE FROM [Term] WHERE [ProjectId] = @projectId;
                DELETE FROM [Variable] WHERE [ProjectId] = @projectId;
                DELETE FROM [CodeList] WHERE [ProjectId] = @projectId;
                DELETE FROM [Dataset] WHERE [ProjectId] = @projectId;
                DELETE FROM [Method] WHERE [ProjectId] = @projectId;
                DELETE FROM [Comment] WHERE [ProjectId] = @projectId;
                DELETE FROM [Document] WHERE [ProjectId] = @projectId;
                DELETE FROM [Dictionary] WHERE [ProjectId] = @projectId;
                """,
                new SugarParameter("@projectId", projectId));

            if (ownsTransaction)
            {
                await projectDb.Ado.CommitTranAsync();
                await lookupStore.RefreshAllAsync();
            }

            return true;
        }
        catch
        {
            if (ownsTransaction)
                await projectDb.Ado.RollbackTranAsync();

            throw;
        }
    }

    public async Task InsertDatasetsWithVariablesAsync(IReadOnlyList<Dataset> datasets)
    {
        if (datasets.Count == 0)
            return;

        var projectDb = sqlSugar.AsTenant().GetConnection("project");
        var variablesToInsert = new List<Variable>();
        foreach (var dataset in datasets)
        {
            dataset.Id = await projectDb.Insertable(dataset).ExecuteReturnIdentityAsync();
            if (dataset.Variables == null)
                continue;

            foreach (var variable in dataset.Variables)
            {
                variable.DatasetId = dataset.Id;
                variablesToInsert.Add(variable);
            }
        }

        if (variablesToInsert.Count > 0)
        {
            await projectDb.Utilities.PageEachAsync(variablesToInsert, 500, async page =>
            {
                await projectDb.Insertable(page).ExecuteCommandAsync();
            });
        }

        await lookupStore.RefreshAsync(LookupKind.Dataset);
    }
}