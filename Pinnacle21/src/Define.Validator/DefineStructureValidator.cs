using Pinnacle21.Define.Models;
using Pinnacle21.Define.Parsers.Xml;
using Pinnacle21.Define.Validator.Content;
using Pinnacle21.Define.Validator.Report;
using Pinnacle21.Define.Validator.Resources;
using Pinnacle21.Define.Validator.Schema;
using Pinnacle21.Validator.Api.Model;
using Rule = Pinnacle21.Define.Validator.Resources.Rule;

namespace Pinnacle21.Define.Validator;

public sealed class DefineStructureValidator
{
    public IReadOnlyList<Diagnostic> Validate(FileInfo defineFile, IStandard? defaultStandard, IReadOnlyDictionary<string, Rule> rules) =>
        Validate(defineFile.FullName, defaultStandard, rules);

    public IReadOnlyList<Diagnostic> Validate(string defineFile, IStandard? defaultStandard, IReadOnlyDictionary<string, Rule> rules)
    {
        using var reader = new DefaultDefineLineReader(defineFile);
        var transformer = new MessageTransformer(CreateSource(Path.GetFullPath(defineFile)), RuleSet.FromMap(rules), reader);
        var metadata = MetadataExtractor.GetDefineMetadata(defineFile);
        Validate(metadata, defineFile, new ConfigOptions(), defaultStandard, transformer);
        return transformer.GetDiagnostics();
    }

    internal static bool Validate(string defineFile, ConfigOptions config, MessageTransformer transformer, CancellationToken cancellationToken = default)
    {
        var metadata = MetadataExtractor.GetDefineMetadata(defineFile);
        var standard = DefaultStandardLookup.GetDefaultStandard(metadata, config);
        return Validate(metadata, defineFile, config, standard, transformer, cancellationToken);
    }

    private static bool Validate(DefineMetadata metadata, string defineFile, ConfigOptions config, IStandard? defaultStandard, MessageTransformer transformer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var terminology = DefaultStandardLookup.GetDefaultTerminology(config, defaultStandard);
        var result = new SchemaValidator(metadata, defineFile, defaultStandard, transformer).Validate();
        if (result.Cause is { } cause) throw new InvalidDataException("Failed to execute Define schema validation.", cause);
        if (!result.IsSuccessful) return true;
        var document = result.Document ?? throw new InvalidDataException("Successful schema validation did not return the XML document.");
        var xpath = XPathEvaluator.NewInstance(document, metadata);
        var lookup = DefaultStandardLookup.NewInstance(metadata, config, defaultStandard, terminology, xpath);
        return new ContentValidator(lookup, transformer, config.DefineResourceExists).Validate(defineFile, document, cancellationToken);
    }

    internal static SourceDetails CreateSource(string location)
    {
        var source = new SourceDetails { Name = "DEFINE", Location = location, Reference = SourceReference.Data };
        source.SetProperty("Label", "Define.xml");
        return source;
    }
}
