using SqlSugar;

namespace PatChes.Models.Settings;

[Tenant("setting")]
[SugarTable("ndf_rt_version")]
public class NdfRtVersion
{
    [SugarColumn(IsPrimaryKey = true, ColumnName = "bit_index")]
    public int BitIndex { get; set; }

    [SugarColumn(ColumnName = "version")]
    public string Version { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "is_latest")]
    public int IsLatest { get; set; }

    public static (long MaskLo, long MaskHi) GetVersionMask(int bitIndex) =>
        SdtmCtVersion.GetVersionMask(bitIndex);
}

[Tenant("setting")]
[SugarTable("ndf_rt_term")]
public class NdfRtTerm
{
    [SugarColumn(IsPrimaryKey = true, IsIdentity = true, ColumnName = "id")]
    public int Id { get; set; }

    [SugarColumn(ColumnName = "code")]
    public string Code { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "name")]
    public string Name { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "version_mask_lo")]
    public long VersionMaskLo { get; set; }

    [SugarColumn(ColumnName = "version_mask_hi")]
    public long VersionMaskHi { get; set; }
}
