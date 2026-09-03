using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using PatChes.Extensions;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Models.Enums;
using PatChes.Services.Interface;
using MapsterMapper;
using SqlSugar;

namespace PatChes.Services;

public class ValueLevelService(ISqlSugarClient sqlSugar, IMapper mapper, IIssueService issueService, ICurrentProjectService currentProjectService) : IValueLevelService
{
    private (int ProjectId, CdiscDataType DataType) GetCurrentProjectContext()
    {
        var projectId = currentProjectService.CurrentProject?.Id ?? 0;
        var dataType = currentProjectService.CdiscDataType;
        return (projectId, dataType);
    }

    public async Task<List<ValueLevelDto>> GetAllValueLevelDtosAsync()
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        var list = await sqlSugar.Queryable<ValueLevel>()
            .Includes(o => o.DatasetEntity)
            .Includes(o => o.VariableEntity)
            .Includes(o=>o.WhereClauses,wc=>wc.VariableEntity,var=>var.CodeList)
            .Includes(o => o.CodeList)
            .Includes(o => o.Method)
            .Includes(o => o.Comment)
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == dataType)
            .Select(o=> new ValueLevelDto(){
                DatasetEntity = o.DatasetEntity,
                VariableEntity = o.VariableEntity,
                Method = o.Method,
                //WhereClauses = o.WhereClauses,
                CodeList = o.CodeList,
                Comment = o.Comment
            },true)
            .ToListAsync();

        //await issueService.RestoreIssuesAsync(list.Cast<BaseDto>(), nameof(ValueLevelDto), dto => dto.Id);

        return list;
    }

    public async Task<List<ValueLevelDto>> GetAllValueLevelDtosWithoutErrorAsync()
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        return await sqlSugar.Queryable<ValueLevel>()
            .Includes(o => o.CodeList)
            .Includes(o => o.WhereClauses)
            .Includes(o => o.Method)
            .Includes(o => o.Comment)
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == dataType && !x.HasErrors)
            .Select(o => new ValueLevelDto
            {
                CodeList = o.CodeList,
                Method = o.Method,
                Comment = o.Comment
            }, true)
            .ToListAsync();
    }

    public async Task<List<ValueLevel>> GetAllValueLevelsWithoutErrorAsync()
    {
        var (projectId, dataType) = GetCurrentProjectContext();
        return await sqlSugar.Queryable<ValueLevel>()
            .Includes(o => o.CodeList)
            .Includes(o => o.Method)
            .Includes(o => o.Comment)
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == dataType && !x.HasErrors)
            .ToListAsync();
    }

    public async Task<int> DeleteValueLevelAsync(ValueLevelDto valueLevelDto)
    {
        return await sqlSugar.Deleteable(mapper.Map<ValueLevel>(valueLevelDto)).ExecuteCommandAsync();
    }

    public async Task<int> UpdateValueLevelAsync(ValueLevelDto valueLevelDto)
    {
        return await sqlSugar.Updateable(mapper.Map<ValueLevel>(valueLevelDto)).ExecuteCommandAsync();
    }

    public async Task<ValueLevelDto> InsertValueLevelAsync(ValueLevel valueLevel)
    {
        var entity = await sqlSugar.Insertable(valueLevel).ExecuteReturnEntityAsync();
        return mapper.Map<ValueLevelDto>(entity);
    }

    public async Task<ValueLevelDto> InsertValueLevelAsync(ValueLevelDto valueLevelDto)
    {
        var valueLevel = mapper.Map<ValueLevel>(valueLevelDto);
        return await InsertValueLevelAsync(valueLevel);
    }

    public async Task<bool> SaveValueLevelsAsync(List<ValueLevelDto> valueLevels)
    {
        var list = mapper.Map<List<ValueLevel>>(valueLevels);
        var executeCommandAsync = await sqlSugar.UpdateNav(list, new UpdateNavRootOptions() { IsInsertRoot = true })
            .Include(x => x.WhereClauses).ExecuteCommandAsync();
        // var storage = await sqlSugar.Storageable(list).ToStorageAsync();
        // var inserted = await storage.AsInsertable.ExecuteCommandAsync();
        // var updated = await storage.AsUpdateable.ExecuteCommandAsync();
        //await issueService.SyncIssuesAsync(valueLevels, nameof(ValueLevelDto), dto => dto.Id);
        return executeCommandAsync;
    }
}
