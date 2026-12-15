using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using PatChes.Extensions;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Models.Enums;
using PatChes.Services.Interface;
using SqlSugar;
using static PatChes.Services.VariableService;

namespace PatChes.Services;

public class DictionaryService(ISqlSugarClient sqlSugar, ICurrentProjectService currentProjectService,IIssueService issueService, ILookupStore lookupStore) : IDictionaryService
{
    internal const string BundledCatalogConnectionId = "bundled-dictionary-catalog";

    private SqlSugarScopeProvider GetDictionaryCatalog()
    {
        var tenant = sqlSugar.AsTenant();
        return tenant.GetConnectionScope(tenant.IsAnyConnection(BundledCatalogConnectionId) ? BundledCatalogConnectionId : "setting");
    }

    private CdiscDataType CurrentDataType => currentProjectService.CdiscDataType;
    private int CurrentProjectId => currentProjectService.CurrentProject?.Id ?? 0;
    
    public async Task<List<Dictionary>> GetAllDictionariesAsync()
    {
        var (projectId, dataType) = (CurrentProjectId, CurrentDataType);
        return await sqlSugar.Queryable<Dictionary>()
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == dataType)
            .OrderBy(x => x.Id)
            .ToListAsync();
    }

    public async Task<List<Dictionary>> GetAllDictionariesWithoutErrorAsync()
    {
        var (projectId, dataType) = (CurrentProjectId, CurrentDataType);
        return await sqlSugar.Queryable<Dictionary>()
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == dataType && !x.HasErrors)
            .OrderBy(x => x.Id)
            .ToListAsync();
    }

    public async Task<List<DictionaryDto>> GetAllDictionaryDtosAsync()
    {
        var (projectId, dataType) = (CurrentProjectId, CurrentDataType);
        const string sql = """
            SELECT Id, UniqueId, Name, DataType, DictionaryName, Version, HasErrors, CdiscDataType, ProjectId
            FROM [Dictionary]
            WHERE ProjectId = @projectId AND CdiscDataType = @dataType
            ORDER BY Id
            """;
        var dictionaryDtos = new List<DictionaryDto>();
        using (var reader = await OpenProjectMetadataReaderAsync(sqlSugar, sql, projectId, dataType))
        {
            while (reader.Read())
            {
                dictionaryDtos.Add(new DictionaryDto
                {
                    Id = reader.GetInt32(0),
                    UniqueId = GetStringOrNull(reader, 1),
                    Name = GetStringOrNull(reader, 2),
                    DataType = GetStringOrNull(reader, 3),
                    DictionaryName = GetStringOrNull(reader, 4),
                    Version = GetStringOrNull(reader, 5),
                    HasErrors = GetBooleanOrDefault(reader, 6),
                    CdiscDataType = (CdiscDataType)reader.GetInt32(7),
                    ProjectId = reader.GetInt32(8)
                });
            }
        }
        await issueService.RestoreErrorsAsync(dictionaryDtos, nameof(DictionaryDto), static dto => dto.Id);
        return dictionaryDtos;
    }

    public async Task<List<DictionaryDto>> GetAllDictionaryDtosWithoutErrorAsync()
    {
        var (projectId, dataType) = (CurrentProjectId, CurrentDataType);
        return await sqlSugar.Queryable<Dictionary>()
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == dataType && !x.HasErrors)
            .OrderBy(x => x.Id)
            .Select<DictionaryDto>()
            .ToListAsync();
    }

    public async Task<Dictionary<string, DictionaryDto>> GetAllDictionaryDtosWithoutErrorDictionaryAsync()
    {
        var dictionaries = await GetAllDictionaryDtosWithoutErrorAsync();
        return dictionaries.ToUniqueDictionary(o => o.UniqueId);
    }

    public async Task<List<string?>> GetDictionaryVersionsByDictionaryNameAsync(string dictionaryName)
    {
        if (string.IsNullOrWhiteSpace(dictionaryName))
            return [];

        return await GetDictionaryCatalog().Queryable<DictionaryVersion>()
            .Where(x => x.DictionaryName == dictionaryName)
            .OrderBy(x => x.Version)
            .Select(x => x.Version)
            .ToListAsync();
    }

    public async Task<List<string>> GetAllDictionaryNamesAsync()
    {
        return await GetDictionaryCatalog().Queryable<DictionaryVersion>()
            .Where(x => !string.IsNullOrWhiteSpace(x.DictionaryName))
            .Select(x=>x.DictionaryName!)
            .Distinct()
            .ToListAsync();
    }

    public async Task<bool> DictionaryExistsAsync(string dictionaryUniqueId)
    {
        var (projectId, dataType) = (CurrentProjectId, CurrentDataType);
        return await sqlSugar.Queryable<Dictionary>()
            .AnyAsync(x => x.ProjectId == projectId && x.CdiscDataType == dataType && x.UniqueId == dictionaryUniqueId);
    }

    public async Task<Dictionary?> GetDictionaryByIdAsync(int id)
    {
        return await sqlSugar.Queryable<Dictionary>()
            .FirstAsync(x => x.Id == id);
    }

    public async Task<Dictionary> InsertDictionaryAsync(DictionaryDto dictionary)
    {
        var entity = dictionary.ToEntity();
        var result = await sqlSugar.Insertable(entity).ExecuteReturnEntityAsync();
        await lookupStore.RefreshAsync(LookupKind.Dictionary);
        return result;
    }

    public async Task<Dictionary> UpdateDictionaryAsync(DictionaryDto dictionary)
    {
        var entity = dictionary.ToEntity();
        var result = await sqlSugar.Updateable(entity).ExecuteReturnEntityAsync();
        await lookupStore.RefreshAsync(LookupKind.Dictionary);
        return result;
    }

    public async Task<Dictionary<string, string>> ConfirmDictionaryReferenceAsync(DictionaryDto dictionary)
    {
        var references = new Dictionary<string, string>();
        var variables = await sqlSugar.Queryable<Variable>()
            .Where(x => x.ProjectId == dictionary.ProjectId && x.CdiscDataType == dictionary.CdiscDataType && x.DictionaryId == dictionary.Id)
            .Select(x => $"{x.DatasetName}.{x.VariableName}")
            .ToListAsync();

        if (variables.Count > 0) references.Add("Variables", string.Join(", ", variables));
        return references;
    }

    public async Task<HashSet<int>> GetReferencedDictionaryIdsAsync()
    {
        var (projectId, dataType) = (CurrentProjectId, CurrentDataType);
        var variableIds = await sqlSugar.Queryable<Variable>()
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == dataType && x.DictionaryId > 0)
            .Select(x => x.DictionaryId)
            .Distinct()
            .ToListAsync();
        var valueLevelDictionaryIds = await sqlSugar.Queryable<ValueLevel>()
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == dataType && x.DictionaryId > 0)
            .Select(x => x.DictionaryId)
            .Distinct()
            .ToListAsync();
        variableIds.AddRange(valueLevelDictionaryIds);
        return variableIds.ToHashSet();
    }

    public async Task<int> DeleteDictionaryAsync(DictionaryDto dictionary, bool clearReferences = true)
    {
        return await DeleteDictionariesAsync([dictionary], new Dictionary<int, bool> { [dictionary.Id] = clearReferences });
    }

    public async Task<int> DeleteDictionariesAsync(IReadOnlyList<DictionaryDto> dictionaries, IReadOnlyDictionary<int, bool>? clearReferencesById = null)
    {
        var (projectId, dataType) = (CurrentProjectId, CurrentDataType);
        var ids = ReferenceDeletionBatch.NormalizeIds(dictionaries
            .Where(dictionary => dictionary.CdiscDataType == dataType &&
                                 (dictionary.ProjectId == 0 || dictionary.ProjectId == projectId))
            .Select(dictionary => dictionary.Id));
        if (projectId <= 0 || ids.Count == 0)
            return 0;

        var deleted = await ReferenceDeletionBatch.ExecuteInProjectTransactionAsync(sqlSugar, async projectDb =>
        {
            var total = 0;
            foreach (var batch in ReferenceDeletionBatch.ChunkIds(ids))
            {
                var validIds = await projectDb.Queryable<Dictionary>()
                    .Where(dictionary => dictionary.ProjectId == projectId && dictionary.CdiscDataType == dataType &&
                                         batch.Contains(dictionary.Id))
                    .Select(dictionary => dictionary.Id)
                    .ToListAsync();
                if (validIds.Count == 0)
                    continue;

                var clearIds = validIds.Where(id => ReferenceDeletionBatch.ShouldClearReferences(clearReferencesById, id)).ToList();
                foreach (var referenceBatch in ReferenceDeletionBatch.ChunkIds(clearIds))
                {
                    if (referenceBatch.Count == 0)
                        continue;
                    await projectDb.Updateable<Variable>()
                        .SetColumns(variable => new Variable
                        {
                            DictionaryId = 0,
                            DictionaryUniqueId = string.Empty,
                            CodeListUniqueId = string.Empty
                        })
                        .Where(variable => variable.ProjectId == projectId && variable.CdiscDataType == dataType &&
                                           referenceBatch.Contains(variable.DictionaryId))
                        .ExecuteCommandAsync();
                    await projectDb.Updateable<ValueLevel>()
                        .SetColumns(valueLevel => new ValueLevel
                        {
                            DictionaryId = 0,
                            DictionaryUniqueId = string.Empty,
                            CodeListUniqueId = string.Empty
                        })
                        .Where(valueLevel => valueLevel.ProjectId == projectId && valueLevel.CdiscDataType == dataType &&
                                             referenceBatch.Contains(valueLevel.DictionaryId))
                        .ExecuteCommandAsync();
                }
                await projectDb.Deleteable<Issue>()
                    .Where(issue => issue.ProjectId == projectId && issue.CdiscDataType == dataType &&
                                    issue.EntityType == nameof(DictionaryDto) && validIds.Contains(issue.EntityId))
                    .ExecuteCommandAsync();
                total += await projectDb.Deleteable<Dictionary>()
                    .Where(dictionary => dictionary.ProjectId == projectId && dictionary.CdiscDataType == dataType &&
                                         validIds.Contains(dictionary.Id))
                    .ExecuteCommandAsync();
            }
            return total;
        });

        if (deleted > 0)
            await lookupStore.RefreshAsync(LookupKind.Dictionary);
        return deleted;
    }

    public async Task<int> SaveDictionariesAsync(List<DictionaryDto> dictionaries)
    {
        var columns = new[]
        {
            "UniqueId", "Name", "DataType", "DictionaryName", "Version", "HasErrors"
        };
        var saved = await SqliteMetadataBatchSave.SaveAsync(
            sqlSugar, currentProjectService, "Dictionary", dictionaries, columns,
            static row =>
            [row.UniqueId, row.Name, row.DataType, row.DictionaryName, row.Version, row.HasErrors],
            issueService: issueService);
        if (saved > 0)
            await lookupStore.RefreshAsync(LookupKind.Dictionary);
        return saved;
    }
}
