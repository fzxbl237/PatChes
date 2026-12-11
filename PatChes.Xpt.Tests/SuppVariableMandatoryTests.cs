using PatChes.Models.Enums;
using PatChes.Services;
using SqlSugar;

namespace PatChes.Xpt.Tests;

public sealed class SuppVariableMandatoryTests
{
    private static SqlSugarScope OpenBundledSettingDb()
    {
        var dbPath = Path.Combine(AppContext.BaseDirectory, "Assets", "cdisc_setting.db");
        Assert.True(File.Exists(dbPath), $"Bundled cdisc_setting.db not found at {dbPath}");
        return new SqlSugarScope([
            new ConnectionConfig
            {
                ConfigId = "setting",
                DbType = DbType.Sqlite,
                ConnectionString = $"DataSource={dbPath};Mode=ReadOnly",
                IsAutoCloseConnection = true
            }
        ]);
    }

    [Theory]
    [InlineData("SUPPAE", "SUPPQUAL")]
    [InlineData("SUPPCM", "SUPPQUAL")]
    [InlineData("suppdm", "SUPPQUAL")]
    [InlineData("SUPPQUAL", "SUPPQUAL")]
    [InlineData("AE", "AE")]
    [InlineData("SS", "SS")]
    public void ResolveStandardDatasetName_MapsSuppDomainsToSuppqual(string datasetName, string expected)
    {
        Assert.Equal(expected, SdtmDefineSpecImportService.ResolveStandardDatasetName(datasetName));
    }

    [Theory]
    [InlineData("SUPPAE", "STUDYID", "Yes")]
    [InlineData("SUPPAE", "RDOMAIN", "Yes")]
    [InlineData("SUPPAE", "QNAM", "Yes")]
    [InlineData("SUPPAE", "QLABEL", "Yes")]
    [InlineData("SUPPAE", "QVAL", "Yes")]
    [InlineData("SUPPAE", "QORIG", "Yes")]
    [InlineData("SUPPAE", "USUBJID", "No")]
    [InlineData("SUPPAE", "IDVAR", "No")]
    [InlineData("SUPPAE", "IDVARVAL", "No")]
    [InlineData("SUPPCM", "QEVAL", "No")]
    public async Task GetStandardVariable_ForSuppDomain_ResolvesMandatoryFromSuppqualTemplate(
        string datasetName,
        string variableName,
        string expectedMandatory)
    {
        using var db = OpenBundledSettingDb();
        var service = new VariableService(db, null!);

        var standardVariable = await service.GetStandardVariableByDatasetAndVariableNameAsync(
            datasetName,
            variableName,
            CdiscDataType.Sdtm);

        Assert.NotNull(standardVariable);
        Assert.Equal(expectedMandatory, standardVariable!.Mandatory);
        Assert.False(string.IsNullOrWhiteSpace(standardVariable.Role));
    }
}
