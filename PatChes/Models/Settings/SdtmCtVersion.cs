using System;
using SqlSugar;

namespace PatChes.Models.Settings;

[Tenant("setting")]
[SugarTable("sdtm_ct_version")]
public class SdtmCtVersion
{
    public const int BitsPerWord = 62;

    [SugarColumn(IsPrimaryKey = true, ColumnName = "bit_index")]
    public int BitIndex { get; set; }

    [SugarColumn(ColumnName = "version_date")]
    public string VersionDate { get; set; } = string.Empty;

    [SugarColumn(ColumnName = "is_latest")]
    public int IsLatest { get; set; }

    public static (long MaskLo, long MaskHi) GetVersionMask(int bitIndex)
    {
        if (bitIndex < 0 || bitIndex >= BitsPerWord * 2)
            throw new ArgumentOutOfRangeException(nameof(bitIndex));

        return bitIndex < BitsPerWord
            ? (1L << bitIndex, 0L)
            : (0L, 1L << (bitIndex - BitsPerWord));
    }
}
