using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using PatChes.Controls.DataGrid;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Models.Enums;
using PatChes.Services.Interface;
using FluentValidation;
using FluentValidation.Results;
using MapsterMapper;
using SqlSugar;

namespace PatChes.Services;

public class IssueService(ISqlSugarClient sqlSugar, IMapper mapper) : IIssueService
{
    public async Task SyncIssuesAsync<TDto>(TDto dto, string entityType, int entityId,int projectId,CdiscDataType cdiscDataType, IEnumerable<ValidationFailure> failures)
        where TDto : BaseDto
    {
        var failureList = failures.ToList();
        var now = DateTime.UtcNow;

        var errorDictionary = failureList
            .GroupBy(x => x.PropertyName)
            .ToDictionary(
                g => g.Key,
                g => g.Select(x => new DataGridValidationResult(
                    x.ErrorMessage,
                    x.Severity == Severity.Error
                        ? DataGridValidationSeverity.Error
                        : DataGridValidationSeverity.Warning)).ToList());
        
        dto.SetErrorDictionary(errorDictionary);
        
        await SyncErrorDictionaryAsync(entityType, entityId,projectId,cdiscDataType, errorDictionary);
    }

    public async Task SyncErrorDictionaryAsync(string entityType, int entityId,int projectId,CdiscDataType cdiscDataType, Dictionary<string, List<DataGridValidationResult>> errorDictionary)
    {
        var now = DateTime.UtcNow;

        var issues = errorDictionary
            .SelectMany(pair => pair.Value.Select(result => new Issue
            {
                EntityType = entityType,
                EntityId = entityId,
                ProjectId = projectId,
                CdiscDataType = cdiscDataType,
                PropertyName = pair.Key,
                ErrorMessage = result.Message,
                Severity = result.Severity==DataGridValidationSeverity.Error?"Error":"Warning",
                CreatedAt = now,
                UpdatedAt = now
            }))
            .ToList();

        await sqlSugar.Deleteable<Issue>()
            .Where(x => x.EntityType == entityType && x.EntityId == entityId && x.ProjectId == projectId && x.CdiscDataType == cdiscDataType)
            .ExecuteCommandAsync();

        if (issues.Count > 0)
        {
            await sqlSugar.Insertable(issues).ExecuteCommandAsync();
        }
    }

    public async Task RestoreErrorsAsync<TDto>(TDto dto, string entityType, int entityId, int projectId, CdiscDataType cdiscDataType)
        where TDto : BaseDto
    {
        var issues = await sqlSugar.Queryable<Issue>()
            .Where(x => x.EntityType == entityType && x.EntityId == entityId && x.ProjectId == projectId && x.CdiscDataType == cdiscDataType)
            .ToListAsync();

        dto.SetErrorDictionary(BuildErrorDictionary(issues));
    }

    public async Task RestoreErrorsAsync<TDto>(IReadOnlyList<TDto> dtos, string entityType, Func<TDto, int> entityIdSelector)
        where TDto : BaseDto
    {
        if (dtos.Count == 0)
            return;

        var contexts = dtos
            .Select(dto => new
            {
                Dto = dto,
                EntityId = entityIdSelector(dto)
            })
            .Where(item => item.EntityId > 0)
            .GroupBy(item => (item.Dto.ProjectId, item.Dto.CdiscDataType))
            .ToList();

        foreach (var context in contexts)
        {
            var entityIds = context.Select(item => item.EntityId).Distinct().ToList();
            var issues = await sqlSugar.Queryable<Issue>()
                .Where(x => x.EntityType == entityType &&
                            x.ProjectId == context.Key.ProjectId &&
                            x.CdiscDataType == context.Key.CdiscDataType &&
                            entityIds.Contains(x.EntityId))
                .ToListAsync();
            var issuesByEntity = issues
                .GroupBy(issue => issue.EntityId)
                .ToDictionary(group => group.Key, group => BuildErrorDictionary(group));

            foreach (var item in context)
            {
                item.Dto.SetErrorDictionary(issuesByEntity.TryGetValue(item.EntityId, out var errors)
                    ? errors
                    : new Dictionary<string, List<DataGridValidationResult>>());
            }
        }
    }

    public async Task SyncErrorDictionariesAsync(
        IReadOnlyList<(BaseDto Dto, int EntityId)> items,
        string entityType)
    {
        if (items.Count == 0)
            return;

        var validItems = items
            .Where(item => item.EntityId > 0)
            .GroupBy(item => (item.Dto.ProjectId, item.Dto.CdiscDataType))
            .ToList();
        foreach (var context in validItems)
        {
            var entityIds = context.Select(item => item.EntityId).Distinct().ToList();
            var now = DateTime.UtcNow;
            var issues = context
                .SelectMany(item => item.Dto.Errors.SelectMany(pair => pair.Value.Select(result => new Issue
                {
                    EntityType = entityType,
                    EntityId = item.EntityId,
                    ProjectId = item.Dto.ProjectId,
                    CdiscDataType = item.Dto.CdiscDataType,
                    PropertyName = pair.Key,
                    ErrorMessage = result.Message,
                    Severity = result.Severity == DataGridValidationSeverity.Error ? "Error" : "Warning",
                    CreatedAt = now,
                    UpdatedAt = now
                })))
                .ToList();

            await sqlSugar.Ado.BeginTranAsync();
            try
            {
                await sqlSugar.Deleteable<Issue>()
                    .Where(x => x.EntityType == entityType &&
                                x.ProjectId == context.Key.ProjectId &&
                                x.CdiscDataType == context.Key.CdiscDataType &&
                                entityIds.Contains(x.EntityId))
                    .ExecuteCommandAsync();
                if (issues.Count > 0)
                    await sqlSugar.Insertable(issues).ExecuteCommandAsync();
                await sqlSugar.Ado.CommitTranAsync();
            }
            catch
            {
                await sqlSugar.Ado.RollbackTranAsync();
                throw;
            }
        }
    }

    private static Dictionary<string, List<DataGridValidationResult>> BuildErrorDictionary(IEnumerable<Issue> issues)
    {
        return issues
            .GroupBy(x => x.PropertyName)
            .ToDictionary(
                g => g.Key,
                g => g.Select(x => new DataGridValidationResult(
                    x.ErrorMessage,
                    x.Severity == "Error"
                        ? DataGridValidationSeverity.Error
                        : DataGridValidationSeverity.Warning)).ToList());
    }

    public async Task<List<IssueDto>> GetIssuesAsync(string entityType, int entityId, int projectId, CdiscDataType cdiscDataType)
    {
        return await sqlSugar.Queryable<Issue>()
            .Where(x => x.EntityType == entityType && x.EntityId == entityId && x.ProjectId == projectId && x.CdiscDataType == cdiscDataType)
            .Select<IssueDto>()
            .ToListAsync();
    }

    public async Task<List<IssueDto>> GetProjectIssuesAsync(int projectId, CdiscDataType cdiscDataType)
    {
        return await sqlSugar.Queryable<Issue>()
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == cdiscDataType)
            .OrderBy(x => x.Severity == "Error" ? 0 : 1)
            .OrderByDescending(x => x.UpdatedAt)
            .Select<IssueDto>()
            .ToListAsync();
    }

    public async Task<int> DeleteIssuesAsync(int projectId, CdiscDataType cdiscDataType, IReadOnlyList<int> issueIds)
    {
        if (issueIds.Count == 0)
            return 0;

        return await sqlSugar.Deleteable<Issue>()
            .Where(x => x.ProjectId == projectId && x.CdiscDataType == cdiscDataType && issueIds.Contains(x.Id))
            .ExecuteCommandAsync();
    }
}
