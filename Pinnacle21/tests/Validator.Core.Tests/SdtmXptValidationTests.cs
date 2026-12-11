using Pinnacle21.Validator.Api.Model;
using Xunit.Abstractions;

namespace Validator.Core.Tests;

public sealed class SdtmXptValidationTests(ITestOutputHelper output)
{
    private const string EngineName = "FDA (2508.1)";
    private const string StandardName = "SDTM";
    private const string DataStandardName = "SDTM-IG 3.4 (FDA)";
    private const string SdtmCtDate = "2026-03-27";

    // Set these to the absolute paths from the local Pinnacle 21 configuration.
    private const string SdtmImplementationGuideAbsolutePath =
        @"C:\Users\zhi\Documents\Pinnacle 21 Community\configs\2508.1\SDTM-IG 3.4 (FDA).xml";
    private const string DefineXmlAbsolutePath =
        @"C:\Users\zhi\Documents\Pinnacle 21 Community\defines\define-2026-10-10T16-14-17-196.xml";
    private const string SdtmCtVersion = "2026-03-27";
    private const string SdtmCtDirectoryAbsolutePath =
        @"C:\Users\zhi\Documents\Pinnacle 21 Community\configs";

    // Fill in the directory containing all SDTM XPT files.
    private const string SdtmXptDirectoryAbsolutePath = @"C:\Users\zhi\Desktop\Regor\sdtm";

    [Fact]
    public void LoadsLocalValueLevelClauseDependencies()
    {
        var manager = new Pinnacle21.Validator.Settings.ConfigurationManager();
        var parser = new Pinnacle21.Validator.Settings.XmlConfigurationParser();
        var definePath = RequireFile(DefineXmlAbsolutePath, "Define.xml");
        var standardPath = RequireFile(SdtmImplementationGuideAbsolutePath, $"{DataStandardName} configuration file");

        Assert.True(
            parser.Parse(
                definePath,
                [standardPath],
                manager,
                new Dictionary<string, string> { ["STD.SDTMIG 3.4"] = standardPath },
                null),
            string.Join(Environment.NewLine, parser.Errors));

        var template = manager.GetConfiguration("DS");
        Assert.NotNull(template);
        var variable = template!.Variables["DSDECOD"];
        Assert.Contains(
            variable.Dependencies,
            dependency => dependency.HasProperty("@Clause", "Y") &&
                          dependency.GetProperty("Expression", "").Length > 0);
    }

    [Fact]
    public async Task ValidatesLocalSdtmXptFilesAndPrintsTheDiagnosticList()
    {
        var xptDirectory = RequireDirectory(SdtmXptDirectoryAbsolutePath, "SDTM XPT directory");
        var sources = Directory.EnumerateFiles(xptDirectory, "*.xpt", SearchOption.TopDirectoryOnly)
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .Select(path => new SourceOptions
            {
                Source = path,
                Name = Path.GetFileNameWithoutExtension(path).ToUpperInvariant(),
                Type = SourceType.SasTransport
            })
            .ToArray();

        if (sources.Length == 0)
            throw new InvalidOperationException($"No .xpt files were found in {xptDirectory}.");

        var config = new ConfigOptions
        {
            DefineFile = RequireFile(DefineXmlAbsolutePath, "Define.xml"),
            ConfigurationFiles =
            [
                RequireFile(SdtmImplementationGuideAbsolutePath, $"{DataStandardName} configuration file")
            ],
            StandardFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["STD.SDTMIG 3.4"] = RequireFile(SdtmImplementationGuideAbsolutePath, $"{DataStandardName} configuration file")
            },
            TerminologyFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["STD.SDTM 2026-03-27"] = RequireTerminologyFile(
                    SdtmCtDirectoryAbsolutePath,
                    SdtmCtVersion)
            }
        };
        config.SetProperty("Engine", EngineName);
        config.SetProperty("Standard", StandardName);
        config.SetProperty("DataStandard", DataStandardName);
        config.SetProperty("TerminologyDirectory", SdtmCtDirectoryAbsolutePath);
        config.SetProperty("CDISC SDTM CT.Version", SdtmCtVersion);

        using var validation = new Pinnacle21.Validator.ValidatorImpl().Prepare(sources, config);
        var result = await validation.RunAsync();

        output.WriteLine($"CompletedSuccessfully: {result.CompletedSuccessfully}");
        output.WriteLine($"IsValid: {result.IsValid}");
        output.WriteLine($"SourceCount: {result.Sources.Count}");
        output.WriteLine($"DiagnosticCount: {result.Diagnostics.Count}");
        if (result.Cause is not null) output.WriteLine($"Cause: {result.Cause}");

        foreach (var diagnostic in result.Diagnostics)
        {
            output.WriteLine(
                $"{diagnostic.Rule.Id} [{diagnostic.Rule.Type}] " +
                $"{diagnostic.Source.Name}: {diagnostic.Rule.Message}");
            output.WriteLine($"  Source: {diagnostic.Source.Location}");
            if (diagnostic.Data is not null)
                output.WriteLine($"  Record: {diagnostic.Data.Record}");
            if (diagnostic.Locator is not null)
            {
                output.WriteLine(
                    $"  Locator: {diagnostic.Locator.SheetName}/" +
                    $"{diagnostic.Locator.ColumnName}/" +
                    diagnostic.Locator.Id);
            }

            foreach (var value in diagnostic.Values.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                output.WriteLine($"  {value.Key}: {value.Value}");
        }

        Assert.True(result.CompletedSuccessfully, result.Cause?.ToString());
        Assert.DoesNotContain(
            result.Diagnostics,
            diagnostic => diagnostic.Rule.Id == "SD0059");
    }

    private static string RequireDirectory(string path, string label)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException($"Set the absolute path for {label} before running this test.");

        var absolutePath = Path.GetFullPath(path);
        if (!Path.IsPathFullyQualified(absolutePath))
            throw new ArgumentException($"The {label} path must be absolute.", nameof(path));

        if (!Directory.Exists(absolutePath))
            throw new DirectoryNotFoundException($"The {label} was not found: {absolutePath}");

        return absolutePath;
    }

    private static string RequireTerminologyFile(string directory, string version)
    {
        var root = RequireDirectory(directory, "SDTM CT terminology directory");
        var path = Directory.EnumerateFiles(root, "SDTM Terminology.odm.xml", SearchOption.AllDirectories)
            .FirstOrDefault(file => file.Contains($"\\{version}\\", StringComparison.OrdinalIgnoreCase));

        if (path is null)
            throw new FileNotFoundException(
                $"The SDTM CT terminology file for version {version} was not found under {root}.");

        return path;
    }

    private static string RequireFile(string path, string label)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException($"Set the absolute path for {label} before running this test.");

        var absolutePath = Path.GetFullPath(path);
        if (!Path.IsPathFullyQualified(absolutePath))
            throw new ArgumentException($"The {label} path must be absolute.", nameof(path));

        if (!File.Exists(absolutePath))
            throw new FileNotFoundException($"The {label} was not found.", absolutePath);

        return absolutePath;
    }
}
