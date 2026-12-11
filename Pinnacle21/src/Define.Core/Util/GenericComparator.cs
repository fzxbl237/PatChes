using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Pinnacle21.Define.Models;
using Pinnacle21.Define.Models.Arm;

namespace Pinnacle21.Define.Util;

public sealed class GenericComparator<T>(bool includeMaps = false)
{
    private const string ReflectionWarning = "Comparison reflects over runtime model types and dictionary entries. Their members may be removed when trimming.";
    private readonly List<string> differences = [];
    private string? className;
    public IReadOnlyList<string> Differences => differences.AsReadOnly();
    [RequiresUnreferencedCode(ReflectionWarning)]
    public bool Compare(T? expected, T? actual)
    {
        if (expected is null || actual is null)
        {
            if (expected is null && actual is null) return true;
            throw new InvalidOperationException(expected is null ? "Expected is null" : "Actual is null");
        }
        if (expected.GetType() != actual.GetType() || expected is DefineMetadata && !ReferenceEquals(expected, actual)) throw new InvalidOperationException("Classes are not of the same type");
        className = expected.GetType().FullName;
        differences.Clear();
        if (JavaFields(expected.GetType()) is { } fields)
        {
            foreach (var field in fields)
            {
                if (field.IsMap && !includeMaps) continue;
                if (field.Getter is null)
                {
                    Console.WriteLine("Getter not found for field: " + field.Name);
                    throw new NullReferenceException();
                }
                var left = field.Getter(expected);
                var right = field.Getter(actual);
                if (!ValuesEqual(left, right)) differences.Add($"Expected {field.Name}: {Render(left)}\n  Actual {field.Name}: {Render(right)}\n");
            }
            return differences.Count == 0;
        }
        foreach (var field in ReflectedFields(expected.GetType(), includeMaps))
        {
            if (field.IsMap && !includeMaps) continue;
            if (field.Getter is null)
            {
                Console.WriteLine("Getter not found for field: " + field.Name);
                throw new NullReferenceException();
            }
            var left = field.Getter(expected);
            var right = field.Getter(actual);
            if (!ValuesEqual(left, right)) differences.Add($"Expected {field.Name}: {Render(left)}\n  Actual {field.Name}: {Render(right)}\n");
        }
        return differences.Count == 0;
    }
    // Native properties do not preserve Java's declared field names, order, or Map-vs-HashMap types.
    [RequiresUnreferencedCode(ReflectionWarning)]
    private static IEnumerable<JavaField>? JavaFields(Type type)
    {
        if (type == typeof(CodeList)) return Strings(type, "oid name dataType code dictionary version")
            .Concat([Property(type, "isExtensible", "IsExtensible"), Missing("external")]);
        if (type == typeof(Item)) return Strings(type, "OID order mandatory methodOid role name dataType length significantDigits format commentOid label codeListOid dictionaryOid valueListOid origin source pages firstPage lastPage predecessor whereClauseOid core assignedValue")
            .Append(Missing("nonStandard"));
        if (type == typeof(ItemGroup)) return [Missing("keys", true), Missing("oid")];
        if (type == typeof(Rule)) return Strings(type, "name id message description category type publisherId impact")
            .Concat([Property(type, "isMetadata", "IsMetadata"), Missing("ignoringContext")]);
        if (type == typeof(RuleRef)) return [Property(type, "ruleId", "RuleId"), Missing("active")];
        if (type == typeof(Rule.Builder)) return [Missing("name")];
        if (type == typeof(Study)) return Strings(type, "name description protocol standardName standardVersion defineVersion baseStandardName baseStandardVersion publisher language commentOid sdtmCtVersion adamCtVersion sendCtVersion")
            .Concat([Property(type, "isTerminologyFile", "IsTerminologyFile"),
                new("standards", value => ((Study)value).GetStandards(), true), new("documents", value => ((Study)value).GetDocuments(), true),
                new("comments", value => ((Study)value).GetComments(), true), new("methods", value => ((Study)value).GetMethods(), true),
                new("codeLists", value => ((Study)value).GetCodeLists(), true), new("dictionaries", value => ((Study)value).GetDictionaries(), true),
                new("itemGroups", value => ((Study)value).GetItemGroups(), true), new("rules", value => ((Study)value).GetRules(), true),
                new("prototypes", value => ((Study)value).GetPrototypes(), true), Missing("identifiedKeyVariables", true)]);
        if (type == typeof(ValueList)) return new JavaField[] { new("items", value => ((ValueList)value).GetItems(), true), Missing("itemsByOid", true) }
            .Concat(Strings(type, "oid sourceItemGroupName sourceItemName"));
        if (type == typeof(Standard)) return [Missing("CONTROLLED_TERMINOLOGY_TYPE")];
        if (type == typeof(ExcelRecord)) return [Missing("YES_LITERAL")];
        if (type == typeof(DefineVersion)) return [Missing("MAJOR_PART")];
        if (type == typeof(ResultDisplay)) return [Missing("oid")];
        if (type == typeof(CodeListItem)) return Strings(type, "codedValue order decodedValue language code definition preferredTerm extendedValue");
        if (type == typeof(Comment)) return Strings(type, "oid description documentOid pages lastPage firstPage");
        if (type == typeof(Method)) return Strings(type, "oid name type description language documentOid pages lastPage firstPage expressionContext expressionCode");
        if (type == typeof(Models.Dictionary)) return Strings(type, "oid name dataType").Append(Property(type, "dictionary", "DictionaryName")).Concat(Strings(type, "version commentOid"));
        if (type == typeof(Document)) return Strings(type, "oid title href");
        if (type == typeof(DocumentReference)) return Strings(type, "documentId pages");
        if (type == typeof(Description)) return Strings(type, "language text");
        if (type == typeof(Prototype)) return [Property(type, "itemGroupOID", "ItemGroupOid"), Property(type, "datasetName", "DatasetName"), Property(type, "keyVariables", "KeyVariables")];
        if (type == typeof(RangeCheck)) return Strings(type, "itemGroupOid itemOid comparator");
        if (type == typeof(WhereClause)) return Strings(type, "oid commentOid");
        if (type == typeof(AnalysisResult)) return Strings(type, "oid parameterOid paramcdDataset analysisReason analysisPurpose");
        if (type == typeof(AnalysisDatasets)) return Strings(type, "commentOid");
        if (type == typeof(ProgrammingCode)) return Strings(type, "context code");
        if (type == typeof(MappedBeanModel) || type == typeof(DefineMetadata) || type == typeof(AnalysisVariable) || type == typeof(AnalysisDataset) || type == typeof(Documentation)) return [];
        return null;
    }
    [RequiresUnreferencedCode(ReflectionWarning)]
    private static IEnumerable<JavaField> ReflectedFields(Type type, bool includeMaps)
    {
        const BindingFlags declared = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        const BindingFlags getters = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.FlattenHierarchy;
        foreach (var field in type.GetFields(declared))
        {
            var fieldType = field.FieldType;
            var isMap = fieldType.IsInterface && (fieldType == typeof(IDictionary) || fieldType.IsGenericType && (fieldType.GetGenericTypeDefinition() == typeof(IDictionary<,>) || fieldType.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>)));
            if (fieldType != typeof(string) && fieldType != typeof(bool?) && !fieldType.IsPrimitive && !(isMap && includeMaps)) continue;
            var propertyName = field.Name.StartsWith('<') ? field.Name[1..field.Name.IndexOf('>')] : char.ToUpperInvariant(field.Name[0]) + field.Name[1..];
            var name = field.Name.StartsWith('<') ? char.ToLowerInvariant(propertyName[0]) + propertyName[1..] : field.Name;
            var boolean = fieldType == typeof(bool) || fieldType == typeof(bool?);
            Func<object, object?>? getter = null;
            if (!boolean || name.StartsWith("is", StringComparison.Ordinal))
            {
                var getterName = boolean ? propertyName : "Get" + propertyName;
                var method = type.GetMethod(getterName, getters, Type.EmptyTypes);
                var property = type.GetProperty(propertyName, getters);
                if (method is not null) getter = value => method.Invoke(value, null);
                else if (property?.GetMethod?.IsPublic == true && property.GetIndexParameters().Length == 0) getter = value => property.GetValue(value);
            }
            yield return new(name, getter, isMap);
        }
    }
    [RequiresUnreferencedCode(ReflectionWarning)]
    private static IEnumerable<JavaField> Strings(Type type, string names) => names.Split(' ').Select(name => Property(type, name, name == "OID" ? "Oid" : char.ToUpperInvariant(name[0]) + name[1..]));
    [RequiresUnreferencedCode(ReflectionWarning)]
    private static JavaField Property(Type type, string name, string property) => new(name, value => type.GetProperty(property)!.GetValue(value));
    private static JavaField Missing(string name, bool isMap = false) => new(name, null, isMap);
    private sealed record JavaField(string Name, Func<object, object?>? Getter, bool IsMap = false);
    [RequiresUnreferencedCode(ReflectionWarning)]
    private static bool ValuesEqual(object? left, object? right)
    {
        if (MapValues(left) is { } leftMap && MapValues(right) is { } rightMap)
            return leftMap.Count == rightMap.Count && leftMap.All(entry => rightMap.Any(other => ValuesEqual(entry.Key, other.Key) && ValuesEqual(entry.Value, other.Value)));
        if (left is IList leftList && right is IList rightList)
            return leftList.Count == rightList.Count && leftList.Cast<object?>().Zip(rightList.Cast<object?>()).All(pair => ValuesEqual(pair.First, pair.Second));
        return Equals(left, right);
    }
    [RequiresUnreferencedCode(ReflectionWarning)]
    private static string Render(object? value)
    {
        if (MapValues(value) is { } map) return "{" + string.Join(", ", map.Select(entry => Render(entry.Key) + "=" + Render(entry.Value))) + "}";
        return value switch
        {
            null => "null",
            bool boolean => boolean ? "true" : "false",
            IList list => "[" + string.Join(", ", list.Cast<object?>().Select(Render)) + "]",
            _ => value.ToString() ?? "null"
        };
    }
    [RequiresUnreferencedCode(ReflectionWarning)]
    private static List<(object? Key, object? Value)>? MapValues(object? value)
    {
        if (value is IDictionary map)
        {
            var entries = new List<(object?, object?)>();
            foreach (DictionaryEntry entry in map) entries.Add((entry.Key, entry.Value));
            return entries;
        }
        if (value is null || !value.GetType().GetInterfaces().Any(type => type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(IDictionary<,>) || type.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>)))) return null;
        return ((IEnumerable)value).Cast<object>().Select(entry => (entry.GetType().GetProperty("Key")!.GetValue(entry), entry.GetType().GetProperty("Value")!.GetValue(entry))).ToList();
    }
    public void ShowDifferences()
    {
        foreach (var difference in differences) System.Diagnostics.Trace.TraceError("Comparison failed for class: {0}\n{1}", className, difference);
    }
}
