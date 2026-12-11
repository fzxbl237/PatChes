using System.Collections.Generic;
using System.Threading.Tasks;
using PatChes.Models;
using PatChes.Models.Dto;

namespace PatChes.Services.Interface;

public interface IProjectService
{
    Task<List<Project>> GetAllProjectsAsync();
    Task<List<ProjectDto>> GetAllProjectDtosAsync();
    Task<int> DeleteProjectAsync(ProjectDto projectDto);
    Task<int> UpdateProjectAsync(ProjectDto projectDto);
    Task<bool> ProjectCodeExistsAsync(string? projectCode);
    Task<ProjectDto> InsertProjectAsync(Project project);
    Task<ProjectDto> InsertProjectAsync(ProjectDto projectDto);
    Task<ProjectDto> CreateProjectAsync(
        ProjectDto projectDto,
        ProjectConfigDto configDto,
        IReadOnlyList<PendingProjectFileUpload>? files = null);
    Task<int> SaveProjectsAsync(List<ProjectDto> projects);
}