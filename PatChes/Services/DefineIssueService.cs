using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Models.Enums;
using PatChes.Services.Interface;
using SqlSugar;
using static PatChes.Services.VariableService;

namespace PatChes.Services;

public sealed class DefineIssueService(ISqlSugarClient sqlSugar) : IDefineIssueService
{
    public async Task<List<DefineIssueDto>> GetProjectIssuesAsync(int projectId, CdiscDataType cdiscDataType)
    {
        const string sql = """
            SELECT Id, ProjectId, CdiscDataType, Domain, Record, Count, Variables, [Values],
                   Pinnacle21Id, Message, Severity, CreatedAt, UpdatedAt
            FROM [DefineIssue]
            WHERE ProjectId = @projectId AND CdiscDataType = @dataType
            ORDER BY CASE WHEN Severity = 'Error' THEN 0 ELSE 1 END, Id
            """;
        using var reader = await OpenProjectMetadataReaderAsync(sqlSugar, sql, projectId, cdiscDataType);
        var issues = new List<DefineIssueDto>();
        while (reader.Read())
        {
            issues.Add(new DefineIssueDto
            {
                Id = reader.GetInt32(0),
                ProjectId = reader.GetInt32(1),
                CdiscDataType = (CdiscDataType)reader.GetInt32(2),
                Domain = reader.GetString(3),
                Record = GetStringOrNull(reader, 4),
                Count = GetStringOrNull(reader, 5),
                Variables = GetStringOrNull(reader, 6),
                Values = GetStringOrNull(reader, 7),
                Pinnacle21Id = reader.GetString(8),
                Message = reader.GetString(9),
                Severity = reader.GetString(10),
                CreatedAt = reader.GetDateTime(11),
                UpdatedAt = reader.GetDateTime(12)
            });
        }
        return issues;
    }

    public async Task<int> DeleteIssuesAsync(int projectId, CdiscDataType cdiscDataType, IReadOnlyList<int> issueIds)
    {
        if (issueIds.Count == 0)
            return 0;

        return await sqlSugar.AsTenant().GetConnectionScope("project").Deleteable<DefineIssue>()
            .Where(issue => issue.ProjectId == projectId
                            && issue.CdiscDataType == cdiscDataType
                            && issueIds.Contains(issue.Id))
            .ExecuteCommandAsync();
    }
}
