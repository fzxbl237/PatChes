using System.ComponentModel;
using SqlSugar;

namespace PatChes.Models;

[TenantAttribute("project")]
public class ProjectConfig
{
    public const string DefaultValidationEngine = "FDA (2508.1)";
    public const string DefaultSdtmCtVersion = "2026-09-25";
    public const string DefaultDataStandardVersion = "SDTM-IG 3.4 (FDA)";

    [SugarColumn(IsPrimaryKey = true, IsIdentity = true)]
    public int Id { get; set; }

    public int ProjectId { get; set; }

    public SdtmIgVersion SdtmIgVersion { get; set; } = SdtmIgVersion.SDTMIG3_4;

    public AdamIgVersion AdamIgVersion { get; set; } = AdamIgVersion.ADAMIG1_3;

    public Language Language { get; set; } = Language.En;

    [SugarColumn(IsNullable = true)]
    public string? ValidationEngine { get; set; } = DefaultValidationEngine;

    [SugarColumn(IsNullable = true)]
    public string? SdtmCtVersion { get; set; } = DefaultSdtmCtVersion;

    [SugarColumn(IsNullable = true)]
    public string? DataStandardVersion { get; set; } = DefaultDataStandardVersion;

    public bool ValidateStandardLabels { get; set; } = true;
}

public enum SdtmIgVersion
{
    [Description("3.2")]
    SDTMIG3_2 = 0,
    [Description("3.3")]
    SDTMIG3_3 = 1,
    [Description("3.4")]
    SDTMIG3_4 = 2
}

public enum AdamIgVersion
{
    [Description("1.1")]
    ADAMIG1_1 = 0,
    [Description("1.2")]
    ADAMIG1_2 = 1,
    [Description("1.3")]
    ADAMIG1_3 = 2
}

public enum Language
{
    [Description("English")]
    En = 0,
    [Description("Chinese")]
    Zh = 1
}
