using System.Xml;
using System.Xml.Linq;
using Pinnacle21.Validator.Api.Model;

namespace Pinnacle21.Define.Validator.Resources;

public sealed class RuleSet
{
    private static readonly IComparer<string> CaseInsensitiveOrder = Comparer<string>.Create(JavaText.CompareIgnoreCase);
    private readonly IReadOnlyDictionary<string, Rule> rules;
    private RuleSet(IReadOnlyDictionary<string, Rule> rules) => this.rules = rules;
    public bool Has(string id) => rules.ContainsKey(id);
    public Rule? Get(string id) => rules.GetValueOrDefault(id);
    public IReadOnlyCollection<Rule> Rules => rules.Values.ToArray();
    public RuleInstance ToInstance(Diagnostic diagnostic)
    {
        var rule = Get(diagnostic.Rule.Id) ?? throw new KeyNotFoundException($"Rule {diagnostic.Rule.Id} is not configured.");
        return diagnostic.Rule with
        {
            Id = rule.Id, Domain = diagnostic.Source.Name, Type = rule.Type,
            Category = rule.Category, Description = rule.Description, PublisherId = rule.PublisherId,
            Metadata = new System.Collections.ObjectModel.ReadOnlyDictionary<string, string?>(new SortedDictionary<string, string?>(CaseInsensitiveOrder) { ["Impact"] = rule.Impact })
        };
    }
    public static RuleSet FromMap(IReadOnlyDictionary<string, Rule> rules) => new(rules);

    public static RuleSet ParseConfig(ConfigOptions config, Action<Rule>? acceptTemplate = null)
    {
        var path = config.ConfigurationFiles.FirstOrDefault() ?? throw new ArgumentException("At least one metadata configuration file is required.", nameof(config));
        try
        {
            var document = config.ConfigurationDocumentLoader?.Invoke(path);
            if (document is null)
            {
                using var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                document = XDocument.Load(reader);
            }
            var metadata = document.Descendants().FirstOrDefault(element => element.Name.LocalName == "MetaDataVersion");
            XNamespace validation = "http://www.opencdisc.org/schema/validator";
            var ruleset = metadata?.Elements(validation + "ValidationRules").FirstOrDefault()
                ?? throw new InvalidDataException($"Unable to find ValidationRules element in config file {Path.GetFullPath(path)}");
            var rules = new SortedDictionary<string, Rule>(CaseInsensitiveOrder);
            foreach (var element in ruleset.Elements())
            {
                var typeName = (string?)element.Attribute("Type");
                var type = Enum.TryParse<DiagnosticType>(typeName, true, out var parsed) ? parsed : DiagnosticType.Error;
                var rule = new Rule((string?)element.Attribute("ID") ?? "", (string?)element.Attribute("Category") ?? "",
                    (string?)element.Attribute("Message") ?? "", (string?)element.Attribute("Description") ?? "", type,
                    (string?)element.Attribute("PublisherID"), (string?)element.Attribute("Impact"));
                rules[rule.Id] = rule;
                if (acceptTemplate is not null)
                {
                    foreach (var handler in acceptTemplate.GetInvocationList().Cast<Action<Rule>>())
                    {
                        try { handler(rule); }
                        catch (Exception exception) { System.Diagnostics.Trace.TraceError("Define rule listener failed: {0}", exception); }
                    }
                }
            }
            return new RuleSet(rules);
        }
        catch (Exception exception) when (exception is IOException or XmlException)
        {
            throw new InvalidDataException("Failed to parse rules", exception);
        }
    }
}
