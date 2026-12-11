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
using static PatChes.Services.VariableService;

namespace PatChes.Services;

public class TermService(ISqlSugarClient sqlSugar, IIssueService issueService, ICurrentProjectService currentProjectService) : ITermService
{

    private (int ProjectId, CdiscDataType DataType) GetCurrentProjectContext()
    {
        var projectId = currentProjectService.CurrentProject?.Id ?? 0;
        var dataType = currentProjectService.CdiscDataType;
        return (projectId, dataType);
    }

    internal const string TermColumns = """
        t.Id, t.Name, t.CommentId, t.CodeListId, t.CodeListUniqueId, t.[Order],
        t.Code, t.DecodedValue, t.HasErrors, t.IsNameDuplicate, t.DecodedValueConsistent,
        t.CdiscDataType, t.ProjectId
        """;

    internal static Term ReadTerm(IDataRecord row) => new()
    {
        Id = row.GetInt32(0),
        Name = GetStringOrNull(row, 1),
        CommentId = GetInt32OrNull(row, 2) ?? 0,
        CodeListId = GetInt32OrNull(row, 3) ?? 0,
        CodeListUniqueId = GetStringOrNull(row, 4),
        Order = row.IsDBNull(5) ? 0 : row.GetFloat(5),
        Code = GetStringOrNull(row, 6),
        DecodedValue = GetStringOrNull(row, 7),
        HasErrors = GetBooleanOrDefault(row, 8),
        IsNameDuplicate = GetBooleanOrDefault(row, 9),
        DecodedValueConsistent = row.IsDBNull(10) || row.GetBoolean(10),
        CdiscDataType = (CdiscDataType)row.GetInt32(11),
        ProjectId = row.GetInt32(12)
    };

    public async Task<List<TermDto>> GetAllTermDtosAsync()
    {
        const string sql = $"""
            SELECT {TermColumns}, {CodeListColumns}
            FROM [Term] AS t
            LEFT JOIN [CodeList] AS l ON l.Id = COALESCE(t.CodeListId, 0)
            WHERE t.ProjectId = @projectId AND t.CdiscDataType = @dataType
            ORDER BY t.Id
            """;
        var (projectId, dataType) = GetCurrentProjectContext();
        var list = new List<TermDto>();
        using (var reader = await OpenProjectMetadataReaderAsync(sqlSugar, sql, projectId, dataType))
        {
            var codeLists = new Dictionary<int, CodeList>();
            var codeListColumn = reader.GetOrdinal("CodeListRowId");
            while (reader.Read())
            {
                list.Add(new TermDto
                {
                    Id = reader.GetInt32(0),
                    Name = GetStringOrNull(reader, 1),
                    CommentId = GetInt32OrNull(reader, 2) ?? 0,
                    CodeListId = GetInt32OrNull(reader, 3) ?? 0,
                    CodeListUniqueId = GetStringOrNull(reader, 4),
                    Order = reader.IsDBNull(5) ? 0 : reader.GetFloat(5),
                    Code = GetStringOrNull(reader, 6),
                    DecodedValue = GetStringOrNull(reader, 7),
                    HasErrors = GetBooleanOrDefault(reader, 8),
                    IsNameDuplicate = GetBooleanOrDefault(reader, 9),
                    DecodedValueConsistent = reader.IsDBNull(10) || reader.GetBoolean(10),
                    CdiscDataType = (CdiscDataType)reader.GetInt32(11),
                    ProjectId = reader.GetInt32(12),
                    CodeList = ReadRelated(reader, codeListColumn, codeLists, ReadCodeList)
                });
            }
        }
        await issueService.RestoreErrorsAsync(list, nameof(TermDto), static dto => dto.Id);
        return list;
    }

