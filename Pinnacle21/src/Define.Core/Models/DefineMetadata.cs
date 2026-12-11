using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Pinnacle21.Define.Models;

public enum StandardType { Sdtm, Adam, Send, Bimo, NonCdisc }

public static class StandardTypeExtensions
{
    public static bool IsStandardOfType(this StandardType type, string? name) => type switch
    {
        StandardType.Sdtm => name == "SDTM",
        StandardType.Adam => name == "ADAM",
        StandardType.Send => name == "SEND",
        StandardType.Bimo => name == "BIMO",
        StandardType.NonCdisc => name is "NonCDISC" or "OTHER" or "Non-CDISC",
        _ => false
    };
}

public sealed class Standard
{
    public const string ControlledTerminologyType = "CT";
    public const string ImplementationGuideType = "IG";
    public const string CdiscNci = "CDISC/NCI";
    public bool IsImplementationGuide => Type == ImplementationGuideType;
    public bool IsControlledTerminology => Type == ControlledTerminologyType;
    public string? Oid { get; set; }
    public string? Name { get; set; }
    public string? Type { get; set; }
    public string? PublishingSet { get; set; }
    public string? Version { get; set; }
    public string? Status { get; set; }
    public string? CommentOid { get; set; }
    public Standard SetOid(string? value) { Oid = value; return this; }
    public Standard SetName(string? value) { Name = value; return this; }
    public Standard SetType(string? value) { Type = value; return this; }
    public Standard SetPublishingSet(string? value) { PublishingSet = value; return this; }
    public Standard SetVersion(string? value) { Version = value; return this; }
    public Standard SetStatus(string? value) { Status = value; return this; }
    public Standard SetCommentOid(string? value) { CommentOid = value; return this; }
}

public interface IDefineNamespaces
{
    string XmlPrefix => "xml";
    string XmlUri => "http://www.w3.org/XML/1998/namespace";
    string ArmPrefix => "arm";
    string XsiUri => "http://www.w3.org/2001/XMLSchema-instance";
    string XlinkUri => "http://www.w3.org/1999/xlink";
    string DefPrefix => "def";
    string OdmPrefix => "odm";
    string XmlnsPrefix => "xmlns";
    string XlinkPrefix => "xlink";
    string XsiPrefix => "xsi";
    string ValPrefix => "val";
    string ValUri => "http://www.opencdisc.org/schema/validator";
    string OcePrefix => "oce";
    string OceUri => "http://oce.opencdisc.com";
    string NciOdmPrefix => "nciodm";
    string NciOdmUri => "http://ncicb.nci.nih.gov/xml/odm/EVS/CDISC";
    string FdxPrefix => "fdx";
    string ArmUri => "http://www.cdisc.org/ns/arm/v1.0";
    string OdmVersion { get; }
    string OdmUri { get; }
    string DefUri { get; }
    string XmlnsUri { get; }
    IReadOnlyDictionary<string, string> XPathNamespaces() => new Dictionary<string, string>
    {
        [XmlnsPrefix] = XmlnsUri, [XmlPrefix] = XmlUri, [OdmPrefix] = OdmUri, [DefPrefix] = DefUri,
        [XsiPrefix] = XsiUri, [ArmPrefix] = ArmUri, [NciOdmPrefix] = NciOdmUri, [ValPrefix] = ValUri
    };
}

