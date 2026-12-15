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
using static PatChes.Services.TermService;
using static PatChes.Services.VariableService;

namespace PatChes.Services;

public class CodeListService(SqlSugarScope sqlSugar, IIssueService issueService,ICurrentProjectService currentProjectService, ILookupStore lookupStore) : ICodeListService
{

    private (int ProjectId, CdiscDataType DataType) GetCurrentProjectContext()
    {
        var projectId = currentProjectService.CurrentProject?.Id ?? 0;
        var dataType = currentProjectService.CdiscDataType;
        return (projectId, dataType);
    }
    
    public Task<List<CodeListDto>> GetAllCodeListDtosAsync() => ReadCodeListDtosAsync(null);

    public async Task<CodeListDto?> GetCodeListDtoAsync(int id)
    {
        var codeLists = await ReadCodeListDtosAsync(id);
        if (codeLists.Count == 0)
            return null;

        var codeList = codeLists[0];
        await issueService.RestoreErrorsAsync(
            codeList,
            nameof(CodeListDto),
            codeList.Id,
            codeList.ProjectId,
            codeList.CdiscDataType);
        return codeList;
    }

    private async Task<List<CodeListDto>> ReadCodeListDtosAsync(int? codeListId)
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        var idFilter = codeListId.HasValue ? " AND l.Id = @codeListId" : string.Empty;
        var listSql = $"""
            SELECT {CodeListColumns}, {CommentColumns}
            FROM [CodeList] AS l
            LEFT JOIN [Comment] AS c ON c.Id = COALESCE(l.CommentId, 0)
                                      AND c.ProjectId = l.ProjectId
                                      AND c.CdiscDataType = l.CdiscDataType
            WHERE l.ProjectId = @projectId AND l.CdiscDataType = @dataType{idFilter}
            ORDER BY l.Id
            """;
        var termIdFilter = codeListId.HasValue ? " AND t.CodeListId = @codeListId" : string.Empty;
        var termSql = $"""
            SELECT {TermColumns}
            FROM [Term] AS t
            INNER JOIN [CodeList] AS l ON l.Id = t.CodeListId
            WHERE l.ProjectId = @projectId AND l.CdiscDataType = @dataType
              AND t.ProjectId = @projectId AND t.CdiscDataType = @dataType{termIdFilter}
            ORDER BY t.Id
            """;
        var parameters = new List<SugarParameter>
        {
            new("@projectId", projectId),
            new("@dataType", (int)dataType)
        };
        if (codeListId.HasValue)
            parameters.Add(new SugarParameter("@codeListId", codeListId.Value));

        var projectDb = sqlSugar.AsTenant().GetConnectionScope("project");
        var list = new List<CodeListDto>();
        var byId = new Dictionary<int, CodeListDto>();
        using (var reader = await projectDb.Ado.GetDataReaderAsync(listSql, parameters.ToArray()))
        {
            var comments = new Dictionary<int, Comment>();
            var commentColumn = reader.GetOrdinal("CommentRowId");
            while (reader.Read())
            {
                var id = reader.GetInt32(0);
                var dto = ReadCodeList(reader, 0, id).ToDto();
                dto.Comment = ReadRelated(reader, commentColumn, comments, ReadComment);
                dto.Terms = [];
                list.Add(dto);
                byId.Add(id, dto);
            }
        }
        if (list.Count == 0)
            return list;

