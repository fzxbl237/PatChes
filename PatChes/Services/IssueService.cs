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
using SqlSugar;
using static PatChes.Services.VariableService;

namespace PatChes.Services;

public class IssueService(ISqlSugarClient sqlSugar) : IIssueService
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

        var dataTypes = dtos
            .Select(dto => (Dto: dto, EntityId: entityIdSelector(dto)))
            .Where(item => item.EntityId > 0)
            .GroupBy(item => item.Dto.CdiscDataType);

        foreach (var dataType in dataTypes)
        {
            var cdiscDataType = dataType.Key;
            // Bound the IN clause without issuing a separate query for every project.
            foreach (var projects in dataType.GroupBy(item => item.Dto.ProjectId).Chunk(500))
            {
                var projectIds = projects.Select(project => project.Key).ToArray();
                var issues = await sqlSugar.Queryable<Issue>()
                    .Where(x => x.EntityType == entityType &&
                                projectIds.Contains(x.ProjectId) &&
                                x.CdiscDataType == cdiscDataType)
                    .ToListAsync();
                var issuesByEntity = issues.ToLookup(issue => (issue.ProjectId, issue.EntityId));

                foreach (var project in projects)
                foreach (var item in project)
                    item.Dto.SetErrorDictionary(BuildErrorDictionary(issuesByEntity[(project.Key, item.EntityId)]));
            }
        }
    }

    public Task SyncErrorDictionariesAsync(
        IReadOnlyList<(BaseDto Dto, int EntityId)> items,
        string entityType) => items.Count == 0 ? Task.CompletedTask :
        SyncErrorDictionariesAsync(sqlSugar.AsTenant().GetConnection("project"), items, entityType);

    internal static async Task SyncErrorDictionariesAsync(ISqlSugarClient projectDb,
        IReadOnlyList<(BaseDto Dto, int EntityId)> items, string entityType)
    {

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

            var ado = projectDb.Ado;
            var ownsTransaction = ado.Transaction == null;
            if (ownsTransaction)
                await ado.BeginTranAsync();
            try
            {
                // SqlSugar dynamically evaluates captured tuple members in expression predicates under Native AOT.
                foreach (var batch in entityIds.Chunk(500))
                {
                    var parameters = new List<SugarParameter>(batch.Length + 3)
                    {
                        new("@entityType", entityType),
                        new("@projectId", context.Key.ProjectId),
                        new("@dataType", (int)context.Key.CdiscDataType)
                    };
                    var placeholders = new string[batch.Length];
                    for (var i = 0; i < batch.Length; i++)
                    {
                        placeholders[i] = $"@id{i}";
                        parameters.Add(new SugarParameter(placeholders[i], batch[i]));
                    }
                    await ado.ExecuteCommandAsync($"""
                        DELETE FROM [Issue]
                        WHERE EntityType = @entityType AND ProjectId = @projectId AND CdiscDataType = @dataType
                          AND EntityId IN ({string.Join(", ", placeholders)})
                        """, parameters.ToArray());
                }
                if (issues.Count > 0)
                    await projectDb.Insertable(issues).ExecuteCommandAsync();
                if (ownsTransaction)
                    await ado.CommitTranAsync();
            }
            catch
            {
                if (ownsTransaction)
                    await ado.RollbackTranAsync();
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
        const string sql = """
            SELECT Id, ProjectId, CdiscDataType, EntityType, EntityId, PropertyName, ErrorMessage,
                   Severity, IssueCode, CreatedAt, UpdatedAt
            FROM [Issue]
            WHERE ProjectId = @projectId AND CdiscDataType = @dataType
            ORDER BY CASE WHEN Severity = 'Error' THEN 0 ELSE 1 END, UpdatedAt DESC
            """;
        using var reader = await OpenProjectMetadataReaderAsync(sqlSugar, sql, projectId, cdiscDataType);
        var issues = new List<IssueDto>();
        while (reader.Read())
        {
            issues.Add(new IssueDto
            {
                Id = reader.GetInt32(0),
                ProjectId = reader.GetInt32(1),
                CdiscDataType = (CdiscDataType)reader.GetInt32(2),
                EntityType = reader.GetString(3),
                EntityId = reader.GetInt32(4),
                PropertyName = reader.GetString(5),
                ErrorMessage = reader.GetString(6),
                Severity = GetStringOrNull(reader, 7),
                IssueCode = GetStringOrNull(reader, 8),
                CreatedAt = reader.GetDateTime(9),
                UpdatedAt = reader.GetDateTime(10)
            });
        }
        return issues;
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
