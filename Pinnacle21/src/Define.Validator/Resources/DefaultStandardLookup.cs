using System.Diagnostics;
using System.Xml;
using System.Xml.Linq;
using Pinnacle21.Define.Models;
using Pinnacle21.Define.Parsers.Xml;
using Pinnacle21.Define.Parsers.Xml.Util;
using Pinnacle21.Define.Validator.Content.Rules;
using Pinnacle21.Validator.Api.Model;

namespace Pinnacle21.Define.Validator.Resources;

public interface IStandardLookup
{
    DefineMetadata DefineMetadata { get; }
    IStandard? DefaultStandard { get; }
    ITerminology? DefaultTerminology { get; }
    ITerminology? DefineTerminology { get; }
    bool HasStandard(string oid);
    IStandard? GetStandard(string? oid);
    IReadOnlyCollection<IStandard> GetStandards();
    bool HasTerminology(string oid);
    ITerminology? GetTerminology(string? oid);
    IReadOnlyCollection<ITerminology> GetTerminologies();
}

public sealed class DefaultStandardLookup : IStandardLookup
{
    private readonly Dictionary<string, IStandard> standards;
    private readonly Dictionary<string, ITerminology> terminologies;
    private DefaultStandardLookup(DefineMetadata metadata, IStandard? standard, ITerminology? terminology, ITerminology? defineTerminology, Dictionary<string, IStandard> standards, Dictionary<string, ITerminology> terminologies)
    {
        DefineMetadata = metadata; DefaultStandard = standard; DefaultTerminology = terminology; DefineTerminology = defineTerminology; this.standards = standards; this.terminologies = terminologies;
    }
    public DefineMetadata DefineMetadata { get; }
    public IStandard? DefaultStandard { get; }
    public ITerminology? DefaultTerminology { get; }
    public ITerminology? DefineTerminology { get; }
    public bool HasStandard(string oid) => standards.ContainsKey(oid);
    public IStandard? GetStandard(string? oid) => oid is null ? null : standards.GetValueOrDefault(oid);
    public IReadOnlyCollection<IStandard> GetStandards() => standards.Values.ToList().AsReadOnly();
    public bool HasTerminology(string oid) => terminologies.ContainsKey(oid);
    public ITerminology? GetTerminology(string? oid) => oid is null ? null : terminologies.GetValueOrDefault(oid);
    public IReadOnlyCollection<ITerminology> GetTerminologies() => terminologies.Values.ToList().AsReadOnly();
    public static IStandardLookup NewInstance(DefineMetadata metadata, ConfigOptions config, XPathEvaluator xpath)
    {
        var standard = GetDefaultStandard(metadata, config);
        return NewInstance(metadata, config, standard, GetDefaultTerminology(config, standard), xpath);
    }
    public static IStandardLookup NewInstance(DefineMetadata metadata, ConfigOptions config, IStandard? defaultStandard, ITerminology? defaultTerminology, XPathEvaluator xpath)
    {
        var standards = new Dictionary<string, IStandard>(StringComparer.Ordinal);
        var terminologies = new Dictionary<string, ITerminology>(StringComparer.Ordinal);
        foreach (var standard in MetadataExtractor.GetStandards(metadata, xpath))
        {
            var oid = standard.Oid;
            if (oid is null) continue;
            var key = ParserUtils.SubstringWithPrefix(metadata.Prefixes.Standard, oid);
            if (RuleUtils.IsBlank(key)) { Trace.TraceWarning("Encountered a standard or terminology with a blank OID."); continue; }
            if (!standard.IsImplementationGuide && !standard.IsControlledTerminology) continue;
            if (standard.IsControlledTerminology && config.Terminologies.TryGetValue(oid, out var terminologySet))
            {
                if (Resources.DefaultTerminology.FromTerminologySet(terminologySet) is { } terminology)
                    terminologies.TryAdd(key, terminology);
                continue;
            }
            var path = config.GetProperty((standard.IsImplementationGuide ? "standard=" : "terminology=") + oid);
            path ??= (standard.IsImplementationGuide ? config.StandardFiles : config.TerminologyFiles).GetValueOrDefault(oid);
            if (path is null) { Trace.TraceWarning("No existing configuration file was provided for {0}.", oid); continue; }
            var loadedDocument = config.ConfigurationDocumentLoader?.Invoke(path);
            if (loadedDocument is null && !File.Exists(path)) { Trace.TraceWarning("No existing configuration file was provided for {0}.", oid); continue; }
            try
            {
                if (standard.IsImplementationGuide)
                    standards.TryAdd(key, loadedDocument is not null
                        ? Resources.DefaultStandard.NewInstance(loadedDocument, standard.Name, standard.Version)
                        : Resources.DefaultStandard.ParseFile(new FileInfo(path), standard.Name, standard.Version));
                else if (loadedDocument is not null)
                {
                    var builder = Resources.DefaultTerminology.NewBuilder();
                    builder.AddTerminology(loadedDocument);
                    terminologies.TryAdd(key, builder.Build());
                }
                else if (Resources.DefaultTerminology.ParseFiles(new FileInfo(path)) is { } terminology) terminologies.TryAdd(key, terminology);
            }
            catch (Exception exception) when (exception is IOException or XmlException or UnauthorizedAccessException) { Trace.TraceError("Failed to parse resource {0}: {1}", oid, exception); }
        }
        return new DefaultStandardLookup(metadata, defaultStandard, defaultTerminology, GetDefineTerminology(config), standards, terminologies);
    }
    public static IStandard? GetDefaultStandard(DefineMetadata metadata, ConfigOptions config)
    {
        if (config.ConfigurationFiles.Count < 2) return null;
        var path = config.ConfigurationFiles[1];
        try
        {
            return config.ConfigurationDocumentLoader?.Invoke(path) is { } loadedDocument
                ? Resources.DefaultStandard.NewInstance(metadata, loadedDocument)
                : Resources.DefaultStandard.ParseFile(metadata, new FileInfo(path));
        }
        catch (Exception exception) when (exception is IOException or XmlException or UnauthorizedAccessException) { Trace.TraceError("Failed to parse the default standard: {0}", exception); return null; }
    }
    public static ITerminology? GetDefaultTerminology(ConfigOptions config, IStandard? standard)
    {
        if (standard is null && config.DefaultTerminologies.Count == 0) return null;
        var builder = Resources.DefaultTerminology.NewBuilder();
        var loaded = false;
        if (standard is not null)
        {
            var files = standard.GetTerminologyRefs().Select(path => ApplySubstitutions(config, path)).Where(path =>
            {
                if (File.Exists(path)) return true;
                Trace.TraceWarning("Terminology {0} is not an existing file, will not be parsed", path);
                return false;
            }).ToArray();
            try
            {
                foreach (var file in files)
                {
                    using var reader = XmlReader.Create(file, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                    builder.AddTerminology(XDocument.Load(reader));
                    loaded = true;
                }
            }
            catch (Exception exception) when (exception is IOException or XmlException or UnauthorizedAccessException)
            {
                Trace.TraceError("Failed to parse default terminology: {0}", exception);
                return null;
            }
        }
        foreach (var terminology in config.DefaultTerminologies)
        {
            builder.AddTerminology(terminology);
            loaded = true;
        }
        return loaded ? builder.Build() : null;
    }
    private static string ApplySubstitutions(ConfigOptions config, string path)
    {
        foreach (var property in config.Properties) path = path.Replace("%System." + property.Key + "%", property.Value, StringComparison.Ordinal);
        return path;
    }
    private static ITerminology? GetDefineTerminology(ConfigOptions config)
    {
        var path = config.GetProperty("DefineXMLTerminology");
        if (RuleUtils.IsBlank(path)) return null;
        try
        {
            if (config.ConfigurationDocumentLoader?.Invoke(path!) is { } loadedDocument)
            {
                var builder = Resources.DefaultTerminology.NewBuilder();
                builder.AddTerminology(loadedDocument);
                return builder.Build();
            }
            return File.Exists(path) ? Resources.DefaultTerminology.ParseFiles(new FileInfo(path)) : null;
        }
        catch (Exception exception) when (exception is IOException or XmlException or UnauthorizedAccessException) { Trace.TraceError("Failed to parse Define terminology: {0}", exception); return null; }
    }
}
