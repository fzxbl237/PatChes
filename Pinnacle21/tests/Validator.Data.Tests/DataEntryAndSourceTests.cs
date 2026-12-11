using Pinnacle21.Validator.Api.Model;
using Pinnacle21.Validator.Data;
using Pinnacle21.Validator.Temporal;

namespace Validator.Data.Tests;

public sealed class DataEntryAndSourceTests
{
    [Fact]
    public void FactoryParsesNumbersAndBlankValues()
    {
        var factory = new DataEntryFactory();

        var integer = factory.Create("42");
        var floating = factory.Create("12.50");
        var blank = factory.Create("text   ");
        var empty = factory.Create("   ");

        Assert.Equal(DataType.Integer, integer.DataType);
        Assert.Equal(42m, integer.NumericValue);
        Assert.Equal(DataType.Float, floating.DataType);
        Assert.Equal(12.50m, floating.NumericValue);
        Assert.Equal("text", blank.ToString());
        Assert.False(empty.HasValue);
    }

    [Fact]
    public void CdiscDateTimePreservesPartialPrecision()
    {
        var value = CdiscDateTime.Parse("2024-05");

        Assert.NotNull(value);
        Assert.Equal(CdiscDateTimePrecision.Month, value.Precision);
        Assert.Null(value.ToDateOnly());
        Assert.Equal(new DateOnly(2024, 5, 1), value.ToDateOnly(true));
        Assert.Equal("2024-05", value.ToString());
    }

    [Fact]
    public void RecordLookupIsCaseInsensitiveAndSupplementCanBeTransient()
    {
        var factory = new DataEntryFactory();
        var source = new SourceDetails { Name = "DM", Location = "memory" };
        var record = new DataRecordImpl(
            new DataDetails(1),
            source,
            new Dictionary<string, DataEntry>(StringComparer.OrdinalIgnoreCase)
            {
                ["USUBJID"] = factory.Create("01")
            });
        var augmented = new SupplementalDataRecord(
            record,
            new Dictionary<string, DataEntry> { ["FLAG"] = factory.Create("Y") },
            transient: true);

        Assert.True(record.DefinesVariable("usubjid"));
        Assert.Equal("01", record.GetValue("usubjid").ToString());
        Assert.True(augmented.DefinesVariable("flag"));
        Assert.True(augmented.IsTransient("FLAG"));
        Assert.Equal("Y", augmented.GetValue("FLAG").ToString());
    }

    [Fact]
    public void CombinedSourceTreatsReadAllAsALimitAndKeepsPhysicalPositions()
    {
        var factory = new DataEntryFactory();
        using var source = new CombinedDataSource(factory,
            new InMemoryDataSource("TS1", ["TSSEQ"], [new Dictionary<string, object?> { ["TSSEQ"] = 7 }]),
            new InMemoryDataSource("TS2", ["TSSEQ"], [new Dictionary<string, object?> { ["TSSEQ"] = 2 }]));
        using var metadata = source.GetMetadata();

        var columns = metadata.GetRecords(int.MaxValue);
        Assert.Equal(2, columns.Count);
        Assert.All(columns, column =>
        {
            Assert.Equal(DataInfo.Metadata, column.DataDetails.Info);
            Assert.Null(column.DataDetails.PhysicalRecord);
        });
        Assert.False(metadata.HasRecords);

        var first = Assert.Single(source.GetRecords(1));
        var second = Assert.Single(source.GetRecords(int.MaxValue));
        Assert.Equal("7", first.GetValue("TSSEQ").ToString());
        Assert.Equal("2", second.GetValue("TSSEQ").ToString());
        Assert.Equal(2, second.Id);
        Assert.Equal(1, second.DataDetails.PhysicalRecord);
        Assert.Equal("memory:TS2", second.SourceDetails.Location);
        Assert.False(source.HasRecords);
    }

    [Fact]
    public void DelimitedSourceReadsHeaderAndQuotedFields()
    {
        var path = Path.Combine(Path.GetTempPath(), $"validator-{Guid.NewGuid():N}.csv");
        File.WriteAllText(path, "USUBJID,COMMENT\n01,\"hello, world\"\n02,plain\n");

        try
        {
            var options = SourceOptions.FromFile(path);
            using var source = new DelimitedDataSource(options, new DataEntryFactory());

            Assert.True(source.Test());
            Assert.Equal(new[] { "USUBJID", "COMMENT" }, source.GetVariables());
            var records = source.GetRecords(10);

            Assert.Equal(2, records.Count);
            Assert.Equal("01", records[0].GetValue("USUBJID").ToString());
            Assert.Equal("hello, world", records[0].GetValue("COMMENT").ToString());
            Assert.Equal("plain", records[1].GetValue("COMMENT").ToString());
        }
        finally
        {
            File.Delete(path);
        }
    }
}
