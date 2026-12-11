using System.Threading;
using System.Threading.Tasks;
using PatChes.Models;
using PatChes.Models.Dto;

namespace PatChes.Services.Interface;

public interface IProjectConfigService
{
    Task<ProjectConfig> GetByProjectIdAsync(int projectId);
    Task<ProjectConfigDto> GetDtoByProjectIdAsync(int projectId);
    Task<ProjectConfigDto> SaveAsync(ProjectConfigDto configDto);
    Task SaveValidationSettingsAsync(int projectId, XptValidationConfig config, CancellationToken cancellationToken);
}
