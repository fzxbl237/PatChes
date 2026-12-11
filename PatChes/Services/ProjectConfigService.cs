using System;
using System.Threading;
using System.Threading.Tasks;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Services.Interface;
using SqlSugar;

namespace PatChes.Services;

public class ProjectConfigService(SqlSugarScope sqlSugar) : IProjectConfigService
{
    public async Task<ProjectConfig> GetByProjectIdAsync(int projectId)
    {
        if (projectId <= 0)
            return CreateDefault(projectId);

        var config = await sqlSugar.GetConnectionScope("project")
            .Queryable<ProjectConfig>()
            .FirstAsync(x => x.ProjectId == projectId);

        return config ?? CreateDefault(projectId);
    }

    public async Task<ProjectConfigDto> GetDtoByProjectIdAsync(int projectId)
    {
        var config = await GetByProjectIdAsync(projectId);
        return ToDto(config);
    }

    public async Task<ProjectConfigDto> SaveAsync(ProjectConfigDto configDto)
    {
        if (configDto.ProjectId <= 0)
            throw new InvalidOperationException("Please select a valid project before saving configuration.");

        var projectDb = sqlSugar.GetConnectionScope("project");
        var existing = await projectDb.Queryable<ProjectConfig>()
            .FirstAsync(x => x.ProjectId == configDto.ProjectId);

        if (existing != null)
        {
            existing.SdtmIgVersion = configDto.SdtmIgVersion;
            existing.AdamIgVersion = configDto.AdamIgVersion;
            existing.Language = configDto.Language;
            existing.ValidationEngine = NormalizeOrDefault(configDto.ValidationEngine, ProjectConfig.DefaultValidationEngine);
            existing.SdtmCtVersion = NormalizeOrDefault(configDto.SdtmCtVersion, ProjectConfig.DefaultSdtmCtVersion);
            existing.DataStandardVersion = NormalizeOrDefault(configDto.DataStandardVersion, ProjectConfig.DefaultDataStandardVersion);
            existing.ValidateStandardLabels = configDto.ValidateStandardLabels;
            await projectDb.Updateable(existing).ExecuteCommandAsync();
            return ToDto(existing);
        }

        var entity = new ProjectConfig
        {
            ProjectId = configDto.ProjectId,
            SdtmIgVersion = configDto.SdtmIgVersion,
            AdamIgVersion = configDto.AdamIgVersion,
            Language = configDto.Language,
            ValidationEngine = NormalizeOrDefault(configDto.ValidationEngine, ProjectConfig.DefaultValidationEngine),
            SdtmCtVersion = NormalizeOrDefault(configDto.SdtmCtVersion, ProjectConfig.DefaultSdtmCtVersion),
            DataStandardVersion = NormalizeOrDefault(configDto.DataStandardVersion, ProjectConfig.DefaultDataStandardVersion),
            ValidateStandardLabels = configDto.ValidateStandardLabels
        };
        var inserted = await projectDb.Insertable(entity).ExecuteReturnEntityAsync();
        return ToDto(inserted);
    }

    public Task SaveValidationSettingsAsync(int projectId, XptValidationConfig config, CancellationToken cancellationToken) =>
        Task.Run(() =>
        {
            using var client = sqlSugar.CreateIsolatedClient();
            var ado = client.GetConnection("project").Ado;
            var defaults = CreateDefault(projectId);
            cancellationToken.ThrowIfCancellationRequested();
            ado.BeginTran();
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                // Update only validation settings; the basic IG versions determine what Define.xml declares.
                var changed = ado.ExecuteCommand("""
                    INSERT INTO [ProjectConfig] ([ProjectId], [SdtmIgVersion], [AdamIgVersion], [Language],
                                                 [ValidationEngine], [DataStandardVersion], [SdtmCtVersion], [ValidateStandardLabels])
                    SELECT [Id], @sdtmIg, @adamIg, @language, @engine, @dataStandard, @sdtmCt, 1
                    FROM [Project] WHERE [Id] = @projectId
                    ON CONFLICT ([ProjectId]) DO UPDATE SET
                        [ValidationEngine] = excluded.[ValidationEngine],
                        [DataStandardVersion] = excluded.[DataStandardVersion],
                        [SdtmCtVersion] = excluded.[SdtmCtVersion];
                    """,
                    new SugarParameter("@projectId", projectId),
                    new SugarParameter("@sdtmIg", (int)defaults.SdtmIgVersion),
                    new SugarParameter("@adamIg", (int)defaults.AdamIgVersion),
                    new SugarParameter("@language", (int)defaults.Language),
                    new SugarParameter("@engine", config.Engine),
                    new SugarParameter("@dataStandard", config.DataStandard),
                    new SugarParameter("@sdtmCt", config.SdtmCtVersion));
                if (changed == 0)
                    throw new InvalidOperationException("The project no longer exists.");
                cancellationToken.ThrowIfCancellationRequested();
                ado.CommitTran();
            }
            catch
            {
                ado.RollbackTran();
                throw;
            }
        }, cancellationToken);

    private static ProjectConfig CreateDefault(int projectId) => new()
    {
        ProjectId = projectId,
        SdtmIgVersion = SdtmIgVersion.SDTMIG3_4,
        AdamIgVersion = AdamIgVersion.ADAMIG1_3,
        Language = Language.En,
        ValidationEngine = ProjectConfig.DefaultValidationEngine,
        SdtmCtVersion = ProjectConfig.DefaultSdtmCtVersion,
        DataStandardVersion = ProjectConfig.DefaultDataStandardVersion
    };

    private static ProjectConfigDto ToDto(ProjectConfig config) => new()
    {
        Id = config.Id,
        ProjectId = config.ProjectId,
        SdtmIgVersion = config.SdtmIgVersion,
        AdamIgVersion = config.AdamIgVersion,
        Language = config.Language,
        ValidationEngine = NormalizeOrDefault(config.ValidationEngine, ProjectConfig.DefaultValidationEngine),
        SdtmCtVersion = NormalizeOrDefault(config.SdtmCtVersion, ProjectConfig.DefaultSdtmCtVersion),
        DataStandardVersion = NormalizeOrDefault(config.DataStandardVersion, ProjectConfig.DefaultDataStandardVersion),
        ValidateStandardLabels = config.ValidateStandardLabels
    };

    private static string NormalizeOrDefault(string? value, string defaultValue) =>
        string.IsNullOrWhiteSpace(value) ? defaultValue : value.Trim();
}
