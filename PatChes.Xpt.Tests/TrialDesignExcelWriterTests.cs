using ClosedXML.Excel;
using PatChes.Services;

namespace PatChes.Xpt.Tests;

public sealed class TrialDesignExcelWriterTests
{
    [Fact]
    public void WritesStandardTsSheetWithOrderedColumnsAndNumericSequence()
    {
        var rows = new IReadOnlyDictionary<string, string>[]
        {
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["STUDYID"] = "STUDY-001",
                ["DOMAIN"] = "TS",
                ["TSSEQ"] = "1",
                ["TSGRPID"] = "GRP1",
                ["TSPARMCD"] = "TITLE",
                ["TSPARM"] = "Trial Title",
                ["TSVAL"] = "Phase III Study 中文标题",
                ["TSVAL1"] = "Continuation part 1",
                ["TSVALCD"] = "C12345",
                ["TSVCDREF"] = "CDISC CT",
                ["TSVCDVER"] = "2026-09-25"
            },
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["STUDYID"] = "STUDY-001",
                ["DOMAIN"] = "TS",
                ["TSSEQ"] = "2",
                ["TSPARMCD"] = "SSTDTC",
                ["TSPARM"] = "Study Start Date",
                ["TSVAL"] = "2026-01",
                ["TSVALNF"] = ""
            }
        };

        var bytes = TrialDesignExcelWriter.Write(rows);

        using var stream = new MemoryStream(bytes);
        using var workbook = new XLWorkbook(stream);
        var sheet = workbook.Worksheet("TS");

        var headers = Enumerable.Range(1, sheet.RangeUsed()!.ColumnCount())
            .Select(col => sheet.Cell(1, col).GetString())
            .ToArray();

        Assert.Equal(
            ["STUDYID", "DOMAIN", "TSSEQ", "TSGRPID", "TSPARMCD", "TSPARM", "TSVAL", "TSVAL1", "TSVALNF", "TSVALCD", "TSVCDREF", "TSVCDVER"],
            headers);

        Assert.Equal("STUDY-001", sheet.Cell(2, 1).GetString());
        Assert.Equal("TS", sheet.Cell(2, 2).GetString());
        Assert.Equal(XLDataType.Number, sheet.Cell(2, 3).DataType);
        Assert.Equal(1, sheet.Cell(2, 3).GetValue<long>());
        Assert.Equal("GRP1", sheet.Cell(2, 4).GetString());
        Assert.Equal("TITLE", sheet.Cell(2, 5).GetString());
        Assert.Equal("Phase III Study 中文标题", sheet.Cell(2, 7).GetString());
        Assert.Equal("Continuation part 1", sheet.Cell(2, 8).GetString());
        Assert.Equal("C12345", sheet.Cell(2, 10).GetString());
        Assert.Equal("CDISC CT", sheet.Cell(2, 11).GetString());
        Assert.Equal("2026-09-25", sheet.Cell(2, 12).GetString());

        // Partial ISO dates must remain text and not be mangled into Excel DateTime serials.
        Assert.Equal(XLDataType.Text, sheet.Cell(3, 7).DataType);
        Assert.Equal("2026-01", sheet.Cell(3, 7).GetString());
        Assert.True(sheet.AutoFilter.IsEnabled);
    }

    [Fact]
    public void RejectsNullRows()
    {
        Assert.Throws<ArgumentNullException>(() => TrialDesignExcelWriter.Write(null!));
    }
}
