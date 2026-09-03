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
    ISqlSugarClient sqlSugar,
    IMapper mapper,
    IIssueService issueService,
    IDatasetService datasetService,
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
        if (projectId > 0)
        {
            await datasetService.DeleteDatasetsByProjectIdAsync(projectId);
            await sqlSugar.Deleteable<DefineIssue>()
                .Where(issue => issue.ProjectId == projectId)
                .ExecuteCommandAsync();
            DeleteProjectFiles(projectId);
        }

        return await sqlSugar.Deleteable(mapper.Map<Project>(projectDto)).ExecuteCommandAsync();
    }

    private void DeleteProjectFiles(int projectId)
    {
        var files = liteDatabase.GetCollection<ProjectFile>("project_files");
        var projectFiles = files.Query()
            .Where(file => file.ProjectId == projectId)
            .ToList();
        foreach (var file in projectFiles)
        {
            liteDatabase.FileStorage.Delete(file.StorageId.ToString());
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