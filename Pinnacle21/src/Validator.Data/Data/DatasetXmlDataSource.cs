using System.Xml;
using System.Xml.Linq;
using Pinnacle21.Validator.Api.Model;

namespace Pinnacle21.Validator.Data;

public sealed class DatasetXmlDataSource : AbstractDataSource
{
    private readonly string definePath;
    private readonly Dictionary<string, string> oids = new(StringComparer.Ordinal);
    private XmlReader? reader;
    private string? metadataOid;
    private string? groupOid;

    public DatasetXmlDataSource(SourceOptions options, DataEntryFactory factory) : base(options, factory)
    {
        definePath = options.GetProperty("Define") ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(options.Source))!, "define.xml");
        if (!File.Exists(options.Source) || !File.Exists(definePath)) throw new InvalidDataException(InvalidDataCode.MissingSource);
    }
    public static XmlReaderSettings SafeXmlSettings() => new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true, IgnoreWhitespace = true };
    private void Open()
    {
        reader?.Dispose();
        reader = XmlReader.Create(Options.Source, SafeXmlSettings());
        var rootSeen = false;
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element) continue;
            if (!rootSeen)
            {
                if (reader.LocalName != "ODM") throw new InvalidDataException(InvalidDataCode.CannotParseSource, "Expected ODM root.");
                rootSeen = true;
            }
            if (reader.LocalName is "ClinicalData" or "ReferenceData") metadataOid = reader.GetAttribute("MetaDataVersionOID");
            if (reader.LocalName != "ItemGroupData") continue;
            groupOid = reader.GetAttribute("ItemGroupOID");
            if (metadataOid is null || groupOid is null) throw new InvalidDataException(InvalidDataCode.CannotParseSource, "Missing ODM OID.");
            return;
        }
        throw new InvalidDataException(InvalidDataCode.NoVariables, "No ItemGroupData found.");
    }
    public override bool Test()
    {
        try { using var copy = new DatasetXmlDataSource(Options, Factory); copy.Open(); return true; }
        catch (Exception ex) when (ex is XmlException or IOException or InvalidDataException) { return false; }
    }
    protected override void ParseVariables()
    {
        try
        {
            Open();
            using var defineReader = XmlReader.Create(definePath, SafeXmlSettings());
            var document = XDocument.Load(defineReader);
            var version = document.Descendants().SingleOrDefault(e => e.Name.LocalName == "MetaDataVersion" && (string?)e.Attribute("OID") == metadataOid)
                ?? throw new InvalidDataException(InvalidDataCode.CannotParseSource, "MetaDataVersionOID does not match define.xml.");
            var group = version.Elements().SingleOrDefault(e => e.Name.LocalName == "ItemGroupDef" && (string?)e.Attribute("OID") == groupOid)
                ?? throw new InvalidDataException(InvalidDataCode.CannotParseSource, $"Unknown ItemGroupOID {groupOid}.");
            var definitions = version.Elements().Where(e => e.Name.LocalName == "ItemDef").ToDictionary(e => (string?)e.Attribute("OID") ?? "", StringComparer.Ordinal);
            foreach (var reference in group.Elements().Where(e => e.Name.LocalName == "ItemRef"))
            {
                var oid = (string?)reference.Attribute("ItemOID") ?? throw new InvalidDataException(InvalidDataCode.CannotParseSource);
                if (!definitions.TryGetValue(oid, out var definition)) throw new InvalidDataException(InvalidDataCode.CannotParseSource, $"Unknown ItemOID {oid}.");
                var name = (string?)definition.Attribute("Name") ?? throw new InvalidDataException(InvalidDataCode.CannotParseSource);
                oids.Add(oid, name);
                Metadata.Add(name);
            }
        }
        catch (Exception ex) when (ex is XmlException or IOException) { throw new InvalidDataException(InvalidDataCode.CannotParseSource, ex.Message, ex); }
    }
    protected override IReadOnlyList<IDataRecord> ParseRecords(int count)
    {
        var result = new List<IDataRecord>(count);
        try
        {
            while (reader is not null && result.Count < count)
            {
                if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "ItemGroupData")
                {
                    if (!reader.Read()) { MarkComplete(); break; }
                    continue;
                }
                var element = (XElement)XNode.ReadFrom(reader);
                if ((string?)element.Attribute("ItemGroupOID") != groupOid) throw new InvalidDataException(InvalidDataCode.CannotParseSource, "Multiple item groups in one source are not supported.");
                var values = oids.Values.ToDictionary(v => v, _ => DataEntry.NullEntry, StringComparer.OrdinalIgnoreCase);
                foreach (var item in element.Elements())
                {
                    if (item.Name.LocalName != "ItemData") continue;
                    var oid = (string?)item.Attribute("ItemOID") ?? "";
                    if (!oids.TryGetValue(oid, out var variable)) throw new InvalidDataException(InvalidDataCode.CannotParseSource, $"Unknown ItemOID {oid}.");
                    values[variable] = Factory.Create((string?)item.Attribute("Value"));
                }
                result.Add(NewRecord(values));
            }
            return result;
        }
        catch (XmlException ex) { throw new InvalidDataException(InvalidDataCode.CannotParseSource, ex.Message, ex); }
    }
    public override IDataSource Replicate() => new DatasetXmlDataSource(Options, Factory);
    public override void Dispose() { reader?.Dispose(); reader = null; }
}
