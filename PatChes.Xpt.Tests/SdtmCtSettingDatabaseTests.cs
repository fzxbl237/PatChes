using Microsoft.Data.Sqlite;
using PatChes.Services;
using PatChes.ViewModels.Dialogs;
using SqlSugar;

namespace PatChes.Xpt.Tests;

public sealed class SdtmCtSettingDatabaseTests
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

    [Fact]
    public async Task BundledSettingDbContainsAll60VersionsAndBackwardCompatibleViews()
    {
        using var db = OpenBundledSettingDb();
        var service = new CodeListService(db, null!, null!, null!);

        var versions = await service.GetSdtmCtVersionsAsync();
        Assert.Equal(60, versions.Count);
        Assert.Equal("2026-09-25", versions[0]);
        Assert.Equal("2011-06-10", versions[^1]);

        var latestRefsViaView = await service.GetAllCodeListReferencesAsync();
        var latestRefsExplicit = await service.GetAllCodeListReferencesAsync("2026-09-25");
        Assert.Equal(1245, latestRefsViaView.Count);
        Assert.Equal(latestRefsViaView.Count, latestRefsExplicit.Count);

        var refs20260327 = await service.GetAllCodeListReferencesAsync("2026-03-27");
        Assert.Equal(1230, refs20260327.Count);

        var refs20110610 = await service.GetAllCodeListReferencesAsync("2011-06-10");
        Assert.Equal(95, refs20110610.Count);

        // Retired codelist exists in early version but not in latest
        Assert.NotNull(await service.GetCodeListReferenceByOidAsync("CL.AGESPAN", "2011-06-10"));
        Assert.Null(await service.GetCodeListReferenceByOidAsync("CL.AGESPAN", "2026-09-25"));
    }

    [Fact]
    public async Task TestCodeCodelistsDecodeToMatchingTestNameValuesAcrossVersions()
    {
        using var db = OpenBundledSettingDb();
        var service = new CodeListService(db, null!, null!, null!);

        var lbTestCd = await service.GetCodeListTermsAsync("CL.LBTESTCD", "2026-09-25");
        var lbTest = await service.GetCodeListTermsAsync("CL.LBTEST", "2026-09-25");
        var lbTestByCode = lbTest
            .Where(t => !string.IsNullOrEmpty(t.Code))
            .ToDictionary(t => t.Code!, t => t.CodeValue!, StringComparer.OrdinalIgnoreCase);

        Assert.NotEmpty(lbTestCd);
        foreach (var term in lbTestCd)
        {
            if (!string.IsNullOrEmpty(term.Code) && lbTestByCode.TryGetValue(term.Code, out var expectedName))
                Assert.Equal(expectedName, term.DecodedValue);
        }

        // Verify paired EnumeratedItem codelist (CL.DIPARMCD -> CL.DIPARM) in 2015-09-25
        var diParmBatch = await service.GetCodeListTermAsync("CL.DIPARMCD", "BATCH", "2015-09-25");
        Assert.NotNull(diParmBatch);
        Assert.Equal("Batch Number", diParmBatch!.DecodedValue);

        // Verify abbreviated paired codelist (CL.CPFATSCD -> CL.CPFATST) in 2026-09-25
        var cpTerm = await service.GetCodeListTermAsync("CL.CPFATSCD", "CUMEXP", "2026-09-25");
        Assert.NotNull(cpTerm);
        Assert.Equal("Cumulative Exposure", cpTerm!.DecodedValue);

        // Verify existing EnumeratedItem NCI Preferred Term is preserved (CL.NY)
        var nyYes = await service.GetCodeListTermAsync("CL.NY", "Y", "2026-03-27");
        Assert.NotNull(nyYes);
        Assert.Equal("Yes", nyYes!.DecodedValue);
    }

    [Theory]
    [InlineData("CL.DOMAIN", "2026-09-25", "LC", "", "Lab Test Results in Conventional Units")]
    [InlineData("CL.MBTEST", "2025-09-26", "Hepatitis B Virus e Antigen", "Hepatitis B Virus e Antigen Measurement", "")]
    [InlineData("CL.CPTESTCD", "2024-09-27", "MYC", "Myel Cells", "Myel Cells")]
    [InlineData("CL.CPTESTCD", "2026-09-25", "MYC", "Myeloid Cells", "Myeloid Cells")]
    [InlineData("CL.OESTESTCD", "2014-09-26", "ASTAXIS", "Astigmatism Axis", "Astigmatism Axis")]
    public async Task TermEditorDefaultsPreserveRawCatalogTerms(
        string reference, string version, string value, string rawDecode, string defaultDecode)
    {
        using var db = OpenBundledSettingDb();
        var service = new CodeListService(db, null!, null!, null!);
        var loader = TermOptionsAsyncLoader.ForCodeList(service, null, reference, $"SDTM {version}");

        var term = Assert.Single(await loader.LoadTermDefaultsAsync(CancellationToken.None), term => term.CodeValue == value);
        Assert.Equal((value, rawDecode), (term.CatalogTerm.CodeValue, term.CatalogTerm.DecodedValue));
        Assert.Equal(defaultDecode, term.DecodedValue);
    }

    [Theory]
    [InlineData("CL.MBTESTCD", "C66734", "2025-09-26", "CL.MBTESTCD", "HBEAG", "Hepatitis B Virus e Antigen")]
    [InlineData("CL.MBTESTCD", "C0", "2025-09-26", "CL.MBTESTCD", "HBEAG", "Hepatitis B Virus e Antigen")]
    [InlineData("CL.OESTESTCD", "C117743", "2026-09-25", "CL.OETESTCD", "ASTAXIS", "Astigmatism Axis")]
    public async Task TermEditorPrefersTheCatalogReferenceAndFallsBackToCodeForMissingReferences(
        string reference, string listCode, string version, string expectedRef, string value, string decode)
    {
        using var db = OpenBundledSettingDb();
        var service = new CodeListService(db, null!, null!, null!);
        var loader = TermOptionsAsyncLoader.ForCodeList(service, listCode, reference, $"SDTM {version}");

        var terms = await loader.LoadTermDefaultsAsync(CancellationToken.None);
        Assert.All(terms, term => Assert.Equal(expectedRef, term.CatalogTerm.CodeListRef));
        Assert.Equal(decode, Assert.Single(terms, term => term.CodeValue == value).DecodedValue);
    }

    [Fact]
    public async Task TestCodeEditorDefaultsNeedAnUnambiguousNciMatchInThePairedListAndVersion()
    {
        var directory = Directory.CreateTempSubdirectory("patches-ct-term-defaults-");
        try
        {
            var dbPath = Path.Combine(directory.FullName, "cdisc_setting.db");
            using (var connection = new SqliteConnection($"Data Source={dbPath};Pooling=False"))
            {
                await connection.OpenAsync();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TABLE sdtm_ct_version (bit_index INTEGER PRIMARY KEY, version_date TEXT NOT NULL);
                    INSERT INTO sdtm_ct_version VALUES (0, '2025-09-26'), (62, '2026-09-25');
                    CREATE TABLE sdtm_ct_code_list (code_list_ref TEXT, code_list_code TEXT, code_list_name TEXT,
                        extensible TEXT, version_mask_lo INTEGER, version_mask_hi INTEGER);
                    INSERT INTO sdtm_ct_code_list VALUES ('CL.MBTESTCD', 'C120527', 'Microbiology Test Code', 'Yes', 1, 1),
                        ('CL.MBTEST', 'C120528', 'Microbiology Test Name', 'Yes', 1, 1),
                        ('CL.LBTEST', 'C67154', 'Lab Test Name', 'Yes', 1, 1),
                        ('CL.EMPTY', 'C100001', 'Empty list', 'Yes', 1, 0);
                    CREATE TABLE sdtm_ct_term (id INTEGER PRIMARY KEY, code_list_ref TEXT, code_value TEXT, code TEXT,
                        decoded_value TEXT, version_mask_lo INTEGER, version_mask_hi INTEGER);
                    INSERT INTO sdtm_ct_term VALUES
                        (1, 'CL.MBTESTCD', 'MATCH', 'C101', 'Raw decode', 1, 1),
                        (2, 'CL.MBTESTCD', 'GAP', 'C102', 'Gap Name', 1, 1),
                        (3, 'CL.MBTESTCD', 'AMBIG', 'C103', 'Raw ambiguous decode', 1, 0),
                        (4, 'CL.MBTESTCD', 'NO_NCI', '', 'Raw decode without NCI', 1, 0),
                        (5, 'CL.MBTEST', 'Historical Name', 'C101', 'Historical preferred name', 1, 0),
                        (6, 'CL.MBTEST', 'Current Name', 'C101', 'Current preferred name', 0, 1),
                        (7, 'CL.MBTEST', 'Gap Name', 'C999', 'Same spelling, wrong NCI', 1, 0),
                        (8, 'CL.MBTEST', 'Gap Name', 'C102', 'Not in historical release', 0, 1),
                        (9, 'CL.LBTEST', 'Unrelated Name', 'C102', 'Same NCI, wrong list', 1, 0),
                        (10, 'CL.MBTEST', 'Ambiguous Name A', 'C103', '', 1, 0),
                        (11, 'CL.MBTEST', 'Ambiguous Name B', 'C103', '', 1, 0),
                        (12, 'CL.MBTEST', 'Name without NCI', '', '', 1, 0);
                    CREATE VIEW code_list_reference AS SELECT code_list_ref, code_list_code, code_list_name, extensible
                        FROM sdtm_ct_code_list WHERE version_mask_hi = 1;
                    CREATE VIEW code_list_term AS SELECT id, code_list_ref, code_value, code, decoded_value
                        FROM sdtm_ct_term WHERE version_mask_hi = 1;
                    """;
                await command.ExecuteNonQueryAsync();
            }

            using var db = new SqlSugarScope([
                new ConnectionConfig
                {
                    ConfigId = "setting", DbType = DbType.Sqlite, IsAutoCloseConnection = true,
                    ConnectionString = $"Data Source={dbPath};Mode=ReadOnly;Pooling=False"
                }
            ]);
            var service = new CodeListService(db, null!, null!, null!);
            Task<List<TermOptionsAsyncLoader.TermDefault>> Defaults(string? version, string? reference = null) =>
                TermOptionsAsyncLoader.ForCodeList(service, "C120527", reference, version).LoadTermDefaultsAsync(CancellationToken.None);

            var historical = (await Defaults("SDTM 2025-09-26")).ToDictionary(term => term.CodeValue!);
            Assert.Equal("Historical Name", historical["MATCH"].DecodedValue);
            Assert.Equal("Raw decode", historical["MATCH"].CatalogTerm.DecodedValue);
            Assert.Equal(string.Empty, historical["GAP"].DecodedValue);
            Assert.Equal(string.Empty, historical["AMBIG"].DecodedValue);
            Assert.Equal(string.Empty, historical["NO_NCI"].DecodedValue);

            var current = (await Defaults("SDTM 2026-09-25")).ToDictionary(term => term.CodeValue!);
            Assert.Equal("Current Name", current["MATCH"].DecodedValue);
            Assert.Equal("Gap Name", current["GAP"].DecodedValue);
            Assert.Equal("Current Name", Assert.Single(await Defaults(null), term => term.CodeValue == "MATCH").DecodedValue);
            Assert.Empty(await Defaults("SDTM 2008-12-31", "CL.MBTESTCD"));
            // A reference that exists but has no terms is not a reason to switch lists.
            Assert.Empty(await Defaults("SDTM 2025-09-26", "CL.EMPTY"));
            // The same reference is missing in the newer release, so the NCI code is used.
            Assert.Equal("Current Name", Assert.Single(await Defaults("SDTM 2026-09-25", "CL.EMPTY"),
                term => term.CodeValue == "MATCH").DecodedValue);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
