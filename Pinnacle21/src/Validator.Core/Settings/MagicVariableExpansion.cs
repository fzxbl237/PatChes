using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Pinnacle21.Validator.Settings;

internal enum MagicProperty
{
    Variables,
    Domains
}

internal sealed class MagicVariable
{
    private static readonly Regex ClausePattern = new(@"\A[A-Za-z0-9!,;*#@_$:.]+\z", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
    private readonly List<List<string>> clauses;
    private readonly List<string> conditions;
    private readonly List<string> clauseConditions;
    private readonly Dictionary<string, string[]> references = new(StringComparer.OrdinalIgnoreCase);

    private MagicVariable(string identifier, string prefix, MagicProperty property, List<List<string>> clauses, List<string> conditions)
    {
        Identifier = identifier;
        Prefix = prefix;
        Property = property;
        this.clauses = clauses;
        this.conditions = [];
        clauseConditions = [];

        foreach (var rawCondition in conditions)
        {
            var condition = rawCondition;
            var separator = condition.IndexOf(':');
            var propertyName = separator < 0 ? condition : condition[..separator];
            var clauseIndex = propertyName.IndexOf("@Clause", StringComparison.Ordinal);
            if (clauseIndex >= 0)
            {
                var prefixText = propertyName[..clauseIndex].TrimEnd('.');
                clauseConditions.Add(
                    (clauseIndex == 0 ? "!" : "") +
                    "Prefix" +
                    (prefixText.Length == 0 ? "" : ":" + prefixText));

                var dotIndex = propertyName.IndexOf('.', clauseIndex);
                var clauseProperty = dotIndex >= 0
                    ? propertyName[(dotIndex + 1)..]
                    : "";
                if (clauseProperty.Length > 0)
                {
                    clauseConditions.Add(
                        clauseProperty +
                        (separator < 0 ? "" : condition[separator..]));
                }

                continue;
            }
            this.conditions.Add(condition);
        }
    }

    public string Identifier { get; }
    public string Prefix { get; }
    public MagicProperty Property { get; }
    public bool IsReplicated => Prefix != "=";
    public bool IsDependencyReplicated => Prefix == "+";
    public bool IsConfigClause => conditions.Any(condition =>
        condition.Equals("Config", StringComparison.OrdinalIgnoreCase) ||
        condition.StartsWith("Config.", StringComparison.OrdinalIgnoreCase));
    public string Singular => Property == MagicProperty.Variables ? "Variable" : "Domain";

    public static MagicVariable? Parse(string value, MagicProperty property)
    {
        var tokenPrefix = value.Length > 0 && value[0] is '=' or '+' ? value[..1] : "";
        var token = value[tokenPrefix.Length..];
        if (!token.StartsWith('%')) return null;

        var bracketDepth = 0;
        var tokenEnd = -1;
        for (var index = 1; index < token.Length; index++)
        {
            if (token[index] == '[') bracketDepth++;
            else if (token[index] == ']') bracketDepth--;
            else if (token[index] == '%' && bracketDepth == 0)
            {
                tokenEnd = index;
                break;
            }
        }

        if (tokenEnd < 0)
        {
            if (token.Contains('[', StringComparison.Ordinal) &&
                !token.Contains(']', StringComparison.Ordinal))
                throw new ConfigurationException($"Invalid magic variable clause in {value}: missing closing ].");
            throw new ConfigurationException($"Invalid magic variable clause in {value}: missing closing %.");
        }

        var tokenBody = token[1..tokenEnd];
        var propertySeparator = tokenBody.IndexOfAny(['[', ':', '.', '$']);
        var propertyName = propertySeparator < 0 ? tokenBody : tokenBody[..propertySeparator];
        if (!propertyName.Equals(property.ToString(), StringComparison.Ordinal)) return null;

        var suffix = tokenBody[propertyName.Length..];
        var identifier = tokenPrefix + token[..(tokenEnd + 1)];
        var clauses = new List<List<string>>();
        var conditions = new List<string>();
        var scoped = false;
        var tokens = suffix.Split('$');
        var first = tokens[0];
        if (first.StartsWith(':'))
        {
            scoped = true;
            var end = first.IndexOfAny(['[', '.']);
            if (end < 0) end = first.Length;
            if (end > 1) conditions.Add(first[1..end]);
            first = first[end..];
        }
        if (first.StartsWith('['))
        {
            var end = first.IndexOf(']');
            if (end < 0) throw new ConfigurationException($"Invalid magic variable clause in {value}: missing closing ].");
            var clauseText = first[1..end];
            if (clauseText.Length == 0 || !ClausePattern.IsMatch(clauseText))
                throw new ConfigurationException($"Invalid magic variable clause in {value}.");
            foreach (var group in clauseText.Split(';'))
            {
                var values = group.Split(',', StringSplitOptions.None).Select(x => x.Trim()).ToList();
                if (values.Any(x => x.Length == 0)) throw new ConfigurationException($"Invalid magic variable clause in {value}.");
                clauses.Add(values);
            }
            first = first[(end + 1)..];
        }
        if (first.StartsWith('.')) first = first[1..];
        tokens[0] = first;
        foreach (var condition in tokens.SelectMany(x => x.Split('$', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
        {
            conditions.Add(condition);
            if (condition.Contains("Define", StringComparison.OrdinalIgnoreCase)) scoped = true;
        }
        if (!scoped) conditions.Add("Config");
        return new MagicVariable(identifier, tokenPrefix, property, clauses, conditions);
    }

    public bool Matches(Definition candidate)
    {
        foreach (var group in clauses)
        {
            var matched = false;
            foreach (var clause in group)
            {
                var negated = clause.StartsWith('!');
                var pattern = negated ? clause[1..] : clause;
                var fullPattern = $"\\A(?:{Regexify(pattern)})\\z";
                var result = Regex.IsMatch(candidate.TargetName, fullPattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
                matched = result ^ negated;
                if (!matched) continue;
                if (!negated)
                {
                    var match = Regex.Match(candidate.TargetName, fullPattern, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
                    if (match.Success && match.Groups.Count > 1 && !references.ContainsKey(candidate.TargetName))
                        references[candidate.TargetName] = match.Groups.Cast<Group>().Skip(1).Select(x => x.Value).ToArray();
                }
                break;
            }
            if (!matched) return false;
        }
        return CheckConditions(conditions, candidate);
    }

    public bool MatchesClause(Definition candidate) => CheckConditions(clauseConditions, candidate);

    private static bool CheckConditions(IEnumerable<string> conditions, Definition candidate)
    {
        foreach (var condition in conditions)
        {
            var pieces = condition.Split(':', 2);
            var property = pieces[0];
            var negated = property.StartsWith('!');
            if (negated) property = property[1..];
            var exists = candidate.HasProperty(property) || property.Equals("Name", StringComparison.OrdinalIgnoreCase);
            if (property.Equals("Present", StringComparison.OrdinalIgnoreCase) &&
                !candidate.HasProperty("Present", "Y"))
                exists = false;
            if (!exists)
            {
                if (!negated) return false;
                continue;
            }
            var value = property.Equals("Name", StringComparison.OrdinalIgnoreCase) ? candidate.TargetName : candidate.GetProperty(property)!;
            if (pieces.Length == 1)
            {
                if (negated) return false;
                continue;
            }
            var expected = pieces[1];
            var matches = expected.Length > 2 && expected.StartsWith('/') && expected.EndsWith('/')
                ? Regex.IsMatch(value, expected[1..^1], RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2))
                : expected.Split('|').Any(x => x.Equals(value, StringComparison.OrdinalIgnoreCase));
            if (matches == negated) return false;
        }
        return true;
    }

    public IReadOnlyList<string> GetReferences(Definition candidate) => references.GetValueOrDefault(candidate.TargetName) ?? [];

    private static string Regexify(string pattern)
    {
        var result = new StringBuilder();
        for (var i = 0; i < pattern.Length;)
        {
            if (i + 1 < pattern.Length && pattern[i + 1] == '*' && pattern[i] is '@' or '#' or '_')
            {
                result.Append(pattern[i] switch { '@' => "([A-Za-z]+)", '#' => "([0-9]+)", _ => "([A-Za-z0-9]+)" });
                i += 2;
                continue;
            }
            if (pattern[i] is '@' or '#' or '_')
            {
                var ch = pattern[i];
                var start = i;
                while (i < pattern.Length && pattern[i] == ch) i++;
                var characterClass = ch switch { '@' => "A-Za-z", '#' => "0-9", _ => "A-Za-z0-9" };
                result.Append("([").Append(characterClass).Append("]{").Append(i - start).Append("})");
                continue;
            }
            if (pattern[i] == '*') { result.Append("([A-Za-z0-9]+)"); i++; continue; }
            result.Append(pattern[i++]);
        }
        return result.ToString();
    }
}

internal static class MagicVariableExpander
{
    private static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> ExpressionProperties =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["CONDITION"] = Set("WHEN", "TEST", "IF"),
            ["FIND"] = Set("WHEN", "IF"),
            ["LOOKUP"] = Set("WHEN"),
            ["MATCH"] = Set("WHEN"),
            ["METADATA"] = Set("WHEN"),
            ["UNIQUE"] = Set("WHEN"),
            ["REGEX"] = Set("WHEN"),
            ["REQUIRED"] = Set("WHEN"),
            ["PROPERTY"] = Set("TEST")
        };

    public static IEnumerable<RuleDefinition> Expand(
        RuleDefinition rule,
        Template template,
        IReadOnlyDictionary<string, Template> templates,
        IReadOnlyCollection<string>? actualVariables = null,
        IReadOnlyDictionary<string, string>? defaults = null)
    {
        var current = new List<RuleDefinition> { rule };
        foreach (var property in Enum.GetValues<MagicProperty>())
        {
            var expanded = new List<RuleDefinition>();
            foreach (var candidateRule in current)
            {
                var magic = Find(candidateRule, property);
                if (magic is null) { expanded.Add(candidateRule); continue; }
                var candidates = property == MagicProperty.Variables
                    ? template.GetVariableCandidates(actualVariables)
                    : templates.Values.Select(x => CreateDomainDefinition(x, template.TargetName)).ToArray();
                var matches = candidates.Where(magic.Matches).ToArray();
                if (matches.Length == 0) continue;
                if (!magic.IsReplicated)
                {
                    expanded.Add(Replace(candidateRule, magic, matches[0], matches, matches, defaults));
                    continue;
                }
                foreach (var candidate in matches)
                {
                    if (!magic.IsDependencyReplicated)
                    {
                        expanded.Add(Replace(candidateRule, magic, candidate, matches, [candidate], defaults));
                        continue;
                    }
                    foreach (var dependency in candidate.Dependencies)
                    {
                        if (!magic.MatchesClause(dependency))
                            continue;

                        var normalized = candidate.Copy();
                        var prefix = dependency.GetProperty("Prefix", "");
                        foreach (var propertyValue in dependency.Properties)
                            normalized.SetProperty(propertyValue.Key, propertyValue.Value);
                        normalized.SetProperty("@Clause", "Y");
                        if (prefix.Length > 0)
                            normalized.SetProperty("Prefix", prefix);
                        else
                            normalized.RemoveProperty("Prefix");
                        if (magic.IsConfigClause)
                        {
                            normalized.RemoveProperty("Config");
                            normalized.RemoveProperty("Define");
                        }
                        else
                        {
                            normalized.SetProperty("Define", "Y");
                        }

                        var expression = normalized.GetProperty("Expression", "");
                        if (expression.Length > 0)
                        {
                            var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(expression)))[..6];
                            normalized.SetProperty("VariableContext", hash);
                        }
                        expanded.Add(Replace(candidateRule, magic, normalized, matches, [normalized], defaults));
                    }
                }
            }
            current = expanded;
        }
        return current;
    }

    private static MagicVariable? Find(RuleDefinition rule, MagicProperty property)
    {
        var names = property == MagicProperty.Variables
            ? new[] { "If", "Terms", "Test", "Variable", "When", "GroupBy" }
            : new[] { "From", "Terms" };
        MagicVariable? found = null;
        foreach (var name in names)
        {
            var value = rule.GetProperty(name);
            if (value is null) continue;
            foreach (var token in FindTokens(value))
            {
                var parsed = MagicVariable.Parse(token, property);
                if (parsed is null) continue;
                if (found is not null) throw new ConfigurationException($"Only one magic variable per rule {rule.Id} is allowed.");
                found = parsed;
            }
        }
        return found;
    }

    private static IEnumerable<string> FindTokens(string value)
    {
        for (var start = 0; start < value.Length; start++)
        {
            if (value[start] is not ('%' or '=' or '+')) continue;
            var tokenStart = value[start] is '=' or '+' ? start + 1 : start;
            if (tokenStart >= value.Length || value[tokenStart] != '%') continue;
            var depth = 0;
            for (var index = tokenStart + 1; index < value.Length; index++)
            {
                if (value[index] == '[') depth++;
                else if (value[index] == ']') depth--;
                else if (value[index] == '%' && depth == 0)
                {
                    yield return value[start..(index + 1)];
                    start = index;
                    break;
                }
            }
        }
    }

    private static RuleDefinition Replace(
        RuleDefinition source,
        MagicVariable magic,
        Definition candidate,
        IReadOnlyList<Definition> matches,
        IReadOnlyList<Definition> contextCandidates,
        IReadOnlyDictionary<string, string>? defaults)
    {
        var result = source.Copy();
        var replacement = magic.IsReplicated ? candidate.TargetName : string.Join(',', matches.Select(x => x.TargetName));
        var expressionReplacement = magic.IsReplicated ? candidate.EscapedTargetName : replacement;
        var expressions = ExpressionProperties.GetValueOrDefault(source.RuleType) ?? EmptySet;
        var context = magic.IsReplicated
            ? candidate.TargetName + (candidate.GetProperty("VariableContext") is { Length: > 0 } suffix ? "." + suffix : "")
            : string.Join(',', contextCandidates.Select(x => x.TargetName));

        foreach (var property in result.Properties.Keys.ToArray())
        {
            var value = result.GetProperty(property)!;
            var text = value.Contains(magic.Identifier, StringComparison.Ordinal)
                ? ReplaceMagic(value, magic.Identifier, replacement, expressionReplacement, expressions.Contains(property))
                : value;
            if (magic.IsReplicated)
            {
                var references = magic.GetReferences(candidate);
                for (var i = 0; i < references.Count; i++) text = text.Replace($"%{magic.Singular}.{i + 1}%", references[i], StringComparison.Ordinal);
                var singularToken = $"%{magic.Singular}%";
                if (text.Contains(singularToken, StringComparison.Ordinal))
                    text = ReplaceMagic(text, singularToken, candidate.TargetName, candidate.EscapedTargetName, expressions.Contains(property));
                var replacer = new PropertyReplacer(magic.Singular, key =>
                {
                    if (key.StartsWith("System.", StringComparison.OrdinalIgnoreCase))
                        return defaults?.GetValueOrDefault(key["System.".Length..]);
                    if (key.Equals("Name", StringComparison.OrdinalIgnoreCase))
                        return candidate.TargetName;
                    return GetCandidateProperty(candidate, key);
                });
                text = replacer.Replace(text);
            }
            if (expressions.Contains(property) ||
                property.Equals("When", StringComparison.OrdinalIgnoreCase) ||
                property.Equals("Test", StringComparison.OrdinalIgnoreCase))
                text = ReplaceUnresolvedMagicTokens(text, candidate);
            if (!string.Equals(text, value, StringComparison.Ordinal)) result.SetProperty(property, text);
        }
        if (magic.IsReplicated) result.SetProperty("Context", context);
        return result;
    }

    private static string ReplaceMagic(string value, string identifier, string replacement, string expressionReplacement, bool expressionProperty)
    {
        var replacementText = replacement;
        if (expressionProperty && !replacement.Equals(expressionReplacement, StringComparison.Ordinal))
        {
            var escapedIdentifier = Regex.Escape(identifier);
            if (!Regex.IsMatch(value, "'" + escapedIdentifier + "'", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2)))
            {
                var quotedIdentifier = "`[^`]*" + escapedIdentifier + "[^`]*`";
                replacementText = Regex.IsMatch(value, quotedIdentifier, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2))
                    ? replacement.Replace("`", "\\`", StringComparison.Ordinal)
                    : expressionReplacement;
            }
        }
        return value.Replace(identifier, replacementText, StringComparison.Ordinal);
    }

