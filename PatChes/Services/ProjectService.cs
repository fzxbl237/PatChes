using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PatChes.Extensions;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Models.Enums;
using PatChes.Services.Interface;
using LiteDB;
using SqlSugar;

namespace PatChes.Services;

public class ProjectService : IProjectService
{
    private readonly Lazy<SqlSugarScope> _sqlSugar;
    private readonly Lazy<IIssueService> _issueService;
    private readonly Lazy<IDatasetService> _datasetService;
    private readonly Lazy<ILiteDatabase> _liteDatabase;

    public ProjectService(
        SqlSugarScope sqlSugar,
        IIssueService issueService,
        IDatasetService datasetService,
        ILiteDatabase liteDatabase)
        : this(
            new Lazy<SqlSugarScope>(sqlSugar),
            new Lazy<IIssueService>(issueService),
            new Lazy<IDatasetService>(datasetService),
            new Lazy<ILiteDatabase>(liteDatabase))
    {
    }

    public ProjectService(
        Lazy<SqlSugarScope> sqlSugar,
        Lazy<IIssueService> issueService,
        Lazy<IDatasetService> datasetService,
        Lazy<ILiteDatabase> liteDatabase)
    {
        _sqlSugar = sqlSugar;
        _issueService = issueService;
        _datasetService = datasetService;
        _liteDatabase = liteDatabase;
    }

    private static Task<T> RunBackgroundDbAsync<T>(Func<Task<T>> work)
    {
        if (ExecutionContext.IsFlowSuppressed())
            return Task.Run(work);

        using (ExecutionContext.SuppressFlow())
            return Task.Run(work);
    }

    private bool ShouldRunOnCurrentContext() =>
        _sqlSugar.IsValueCreated && _sqlSugar.Value is not AotSqlSugarScope;

    public async Task<List<Project>> GetAllProjectsAsync()
    {
        if (ShouldRunOnCurrentContext())
            return await _sqlSugar.Value.Queryable<Project>().ToListAsync();

        return await RunBackgroundDbAsync(async () =>
        {
            using var isolatedClient = _sqlSugar.Value.CreateIsolatedClient();
            return await isolatedClient.GetConnection("project")
                .Queryable<Project>()
                .ToListAsync();
        });
    }

    public async Task<List<ProjectDto>> GetAllProjectDtosAsync()
    {
        var (_, dtos) = await GetStartupProjectsAsync(runOnBackgroundThread: true);
        return dtos;
    }

    internal async Task<(List<Project> Projects, List<ProjectDto> ProjectDtos)> GetStartupProjectsAsync(bool runOnBackgroundThread = true)
    {
        if (ShouldRunOnCurrentContext())
        {
            var projects = await _sqlSugar.Value.Queryable<Project>().ToListAsync();
            var dtos = MapProjectDtos(projects);
            if (dtos.Count > 0)
                await _issueService.Value.RestoreErrorsAsync(dtos, nameof(ProjectDto), static dto => dto.Id);
            return (projects, dtos);
        }

        async Task<(List<Project> Projects, List<ProjectDto> ProjectDtos)> QueryIsolatedAsync()
        {
            using var isolatedClient = _sqlSugar.Value.CreateIsolatedClient();
            var projects = await isolatedClient.GetConnection("project")
                .Queryable<Project>()
                .ToListAsync();
            var dtos = MapProjectDtos(projects);
            if (dtos.Count > 0)
                await _issueService.Value.RestoreErrorsAsync(dtos, nameof(ProjectDto), static dto => dto.Id);
            return (projects, dtos);
        }

        return runOnBackgroundThread
            ? await RunBackgroundDbAsync(QueryIsolatedAsync)
            : await QueryIsolatedAsync();
    }

    private static List<ProjectDto> MapProjectDtos(List<Project> projects) =>
        projects.Select(project => new ProjectDto
        {
            Id = project.Id,
            ProjectId = project.Id,
            ProjectCode = project.ProjectCode,
            ProtocolCode = project.ProtocolCode,
            ProtocolDescription = project.ProtocolDescription,
            DrugCode = project.DrugCode,
            HasErrors = project.HasErrors
        }).ToList();

