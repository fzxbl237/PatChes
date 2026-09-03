using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using PatChes.Extensions;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Models.Enums;
using PatChes.Models.Settings;
using PatChes.Services.Interface;
using MapsterMapper;
using SqlSugar;

namespace PatChes.Services;

public class TermService(ISqlSugarClient sqlSugar, IMapper mapper, IIssueService issueService, ICurrentProjectService currentProjectService) : ITermService
{

    private (int ProjectId, CdiscDataType DataType) GetCurrentProjectContext()
    {
        var projectId = currentProjectService.CurrentProject?.Id ?? 0;
        var dataType = currentProjectService.CdiscDataType;
        return (projectId, dataType);
    }

    public async Task<List<TermDto>> GetAllTermDtosAsync()
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        var list = await sqlSugar.Queryable<Term>()
            .Includes(o=>o.CodeList)
            .Where(x => x.ProjectId == projectId && x.CdiscDataType==dataType)
            .Select(o=>new TermDto(){CodeList = o.CodeList},true)
            .ToListAsync();
        await issueService.RestoreIssuesAsync(list.Cast<BaseDto>(), nameof(TermDto), dto => dto.Id);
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
        return await sqlSugar.Deleteable(mapper.Map<Term>(term))
            .ExecuteCommandAsync();
    }

    public async Task<int> UpdateTermAsync(TermDto termDto)
    {
        return await sqlSugar.Updateable(mapper.Map<Term>(termDto)).ExecuteCommandAsync();
    }

    public async Task<TermDto> InsertTermAsync(Term term)
    {
        var entity = await sqlSugar.Insertable(term)
            .ExecuteReturnEntityAsync();
        return mapper.Map<TermDto>(entity);
    }

    public async Task<TermDto> InsertTermAsync(TermDto termDto)
    {
        var term = mapper.Map<Term>(termDto);
        return await InsertTermAsync(term);
    }

    public async Task<int> InsertTermsAsync(List<Term> terms)
    {
        return await sqlSugar.Insertable(terms)
            .ExecuteCommandAsync();
    }


    public async Task<int> SaveTermsAsync(List<TermDto> terms)
    {
        var list = mapper.Map<List<Term>>(terms);
        var x= await sqlSugar.Storageable(list).ToStorageAsync();
        var res1 = await x.AsInsertable.ExecuteCommandAsync();
        var res2 = await x.AsUpdateable.ExecuteCommandAsync();

        await issueService.SyncIssuesAsync(terms, nameof(TermDto), dto => dto.Id);

        return res1+res2;
    }
}