    public async Task<List<TermDto>> GetAllTermDtosWithoutErrorAsync()
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        var list = await sqlSugar.Queryable<Term>()
            .Includes(o=>o.CodeList)
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == dataType && !x.HasErrors)
            .Select(o=>new TermDto(){CodeList = o.CodeList},true)
            .ToListAsync();
        return list;
    }

    public async Task<List<Term>> GetAllTermsWithoutErrorAsync()
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        return await sqlSugar.Queryable<Term>()
            .Includes(o=>o.CodeList)
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == dataType && !x.HasErrors)
            .ToListAsync();
    }

    public async Task<List<Term>?> GetTermsByCodeListIdAsync(int? codeListId)
    {
        return await sqlSugar.Queryable<Term>()
            .Includes(o => o.CodeList)
            .Where(x => x.CodeListId == codeListId)
            .ToListAsync();
    }

    public async Task<List<TermDto>?> GetTermDtosByCodeListIdAsync(int? codeListId)
    {
        return await sqlSugar.Queryable<Term>()
            .Includes(o => o.CodeList)
            .Where(x => x.CodeListId == codeListId)
            .Select(o=>new TermDto(){CodeList = o.CodeList},true)
            .ToListAsync();
    }

    public async Task<List<string?>> GetTermCodesByCodeListIdAsync(string? codeListId)
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        var list = await sqlSugar.Queryable<Term>()
            .Includes(o=>o.CodeList)
            .Where(x => x.ProjectId == projectId 
                        && x.CdiscDataType == dataType
                        && !string.IsNullOrWhiteSpace(x.Code)
                        && x.CodeListUniqueId==codeListId).ToListAsync();
        return list.Select(o=>o.Code).Distinct().ToList();
    }

    public async Task<CodeListTerm?> GetCodeListTermByCodeValueAsync(string? codeListCode, string? codeValue)
    {
        return await sqlSugar.AsTenant()
            .QueryableWithAttr<CodeListTerm>()
            .AsWithAttr()
            .LeftJoin<CodeListReference>((a,b)=>a.CodeListRef==b.CodeListRef)
            .Where((a,b)=>a.CodeValue == codeValue && b.CodeListCode == codeListCode)
            .FirstAsync();
    }

    public async Task<Dictionary<string, CodeListTerm?>> GetTermDictionaryByCodeListCodeAsync(string? codeListCode)
    {
        var codeListTerms = await sqlSugar.AsTenant()
            .QueryableWithAttr<CodeListTerm>()
            .AsWithAttr()
            .LeftJoin<CodeListReference>((a,b)=>a.CodeListRef==b.CodeListRef)
            .Where((a,b)=>b.CodeListCode == codeListCode)
            .ToListAsync();
        var dictionary = codeListTerms
            .Where(o=>!string.IsNullOrWhiteSpace(o.CodeValue))
            .GroupBy(o=>o.CodeValue!)
            .ToDictionary(k=>k.Key,
                v=>v.FirstOrDefault());
        return dictionary;
    }

    public async Task<int> DeleteTermAsync(TermDto term)
    {
        return await sqlSugar.Deleteable(term.ToEntity())
            .ExecuteCommandAsync();
    }

    public async Task<int> UpdateTermAsync(TermDto termDto)
    {
        return await sqlSugar.Updateable(termDto.ToEntity()).ExecuteCommandAsync();
    }

    public async Task<TermDto> InsertTermAsync(Term term)
    {
        var entity = await sqlSugar.Insertable(term)
            .ExecuteReturnEntityAsync();
        return entity.ToDto();
    }

    public async Task<TermDto> InsertTermAsync(TermDto termDto)
    {
        var term = termDto.ToEntity();
        return await InsertTermAsync(term);
    }

    public async Task<int> InsertTermsAsync(List<Term> terms)
    {
        return await sqlSugar.Insertable(terms)
            .ExecuteCommandAsync();
    }


    public async Task<int> SaveTermsAsync(List<TermDto> terms)
    {
        var list = terms.Select(static dto => dto.ToEntity()).ToList();
        var x= await sqlSugar.Storageable(list).ToStorageAsync();
        var res1 = await x.AsInsertable.ExecuteCommandAsync();
        var res2 = await x.AsUpdateable.ExecuteCommandAsync();

        await issueService.SyncIssuesAsync(terms, nameof(TermDto), dto => dto.Id);

        return res1+res2;
    }
}