    public Task<int> DeleteProjectAsync(ProjectDto projectDto)
    {
        var projectId = projectDto.Id;
        if (projectId <= 0)
            return Task.FromResult(0);

        return RunBackgroundDbAsync(async () =>
        {
            using var isolatedClient = _sqlSugar.Value.CreateIsolatedClient();
            var projectDb = isolatedClient.GetConnection("project");
            await projectDb.Ado.BeginTranAsync();
            int deletedProjects;
            try
            {
                await _datasetService.Value.DeleteDatasetsByProjectIdAsync(projectId, projectDb);

                var param = new SugarParameter("@projectId", projectId);
                await projectDb.Ado.ExecuteCommandAsync(
                    """
                    DELETE FROM [DefineIssue] WHERE [ProjectId] = @projectId;
                    DELETE FROM [ProjectConfig] WHERE [ProjectId] = @projectId;
                    """,
                    param);

                deletedProjects = await projectDb.Ado.ExecuteCommandAsync(
                    "DELETE FROM [Project] WHERE [Id] = @projectId",
                    new SugarParameter("@projectId", projectId));

                await projectDb.Ado.CommitTranAsync();
            }
            catch
            {
                await projectDb.Ado.RollbackTranAsync();
                throw;
            }

            // Attachments live in LiteDB and cannot join the SQLite transaction, so remove them
            // inside a single LiteDB transaction after the SQLite changes are committed.
            DeleteProjectAttachments(projectId);

            return deletedProjects;
        });
    }

    private void DeleteProjectAttachments(int projectId)
    {
        var liteDatabase = _liteDatabase.Value;
        var files = liteDatabase.GetCollection("project_files");
        var trialDesigns = liteDatabase.GetCollection(TrialDesignStore.CollectionName);

        var startedTransaction = liteDatabase.BeginTrans();
        try
        {
            var projectFiles = files.Find(Query.EQ("ProjectId", projectId)).ToList();
            foreach (var doc in projectFiles)
            {
                if (!doc.TryGetValue("StorageId", out var storageValue) || storageValue.IsNull)
                    continue;

                var storageId = storageValue.IsObjectId
                    ? storageValue.AsObjectId.ToString()
                    : storageValue.AsString;
                if (!string.IsNullOrWhiteSpace(storageId))
                    liteDatabase.FileStorage.Delete(storageId);
            }

            if (projectFiles.Count > 0)
                files.DeleteMany(Query.EQ("ProjectId", projectId));

            trialDesigns.Delete(projectId);

            if (startedTransaction)
                liteDatabase.Commit();
        }
        catch
        {
            if (startedTransaction)
                liteDatabase.Rollback();
            throw;
        }
    }

    public async Task<int> UpdateProjectAsync(ProjectDto projectDto)
    {
        if (projectDto.Id <= 0)
            return 0;

        var project = projectDto.ToEntity();
        return await _sqlSugar.Value.Updateable(project)
            .Where(entity => entity.Id == projectDto.Id)
            .ExecuteCommandAsync();
    }

    public async Task<bool> ProjectCodeExistsAsync(string? projectCode)
    {
        if (string.IsNullOrWhiteSpace(projectCode))
        {
            return false;
        }

        return await _sqlSugar.Value.Queryable<Project>()
            .AnyAsync(x => x.ProjectCode == projectCode);
    }

    public async Task<ProjectDto> InsertProjectAsync(Project project)
    {
        using var isolatedClient = _sqlSugar.Value.CreateIsolatedClient();
        var projectDb = isolatedClient.GetConnection("project");
        await projectDb.Ado.BeginTranAsync();
        Project entity;
        try
        {
            entity = await projectDb.Insertable(project).ExecuteReturnEntityAsync();
            await projectDb.Insertable(new ProjectConfig
            {
                ProjectId = entity.Id,
                SdtmIgVersion = SdtmIgVersion.SDTMIG3_4,
                AdamIgVersion = AdamIgVersion.ADAMIG1_3,
                Language = Language.En,
                ValidationEngine = ProjectConfig.DefaultValidationEngine,
                SdtmCtVersion = ProjectConfig.DefaultSdtmCtVersion,
                DataStandardVersion = ProjectConfig.DefaultDataStandardVersion
            }).ExecuteCommandAsync();
            await projectDb.Ado.CommitTranAsync();
        }
        catch
        {
            await projectDb.Ado.RollbackTranAsync();
            throw;
        }

        return entity.ToDto();
    }

    public async Task<ProjectDto> InsertProjectAsync(ProjectDto projectDto)
    {
        var project = projectDto.ToEntity();
        return await InsertProjectAsync(project);
    }