public interface IDefineStandards
{
    static IReadOnlyList<Func<IDefineStandards, string?>> StandardNameGetters { get; } = Array.AsReadOnly<Func<IDefineStandards, string?>>([s => s.Sdtm(), s => s.Send(), s => s.Adam(), s => s.SendAr(), s => s.SendDart(), s => s.SendGenetox(), s => s.Bimo()]);
    static DefineMetadata FindDefineVersion(string? standardName) => DefineMetadata.FindByStandardName(standardName);
    string Bimo() => "BIMO";
    string? Sdtm();
    string? Send();
    string? Adam();
    string? SendAr();
    string? SendDart();
    string? SendGenetox();
    bool HasStandard(string? standardName)
    {
        var versions = StandardToVersions();
        return standardName is null ? versions.Keys.Any(key => key is null) : versions.ContainsKey(standardName);
    }
    bool HasStandardVersion(string? standardName, string? standardVersion)
    {
        var map = StandardToVersions();
        var versions = standardName is null ? map.FirstOrDefault(pair => pair.Key is null).Value : map.GetValueOrDefault(standardName);
        return versions is not null && versions.Contains(standardVersion!);
    }
    IReadOnlyDictionary<string, IReadOnlyCollection<string>> StandardToVersions()
    {
        var versions = new DefineMetadata.StandardVersionMap();
        versions[Sdtm()!] = new RangeCheck.ValueSet(["3.1.1", "3.1.2", "3.1.3", "3.2", "3.3", "3.4"]);
        versions[Send()!] = new RangeCheck.ValueSet(["3.0", "3.1", "3.1.1"]);
        versions[Adam()!] = new RangeCheck.ValueSet(["1.0", "1.1", "1.2", "1.3"]);
        if (SendAr() is { } sendAr) versions[sendAr] = new ReadOnlySet<string>(new HashSet<string>(["1.0"], StringComparer.Ordinal));
        if (SendDart() is { } sendDart) versions[sendDart] = new ReadOnlySet<string>(new HashSet<string>(["1.1"], StringComparer.Ordinal));
        if (SendGenetox() is { } sendGenetox) versions[sendGenetox] = new ReadOnlySet<string>(new HashSet<string>(["1.0"], StringComparer.Ordinal));
        versions[Bimo()] = new RangeCheck.ValueSet(["1.0", "2.0", "3.0"]);
        return versions;
    }
    StandardType? GetStandardType(string? standardName)
    {
        if (IsSdtm(standardName)) return StandardType.Sdtm;
        if (IsAdam(standardName)) return StandardType.Adam;
        if (IsSend(standardName)) return StandardType.Send;
        if (IsBimo(standardName)) return StandardType.Bimo;
        return standardName == "OTHER" ? StandardType.NonCdisc : null;
    }
    string? Translate(string? name, DefineMetadata to)
    {
        ArgumentNullException.ThrowIfNull(to);
        foreach (var getter in StandardNameGetters)
        {
            if (string.Equals(name, getter(this), StringComparison.Ordinal)) return getter(to.Standards) ?? name;
        }
        return name;
    }
    bool IsSdtm(string? name) => SdtmNames().Contains(name!);
    bool IsAdam(string? name) => AdamNames().Contains(name!);
    bool IsSend(string? name) => SendNames().Contains(name!);
    bool IsBimo(string? name) => BimoNames().Contains(name!);
    IReadOnlySet<string> SdtmNames() => new ReadOnlySet<string>(new HashSet<string>([Sdtm()!], StringComparer.Ordinal));
    IReadOnlySet<string> AdamNames() => new ReadOnlySet<string>(new HashSet<string>([Adam()!], StringComparer.Ordinal));
    IReadOnlySet<string> SendNames() => new ReadOnlySet<string>(new HashSet<string>(new[] { Send(), SendAr(), SendDart(), SendGenetox() }.Where(name => name is not null)!, StringComparer.Ordinal));
    IReadOnlySet<string> BimoNames() => new ReadOnlySet<string>(new HashSet<string>([Bimo()], StringComparer.Ordinal));
}

public interface IDefinePrefixes
{
    string MetaDataVersion => "MDV.";
    string Leaf => "LF.";
    string Codelist => "CL.";
    string WhereClause => "WC.";
    string ItemGroup => "IG.";
    string Item => "IT.";
    string Method => "MT.";
    string Comment => "COM.";
    string AnalysisResult => "AR.";
    string ResultDisplay => "RD.";
    string Standard => "STD.";
    string ValueList { get; }
}

public interface IDefineClasses
{
    IReadOnlySet<string> Adam() => DefineClasses.Adam();
    IReadOnlySet<string> Adam(string? version)
    {
        var classes = Adam();
        if (version == "1.0")
        {
            var mutable = (ISet<string>)classes;
            mutable.Remove(DefineClasses.OccurrenceDataStructure);
            mutable.Remove(DefineClasses.ReferenceDataStructure);
            mutable.Remove(DefineClasses.DeviceLevelAnalysisDataset);
            mutable.Remove(DefineClasses.MedicalDeviceBasicDataStructure);
            mutable.Remove(DefineClasses.MedicalDeviceOccurrenceDataStructure);
        }
        return classes;
    }
    IReadOnlySet<string> Sdtm() => DefineClasses.Sdtm();
    IReadOnlySet<string> Sdtm(string? version) => Sdtm();
}