    private static string ReplaceUnresolvedMagicTokens(string value, Definition candidate)
    {
        return Regex.Replace(
            value,
            @"%(?<name>Variable|Domain)(?<property>\.[^%]*)?%",
            match =>
            {
                var name = match.Groups["name"].Value;
                var property = match.Groups["property"].Success
                    ? match.Groups["property"].Value[1..]
                    : "Name";
                return name.Equals("Variable", StringComparison.Ordinal)
                    ? GetCandidateProperty(candidate, property)
                    : candidate.GetProperty(property, candidate.GetProperty("Name", candidate.TargetName));
            },
            RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(2));
    }

    private static string GetCandidateProperty(Definition candidate, string key)
    {
        if (key.Equals("Name", StringComparison.OrdinalIgnoreCase))
            return candidate.TargetName;

        var value = candidate.GetProperty(key);
        if (value is not null) return value;

        var normalized = key;
        if (normalized.StartsWith("Config.", StringComparison.OrdinalIgnoreCase))
            normalized = normalized["Config.".Length..];
        if (normalized.StartsWith("Define.", StringComparison.OrdinalIgnoreCase))
            normalized = normalized["Define.".Length..];
        if (normalized.StartsWith("@Clause.", StringComparison.OrdinalIgnoreCase))
            normalized = normalized["@Clause.".Length..];

        value = candidate.GetProperty(normalized);
        if (value is not null) return value;

        return candidate.Dependencies
            .Where(dependency => dependency.HasProperty("@Clause", "Y"))
            .Select(dependency => dependency.GetProperty(normalized))
            .FirstOrDefault(item => item is not null) ?? "";
    }

    private static Definition CreateDomainDefinition(Template template, string currentDomain)
    {
        var definition = new Definition(DefinitionTarget.Domain, template.TargetName);
        foreach (var property in template.Properties) definition.SetProperty(property.Key, property.Value);
        definition.SetProperty("From", template.TargetName);
        definition.SetProperty("Name", currentDomain);
        return definition;
    }

    private static readonly IReadOnlySet<string> EmptySet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private static IReadOnlySet<string> Set(params string[] values) => values.ToHashSet(StringComparer.OrdinalIgnoreCase);
}
