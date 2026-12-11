using CommunityToolkit.Mvvm.ComponentModel;

namespace PatChes.Models.Dto;

public partial class ProjectDto : BaseDto
{
    [ObservableProperty]
    private string? _projectCode;

    [ObservableProperty]
    private string? _protocolCode;

    [ObservableProperty]
    private string? _protocolDescription;

    [ObservableProperty]
    private string? _drugCode;
}