public static class DefineClasses
{
    public const string AdamOther = "ADAM OTHER";
    public const string BasicDataStructure = "BASIC DATA STRUCTURE";
    public const string IntegratedBasicDataStructure = "INTEGRATED BASIC DATA STRUCTURE";
    public const string OccurrenceDataStructure = "OCCURRENCE DATA STRUCTURE";
    public const string IntegratedOccurrenceDataStructure = "INTEGRATED OCCURRENCE DATA STRUCTURE";
    public const string SubjectLevelAnalysisDataset = "SUBJECT LEVEL ANALYSIS DATASET";
    public const string IntegratedSubjectLevel = "INTEGRATED SUBJECT LEVEL";
    public const string ReferenceDataStructure = "REFERENCE DATA STRUCTURE";
    public const string DeviceLevelAnalysisDataset = "DEVICE LEVEL ANALYSIS DATASET";
    public const string MedicalDeviceBasicDataStructure = "MEDICAL DEVICE BASIC DATA STRUCTURE";
    public const string MedicalDeviceOccurrenceDataStructure = "MEDICAL DEVICE OCCURRENCE DATA STRUCTURE";
    public const string Events = "EVENTS";
    public const string Findings = "FINDINGS";
    public const string FindingsAbout = "FINDINGS ABOUT";
    public const string Interventions = "INTERVENTIONS";
    public const string Relationship = "RELATIONSHIP";
    public const string SpecialPurpose = "SPECIAL PURPOSE";
    public const string StudyReference = "STUDY REFERENCE";
    public const string TrialDesign = "TRIAL DESIGN";
    public static IReadOnlySet<string> Adam() => new HashSet<string>
    {
        AdamOther, BasicDataStructure, "INTEGRATED BASIC DATA STRUCTURE", "OCCURRENCE DATA STRUCTURE",
        "INTEGRATED OCCURRENCE DATA STRUCTURE", "SUBJECT LEVEL ANALYSIS DATASET", "INTEGRATED SUBJECT LEVEL",
        "REFERENCE DATA STRUCTURE", "DEVICE LEVEL ANALYSIS DATASET", "MEDICAL DEVICE BASIC DATA STRUCTURE",
        "MEDICAL DEVICE OCCURRENCE DATA STRUCTURE"
    };
    public static IReadOnlySet<string> Adam(string? version)
    {
        var classes = Adam().ToHashSet();
        if (version == "1.0")
        {
            classes.Remove("OCCURRENCE DATA STRUCTURE");
            classes.Remove("REFERENCE DATA STRUCTURE");
            classes.Remove("DEVICE LEVEL ANALYSIS DATASET");
            classes.Remove("MEDICAL DEVICE BASIC DATA STRUCTURE");
            classes.Remove("MEDICAL DEVICE OCCURRENCE DATA STRUCTURE");
        }
        return classes;
    }
    public static IReadOnlySet<string> Sdtm(string? version = null) => new HashSet<string>
    {
        Events, Findings, FindingsAbout, Interventions, Relationship, SpecialPurpose, StudyReference, TrialDesign
    };
}

public interface IDefineOrigins
{
    const string Predecessor = "Predecessor";
    const string Crf = "CRF";
    const string Derived = "Derived";
    const string Assigned = "Assigned";
    const string Protocol = "Protocol";
    const string Edt = "eDT";
    const string Collected = "Collected";
    const string NotAvailable = "Not Available";
    const string Other = "Other";
    IReadOnlySet<string> Sdtm();
    IReadOnlySet<string> Adam();
    IReadOnlySet<string> Send();
    bool ArePagesRequired(Item item);
}

