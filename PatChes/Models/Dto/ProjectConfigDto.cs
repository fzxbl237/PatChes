using CommunityToolkit.Mvvm.ComponentModel;

namespace PatChes.Models.Dto;

public partial class ProjectConfigDto : ObservableObject
{
    [ObservableProperty]
    private int _id;

    [ObservableProperty]
    private int _projectId;

    [ObservableProperty]
    private SdtmIgVersion _sdtmIgVersion = SdtmIgVersion.SDTMIG3_4;

    [ObservableProperty]
    private AdamIgVersion _adamIgVersion = AdamIgVersion.ADAMIG1_3;

    [ObservableProperty]
    private Language _language = Language.En;

    [ObservableProperty]
    private string? _validationEngine = ProjectConfig.DefaultValidationEngine;

    [ObservableProperty]
    private string? _sdtmCtVersion = ProjectConfig.DefaultSdtmCtVersion;

    [ObservableProperty]
    private string? _dataStandardVersion = ProjectConfig.DefaultDataStandardVersion;

    [ObservableProperty]
    private bool _validateStandardLabels = true;
}
