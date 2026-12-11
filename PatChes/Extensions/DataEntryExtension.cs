using System;
using System.Collections.Generic;
using System.Linq;
using Pinnacle21.Validator.Data;

namespace PatChes.Extensions;

public static class DataEntryExtension
{
    public static int? GetDecimalPlaces(this List<IDataRecord> allRecords, string variableName)
    {
        var entries = allRecords
            .Select(record => record.GetValue(variableName))
            .ToList();

        if (entries.Count == 0)
            return null;

        return entries.Max(entry =>
        {
            var value = entry.ToString();
            if (string.IsNullOrWhiteSpace(value))
                return null;

            var trimmedValue = value.Trim();
            var decimalPoint = trimmedValue.IndexOf('.');
            if (decimalPoint < 0)
                return null;

            return trimmedValue[(decimalPoint + 1)..].TrimEnd('0').Length;
        });
    }

    public static string? InferDataType(this List<IDataRecord> allRecords, string variableName)
    {
        var entries = allRecords
            .Select(record => record.GetValue(variableName))
            .ToList();

        if (entries.Count == 0)
            return null;

        if (variableName.EndsWith("DTC", StringComparison.OrdinalIgnoreCase))
        {
            var sawPartial = false;
            foreach (var entry in entries)
            {
                if (!entry.HasValue || entry.TemporalValue is not { } temporalValue)
                    continue;

                if (temporalValue.IsIncomplete)
                    return "incompleteDatetime";

                if (temporalValue.DayOfMonth is null ||
                    (temporalValue.Hour is not null && temporalValue.Minute is null))
                {
                    sawPartial = true;
                }
            }

            return sawPartial ? "partialDatetime" : "datetime";
        }

        var factory = new DataEntryFactory();
        var minimumType = entries.Min(entry => factory.Create(entry.ToString()).DataType);
        return minimumType.ToString().ToLowerInvariant();
    }

    public static string? InferOrigin(this string variableName)
    {
        if (string.IsNullOrWhiteSpace(variableName))
        {
            return null;
        }

        // 转换为标准格式用于比较
        var upperName = variableName.ToUpperInvariant();

        // DD0105: Study Day 变量 (--DY, --STDY, --ENDY) 必须设置为 Derived
        if (upperName.EndsWith("DY") || upperName.EndsWith("STDY") || upperName.EndsWith("ENDY"))
        {
            return "Derived";
        }

        // DD0106: DOMAIN 变量应该设置为 Assigned
        if (upperName == "DOMAIN")
        {
            return "Assigned";
        }

        // DD0107: RDOMAIN 变量应该设置为 Assigned
        if (upperName == "RDOMAIN")
        {
            return "Assigned";
        }

        // DD0108: STUDYID 变量应该设置为 Protocol
        if (upperName == "STUDYID")
        {
            return "Protocol";
        }

        // 其他变量返回 null
        return null;
    }

    public static string InferCodeListOid(this List<string?>? values)
    {
        if (values == null || values.Count == 0)
        {
            return "CL.YN";
        }

        // 转换为 HashSet 进行集合操作，忽略大小写
        var inputSet = new HashSet<string>(values.Select(v => v?.ToUpperInvariant() ?? string.Empty));
        
        // 定义基准集合
        var nySet = new HashSet<string> { "Y", "N" };
        var nynaSet = new HashSet<string> { "Y", "N", "NA" };
        var nyuSet = new HashSet<string> { "Y", "N", "U" };

        // 检查是否是 {"Y", "N"} 的子集
        if (inputSet.IsSubsetOf(nySet))
        {
            return "CL.NYO";
        }

        // 检查是否是 {"Y", "N", "NA"} 的子集
        if (inputSet.IsSubsetOf(nynaSet))
        {
            return "CL.NYNA";
        }

        // 检查是否是 {"Y", "N", "U"} 的子集
        if (inputSet.IsSubsetOf(nyuSet))
        {
            return "CL.NYU";
        }

        // 其他情况
        return "CL.YN";
    }


}