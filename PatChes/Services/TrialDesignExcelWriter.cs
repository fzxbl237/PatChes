using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using ClosedXML.Excel;

namespace PatChes.Services;

public static class TrialDesignExcelWriter
{
    private const string WorksheetName = "TS";

    private static readonly string[] OrderedColumns =
    [
        "STUDYID",
        "DOMAIN",
        "TSSEQ",
        "TSGRPID",
        "TSPARMCD",
        "TSPARM",
        "TSVAL",
        "TSVAL1",
        "TSVAL2",
        "TSVAL3",
        "TSVAL4",
        "TSVAL5",
        "TSVAL6",
        "TSVAL7",
        "TSVAL8",
        "TSVAL9",
        "TSVAL10",
        "TSVALNF",
        "TSVALCD",
        "TSVCDREF",
        "TSVCDVER",
        "TSSTDTC",
        "TSENDTC",
        "TSDUR",
        "TSDY",
        "VISITNUM",
        "VISIT",
        "EPOCH"
    ];

    private static readonly HashSet<string> DefaultVisibleColumns = new(StringComparer.OrdinalIgnoreCase)
    {
        "STUDYID",
        "DOMAIN",
        "TSSEQ",
        "TSGRPID",
        "TSPARMCD",
        "TSPARM",
        "TSVAL",
        "TSVALNF",
        "TSVALCD",
        "TSVCDREF",
        "TSVCDVER"
    };

    private static readonly Dictionary<string, (double Min, double Max)> ColumnWidthBounds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["STUDYID"] = (14, 28),
        ["DOMAIN"] = (10, 12),
        ["TSSEQ"] = (10, 14),
        ["TSGRPID"] = (12, 24),
        ["TSPARMCD"] = (14, 20),
        ["TSPARM"] = (24, 44),
        ["TSVAL"] = (24, 56),
        ["TSVALNF"] = (12, 18),
        ["TSVALCD"] = (14, 28),
        ["TSVCDREF"] = (16, 32),
        ["TSVCDVER"] = (14, 24)
    };

    public static byte[] Write(IReadOnlyList<IReadOnlyDictionary<string, string>> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);

        var columns = ResolveColumns(rows);
        using var workbook = new XLWorkbook();
        var worksheet = workbook.AddWorksheet(WorksheetName);

        var maxLengths = new int[columns.Count];
        for (var col = 0; col < columns.Count; col++)
        {
            var header = columns[col];
            worksheet.Cell(1, col + 1).Value = header;
            maxLengths[col] = header.Length;
        }

        for (var rowIndex = 0; rowIndex < rows.Count; rowIndex++)
        {
            var row = rows[rowIndex] ?? throw new ArgumentException($"Row {rowIndex + 1}: must not be null.", nameof(rows));
            var excelRow = rowIndex + 2;

            for (var col = 0; col < columns.Count; col++)
            {
                var columnName = columns[col];
                var value = GetValue(row, columnName);
                var cell = worksheet.Cell(excelRow, col + 1);

                if (string.Equals(columnName, "TSSEQ", StringComparison.OrdinalIgnoreCase) &&
                    long.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var sequence))
                {
                    cell.Value = sequence;
                }
                else
                {
                    cell.Value = value;
                }

                if (value.Length > maxLengths[col])
                    maxLengths[col] = value.Length;
            }
        }

        var headerRange = worksheet.Range(1, 1, 1, columns.Count);
        headerRange.Style.Fill.BackgroundColor = XLColor.FromHtml("EEF2F6");
        headerRange.Style.Font.Bold = true;
        headerRange.Style.Font.FontColor = XLColor.FromHtml("181D1F");
        headerRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Left;
        headerRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        worksheet.Row(1).Height = 24;

        var fullRange = worksheet.Range(1, 1, Math.Max(1, rows.Count + 1), columns.Count);
        fullRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        fullRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        fullRange.Style.Border.OutsideBorderColor = XLColor.FromHtml("D9D9D9");
        fullRange.Style.Border.InsideBorderColor = XLColor.FromHtml("E8E8E8");
        fullRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;

        for (var col = 0; col < columns.Count; col++)
        {
            var (minWidth, maxWidth) = ColumnWidthBounds.TryGetValue(columns[col], out var bounds)
                ? bounds
                : (12d, 40d);
            worksheet.Column(col + 1).Width = Math.Clamp(maxLengths[col] + 4, minWidth, maxWidth);
            if (columns[col] is "TSPARM" or "TSVAL" || columns[col].StartsWith("TSVAL", StringComparison.OrdinalIgnoreCase))
                worksheet.Column(col + 1).Style.Alignment.WrapText = true;
        }

        worksheet.SheetView.FreezeRows(1);
        fullRange.SetAutoFilter();

        using var output = new MemoryStream();
        workbook.SaveAs(output);
        return output.ToArray();
    }

    private static List<string> ResolveColumns(IReadOnlyList<IReadOnlyDictionary<string, string>> rows)
    {
        var populated = new HashSet<string>(DefaultVisibleColumns, StringComparer.OrdinalIgnoreCase);
        var extra = new List<string>();
        var known = new HashSet<string>(OrderedColumns, StringComparer.OrdinalIgnoreCase);

        foreach (var row in rows)
        {
            if (row is null)
                continue;

            foreach (var (key, value) in row)
            {
                if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(value))
                    continue;

                var normalized = key.Trim().ToUpperInvariant();
                if (known.Contains(normalized))
                {
                    populated.Add(normalized);
                }
                else if (populated.Add(normalized))
                {
                    extra.Add(normalized);
                }
            }
        }

        var result = OrderedColumns.Where(populated.Contains).ToList();
        result.AddRange(extra.OrderBy(name => name, StringComparer.OrdinalIgnoreCase));
        return result;
    }

    private static string GetValue(IReadOnlyDictionary<string, string> row, string columnName)
    {
        if (row.TryGetValue(columnName, out var exact))
            return exact ?? string.Empty;

        foreach (var (key, value) in row)
        {
            if (string.Equals(key, columnName, StringComparison.OrdinalIgnoreCase))
                return value ?? string.Empty;
        }

        return string.Equals(columnName, "DOMAIN", StringComparison.OrdinalIgnoreCase) ? "TS" : string.Empty;
    }
}
