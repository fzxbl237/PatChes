using System.Xml;
using System.Xml.Linq;
using PatChes.Services;
using PatChes.Utils;

namespace PatChes.Xpt.Tests;

public sealed class P21ConfigSettingDatabaseTests
{
    [Fact]
    public void BundledSettingDbContainsAllActiveNonSendEnginesAndDefineTerminology()
    {
        Assert.True(P21ConfigStore.IsAvailable());
        Assert.True(P21ConfigStore.HasDefineTerminology());

        var engines = P21ConfigStore.GetEngines();
        Assert.Equal(8, engines.Count);
        Assert.Contains(engines, e => e.Name == "FDA (2508.1)");
        Assert.Contains(engines, e => e.Name == "NMPA (2508.1)");
        Assert.Contains(engines, e => e.Name == "PMDA (2411.1)");
        Assert.Contains(engines, e => e.Name == "PMDA Legacy (2010.2)");

        foreach (var engine in engines)
        {
            Assert.NotEmpty(engine.Files);
            Assert.All(engine.Files, file =>
            {
                Assert.False(file.StartsWith("SEND", StringComparison.OrdinalIgnoreCase), $"Unexpected SEND config: {file}");
                Assert.True(P21ConfigStore.HasConfig(engine.Version, file));
            });
        }

        var options = DefineValidationOptionsProvider.Load();
        Assert.Equal(8, options.Engines.Count);
        Assert.All(options.DataStandardsByEngine.Values.SelectMany(x => x),
            standard => Assert.False(standard.StartsWith("SEND", StringComparison.OrdinalIgnoreCase)));
    }

    [Theory]
    [InlineData("2508.1", "SDTM-IG 3.4 (FDA).xml")]
    [InlineData("2508.1", "Define-XML 2.1 (FDA).xml")]
    [InlineData("2411.1", "ADaM-IG 1.3 (PMDA).xml")]
    [InlineData("2010.2", "SDTM-IG 3.1.2 (PMDA).xml")]
    [InlineData(P21ConfigStore.DefineTerminologyVersion, P21ConfigStore.DefineTerminologyFileName)]
    public void ReconstructedXmlMatchesSourceFileLosslessly(string version, string fileName)
    {
        var reconstructed = P21ConfigStore.TryLoadDocument(version, fileName);
        Assert.NotNull(reconstructed);
        Assert.NotNull(reconstructed!.Root);

        // Also verify path-based lookup resolves the same document
        var virtualPath = Path.Combine(AppContext.BaseDirectory, "configs", version.Replace('/', Path.DirectorySeparatorChar), fileName);
        var byPath = P21ConfigStore.TryLoadByPath(virtualPath);
        Assert.NotNull(byPath);

        // Compare against repo source XML if present
        var repoConfigs = FindRepoConfigsDirectory();
        if (repoConfigs is null)
            return;

        var sourcePath = Path.Combine(repoConfigs, version.Replace('/', Path.DirectorySeparatorChar), fileName);
        if (!File.Exists(sourcePath))
            return;

        using var reader = XmlReader.Create(sourcePath, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreWhitespace = true
        });
        var expected = XDocument.Load(reader);
        AssertElementsEqual(expected.Root!, reconstructed.Root!);
    }

    private static string? FindRepoConfigsDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "Pinnacle21", "configs");
            if (Directory.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }
        return null;
    }

    private static void AssertElementsEqual(XElement expected, XElement actual, string path = "")
    {
        var current = $"{path}/{expected.Name.LocalName}";
        Assert.Equal(expected.Name, actual.Name);

        var expectedAttrs = expected.Attributes().Where(a => !a.IsNamespaceDeclaration)
            .OrderBy(a => a.Name.NamespaceName, StringComparer.Ordinal)
            .ThenBy(a => a.Name.LocalName, StringComparer.Ordinal)
            .Select(a => (a.Name, a.Value)).ToArray();
        var actualAttrs = actual.Attributes().Where(a => !a.IsNamespaceDeclaration)
            .OrderBy(a => a.Name.NamespaceName, StringComparer.Ordinal)
            .ThenBy(a => a.Name.LocalName, StringComparer.Ordinal)
            .Select(a => (a.Name, a.Value)).ToArray();
        Assert.Equal(expectedAttrs, actualAttrs);

        var expectedText = string.Concat(expected.Nodes().OfType<XText>().Select(t => t.Value)).Trim();
        var actualText = string.Concat(actual.Nodes().OfType<XText>().Select(t => t.Value)).Trim();
        Assert.Equal(expectedText, actualText);

        var expectedChildren = expected.Elements().ToArray();
        var actualChildren = actual.Elements().ToArray();
        Assert.Equal(expectedChildren.Length, actualChildren.Length);
        for (var i = 0; i < expectedChildren.Length; i++)
            AssertElementsEqual(expectedChildren[i], actualChildren[i], current);
    }
}