public sealed class DefineMetadata : IComparable<DefineMetadata>
{
    private static readonly IDefineClasses DefaultClassesInstance = new DefaultClasses();
    private static readonly IDefinePrefixes ModernPrefixes = new V2Prefixes();
    public static readonly DefineMetadata V1 = new(new DefineVersion(1, 0, 0), new V1Namespaces(), new V1Standards(), new V1Prefixes(), new V1Origins(), "1.2.1", "define2-0-0.xsl", "1.0", "validation/schema/Define1/define1-0-0.xsd", false);
    public static readonly DefineMetadata V2 = new(new DefineVersion(2, 0, 0), new V2Namespaces(), new V2Standards(), ModernPrefixes, new V2Origins(), "1.3.2", "define2-0-0.xsl", "2.0", "validation/schema/Define2/cdisc-arm-1.0/arm1-0-0.xsd", false);
    public static readonly DefineMetadata V2_1 = new(new DefineVersion(2, 1, 0), new V21Namespaces(), new V21Standards(), ModernPrefixes, new V21Origins(), "1.3.2", "define2-1-0.xsl", "2.1", "validation/schema/Define2.1/cdisc-arm-1.0/arm1-0-0.xsd", true);
    private static readonly DefineMetadata[] All = [V1, V2, V2_1];
    // Java Pattern.CASE_INSENSITIVE without UNICODE_CASE folds only ASCII, and \s is [ \t\n\x0B\f\r].
    private static readonly Regex VersionRegex = new("[: ][Dd][Ee][Ff][Ii][Nn][Ee][Vv][Ee][Rr][Ss][Ii][Oo][Nn][ \t\n\u000B\f\r]*=[ \t\n\u000B\f\r]*\"(?<version>[^\"]+)\"", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));

    private DefineMetadata(DefineVersion version, IDefineNamespaces namespaces, IDefineStandards standards, IDefinePrefixes prefixes, IDefineOrigins origins, string odmMetadataVersion, string stylesheet, string defineMetadataVersion, string schemaResourcePath, bool multipleStandards)
    {
        VersionValue = version;
        Namespaces = namespaces;
        Standards = standards;
        Prefixes = prefixes;
        Origins = origins;
        OdmMetadataVersion = odmMetadataVersion;
        Stylesheet = stylesheet;
        DefineMetadataVersion = defineMetadataVersion;
        DefineSchemaResourcePath = schemaResourcePath;
        SupportsMultipleStandards = multipleStandards;
    }

    public static class Attributes
    {
        public const string Origin = "Origin";
        public const string Name = "Name";
        public const string Oid = "OID";
    }
    public static class DataTypes
    {
        public const string Float = "float";
        public const string Integer = "integer";
        public const string Text = "text";
        public const string DateTime = "datetime";
        public const string Date = "date";
        public const string Time = "time";
        public const string PartialDate = "partialDate";
        public const string PartialTime = "partialTime";
        public const string PartialDateTime = "partialDatetime";
    }
    public static class Dictionaries { public const string Meddra = "MedDRA"; }
    public static class Categories
    {
        public const string Findings = "FINDINGS";
        public const string FindingsAbout = "FINDINGS ABOUT";
        public const string Events = "EVENTS";
        public const string Interventions = "INTERVENTIONS";
    }
    internal sealed class StandardVersionMap : IDictionary<string, IReadOnlyCollection<string>>, IReadOnlyDictionary<string, IReadOnlyCollection<string>>
    {
        private readonly Dictionary<ValueTuple<string?>, IReadOnlyCollection<string>> entries = [];
        private ICollection<string>? keys;
        private ICollection<IReadOnlyCollection<string>>? values;
        public int Count => entries.Count;
        public bool IsReadOnly => false;
        public IReadOnlyCollection<string> this[string key] { get => entries[new(key)]; set => entries[new(key)] = value; }
        public ICollection<string> Keys => keys ??= new CollectionView<string>(() => Count, () => entries.Keys.Select(key => key.Item1!));
        public ICollection<IReadOnlyCollection<string>> Values => values ??= new CollectionView<IReadOnlyCollection<string>>(() => Count, () => entries.Values);
        IEnumerable<string> IReadOnlyDictionary<string, IReadOnlyCollection<string>>.Keys => Keys;
        IEnumerable<IReadOnlyCollection<string>> IReadOnlyDictionary<string, IReadOnlyCollection<string>>.Values => Values;
        public void Add(string key, IReadOnlyCollection<string> value) => entries.Add(new(key), value);
        public bool ContainsKey(string key) => entries.ContainsKey(new(key));
        public bool Remove(string key) => entries.Remove(new(key));
        public bool TryGetValue(string key, out IReadOnlyCollection<string> value)
        {
            var found = entries.TryGetValue(new(key), out var result);
            value = result!;
            return found;
        }
        public void Add(KeyValuePair<string, IReadOnlyCollection<string>> item) => Add(item.Key, item.Value);
        public void Clear() => entries.Clear();
        public bool Contains(KeyValuePair<string, IReadOnlyCollection<string>> item) => TryGetValue(item.Key, out var value) && EqualityComparer<IReadOnlyCollection<string>>.Default.Equals(value, item.Value);
        public bool Remove(KeyValuePair<string, IReadOnlyCollection<string>> item) => Contains(item) && Remove(item.Key);
        public void CopyTo(KeyValuePair<string, IReadOnlyCollection<string>>[] array, int arrayIndex) => entries.Select(pair => new KeyValuePair<string, IReadOnlyCollection<string>>(pair.Key.Item1!, pair.Value)).ToArray().CopyTo(array, arrayIndex);
        public IEnumerator<KeyValuePair<string, IReadOnlyCollection<string>>> GetEnumerator() => entries.Select(pair => new KeyValuePair<string, IReadOnlyCollection<string>>(pair.Key.Item1!, pair.Value)).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

        private sealed class CollectionView<T>(Func<int> count, Func<IEnumerable<T>> source) : ICollection<T>
        {
            public int Count => count();
            public bool IsReadOnly => true;
            public bool Contains(T item) => source().Contains(item);
            public void CopyTo(T[] array, int arrayIndex) => source().ToArray().CopyTo(array, arrayIndex);
            public IEnumerator<T> GetEnumerator() => source().GetEnumerator();
            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
            public void Add(T item) => throw new NotSupportedException();
            public bool Remove(T item) => throw new NotSupportedException();
            public void Clear() => throw new NotSupportedException();
        }
    }

    private sealed class DefaultClasses : IDefineClasses
    {
        public IReadOnlySet<string> Adam() => DefineClasses.Adam();
        public IReadOnlySet<string> Adam(string? version) => DefineClasses.Adam(version);
        public IReadOnlySet<string> Sdtm(string? version = null) => DefineClasses.Sdtm(version);
    }

    public DefineVersion VersionValue { get; }
    public DefineVersion AsVersion() => new(VersionValue.Major, VersionValue.Minor, VersionValue.Build);
    public IDefineClasses Classes => DefaultClassesInstance;
    public IDefineNamespaces Namespaces { get; }
    public IDefineStandards Standards { get; }
    public IDefinePrefixes Prefixes { get; }
    public IDefineOrigins Origins { get; }
    public string OdmMetadataVersion { get; }
    public string Stylesheet { get; }
    public string DefineMetadataVersion { get; }
    public string DefineSchemaResourcePath { get; }
    public bool SupportsMultipleStandards { get; }
    public string Version => VersionValue.ToString();
    public int CompareTo(DefineMetadata? other) => other is null ? 1 : VersionValue.CompareTo(other.VersionValue);
    public override string ToString() => "Define.xml v" + Version;

    public static string? TranslateStandardName(string? name, DefineMetadata from, DefineMetadata to)
    {
        ArgumentNullException.ThrowIfNull(from);
        return from.Standards.Translate(name, to);
    }
    public static int Compare(string? version, DefineMetadata metadata) => Compare(DefineVersion.Parse(version), metadata);
    public static int Compare(DefineVersion? version, DefineMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(version);
        return version.CompareTo(metadata.VersionValue);
    }
    public static int Compare(DefineMetadata left, DefineMetadata right) => left.VersionValue.CompareTo(right.VersionValue);
    public static DefineMetadata? Parse(string? version)
    {
        var parsed = DefineVersion.Parse(version, 3);
        return All.FirstOrDefault(metadata => metadata.VersionValue.Equals(parsed));
    }
    public static DefineMetadata FindByStandardName(string? standardName) =>
        All.FirstOrDefault(metadata => metadata.Standards.HasStandard(standardName)) ?? V2;

    public static DefineMetadata ParseVersion(Stream stream)
    {
        var readBuffer = new byte[300];
        var inspection = "";
        DefineMetadata? fallback = null;
        // Java decodes the entire 300-byte array, including bytes this read did not overwrite.
        while (stream.Read(readBuffer, 0, readBuffer.Length) > 0)
        {
            inspection += System.Text.Encoding.UTF8.GetString(readBuffer).Replace("\n", "").Replace("\r", "").Replace("\t", "");
            if (inspection.Length > 400) inspection = inspection[^400..];
            foreach (Match match in VersionRegex.Matches(inspection))
            {
                // Java \D is ASCII-only unless UNICODE_CHARACTER_CLASS is set.
                var version = Regex.Replace(Regex.Replace(match.Groups["version"].Value, "[^0-9]", "."), "\\.+", ".");
                var metadata = All.FirstOrDefault(candidate => candidate.Version.StartsWith(version, StringComparison.Ordinal) || version.StartsWith(candidate.Version, StringComparison.Ordinal));
                if (metadata is not null) return metadata;
            }
            if (fallback is null)
            {
                fallback = All.FirstOrDefault(candidate => JavaText.ContainsIgnoreCase(inspection, candidate.Namespaces.DefUri));
            }
        }
        return fallback ?? V2;
    }

    private sealed class V1Namespaces : IDefineNamespaces
    {
        public string OdmVersion => "1.2";
        public string OdmUri => "http://www.cdisc.org/ns/odm/v1.2";
        public string DefUri => "http://www.cdisc.org/ns/def/v1.0";
        public string XmlnsUri => "http://www.cdisc.org/ns/odm/v1.2";
    }
    private sealed class V2Namespaces : IDefineNamespaces
    {
        public string OdmVersion => "1.3.2";
        public string OdmUri => "http://www.cdisc.org/ns/odm/v1.3";
        public string DefUri => "http://www.cdisc.org/ns/def/v2.0";
        public string XmlnsUri => "http://www.cdisc.org/ns/odm/v1.3";
    }
    private sealed class V21Namespaces : IDefineNamespaces
    {
        public string OdmVersion => "1.3.2";
        public string OdmUri => "http://www.cdisc.org/ns/odm/v1.3";
        public string DefUri => "http://www.cdisc.org/ns/def/v2.1";
        public string XmlnsUri => "http://www.cdisc.org/ns/odm/v1.3";
    }
    private sealed class V1Standards : IDefineStandards
    {
        public string? Sdtm() => "CDISC SDTM";
        public string? Send() => "CDISC SEND";
        public string? Adam() => "CDISC ADaM";
        public string? SendAr() => null;
        public string? SendDart() => null;
        public string? SendGenetox() => null;
    }
    private sealed class V2Standards : IDefineStandards
    {
        public string? Sdtm() => "SDTM-IG";
        public string? Send() => "SEND-IG";
        public string? Adam() => "ADaM-IG";
        public string? SendAr() => "SEND-IG-AR";
        public string? SendDart() => "SEND-IG-DART";
        public string? SendGenetox() => "SEND-IG-GENETOX";
    }
    private sealed class V21Standards : IDefineStandards
    {
        public string? Sdtm() => "SDTMIG";
        public string? Send() => "SENDIG";
        public string? Adam() => "ADaMIG";
        public string? SendAr() => "SENDIG-AR";
        public string? SendDart() => "SENDIG-DART";
        public string? SendGenetox() => "SENDIG-GENETOX";
    }
    private sealed class V1Prefixes : IDefinePrefixes { public string ValueList => "ValueList."; }
    private sealed class V2Prefixes : IDefinePrefixes { public string ValueList => "VL."; }
    private sealed class V1Origins : IDefineOrigins
    {
        private static readonly ReadOnlySet<string> Empty = new(new HashSet<string>(StringComparer.Ordinal));
        public IReadOnlySet<string> Sdtm() => Empty;
        public IReadOnlySet<string> Adam() => Empty;
        public IReadOnlySet<string> Send() => Empty;
        public bool ArePagesRequired(Item item) => JavaText.DefaultString(item.Origin).ToLower(CultureInfo.CurrentCulture).Contains("crf", StringComparison.Ordinal);
    }
    private sealed class V2Origins : IDefineOrigins
    {
        private static readonly HashSet<string> General = ["CRF", "Derived", "Assigned", "Protocol", "eDT", "Predecessor"];
        private static readonly HashSet<string> SendOrigins = ["COLLECTED", "DERIVED", "OTHER", "NOT AVAILABLE"];
        public IReadOnlySet<string> Sdtm() => General;
        public IReadOnlySet<string> Adam() => General;
        public IReadOnlySet<string> Send() => SendOrigins;
        public bool ArePagesRequired(Item item) => item.Origin == "CRF";
    }
    private sealed class V21Origins : IDefineOrigins
    {
        private static readonly HashSet<string> SdtmOrigins = ["Collected", "Derived", "Assigned", "Protocol", "Predecessor"];
        private static readonly HashSet<string> AdamOrigins = ["Derived", "Assigned", "Predecessor"];
        private static readonly HashSet<string> SendOrigins = ["Collected", "Derived", "Assigned", "Protocol", "Predecessor", "Other", "Not Available"];
        public IReadOnlySet<string> Sdtm() => SdtmOrigins;
        public IReadOnlySet<string> Adam() => AdamOrigins;
        public IReadOnlySet<string> Send() => SendOrigins;
        public bool ArePagesRequired(Item item) => item.Origin == "Collected" && item.Source is "Investigator" or "Subject";
    }
}
