using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using PatChes.Extensions;
using PatChes.Models;
using PatChes.Models.Dto;
using PatChes.Services.Interface;
using LiteDB;
using MapsterMapper;
using SqlSugar;

namespace PatChes.Services;

public class ProjectService(
    SqlSugarScope sqlSugar,
    IMapper mapper,
    IIssueService issueService,
    IDatasetService datasetService,
    ILookupStore lookupStore,
    ILiteDatabase liteDatabase) : IProjectService
{
    public async Task<List<Project>> GetAllProjectsAsync()
    {
        return await sqlSugar.Queryable<Project>()
            .ToListAsync();
    }

    public async Task<List<ProjectDto>> GetAllProjectDtosAsync()
    {
        var dtos = await sqlSugar.Queryable<Project>()
            .Select<ProjectDto>()
            .ToListAsync();
        await issueService.RestoreIssuesAsync(dtos.Cast<BaseDto>(), nameof(ProjectDto), dto => dto.Id);

        return dtos;
    }

    public async Task<int> DeleteProjectAsync(ProjectDto projectDto)
    {
        var projectId = projectDto.Id;
        if (projectId <= 0)
            return 0;

        var projectDb = sqlSugar.GetConnectionScope("project");
        await projectDb.Ado.BeginTranAsync();
        int deletedProjects;
        try
        {
            await datasetService.DeleteDatasetsByProjectIdAsync(projectId, projectDb);

            await projectDb.Deleteable<DefineIssue>()
                .Where(issue => issue.ProjectId == projectId)
                .ExecuteCommandAsync();

            deletedProjects = await projectDb.Deleteable(mapper.Map<Project>(projectDto)).ExecuteCommandAsync();

            await projectDb.Ado.CommitTranAsync();
        }
        catch
        {
            await projectDb.Ado.RollbackTranAsync();
            throw;
        }

        await lookupStore.RefreshAllAsync();

        // Attachments live in LiteDB and cannot join the transaction, so they are removed
        // only after the database changes are committed.
        DeleteProjectFiles(projectId);

        return deletedProjects;
    }

    private void DeleteProjectFiles(int projectId)
    {
        var files = liteDatabase.GetCollection<ProjectFile>("project_files");
        var projectFiles = files.Query()
            .Where(file => file.ProjectId == projectId)
            .ToList();
        foreach (var file in projectFiles)
        {
            var storageId = file.StorageId.ToString();
            if (liteDatabase.FileStorage.Exists(storageId))
                liteDatabase.FileStorage.Delete(storageId);

            files.Delete(file.Id);
        }
    }

    public async Task<int> UpdateProjectAsync(ProjectDto projectDto)
    {
        return await sqlSugar.Updateable(mapper.Map<Project>(projectDto)).ExecuteCommandAsync();
    }

    public async Task<bool> ProjectCodeExistsAsync(string? projectCode)
    {
        if (string.IsNullOrWhiteSpace(projectCode))
        {
            return false;
        }

        return await sqlSugar.Queryable<Project>()
            .AnyAsync(x => x.ProjectCode == projectCode);
    }

    public async Task<ProjectDto> InsertProjectAsync(Project project)
    {
        var entity = await sqlSugar.Insertable(project).ExecuteReturnEntityAsync();
        return mapper.Map<ProjectDto>(entity);
    }

    public async Task<ProjectDto> InsertProjectAsync(ProjectDto projectDto)
    {
        var project = mapper.Map<Project>(projectDto);
        return await InsertProjectAsync(project);
    }

    public async Task<int> SaveProjectsAsync(List<ProjectDto> projects)
    {
        var list = mapper.Map<List<Project>>(projects);
        var storage = await sqlSugar.Storageable(list).ToStorageAsync();
        var inserted = await storage.AsInsertable.ExecuteCommandAsync();
        var updated = await storage.AsUpdateable.ExecuteCommandAsync();
        await issueService.SyncIssuesAsync(projects, nameof(ProjectDto), dto => dto.Id);
        return inserted + updated;
    }
}