        // Load children in one pass without repeating the parent fields for each term.
        using (var reader = await projectDb.Ado.GetDataReaderAsync(termSql, parameters.ToArray()))
        {
            while (reader.Read())
            {
                var term = ReadTerm(reader);
                if (byId.TryGetValue(term.CodeListId, out var parent))
                    parent.Terms!.Add(term);
            }
        }
        if (!codeListId.HasValue)
            await issueService.RestoreErrorsAsync(list, nameof(CodeListDto), static dto => dto.Id);
        return list;
    }
    public async Task<List<CodeListDto>> GetAllCodeListDtosWithoutErrorAsync()
    {
        var (currentProjectId, currentDataType) = GetCurrentProjectContext();
        return await sqlSugar.Queryable<CodeList>()
            .Includes(o=>o.Comment)
            .Includes(o=>o.Terms)
            .Where(x => x.ProjectId == currentProjectId && x.CdiscDataType == currentDataType && !x.HasErrors)
            .Select(o => new CodeListDto
            {
                Comment = o.Comment,
                Terms = o.Terms
            }, true)
            .ToListAsync();
    }

    public async Task<Dictionary<string, CodeListDto>> GetAllCodeListDtosWithoutErrorDictionaryAsync()
    {
        var codeLists = await GetAllCodeListDtosWithoutErrorAsync();
        return codeLists.ToUniqueDictionary(o => o.UniqueId);
    }

    public async Task<List<CodeList>> GetAllCodeListsWithoutErrorAsync()
    {
        var (currentProjectId, currentDataType) = GetCurrentProjectContext();
        return await sqlSugar.Queryable<CodeList>()
            .Where(x => x.ProjectId == currentProjectId && x.CdiscDataType == currentDataType && !x.HasErrors)
            .ToListAsync();
    }
    public async Task<List<CodeList>> GetAllCodeListsAsync()
    {
        var (currentProjectId, currentDataType) = GetCurrentProjectContext();
        var list = await sqlSugar.Queryable<CodeList>()
            .Includes(o=>o.Comment)
            .Includes(o=>o.Terms)
            .Where(x => x.ProjectId == currentProjectId && x.CdiscDataType==currentDataType).ToListAsync();
        return list;
    }

    public async Task<Dictionary<string, string>> ConfirmCodeListReferenceAsync(CodeListDto codeList)
    {
        var references = new Dictionary<string, string>();
        var variables = await sqlSugar.Queryable<Variable>()
            .Where(x => x.ProjectId == codeList.ProjectId && x.CdiscDataType == codeList.CdiscDataType && x.CodeListId == codeList.Id)
            .Select(x => $"{x.DatasetName}.{x.VariableName}")
            .ToListAsync();
        var valueLevels = await sqlSugar.Queryable<ValueLevel>()
            .Where(x => x.ProjectId == codeList.ProjectId && x.CdiscDataType == codeList.CdiscDataType && x.CodeListId == codeList.Id)
            .Select(x => $"{x.Dataset}.{x.Variable}")
            .ToListAsync();

        if (variables.Count > 0) references.Add("Variables", string.Join(", ", variables));
        if (valueLevels.Count > 0) references.Add("ValueLevels", string.Join(", ", valueLevels));
        return references;
    }

    public async Task<HashSet<int>> GetReferencedCodeListIdsAsync()
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        var variableIds = await sqlSugar.Queryable<Variable>()
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == dataType && x.CodeListId > 0)
            .Select(x => x.CodeListId)
            .Distinct()
            .ToListAsync();
        var valueLevelIds = await sqlSugar.Queryable<ValueLevel>()
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == dataType && x.CodeListId > 0)
            .Select(x => x.CodeListId)
            .Distinct()
            .ToListAsync();
        return variableIds.Concat(valueLevelIds).ToHashSet();
    }

    public async Task<bool> DeleteCodeListAsync(CodeListDto codeList, bool clearReferences = true)
    {
        var deleted = await DeleteCodeListsAsync([codeList], new Dictionary<int, bool> { [codeList.Id] = clearReferences });
        return deleted > 0;
    }

    public async Task<int> DeleteCodeListsAsync(IReadOnlyList<CodeListDto> codeLists, IReadOnlyDictionary<int, bool>? clearReferencesById = null)
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        var ids = ReferenceDeletionBatch.NormalizeIds(codeLists
            .Where(codeList => codeList.CdiscDataType == dataType &&
                               (codeList.ProjectId == 0 || codeList.ProjectId == projectId))
            .Select(codeList => codeList.Id));
        if (projectId <= 0 || ids.Count == 0)
            return 0;

        var deleted = await ReferenceDeletionBatch.ExecuteInProjectTransactionAsync(sqlSugar, async projectDb =>
        {
            var total = 0;
            foreach (var batch in ReferenceDeletionBatch.ChunkIds(ids))
            {
                var validIds = await projectDb.Queryable<CodeList>()
                    .Where(codeList => codeList.ProjectId == projectId && codeList.CdiscDataType == dataType && batch.Contains(codeList.Id))
                    .Select(codeList => codeList.Id)
                    .ToListAsync();
                if (validIds.Count == 0)
                    continue;

                var clearIds = validIds.Where(id => ReferenceDeletionBatch.ShouldClearReferences(clearReferencesById, id)).ToList();
                foreach (var referenceBatch in ReferenceDeletionBatch.ChunkIds(clearIds))
                {
                    if (referenceBatch.Count == 0)
                        continue;
                    await projectDb.Updateable<Variable>()
                        .SetColumns(variable => new Variable { CodeListId = 0, CodeListUniqueId = string.Empty })
                        .Where(variable => variable.ProjectId == projectId && variable.CdiscDataType == dataType &&
                                           referenceBatch.Contains(variable.CodeListId))
                        .ExecuteCommandAsync();
                    await projectDb.Updateable<ValueLevel>()
                        .SetColumns(valueLevel => new ValueLevel { CodeListId = 0, CodeListUniqueId = string.Empty })
                        .Where(valueLevel => valueLevel.ProjectId == projectId && valueLevel.CdiscDataType == dataType &&
                                             referenceBatch.Contains(valueLevel.CodeListId))
                        .ExecuteCommandAsync();
                }

                var termIds = await projectDb.Queryable<Term>()
                    .Where(term => term.ProjectId == projectId && term.CdiscDataType == dataType && validIds.Contains(term.CodeListId))
                    .Select(term => term.Id)
                    .ToListAsync();
                foreach (var termBatch in ReferenceDeletionBatch.ChunkIds(termIds))
                    await projectDb.Deleteable<Issue>()
                        .Where(issue => issue.ProjectId == projectId && issue.CdiscDataType == dataType &&
                                        issue.EntityType == nameof(TermDto) && termBatch.Contains(issue.EntityId))
                        .ExecuteCommandAsync();
                await projectDb.Deleteable<Term>()
                    .Where(term => term.ProjectId == projectId && term.CdiscDataType == dataType && validIds.Contains(term.CodeListId))
                    .ExecuteCommandAsync();
                await projectDb.Deleteable<Issue>()
                    .Where(issue => issue.ProjectId == projectId && issue.CdiscDataType == dataType &&
                                    issue.EntityType == nameof(CodeListDto) && validIds.Contains(issue.EntityId))
                    .ExecuteCommandAsync();
                total += await projectDb.Deleteable<CodeList>()
                    .Where(codeList => codeList.ProjectId == projectId && codeList.CdiscDataType == dataType &&
                                       validIds.Contains(codeList.Id))
                    .ExecuteCommandAsync();
            }
            return total;
        });

        if (deleted > 0)
            await lookupStore.RefreshAsync(LookupKind.CodeList);
        return deleted;
    }

    public async Task<int> UpdateCodeListAsync(CodeListDto codeListDto, bool updateReferenceIds = false)
    {
        var codeList = codeListDto.ToEntity();
        var result = updateReferenceIds
            ? await UpdateCodeListWithReferenceIdsAsync(codeList)
            : await sqlSugar.Updateable(codeList).ExecuteCommandAsync();
        await lookupStore.RefreshAsync(LookupKind.CodeList);
        return result;
    }

    private async Task<int> UpdateCodeListWithReferenceIdsAsync(CodeList codeList)
    {
        using var isolatedClient = sqlSugar.CreateIsolatedClient();
        var projectDb = isolatedClient.GetConnection("project");
        await projectDb.Ado.BeginTranAsync();
        try
        {
            var result = await projectDb.Updateable(codeList).ExecuteCommandAsync();
            if (result > 0)
            {
                // Update the cached IDs without replacing terms or changing their content.
                foreach (var table in new[] { "Term", "Variable", "ValueLevel" })
                {
                    await projectDb.Ado.ExecuteCommandAsync($"""
                        UPDATE [{table}] SET CodeListUniqueId = @uniqueId
                        WHERE CodeListId = @id AND ProjectId = @projectId AND CdiscDataType = @dataType
                        """,
                        new SugarParameter("@uniqueId", codeList.UniqueId),
                        new SugarParameter("@id", codeList.Id),
                        new SugarParameter("@projectId", codeList.ProjectId),
                        new SugarParameter("@dataType", (int)codeList.CdiscDataType));
                }
            }
            await projectDb.Ado.CommitTranAsync();
            return result;
        }
        catch
        {
            await projectDb.Ado.RollbackTranAsync();
            throw;
        }
    }

    public async Task<int> UpdateCodeListWithTermsAsync(CodeListDto codeListDto)
    {
        var codeList = codeListDto.ToEntity();
        var terms = codeList.Terms ?? [];
        foreach (var term in terms)
        {
            term.Id = 0;
            term.CodeListId = codeList.Id;
            term.CodeListUniqueId = codeList.UniqueId;
            term.ProjectId = codeList.ProjectId;
            term.CdiscDataType = codeList.CdiscDataType;
        }

        using var isolatedClient = sqlSugar.CreateIsolatedClient();
        var projectDb = isolatedClient.GetConnection("project");
        await projectDb.Ado.BeginTranAsync();
        try
        {
            var result = await projectDb.Updateable(codeList).ExecuteCommandAsync();
            await projectDb.Deleteable<Term>()
                .Where(o => o.ProjectId == codeList.ProjectId
                            && o.CdiscDataType == codeList.CdiscDataType
                            && o.CodeListId == codeList.Id)
                .ExecuteCommandAsync();
            if (terms.Count > 0)
                await projectDb.Insertable(terms).ExecuteCommandAsync();
            await projectDb.Ado.CommitTranAsync();
            await lookupStore.RefreshAsync(LookupKind.CodeList);
            return result;
        }
        catch
        {
            await projectDb.Ado.RollbackTranAsync();
            throw;
        }
    }

    public async Task<CodeListDto> InsertCodeListAsync(CodeList codeList)
    {
        var entity = await sqlSugar.InsertNav(codeList)
            .Include(o => o.Terms)
            .ExecuteReturnEntityAsync();
        await lookupStore.RefreshAsync(LookupKind.CodeList);
        return entity.ToDto();
    }

    public async Task<CodeListDto> InsertCodeListAsync(CodeListDto codeListDto)
    {
        var codeList = codeListDto.ToEntity();
        return await InsertCodeListAsync(codeList);
    }

    public async Task MergeCodeListsAsync(CodeListDto mergedCodeList, List<int> sourceCodeListIds)
    {
        var sourceIds = sourceCodeListIds.Distinct().ToList();
        if (sourceIds.Count < 2 || !sourceIds.Contains(mergedCodeList.Id))
            throw new ArgumentException("At least two code lists, including the retained code list, are required.");

        var (projectId, dataType) = GetCurrentProjectContext();
        var sourceCodeLists = await sqlSugar.Queryable<CodeList>()
            .Where(o => sourceIds.Contains(o.Id)
                        && o.ProjectId == projectId
                        && o.CdiscDataType == dataType)
            .ToListAsync();
        if (sourceCodeLists.Count != sourceIds.Count)
            throw new InvalidOperationException("One or more code lists are no longer available.");

        var retainedCodeList = sourceCodeLists.FirstOrDefault(o => o.Id == mergedCodeList.Id)
                               ?? throw new InvalidOperationException("The retained code list is no longer available.");
        retainedCodeList.UniqueId = mergedCodeList.UniqueId;
        retainedCodeList.Name = mergedCodeList.Name;

        var terms = (mergedCodeList.Terms ?? [])
            .GroupBy(o => (o.Name, o.Code, o.DecodedValue))
            .Select((group, index) =>
            {
                var term = group.First();
                return new Term
                {
                    Name = term.Name,
                    CommentId = term.CommentId,
                    CommentUniqueId = term.CommentUniqueId,
                    CodeListId = retainedCodeList.Id,
                    CodeListUniqueId = retainedCodeList.UniqueId,
                    Order = index + 1,
                    Code = term.Code,
                    DecodedValue = term.DecodedValue,
                    HasErrors = term.HasErrors,
                    IsNameDuplicate = term.IsNameDuplicate,
                    DecodedValueConsistent = term.DecodedValueConsistent,
                    CdiscDataType = dataType,
                    ProjectId = projectId
                };
            })
            .ToList();
        var deletedCodeListIds = sourceIds.Where(o => o != retainedCodeList.Id).ToList();

        using var isolatedClient = sqlSugar.CreateIsolatedClient();
        var projectDb = isolatedClient.GetConnection("project");
        await projectDb.Ado.BeginTranAsync();
        try
        {
            await projectDb.Updateable(retainedCodeList).ExecuteCommandAsync();
            await projectDb.Updateable<Variable>()
                .SetColumns(o => new Variable
                {
                    CodeListId = retainedCodeList.Id,
                    CodeListUniqueId = retainedCodeList.UniqueId
                })
                .Where(o => sourceIds.Contains(o.CodeListId)
                            && o.ProjectId == projectId
                            && o.CdiscDataType == dataType)
                .ExecuteCommandAsync();
            await projectDb.Updateable<ValueLevel>()
                .SetColumns(o => new ValueLevel { CodeListId = retainedCodeList.Id })
                .Where(o => sourceIds.Contains(o.CodeListId)
                            && o.ProjectId == projectId
                            && o.CdiscDataType == dataType)
                .ExecuteCommandAsync();
            await projectDb.Deleteable<Term>()
                .Where(o => sourceIds.Contains(o.CodeListId)
                            && o.ProjectId == projectId
                            && o.CdiscDataType == dataType)
                .ExecuteCommandAsync();
            if (terms.Count > 0)
                await projectDb.Insertable(terms).ExecuteCommandAsync();
            if (deletedCodeListIds.Count > 0)
                await projectDb.Deleteable<CodeList>()
                    .Where(o => deletedCodeListIds.Contains(o.Id)
                                && o.ProjectId == projectId
                                && o.CdiscDataType == dataType)
                    .ExecuteCommandAsync();

            await projectDb.Ado.CommitTranAsync();
        }
        catch
        {
            await projectDb.Ado.RollbackTranAsync();
            throw;
        }

        await lookupStore.RefreshAsync(LookupKind.CodeList);
    }

    public async Task<int> SaveCodeListsAsync(List<CodeListDto> codeLists)
    {
        var columns = new[]
        {
            "UniqueId", "CodeListRef", "Name", "Code", "Type", "Terminology", "CommentId",
            "CommentUniqueId", "DeveloperNotes", "HasErrors"
        };
        var saved = await SqliteMetadataBatchSave.SaveAsync(
            sqlSugar, currentProjectService, "CodeList", codeLists, columns,
            static row =>
            [
                row.UniqueId, row.CodeListRef, row.Name, row.Code, row.Type, row.Terminology, row.CommentId,
                row.CommentUniqueId, row.DeveloperNotes, row.HasErrors
            ],
            issueService: issueService,
            updateOnly: true);
        if (saved > 0)
            await lookupStore.RefreshAsync(LookupKind.CodeList);
        return saved;
    }

    public async Task<VariableCodeList?> GetCodeListRefByVariableAsync(string? variableName)
    {
        return  await sqlSugar.AsTenant().QueryableWithAttr<VariableCodeList>()
            .Where(o=>o.VariableName == variableName)
            .FirstAsync();
    }

    public async Task<CodeListTerm?> GetCodeListTermAsync(string? codeListOid, string? term)
    {
        return await  sqlSugar.AsTenant().QueryableWithAttr<CodeListTerm>()
            .AsWithAttr().Where(o=>o.CodeListRef == codeListOid &&  o.CodeValue == term)
            .FirstAsync();
    }

    public async Task<List<CodeListTerm>> GetCodeListTermsByCodeAsync(string? codeListCode)
    {
        if (string.IsNullOrWhiteSpace(codeListCode))
            return [];

        var references = await sqlSugar.AsTenant()
            .QueryableWithAttr<CodeListReference>()
            .AsWithAttr()
            .Where(reference => reference.CodeListCode == codeListCode && !string.IsNullOrEmpty(reference.CodeListRef))
            .ToListAsync();
        var codeListRefs = references
            .Select(reference => reference.CodeListRef)
            .Where(codeListRef => !string.IsNullOrWhiteSpace(codeListRef))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (codeListRefs.Count == 0)
            return [];

        var terms = await sqlSugar.AsTenant()
            .QueryableWithAttr<CodeListTerm>()
            .AsWithAttr()
            .Where(term => codeListRefs.Contains(term.CodeListRef!))
            .ToListAsync();
        if (codeListRefs.Count == 1)
            return terms;

        return terms
            .GroupBy(term => new { term.CodeValue, term.Code, term.DecodedValue })
            .Select(group => group.First())
            .ToList();
    }

    public async Task<CodeListTerm?> GetCodeListTermByCodeAsync(string? codeListCode, string? codeValue)
    {
        if (string.IsNullOrWhiteSpace(codeValue))
            return null;

        var terms = await GetCodeListTermsByCodeAsync(codeListCode);
        return terms.FirstOrDefault(term => term.CodeValue == codeValue);
    }

    public async Task<List<CodeListTerm>> GetCodeListTermsAsync(string? codeListOid)
    {
        return  await sqlSugar.AsTenant().QueryableWithAttr<CodeListTerm>()
            .AsWithAttr().Where(o=>o.CodeListRef == codeListOid)
            .ToListAsync();
    }

    public async Task<CodeListReference?> GetCodeListReferenceByOidAsync(string? codeListOid)
    {
         return  await sqlSugar.AsTenant().QueryableWithAttr<CodeListReference>()
            .AsWithAttr().Where(o=>o.CodeListRef == codeListOid)
            .FirstAsync();
    }

    public async Task<List<CodeListReference>> GetAllCodeListReferencesAsync()
    {
        return await sqlSugar.AsTenant()
            .QueryableWithAttr<CodeListReference>()
            .AsWithAttr()
            .Where(o => !string.IsNullOrWhiteSpace(o.CodeListRef))
            .OrderBy(o => o.CodeListRef)
            .ToListAsync();
    }

    public async Task<List<string>> GetSdtmCtVersionsAsync()
    {
        var setting = sqlSugar.AsTenant().GetConnectionScope("setting");
        // Older settings overrides can have the compatibility views but no release catalog.
        using (var catalog = await setting.Ado.GetDataReaderAsync(
                   "SELECT 1 FROM sqlite_master WHERE name = 'sdtm_ct_version' AND type IN ('table', 'view')"))
        {
            if (!catalog.Read())
                return [];
        }

        const string sql = "SELECT version_date FROM sdtm_ct_version ORDER BY bit_index DESC";
        var versions = new List<string>();
        using var reader = await setting.Ado.GetDataReaderAsync(sql);
        while (reader.Read())
        {
            if (!reader.IsDBNull(0))
                versions.Add(reader.GetString(0));
        }
        return versions;
    }

    public async Task<List<CodeListReference>> GetAllCodeListReferencesAsync(string? sdtmCtVersion)
    {
        if (string.IsNullOrWhiteSpace(sdtmCtVersion))
            return await GetAllCodeListReferencesAsync();

        var mask = await ResolveSdtmCtVersionMaskAsync(sdtmCtVersion);
        if (mask is not { } m)
            return [];

        const string sql = """
            SELECT code_list_ref, code_list_code, code_list_name, extensible
            FROM sdtm_ct_code_list
            WHERE ((version_mask_lo & @maskLo) != 0 OR (version_mask_hi & @maskHi) != 0)
              AND code_list_ref IS NOT NULL AND code_list_ref != ''
            ORDER BY code_list_ref
            """;
        var result = new List<CodeListReference>();
        using var reader = await sqlSugar.AsTenant().GetConnectionScope("setting").Ado.GetDataReaderAsync(sql,
            new SugarParameter("@maskLo", m.MaskLo),
            new SugarParameter("@maskHi", m.MaskHi));
        while (reader.Read())
        {
            result.Add(new CodeListReference
            {
                CodeListRef = reader.IsDBNull(0) ? null : reader.GetString(0),
                CodeListCode = reader.IsDBNull(1) ? null : reader.GetString(1),
                CodeListName = reader.IsDBNull(2) ? null : reader.GetString(2),
                Extensible = reader.IsDBNull(3) ? null : reader.GetString(3),
            });
        }
        return result;
    }

    public async Task<CodeListReference?> GetCodeListReferenceByOidAsync(string? codeListOid, string? sdtmCtVersion)
    {
        if (string.IsNullOrWhiteSpace(sdtmCtVersion))
            return await GetCodeListReferenceByOidAsync(codeListOid);
        if (string.IsNullOrWhiteSpace(codeListOid))
            return null;

        var mask = await ResolveSdtmCtVersionMaskAsync(sdtmCtVersion);
        if (mask is not { } m)
            return null;

        const string sql = """
            SELECT code_list_ref, code_list_code, code_list_name, extensible
            FROM sdtm_ct_code_list
            WHERE code_list_ref = @oid
              AND ((version_mask_lo & @maskLo) != 0 OR (version_mask_hi & @maskHi) != 0)
            LIMIT 1
            """;
        using var reader = await sqlSugar.AsTenant().GetConnectionScope("setting").Ado.GetDataReaderAsync(sql,
            new SugarParameter("@oid", codeListOid),
            new SugarParameter("@maskLo", m.MaskLo),
            new SugarParameter("@maskHi", m.MaskHi));
        if (!reader.Read())
            return null;

        return new CodeListReference
        {
            CodeListRef = reader.IsDBNull(0) ? null : reader.GetString(0),
            CodeListCode = reader.IsDBNull(1) ? null : reader.GetString(1),
            CodeListName = reader.IsDBNull(2) ? null : reader.GetString(2),
            Extensible = reader.IsDBNull(3) ? null : reader.GetString(3),
        };
    }

    public async Task<List<CodeListTerm>> GetCodeListTermsAsync(string? codeListOid, string? sdtmCtVersion)
    {
        if (string.IsNullOrWhiteSpace(sdtmCtVersion))
            return await GetCodeListTermsAsync(codeListOid);
        if (string.IsNullOrWhiteSpace(codeListOid))
            return [];

        var mask = await ResolveSdtmCtVersionMaskAsync(sdtmCtVersion);
        if (mask is not { } m)
            return [];

        const string sql = """
            SELECT id, code_list_ref, code_value, code, decoded_value
            FROM sdtm_ct_term
            WHERE code_list_ref = @oid
              AND ((version_mask_lo & @maskLo) != 0 OR (version_mask_hi & @maskHi) != 0)
            """;
        var result = new List<CodeListTerm>();
        using var reader = await sqlSugar.AsTenant().GetConnectionScope("setting").Ado.GetDataReaderAsync(sql,
            new SugarParameter("@oid", codeListOid),
            new SugarParameter("@maskLo", m.MaskLo),
            new SugarParameter("@maskHi", m.MaskHi));
        while (reader.Read())
        {
            result.Add(new CodeListTerm
            {
                Id = reader.GetInt32(0),
                CodeListRef = reader.IsDBNull(1) ? null : reader.GetString(1),
                CodeValue = reader.IsDBNull(2) ? null : reader.GetString(2),
                Code = reader.IsDBNull(3) ? null : reader.GetString(3),
                DecodedValue = reader.IsDBNull(4) ? null : reader.GetString(4),
            });
        }
        return result;
    }

    public async Task<List<CodeListTerm>> GetCodeListTermsByCodeAsync(string? codeListCode, string? sdtmCtVersion)
    {
        if (string.IsNullOrWhiteSpace(sdtmCtVersion))
            return await GetCodeListTermsByCodeAsync(codeListCode);
        if (string.IsNullOrWhiteSpace(codeListCode))
            return [];

        var mask = await ResolveSdtmCtVersionMaskAsync(sdtmCtVersion);
        if (mask is not { } m)
            return [];

        const string sql = """
            SELECT t.id, t.code_list_ref, t.code_value, t.code, t.decoded_value
            FROM sdtm_ct_term t
            INNER JOIN sdtm_ct_code_list c ON c.code_list_ref = t.code_list_ref
            WHERE c.code_list_code = @code
              AND ((c.version_mask_lo & @maskLo) != 0 OR (c.version_mask_hi & @maskHi) != 0)
              AND ((t.version_mask_lo & @maskLo) != 0 OR (t.version_mask_hi & @maskHi) != 0)
            """;
        var terms = new List<CodeListTerm>();
        using var reader = await sqlSugar.AsTenant().GetConnectionScope("setting").Ado.GetDataReaderAsync(sql,
            new SugarParameter("@code", codeListCode),
            new SugarParameter("@maskLo", m.MaskLo),
            new SugarParameter("@maskHi", m.MaskHi));
        while (reader.Read())
        {
            terms.Add(new CodeListTerm
            {
                Id = reader.GetInt32(0),
                CodeListRef = reader.IsDBNull(1) ? null : reader.GetString(1),
                CodeValue = reader.IsDBNull(2) ? null : reader.GetString(2),
                Code = reader.IsDBNull(3) ? null : reader.GetString(3),
                DecodedValue = reader.IsDBNull(4) ? null : reader.GetString(4),
            });
        }

        return terms
            .GroupBy(term => new { term.CodeValue, term.Code, term.DecodedValue })
            .Select(group => group.First())
            .ToList();
    }

    public async Task<CodeListTerm?> GetCodeListTermAsync(string? codeListOid, string? term, string? sdtmCtVersion)
    {
        if (string.IsNullOrWhiteSpace(sdtmCtVersion))
            return await GetCodeListTermAsync(codeListOid, term);
        if (string.IsNullOrWhiteSpace(codeListOid) || string.IsNullOrWhiteSpace(term))
            return null;

        var mask = await ResolveSdtmCtVersionMaskAsync(sdtmCtVersion);
        if (mask is not { } m)
            return null;

        const string sql = """
            SELECT id, code_list_ref, code_value, code, decoded_value
            FROM sdtm_ct_term
            WHERE code_list_ref = @oid AND code_value = @term
              AND ((version_mask_lo & @maskLo) != 0 OR (version_mask_hi & @maskHi) != 0)
            LIMIT 1
            """;
        using var reader = await sqlSugar.AsTenant().GetConnectionScope("setting").Ado.GetDataReaderAsync(sql,
            new SugarParameter("@oid", codeListOid),
            new SugarParameter("@term", term),
            new SugarParameter("@maskLo", m.MaskLo),
            new SugarParameter("@maskHi", m.MaskHi));
        if (!reader.Read())
            return null;

        return new CodeListTerm
        {
            Id = reader.GetInt32(0),
            CodeListRef = reader.IsDBNull(1) ? null : reader.GetString(1),
            CodeValue = reader.IsDBNull(2) ? null : reader.GetString(2),
            Code = reader.IsDBNull(3) ? null : reader.GetString(3),
            DecodedValue = reader.IsDBNull(4) ? null : reader.GetString(4),
        };
    }

    private async Task<(long MaskLo, long MaskHi)?> ResolveSdtmCtVersionMaskAsync(string sdtmCtVersion)
    {
        var setting = sqlSugar.AsTenant().GetConnectionScope("setting");
        using (var catalog = await setting.Ado.GetDataReaderAsync(
                   "SELECT 1 FROM sqlite_master WHERE name = 'sdtm_ct_version' AND type IN ('table', 'view')"))
        {
            if (!catalog.Read())
                return null;
        }

        var normalized = sdtmCtVersion.Trim();
        const string sql = "SELECT bit_index FROM sdtm_ct_version WHERE version_date = @version LIMIT 1";
        using var reader = await setting.Ado.GetDataReaderAsync(sql,
            new SugarParameter("@version", normalized));
        if (!reader.Read())
            return null;

        return SdtmCtVersion.GetVersionMask(reader.GetInt32(0));
    }
}