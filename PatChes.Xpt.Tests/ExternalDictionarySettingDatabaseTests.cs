using Microsoft.Data.Sqlite;
using PatChes.Models.Settings;
using PatChes.Services;
using PatChes.ViewModels;
using SqlSugar;

namespace PatChes.Xpt.Tests;

public sealed class ExternalDictionarySettingDatabaseTests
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
    public async Task DictionaryServiceReadsStandardNamesAndVersionsFromBundledSettingDb()
    {
        using var db = OpenBundledSettingDb();
        var dictionaries = new DictionaryService(db, new CurrentProjectService(), null!, null!);

        Assert.Equal(new[] { "ADAM", "LOINC", "MedDRA", "NDF-RT/MED-RT", "SDTM", "SNOMED", "UNII", "WHODD" },
            (await dictionaries.GetAllDictionaryNamesAsync()).OrderBy(name => name, StringComparer.Ordinal));
        var versions = await dictionaries.GetDictionaryVersionsByDictionaryNameAsync("MedDRA");
        Assert.Equal(19, versions.Count);
        Assert.Equal("18.0", versions[0]);
        Assert.Equal("29.0", versions[^1]);
        Assert.Empty(await dictionaries.GetDictionaryVersionsByDictionaryNameAsync("Custom Dictionary"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SettingDatabaseOverrideFallsBackToBundledCatalogOnlyWhenMissing(bool hasCatalog)
    {
        var directory = Directory.CreateTempSubdirectory("patches-dictionary-catalog-");
        try
        {
            var settingPath = Path.Combine(directory.FullName, "cdisc_setting.db");
            using (var connection = new SqliteConnection($"Data Source={settingPath};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "CREATE TABLE OverrideMarker (Value TEXT); INSERT INTO OverrideMarker VALUES ('override');";
                if (hasCatalog)
                    command.CommandText += """
                        CREATE TABLE config_dictionary_version (Id INTEGER PRIMARY KEY, DictionaryName TEXT, Version TEXT);
                        INSERT INTO config_dictionary_version VALUES (1, 'MedDRA', 'override-version');
                        """;
                command.ExecuteNonQuery();
            }

            var bundledPath = Path.Combine(AppContext.BaseDirectory, "Assets", "cdisc_setting.db");
            var connections = new List<ConnectionConfig>();
            App.AddSettingConnections(connections, settingPath, bundledPath);
            foreach (var config in connections)
                config.ConnectionString = new SqliteConnectionStringBuilder(config.ConnectionString) { Pooling = false }.ToString();
            using var db = new AotSqlSugarScope(connections);
            Assert.Equal("override", db.GetConnectionScope("setting").Ado.GetString("SELECT Value FROM OverrideMarker"));
            var dictionaries = new DictionaryService(db, new CurrentProjectService(), null!, null!);
            var versions = await dictionaries.GetDictionaryVersionsByDictionaryNameAsync("MedDRA");
            if (hasCatalog)
                Assert.Equal("override-version", Assert.Single(versions));
            else
                Assert.Contains("26.1", versions);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task BundledSettingDbContainsAllLoincNdfRtAndUniiVersionsAndTerms()
    {
        using var db = OpenBundledSettingDb();
        var settings = db.AsTenant().GetConnectionScope("setting");

        // LOINC: 10 versions (2.72 .. 2.81)
        var loincVersions = await settings.Queryable<LoincVersion>()
            .OrderByDescending(v => v.BitIndex)
            .ToListAsync();
        Assert.Equal(10, loincVersions.Count);
        Assert.Equal("2.81", loincVersions[0].Version);
        Assert.Equal(1, loincVersions[0].IsLatest);
        Assert.Equal("2.72", loincVersions[^1].Version);

        var (loincLatestLo, loincLatestHi) = LoincVersion.GetVersionMask(loincVersions[0].BitIndex);
        var loinc281Code = await settings.Ado.GetStringAsync(
            "SELECT code FROM loinc_term WHERE code = @code AND ((version_mask_lo & @lo) != 0 OR (version_mask_hi & @hi) != 0)",
            new { code = "100000-9", lo = loincLatestLo, hi = loincLatestHi });
        Assert.Equal("100000-9", loinc281Code);

        var (loinc272Lo, loinc272Hi) = LoincVersion.GetVersionMask(loincVersions[^1].BitIndex);
        var loinc272Missing = await settings.Ado.GetStringAsync(
            "SELECT code FROM loinc_term WHERE code = @code AND ((version_mask_lo & @lo) != 0 OR (version_mask_hi & @hi) != 0)",
            new { code = "100000-9", lo = loinc272Lo, hi = loinc272Hi });
        Assert.True(string.IsNullOrEmpty(loinc272Missing));

        // NDF-RT: 77 versions (2015-02-02 .. 2026-06-01), exercising both lo and hi 62-bit masks
        var ndfVersions = await settings.Queryable<NdfRtVersion>()
            .OrderByDescending(v => v.BitIndex)
            .ToListAsync();
        Assert.Equal(77, ndfVersions.Count);
        Assert.Equal("2026-06-01", ndfVersions[0].Version);
        Assert.Equal(76, ndfVersions[0].BitIndex);
        Assert.Equal("2015-02-02", ndfVersions[^1].Version);

        var (ndfLatestLo, ndfLatestHi) = NdfRtVersion.GetVersionMask(ndfVersions[0].BitIndex);
        Assert.Equal(0L, ndfLatestLo);
        Assert.NotEqual(0L, ndfLatestHi);
        var ndfLatestName = await settings.Ado.GetStringAsync(
            "SELECT name FROM ndf_rt_term WHERE code = @code AND ((version_mask_lo & @lo) != 0 OR (version_mask_hi & @hi) != 0)",
            new { code = "N0000008290", lo = ndfLatestLo, hi = ndfLatestHi });
        Assert.Equal("Acetylcholine Activity Alteration", ndfLatestName);

        var (ndfEarliestLo, ndfEarliestHi) = NdfRtVersion.GetVersionMask(ndfVersions[^1].BitIndex);
        var ndfEarliestName = await settings.Ado.GetStringAsync(
            "SELECT name FROM ndf_rt_term WHERE code = @code AND ((version_mask_lo & @lo) != 0 OR (version_mask_hi & @hi) != 0)",
            new { code = "N0000000065", lo = ndfEarliestLo, hi = ndfEarliestHi });
        Assert.Equal("Physiochemical Activity", ndfEarliestName);

        // UNII: 58 versions (2014-09-10 .. 2026-08-04), with CSV quotes normalized
        var uniiVersions = await settings.Queryable<UniiVersion>()
            .OrderByDescending(v => v.BitIndex)
            .ToListAsync();
        Assert.Equal(58, uniiVersions.Count);
        Assert.Equal("2026-08-04", uniiVersions[0].Version);
        Assert.Equal("2014-09-10", uniiVersions[^1].Version);

        var (uniiLatestLo, uniiLatestHi) = UniiVersion.GetVersionMask(uniiVersions[0].BitIndex);
        var uniiLatestName = await settings.Ado.GetStringAsync(
            "SELECT name FROM unii_term WHERE code = @code AND ((version_mask_lo & @lo) != 0 OR (version_mask_hi & @hi) != 0)",
            new { code = "DBK98M4ZT7", lo = uniiLatestLo, hi = uniiLatestHi });
        Assert.Equal("ADENOSINE 5'-TETRAPHOSPHATE", uniiLatestName);

        var (uniiEarliestLo, uniiEarliestHi) = UniiVersion.GetVersionMask(uniiVersions[^1].BitIndex);
        var uniiUnquotedName = await settings.Ado.GetStringAsync(
            "SELECT name FROM unii_term WHERE code = @code AND ((version_mask_lo & @lo) != 0 OR (version_mask_hi & @hi) != 0)",
            new { code = "ZQ7AHN9PCK", lo = uniiEarliestLo, hi = uniiEarliestHi });
        Assert.Equal("(1,2,4-TRIAZOL-4-YL) ITRACONAZOLE", uniiUnquotedName);
    }

    [Fact]
    public async Task BundledSettingDbContainsAllAdamCtVersionsCodeListsAndTerms()
    {
        using var db = OpenBundledSettingDb();
        var settings = db.AsTenant().GetConnectionScope("setting");

        var versions = await settings.Queryable<AdamCtVersion>()
            .OrderByDescending(v => v.BitIndex)
            .ToListAsync();
        Assert.Equal(5, versions.Count);
        Assert.Equal("2026-03-27", versions[0].VersionDate);
        Assert.Equal(1, versions[0].IsLatest);
        Assert.Equal("2024-03-29", versions[^1].VersionDate);

        var (latestLo, latestHi) = AdamCtVersion.GetVersionMask(versions[0].BitIndex);
        var latestClCount = await settings.Ado.GetIntAsync(
            "SELECT COUNT(*) FROM adam_ct_code_list WHERE (version_mask_lo & @lo) != 0 OR (version_mask_hi & @hi) != 0",
            new { lo = latestLo, hi = latestHi });
        Assert.Equal(25, latestClCount);

        var latestTermCount = await settings.Ado.GetIntAsync(
            "SELECT COUNT(*) FROM adam_ct_term WHERE (version_mask_lo & @lo) != 0 OR (version_mask_hi & @hi) != 0",
            new { lo = latestLo, hi = latestHi });
        Assert.Equal(144, latestTermCount);

        // New codelist introduced in 2026-03-27 exists in latest but not 2024-03-29
        var pclDecode = await settings.Ado.GetStringAsync(
            "SELECT decoded_value FROM adam_ct_term WHERE code_list_ref = 'CL.PCL01PC' AND code_value = 'PCL01TS' AND ((version_mask_lo & @lo) != 0 OR (version_mask_hi & @hi) != 0)",
            new { lo = latestLo, hi = latestHi });
        Assert.Equal("PCL01-Total Score - Analysis", pclDecode);

        var (earliestLo, earliestHi) = AdamCtVersion.GetVersionMask(versions[^1].BitIndex);
        var earliestClCount = await settings.Ado.GetIntAsync(
            "SELECT COUNT(*) FROM adam_ct_code_list WHERE (version_mask_lo & @lo) != 0 OR (version_mask_hi & @hi) != 0",
            new { lo = earliestLo, hi = earliestHi });
        Assert.Equal(16, earliestClCount);

        var pclInEarliest = await settings.Ado.GetIntAsync(
            "SELECT COUNT(*) FROM adam_ct_code_list WHERE code_list_ref = 'CL.PCL01PC' AND ((version_mask_lo & @lo) != 0 OR (version_mask_hi & @hi) != 0)",
            new { lo = earliestLo, hi = earliestHi });
        Assert.Equal(0, pclInEarliest);
    }

    [Fact]
    public async Task TrialDesignCatalogPrefersExternalDictionaryVersionsFromSettingDatabase()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"patches-ext-dict-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var projectDbPath = Path.Combine(tempDir, "project.db");
            var settingDbPath = Path.Combine(tempDir, "setting.db");
            using (var db = new SqlSugarScope([
                new ConnectionConfig { ConfigId = "project", DbType = DbType.Sqlite, ConnectionString = $"DataSource={projectDbPath};Pooling=False", IsAutoCloseConnection = true },
                new ConnectionConfig { ConfigId = "setting", DbType = DbType.Sqlite, ConnectionString = $"DataSource={settingDbPath};Pooling=False", IsAutoCloseConnection = true }
            ]))
            {
                var project = db.GetConnectionScope("project");
                project.CodeFirst.InitTables(
                    typeof(PatChes.Models.Dataset),
                    typeof(PatChes.Models.Variable),
                    typeof(PatChes.Models.CodeList),
                    typeof(PatChes.Models.Term),
                    typeof(PatChes.Models.Dictionary),
                    typeof(PatChes.Models.ValueLevel),
                    typeof(PatChes.Models.WhereClause));

                var setting = db.GetConnectionScope("setting");
                setting.CodeFirst.InitTables(
                    typeof(VariableCodeList),
                    typeof(CodeListReference),
                    typeof(CodeListTerm),
                    typeof(UniiVersion),
                    typeof(NdfRtVersion),
                    typeof(LoincVersion));

                setting.Insertable(new[]
                {
                    new UniiVersion { BitIndex = 0, Version = "2024-01-27", IsLatest = 0 },
                    new UniiVersion { BitIndex = 1, Version = "2026-08-04", IsLatest = 1 }
                }).ExecuteCommand();
                setting.Insertable(new[]
                {
                    new NdfRtVersion { BitIndex = 0, Version = "2025-02-03", IsLatest = 0 },
                    new NdfRtVersion { BitIndex = 1, Version = "2026-06-01", IsLatest = 1 }
                }).ExecuteCommand();
                setting.Insertable(new[]
                {
                    new LoincVersion { BitIndex = 0, Version = "2.80", IsLatest = 0 },
                    new LoincVersion { BitIndex = 1, Version = "2.81", IsLatest = 1 }
                }).ExecuteCommand();

                var catalog = await new TrialDesignCatalogService(db).LoadAsync(101, []);

                var trtRow = new TrialDesignRow(catalog, new Dictionary<string, string> { ["TSPARMCD"] = "TRT" });
                Assert.Equal(["2026-08-04", "2024-01-27"], trtRow.VersionOptions);

                var pclassRow = new TrialDesignRow(catalog, new Dictionary<string, string> { ["TSPARMCD"] = "PCLASS" });
                Assert.Equal(["2026-06-01", "2025-02-03"], pclassRow.VersionOptions);

                var loincRow = new TrialDesignRow(catalog, new Dictionary<string, string> { ["TSPARMCD"] = "CUSTOM", ["TSVCDREF"] = "LOINC" });
                Assert.Equal(["2.81", "2.80"], loincRow.VersionOptions);
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
}
