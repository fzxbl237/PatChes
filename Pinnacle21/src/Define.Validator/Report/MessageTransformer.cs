using System.Text.RegularExpressions;
using Pinnacle21.Define.Validator.Content.Rules;
using Pinnacle21.Define.Validator.Resources;
using Pinnacle21.Validator.Api.Model;

namespace Pinnacle21.Define.Validator.Report;

public sealed class MessageTransformer
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);
    private static readonly IReadOnlyDictionary<string, string[]> Patterns = new Dictionary<string, string[]>
    {
        ["DD0002"] = ["\"(?<namespace>[A-Za-z]*)\""],
        ["DD0003"] = ["The value '.*' of attribute (?<attribute>'.*') on element (?<object>'.*') .*"],
        ["DD0004"] = ["Attribute (?<attribute>'.*') is not allowed to appear in element (?<element>'.*')"],
        ["DD0006"] = ["\\{\".*\"(?<element>.*)}"],
        ["OD0013"] = ["The value '.*' of attribute (?<attribute>'.*') on element '.*' is not valid with respect to its type, 'positiveInteger'", "of attribute (?<attribute>'.*') on", "(?<attribute>'.*') is not a valid"],
        ["OD0017"] = ["The value '.*' of attribute (?<attribute>'.*') on element '.*' is not valid with respect to its type, 'datetime'."]
    };
    private static readonly HashSet<string> TemplateRules = new(("DD0009 DD0012 DD0013 DD0014 DD0029 DD0030 DD0044 DD0048 DD0049 DD0062 OD0010 OD0011 OD0012 OD0019 OD0021 OD0072 OD0074 OD0075 OD0076 OD0077 DD0016 DD0017 DD0041 DD0042 DD0045 DD0047 DD0051 DD0052 DD0060 DD0063 DD0064 DD0070 DD0071 DD0084 DD0085 OD0022 OD0027 OD0030 OD0031 OD0032 OD0041 OD0046 OD0048 DD0015 DD0019 DD0020 DD0020A DD0020B DD0022 DD0025 DD0031 OD0081 OD0079 DD0067").Split(' '), StringComparer.Ordinal);
    private readonly List<Diagnostic> diagnostics = [];
    private readonly HashSet<string> namespaces = new(StringComparer.Ordinal);
    private readonly HashSet<string> schemaDd0007 = new(StringComparer.Ordinal);
    private readonly SourceDetails source;
    private readonly RuleSet ruleSet;
    private readonly IReadOnlyDictionary<string, string> ruleIdMap;
    public IDefineLineReader LineReader { get; }

    public MessageTransformer(SourceDetails source, RuleSet ruleSet, IDefineLineReader lineReader, IReadOnlyDictionary<string, string>? ruleIdMap = null)
    {
        this.source = source;
        this.ruleSet = ruleSet;
        LineReader = lineReader;
        this.ruleIdMap = new Dictionary<string, string>(ruleIdMap ?? new Dictionary<string, string>());
    }

    public bool IsRuleEnabled(string ruleId) => ruleSet.Has(MapId(ruleId));
    public void Map(string ruleId, string cleanedMessage, int lineNumber) => CreateMessage(ruleId, GetSchemaMessage(ruleId, cleanedMessage),
        new Dictionary<string, string?> { ["Line Number"] = lineNumber.ToString(System.Globalization.CultureInfo.InvariantCulture), ["XML"] = LineReader.GetLine(lineNumber) }, null);
    public void Map(string ruleId, IReadOnlyDictionary<string, string?> values) => Map(ruleId, values, (DiagnosticLocator?)null);
    public void Map(string ruleId, IReadOnlyDictionary<string, string?> values, DiagnosticLocator? locator) => CreateMessage(ruleId, GetMessage(ruleId, new Dictionary<string, string?>()), values, locator);
    public void Map(string ruleId, IReadOnlyDictionary<string, string?> replacements, IReadOnlyDictionary<string, string?> values) => Map(ruleId, replacements, values, null);
    public void Map(string ruleId, IReadOnlyDictionary<string, string?> replacements, IReadOnlyDictionary<string, string?> values, DiagnosticLocator? locator) => CreateMessage(ruleId, GetMessage(ruleId, replacements), values, locator);
    private string MapId(string id) => ruleIdMap.GetValueOrDefault(id) ?? id;

    private void CreateMessage(string id, string message, IReadOnlyDictionary<string, string?> values, DiagnosticLocator? locator)
    {
        var mapped = MapId(id);
        var rule = ruleSet.Get(mapped);
        if (rule is null) return;
        if (mapped == "DD0002")
        {
            var match = Regex.Match(message, "invalid '(?<namespace>[^']+)' namespace", RegexOptions.None, RegexTimeout);
            if (match.Success)
            {
                var value = match.Groups["namespace"].Value;
                var index = value.IndexOf(':');
                namespaces.Add(JavaTrim(index < 0 ? value : value[(index + 1)..]) + ":");
            }
        }
        if (mapped == "DD0007" && values.ContainsKey("Line Number")) schemaDd0007.Add(message);
        diagnostics.Add(rule.ToDiagnostic(source, message, values, locator));
    }

    private string GetMessage(string id, IReadOnlyDictionary<string, string?> replacements)
    {
        var rule = ruleSet.Get(MapId(id));
        if (rule is null) return $"Rule {MapId(id)} is not found in the metadata config!";
        var message = rule.Message;
        foreach (var replacement in replacements) message = message.Replace("%" + replacement.Key + "%", RemoveQuotes(replacement.Value), StringComparison.Ordinal);
        return message;
    }

    private string GetSchemaMessage(string id, string original)
    {
        var mapped = MapId(id);
        var rule = ruleSet.Get(mapped);
        if (rule is null) return original;
        if (mapped == "DD0001") return AddHints(original);
        if (mapped == "DD0007") return original.Split(" One of", StringSplitOptions.None)[0].Split(" No child", StringSplitOptions.None)[0];
        if (mapped == "OD0001") return rule.Message + " " + original;
        if (TemplateRules.Contains(mapped)) return rule.Message;
        if (Patterns.TryGetValue(mapped, out var patterns))
        {
            foreach (var pattern in patterns)
            {
                var regex = new Regex(pattern, RegexOptions.None, RegexTimeout);
                var match = regex.Match(original);
                if (match.Success)
                {
                    var replacements = regex.GetGroupNames().Where(name => name != "0" && !RuleUtils.IsBlank(match.Groups[name].Value))
                        .ToDictionary(name => name, name => (string?)match.Groups[name].Value);
                    return GetMessage(id, replacements);
                }
            }
        }
        return original;
    }

    private static string AddHints(string message)
    {
        if (!message.StartsWith("Cannot find the declaration of element", StringComparison.Ordinal)) return message;
        var match = Regex.Match(message, "'(?<name>.*)'\\.", RegexOptions.None, RegexTimeout);
        var element = match.Success ? "'" + match.Groups["name"].Value + "'" : "the element";
        return message[..^1] + $" using the namespace(s) found on the element. Confirm that {element} is allowed in the Define.xml Standard and has the correct namespace(s).";
    }

    public IReadOnlyList<Diagnostic> GetDiagnostics()
    {
        var filters = namespaces.Select(value => new Regex("'" + Regex.Escape(value) + "(?<element>[^']+)'", RegexOptions.None, RegexTimeout)).ToArray();
        var elements = diagnostics.SelectMany(diagnostic => filters.SelectMany(filter => filter.Matches(diagnostic.Rule.Message).Select(match => match.Groups["element"].Value))).Distinct().ToArray();
        return diagnostics.Where(diagnostic =>
        {
            var id = diagnostic.Rule.Id;
            if (id == "DD0007" && !diagnostic.Values.ContainsKey("Line Number") && schemaDd0007.Contains(diagnostic.Rule.Message + ".")) return false;
            if (id is "DD0004" or "DD0029" or "DD0015" or "DD0020" && diagnostic.Values.Values.Any(value => value?.StartsWith('<') == true)) return false;
            return !elements.Any(element => diagnostic.Rule.Message.Contains(element, StringComparison.Ordinal));
        }).ToArray();
    }

    private static string RemoveQuotes(string? value) => value?.StartsWith('\'') == true && value.EndsWith('\'') ? value[1..^1] : value ?? "";

    private static string JavaTrim(string value)
    {
        var start = 0;
        var end = value.Length;
        while (start < end && value[start] <= ' ') start++;
        while (end > start && value[end - 1] <= ' ') end--;
        return value[start..end];
    }
}
