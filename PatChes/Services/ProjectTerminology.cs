using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using PatChes.Models.Settings;
using Pinnacle21.Validator.Api.Model;
using SqlSugar;

namespace PatChes.Services;

internal static class ProjectTerminology
{
    public static async Task<TerminologySet?> LoadAsync(
        ISqlSugarClient settingDb, string? version, bool adam, CancellationToken cancellationToken = default)
    {
        var prefix = adam ? "adam" : "sdtm";
        var versionSql = version is null
            ? $"SELECT bit_index, version_date FROM {prefix}_ct_version WHERE is_latest = 1 ORDER BY version_date DESC LIMIT 1"
            : $"SELECT bit_index, version_date FROM {prefix}_ct_version WHERE version_date = @version LIMIT 1";
        int bitIndex;
        string release;
        using (var reader = await settingDb.Ado.GetDataReaderAsync(versionSql, new SugarParameter("@version", version)))
        {
            if (!reader.Read() || reader.IsDBNull(0))
                return null;
            bitIndex = reader.GetInt32(0);
            release = reader.GetString(1);
        }

        var (maskLo, maskHi) = SdtmCtVersion.GetVersionMask(bitIndex);
        var termsSql = $"""
            SELECT code_list_ref, code_value, code, decoded_value
            FROM {prefix}_ct_term
            WHERE (version_mask_lo & @maskLo) != 0 OR (version_mask_hi & @maskHi) != 0
            """;
        var termsByCodeList = new Dictionary<string, List<TerminologyCodeListItem>>(StringComparer.Ordinal);
        using (var reader = await settingDb.Ado.GetDataReaderAsync(termsSql,
                   new SugarParameter("@maskLo", maskLo), new SugarParameter("@maskHi", maskHi)))
        {
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (reader.IsDBNull(0))
                    continue;
                var codeListRef = reader.GetString(0);
                if (!termsByCodeList.TryGetValue(codeListRef, out var items))
                    termsByCodeList[codeListRef] = items = [];
                var codeValue = reader.IsDBNull(1) ? null : reader.GetString(1);
                var code = reader.IsDBNull(2) ? null : reader.GetString(2);
                var decoded = reader.IsDBNull(3) ? null : reader.GetString(3);
                items.Add(new TerminologyCodeListItem(codeValue,
                    string.IsNullOrWhiteSpace(code) ? null : code,
                    string.IsNullOrWhiteSpace(decoded) ? null : decoded));
            }
        }

        var codeListsSql = $"""
            SELECT code_list_ref, code_list_code, code_list_name, extensible
            FROM {prefix}_ct_code_list
            WHERE (version_mask_lo & @maskLo) != 0 OR (version_mask_hi & @maskHi) != 0
            """;
        var codeLists = new List<TerminologyCodeList>();
        using (var reader = await settingDb.Ado.GetDataReaderAsync(codeListsSql,
                   new SugarParameter("@maskLo", maskLo), new SugarParameter("@maskHi", maskHi)))
        {
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (reader.IsDBNull(0))
                    continue;
                var codeListRef = reader.GetString(0);
                var code = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                var name = reader.IsDBNull(2) ? null : reader.GetString(2);
                var extensible = reader.IsDBNull(3) ? null : reader.GetString(3);
                var isExtensible = string.Equals(extensible, "Yes", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(extensible, "True", StringComparison.OrdinalIgnoreCase);
                codeLists.Add(new TerminologyCodeList(codeListRef, name, code, isExtensible,
                    termsByCodeList.TryGetValue(codeListRef, out var items) ? items : []));
            }
        }

        return new TerminologySet(adam ? "ADaM" : "SDTM", release, codeLists);
    }
}