    public async Task<ProjectDto> CreateProjectAsync(
        ProjectDto projectDto,
        ProjectConfigDto configDto,
        IReadOnlyList<PendingProjectFileUpload>? files = null)
    {
        var project = projectDto.ToEntity();
        using var isolatedClient = _sqlSugar.Value.CreateIsolatedClient();
        var projectDb = isolatedClient.GetConnection("project");
        await projectDb.Ado.BeginTranAsync();
        Project entity;
        try
        {
            entity = await projectDb.Insertable(project).ExecuteReturnEntityAsync();
            await projectDb.Insertable(new ProjectConfig
            {
                ProjectId = entity.Id,
                SdtmIgVersion = configDto.SdtmIgVersion,
                AdamIgVersion = configDto.AdamIgVersion,
                Language = configDto.Language,
                ValidationEngine = string.IsNullOrWhiteSpace(configDto.ValidationEngine)
                    ? ProjectConfig.DefaultValidationEngine
                    : configDto.ValidationEngine.Trim(),
                SdtmCtVersion = string.IsNullOrWhiteSpace(configDto.SdtmCtVersion)
                    ? ProjectConfig.DefaultSdtmCtVersion
                    : configDto.SdtmCtVersion.Trim(),
                DataStandardVersion = string.IsNullOrWhiteSpace(configDto.DataStandardVersion)
                    ? ProjectConfig.DefaultDataStandardVersion
                    : configDto.DataStandardVersion.Trim()
            }).ExecuteCommandAsync();
            await projectDb.Ado.CommitTranAsync();
        }
        catch
        {
            await projectDb.Ado.RollbackTranAsync();
            throw;
        }

        if (files is { Count: > 0 })
        {
            await SaveInitialProjectFilesAsync(entity.Id, files);
        }

        var createdDto = entity.ToDto();
        createdDto.ProjectId = entity.Id;
        return createdDto;
    }

    private async Task SaveInitialProjectFilesAsync(int projectId, IReadOnlyList<PendingProjectFileUpload> files)
    {
        var deduplicated = files
            .Where(file => !string.IsNullOrWhiteSpace(file.LocalPath) && File.Exists(file.LocalPath))
            .GroupBy(file => (file.FileType, FileName: file.FileName.Trim()), new FileUploadKeyComparer())
            .Select(group => group.Last())
            .ToList();

        if (deduplicated.Count == 0)
            return;

        await Task.Run(() =>
        {
            var liteDatabase = _liteDatabase.Value;
            var collection = liteDatabase.GetCollection<ProjectFile>("project_files");
            collection.EnsureIndex(x => x.ProjectId);
            collection.EnsureIndex(x => x.FileType);

            var startedTransaction = liteDatabase.BeginTrans();
            try
            {
                foreach (var file in deduplicated)
                {
                    using var stream = new FileStream(
                        file.LocalPath,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.Read,
                        bufferSize: LiteDbFileStorage.MaxChunkSize,
                        FileOptions.SequentialScan);
                    var storageId = ObjectId.NewObjectId();
                    liteDatabase.FileStorage.Upload(storageId.ToString(), file.FileName, stream);
                    collection.Insert(new ProjectFile
                    {
                        ProjectId = projectId,
                        FileType = file.FileType,
                        FileName = file.FileName,
                        Size = stream.Length,
                        UploadedAt = DateTime.Now,
                        StorageId = storageId
                    });
                }

                if (startedTransaction)
                    liteDatabase.Commit();
            }
            catch
            {
                if (startedTransaction)
                    liteDatabase.Rollback();
                throw;
            }
        });
    }

    private sealed class FileUploadKeyComparer : IEqualityComparer<(ProjectFileType FileType, string FileName)>
    {
        public bool Equals((ProjectFileType FileType, string FileName) x, (ProjectFileType FileType, string FileName) y) =>
            x.FileType == y.FileType && string.Equals(x.FileName, y.FileName, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((ProjectFileType FileType, string FileName) obj) =>
            HashCode.Combine(obj.FileType, StringComparer.OrdinalIgnoreCase.GetHashCode(obj.FileName));
    }

    public async Task<int> SaveProjectsAsync(List<ProjectDto> projects)
    {
        var list = projects.Select(static dto => dto.ToEntity()).ToList();
        var storage = await _sqlSugar.Value.Storageable(list).ToStorageAsync();
        var inserted = await storage.AsInsertable.ExecuteCommandAsync();
        var updated = await storage.AsUpdateable.ExecuteCommandAsync();
        await _issueService.Value.SyncIssuesAsync(projects, nameof(ProjectDto), dto => dto.Id);
        return inserted + updated;
    }
}
