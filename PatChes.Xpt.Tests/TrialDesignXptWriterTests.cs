using System.Buffers.Binary;
using System.Text;
using PatChes.Services;
using Pinnacle21.Validator.Api.Model;
using Pinnacle21.Validator.Data;

namespace PatChes.Xpt.Tests;

public sealed class TrialDesignXptWriterTests
{
    [Fact]
    public void WritesOrderedTsRowsReadableByTheApplicationReader()
    {
        var rows = new IReadOnlyDictionary<string, string>[]
        {
            Row(("TSVAL", "A"), ("TSVAL1", "part one"), ("TSVAL2", "part two"), ("TSSEQ", "1")),
            Row(("TSVAL", ""), ("TSVALNF", "UNK"), ("TSSEQ", "2"), ("TSPARMCD", "SAMP"), ("TSPARM", "Sample"),
                ("DOMAIN", "TS"), ("STUDYID", "STUDY-1"))
        };

        var bytes = TrialDesignXptWriter.Write(rows);
        using var source = OpenReader(bytes);
        var variables = source.GetVariables();
        var records = source.GetRecords(10);

        Assert.Equal(
            ["STUDYID", "DOMAIN", "TSSEQ", "TSPARMCD", "TSPARM", "TSVAL", "TSVAL1", "TSVAL2", "TSVALNF"],
            variables);
        Assert.Equal("Study Identifier", source.GetVariableProperty("STUDYID", VariableProperty.Label));
        Assert.Equal("Sequence Number", source.GetVariableProperty("TSSEQ", VariableProperty.Label));
        Assert.Equal("Parameter Value 1", source.GetVariableProperty("TSVAL1", VariableProperty.Label));
        Assert.Equal(2, records.Count);
        Assert.Equal("STUDY-1", records[0].GetValue("STUDYID").ToString());
        Assert.Equal("1", records[0].GetValue("TSSEQ").ToString());
        Assert.Equal("A", records[0].GetValue("TSVAL").ToString());
        Assert.Equal("part one", records[0].GetValue("TSVAL1").ToString());
        Assert.Equal("part two", records[0].GetValue("TSVAL2").ToString());
        Assert.Equal("2", records[1].GetValue("TSSEQ").ToString());
        Assert.False(records[1].GetValue("TSVAL").HasValue);
        Assert.Equal("UNK", records[1].GetValue("TSVALNF").ToString());
    }

    [Fact]
    public void WritesStandardColumnOrderLabelsLengthsAndOffsets()
    {
        var bytes = TrialDesignXptWriter.Write(
        [
            Row(("TSGRPID", "G1"), ("TSVAL1", "longer"), ("TSVALNF", "UNK"), ("TSVCDVER", "2026"),
                ("TSSTDTC", "2025-01-01"), ("TSENDTC", "2025-02-01"), ("TSVAL", ""))
        ]);
        using var source = OpenReader(bytes);
        var variables = source.GetVariables();
        Assert.Equal(
            ["STUDYID", "DOMAIN", "TSSEQ", "TSGRPID", "TSPARMCD", "TSPARM", "TSVAL", "TSVAL1", "TSVALNF",
                "TSVCDVER", "TSSTDTC", "TSENDTC"],
            variables);
        Assert.Equal("Group ID", source.GetVariableProperty("TSGRPID", VariableProperty.Label));
        Assert.Equal("Version of the Reference Terminology", source.GetVariableProperty("TSVCDVER", VariableProperty.Label));
        Assert.Equal("Trial Summary Start Date/Time", source.GetVariableProperty("TSSTDTC", VariableProperty.Label));
        Assert.Equal(6, source.GetVariableProperty("TSVAL1", VariableProperty.Length));

        const int nameStringHeaderStart = 7 * 80;
        const int nameStringStart = nameStringHeaderStart + 80;
        var count = int.Parse(Encoding.ASCII.GetString(bytes, nameStringHeaderStart + 54, 4));
        var expectedOffset = 0;
        for (var index = 0; index < count; index++)
        {
            var definition = bytes.AsSpan(nameStringStart + (index * 140), 140);
            var name = Encoding.ASCII.GetString(definition.Slice(8, 8)).Trim();
            var length = BinaryPrimitives.ReadInt16BigEndian(definition[4..]);
            var offset = BinaryPrimitives.ReadInt32BigEndian(definition[84..]);
            Assert.Equal(expectedOffset, offset);
            expectedOffset += length;
            if (name == "TSSEQ")
                Assert.Equal(1, BinaryPrimitives.ReadInt16BigEndian(definition));
        }
        Assert.Equal(Encoding.ASCII.GetBytes("HEADER RECORD*******"), bytes.AsSpan(0, 20).ToArray());
    }

    [Fact]
    public void AllowsSequenceNumbersToRepeatAcrossStudies()
    {
        var bytes = TrialDesignXptWriter.Write(
        [
            Row(("STUDYID", "STUDY-1"), ("TSSEQ", "1")),
            Row(("STUDYID", "STUDY-2"), ("TSSEQ", "1"))
        ]);

        using var source = OpenReader(bytes);
        Assert.Equal(2, source.GetRecords(10).Count);
    }

