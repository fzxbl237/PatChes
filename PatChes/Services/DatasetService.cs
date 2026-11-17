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
using MapsterMapper;
using SqlSugar;

namespace PatChes.Services;

public class DatasetService(
    SqlSugarScope sqlSugar,
    IMapper mapper,
    IIssueService issueService,
    ICurrentProjectService currentProjectService,
    ILookupStore lookupStore) : IDatasetService
{

    public async Task<List<DatasetDto>> GetAllDatasetsAsync()
    {
        var projectId = currentProjectService.CurrentProject?.Id ?? 0;
        var dataType = currentProjectService.CdiscDataType;

        var list = await sqlSugar.Queryable<Dataset>()
            .Includes(o=>o.Comment)
            .Where(x => x.ProjectId == projectId && x.CdiscDataType==dataType)
            .Select(o=> new DatasetDto(){
                Comment = o.Comment
            },true).ToListAsync();
        //await issueService.RestoreIssuesAsync(dtos.Cast<BaseDto>(), nameof(DatasetDto), dto => dto.Id);
        return list;
    }

    public async Task<List<Dataset>> GetAllDatasetsWithoutErrorAsync()
    {
        var projectId = currentProjectService.CurrentProject?.Id ?? 0;
        var dataType = currentProjectService.CdiscDataType;

        return await sqlSugar.Queryable<Dataset>()
            .Includes(o => o.Comment)
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == dataType && !x.HasErrors)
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

    public async Task<List<DatasetDto>> GetAllDatasetDtosWithoutErrorAsync()
    {
        var projectId = currentProjectService.CurrentProject?.Id ?? 0;
        var dataType = currentProjectService.CdiscDataType;

        return await sqlSugar.Queryable<Dataset>()
            .Includes(o => o.Comment)
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == dataType && !x.HasErrors)
            .Select(o => new DatasetDto
            {
                Comment = o.Comment
            }, true)
            .ToListAsync();
    }

    public async Task<DatasetDto> InsertDatasetAsync(DatasetDto datasetDto)
    {
        var dataset = mapper.Map<Dataset>(datasetDto);
        var entity = await sqlSugar.Insertable(dataset).ExecuteReturnEntityAsync();
        await lookupStore.RefreshAsync(LookupKind.Dataset);
        return mapper.Map<DatasetDto>(entity);
    }

    public async Task<bool> InsertDatasetsAsync(List<Dataset> datasets)
    {
        var result = await sqlSugar.InsertNav(datasets)
            .Include(o=>o.Variables)
            .ThenInclude(v=>v.CodeList)
            .ThenInclude(c=>c.Terms)
            .ExecuteCommandAsync();
        await lookupStore.RefreshAsync(LookupKind.Dataset);
        return result;
    }

    public async Task<int> UpdateDatasetAsync(DatasetDto datasetDto)
    {
        var result = await sqlSugar.Updateable(mapper.Map<Dataset>(datasetDto)).ExecuteCommandAsync();
        await lookupStore.RefreshAsync(LookupKind.Dataset);
        return result;
    }

    public async Task<int> SaveDatasetsAsync(IReadOnlyList<DatasetDto> datasetDtos)
    {
        var list = mapper.Map<List<Dataset>>(datasetDtos);
        await sqlSugar.Utilities.PageEachAsync(list, 200, async pageList =>
        {
            var storage = await sqlSugar.Storageable(pageList).ToStorageAsync();
            await storage.AsInsertable.ExecuteCommandAsync();
            await storage.AsUpdateable.ExecuteCommandAsync();
        });
        await lookupStore.RefreshAsync(LookupKind.Dataset);
        return 1;
    }

    public async Task<bool> DeleteDatasetAsync(DatasetDto datasetDto)
    {
        if (datasetDto.Id <= 0)
            return false;

        var projectId = datasetDto.ProjectId > 0
            ? datasetDto.ProjectId
            : currentProjectService.CurrentProject?.Id ?? 0;
        if (projectId <= 0)
            return false;

        var projectDb = sqlSugar.GetConnectionScope("project");
        await projectDb.Ado.BeginTranAsync();
        try
        {
            var valueLevelIds = await projectDb.Queryable<ValueLevel>()
                .Where(o => o.ProjectId == projectId && o.DatasetId == datasetDto.Id)
                .Select(o => o.Id)
                .ToListAsync();
            var variableIds = await projectDb.Queryable<Variable>()
                .Where(o => o.ProjectId == projectId && o.DatasetId == datasetDto.Id)
                .Select(o => o.Id)
                .ToListAsync();

            if (valueLevelIds.Count > 0)
            {
                await projectDb.Deleteable<Issue>()
                    .Where(o => o.ProjectId == projectId &&
                                o.CdiscDataType == datasetDto.CdiscDataType &&
                                o.EntityType == nameof(ValueLevel) &&
                                valueLevelIds.Contains(o.EntityId))
                    .ExecuteCommandAsync();
                await projectDb.Deleteable<WhereClause>()
                    .Where(o => valueLevelIds.Contains(o.ValueLevelId))
                    .ExecuteCommandAsync();
                await projectDb.Deleteable<ValueLevel>()
                    .Where(o => valueLevelIds.Contains(o.Id))
                    .ExecuteCommandAsync();
            }

            if (variableIds.Count > 0)
            {
                await projectDb.Deleteable<Issue>()
                    .Where(o => o.ProjectId == projectId &&
                                o.CdiscDataType == datasetDto.CdiscDataType &&
                                o.EntityType == nameof(Variable) &&
                                variableIds.Contains(o.EntityId))
                    .ExecuteCommandAsync();
                await projectDb.Deleteable<Variable>()
                    .Where(o => variableIds.Contains(o.Id))
                    .ExecuteCommandAsync();
            }

            await projectDb.Deleteable<Issue>()
                .Where(o => o.ProjectId == projectId &&
                            o.CdiscDataType == datasetDto.CdiscDataType &&
                            o.EntityType == nameof(DatasetDto) &&
                            o.EntityId == datasetDto.Id)
                .ExecuteCommandAsync();
            var deleted = await projectDb.Deleteable<Dataset>()
                .Where(o => o.ProjectId == projectId &&
                            o.CdiscDataType == datasetDto.CdiscDataType &&
                            o.Id == datasetDto.Id)
                .ExecuteCommandAsync();

            await projectDb.Ado.CommitTranAsync();
            await lookupStore.RefreshAsync(LookupKind.Dataset);
            return deleted > 0;
        }
        catch
        {
            await projectDb.Ado.RollbackTranAsync();
            throw;
        }
    }

    public async Task<bool> DeleteDatasetsByProjectIdAsync(int projectId, ISqlSugarClient? projectDb = null)
    {
        var ownsTransaction = projectDb == null;
        projectDb ??= sqlSugar.GetConnectionScope("project");
        if (ownsTransaction)
            await projectDb.Ado.BeginTranAsync();
        try
        {
            var valueLevelIds = await projectDb.Queryable<ValueLevel>()
                .Where(o => o.ProjectId == projectId)
                .Select(o => o.Id)
                .ToListAsync();

            await projectDb.Deleteable<Issue>()
                .Where(o => o.ProjectId == projectId)
                .ExecuteCommandAsync();
            if (valueLevelIds.Count > 0)
            {
                await projectDb.Deleteable<WhereClause>()
                    .Where(o => valueLevelIds.Contains(o.ValueLevelId))
                    .ExecuteCommandAsync();
            }

            await projectDb.Deleteable<ValueLevel>()
                .Where(o => o.ProjectId == projectId)
                .ExecuteCommandAsync();
            await projectDb.Deleteable<Term>()
                .Where(o => o.ProjectId == projectId)
                .ExecuteCommandAsync();
            await projectDb.Deleteable<Variable>()
                .Where(o => o.ProjectId == projectId)
                .ExecuteCommandAsync();
            await projectDb.Deleteable<CodeList>()
                .Where(o => o.ProjectId == projectId)
                .ExecuteCommandAsync();
            await projectDb.Deleteable<Dataset>()
                .Where(o => o.ProjectId == projectId)
                .ExecuteCommandAsync();
            await projectDb.Deleteable<Method>()
                .Where(o => o.ProjectId == projectId)
                .ExecuteCommandAsync();
            await projectDb.Deleteable<Comment>()
                .Where(o => o.ProjectId == projectId)
                .ExecuteCommandAsync();
            await projectDb.Deleteable<Document>()
                .Where(o => o.ProjectId == projectId)
                .ExecuteCommandAsync();
            await projectDb.Deleteable<Dictionary>()
                .Where(o => o.ProjectId == projectId)
                .ExecuteCommandAsync();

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
        foreach (var dataset in datasets)
        {
            await sqlSugar.InsertNav(dataset).Include(o => o.Variables).ExecuteReturnEntityAsync();
        }

        await lookupStore.RefreshAsync(LookupKind.Dataset);
    }
}