    [Fact]
    public void PreservesSharedSequenceNumbersAcrossParametersInOneStudy()
    {
        var bytes = TrialDesignXptWriter.Write([ValidRow(), Row(("TSPARMCD", "OTHER"))]);
        using var source = OpenReader(bytes);
        var records = source.GetRecords(10);
        Assert.Equal(["SAMP", "OTHER"], records.Select(record => record.GetValue("TSPARMCD").ToString()));
        Assert.All(records, record => Assert.Equal("1", record.GetValue("TSSEQ").ToString()));
    }

    [Fact]
    public void DoesNotRequireTsvcdverWhenNullFlavorIsUsed()
    {
        var bytes = TrialDesignXptWriter.Write(
        [
            Row(("TSVAL", ""), ("TSVALNF", "UNK"), ("TSSEQ", "1"))
        ]);

        using var source = OpenReader(bytes);
        Assert.Contains("TSVALNF", source.GetVariables());
        Assert.DoesNotContain("TSVCDVER", source.GetVariables());
    }

    [Theory]
    [InlineData("STUDYID", "", "required")]
    [InlineData("DOMAIN", "AE", "DOMAIN")]
    [InlineData("TSSEQ", "0", "TSSEQ")]
    [InlineData("TSSEQ", "not-a-number", "TSSEQ")]
    [InlineData("TSPARMCD", "TOOLONGCD", "TSPARMCD")]
    [InlineData("TSPARM", "", "TSPARM")]
    [InlineData("TSVAL", "", "TSVAL/TSVALNF")]
    [InlineData("TSVALNF", "UNK", "TSVAL/TSVALNF")]
    public void RejectsInvalidRequiredAndValueFields(string field, string value, string errorField)
    {
        var row = ValidRow();
        row[field] = value;
        var exception = Assert.Throws<ArgumentException>(() => TrialDesignXptWriter.Write([row]));
        Assert.Contains("Row 1", exception.Message);
        Assert.Contains(errorField, exception.Message);
    }

    [Fact]
    public void RejectsMissingRequiredFieldsWithRowAndField()
    {
        var row = ValidRow();
        row.Remove("STUDYID");

        var exception = Assert.Throws<ArgumentException>(() => TrialDesignXptWriter.Write([row]));

        Assert.Contains("Row 1, field STUDYID", exception.Message);
    }

    [Fact]
    public void RejectsDuplicateSequenceWithinOneStudyAndParameter()
    {
        var rows = new[] { ValidRow(), Row(("STUDYID", "STUDY-1 "), ("TSPARMCD", "SAMP ")) };

        var exception = Assert.Throws<ArgumentException>(() => TrialDesignXptWriter.Write(rows));

        Assert.Contains("Row 2, field TSSEQ", exception.Message);
    }

    [Theory]
    [InlineData("UNKNOWN", "value")]
    [InlineData("tsval", "value")]
    public void RejectsUnknownOrNonUppercaseFields(string field, string value)
    {
        var row = ValidRow();
        row[field] = value;

        var exception = Assert.Throws<ArgumentException>(() => TrialDesignXptWriter.Write([row]));

        Assert.Contains(field, exception.Message);
        Assert.Contains("Row 1", exception.Message);
    }

    [Theory]
    [InlineData(201)]
    [InlineData(256)]
    public void RejectsCharacterValuesLongerThanTwoHundredBytes(int length)
    {
        var row = ValidRow();
        row["TSVAL"] = new string('A', length);

        var exception = Assert.Throws<ArgumentException>(() => TrialDesignXptWriter.Write([row]));

        Assert.Contains("Row 1, field TSVAL", exception.Message);
        Assert.Contains("200-byte", exception.Message);
    }

    [Fact]
    public void RejectsNonAsciiInsteadOfSilentlyReplacingIt()
    {
        var row = ValidRow();
        row["TSVAL"] = "café";

        var exception = Assert.Throws<ArgumentException>(() => TrialDesignXptWriter.Write([row]));

        Assert.Contains("Row 1, field TSVAL", exception.Message);
        Assert.Contains("ASCII", exception.Message);
    }

    [Fact]
    public void RejectsNullInput()
    {
        Assert.Throws<ArgumentNullException>(() => TrialDesignXptWriter.Write(null!));
    }

    private static SasTransportDataSource OpenReader(byte[] bytes) => new(
        SourceOptions.FromFile("ts.xpt"),
        new DataEntryFactory(),
        () => new MemoryStream(bytes, writable: false));

    private static Dictionary<string, string> ValidRow() => Row();

    private static Dictionary<string, string> Row(params (string Name, string Value)[] values)
    {
        var row = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["STUDYID"] = "STUDY-1",
            ["DOMAIN"] = "TS",
            ["TSSEQ"] = "1",
            ["TSPARMCD"] = "SAMP",
            ["TSPARM"] = "Sample",
            ["TSVAL"] = "value"
        };
        foreach (var (name, value) in values)
            row[name] = value;
        return row;
    }
}
