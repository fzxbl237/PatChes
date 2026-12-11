using System.Xml;
using System.Xml.Linq;
using Pinnacle21.Define.Parsers.Xml;
using Pinnacle21.Define.Models;

namespace Pinnacle21.Define;

public static class MetadataExtractor
{
    public static DefineMetadata GetDefineMetadata(FileInfo defineFile) => GetDefineMetadata(defineFile.FullName);
    public static IReadOnlyCollection<Standard> GetStandards(FileInfo defineFile) => GetStandards(defineFile.FullName);
    public static IReadOnlyCollection<Standard> GetStandards(FileInfo defineFile, DefineMetadata metadata) => GetStandards(defineFile.FullName, metadata);

    public static DefineMetadata GetDefineMetadata(string defineFile)
    {
        using var stream = new FileStream(defineFile, FileMode.Open, FileAccess.Read, FileShare.Read);
        return DefineMetadata.ParseVersion(stream);
    }

    public static IReadOnlyCollection<Standard> GetStandards(string defineFile) =>
        GetStandards(defineFile, GetDefineMetadata(defineFile));

    public static IReadOnlyCollection<Standard> GetStandards(string defineFile, DefineMetadata metadata)
    {
        try
        {
            using var reader = XmlReader.Create(defineFile, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            var document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
            return GetStandards(metadata, document);
        }
        catch (Exception exception) when (exception is IOException or System.Xml.XmlException)
        {
            throw new IOException("Failed to extract the standards from the define document.", exception);
        }
    }

    public static IReadOnlyCollection<Standard> GetStandards(DefineMetadata metadata, XDocument document) =>
        GetStandards(metadata, XPathEvaluator.NewInstance(document, metadata));

    public static IReadOnlyCollection<Standard> GetStandards(DefineMetadata metadata, XPathEvaluator xpath)
    {
        if (!metadata.SupportsMultipleStandards) return [];
        var standards = xpath.SelectSingleElement("/*[self::ODM or self::odm:ODM]/odm:Study/odm:MetaDataVersion/def:Standards");
        if (standards is null) return [];
        return xpath.SelectElements(standards, "./def:Standard")
            .Select(element => new Standard
            {
                Oid = Attribute(element, "OID"),
                Name = Attribute(element, "Name"),
                Type = Attribute(element, "Type"),
                PublishingSet = Attribute(element, "PublishingSet"),
                Version = Attribute(element, "Version"),
                Status = Attribute(element, "Status"),
                CommentOid = Attribute(element, "CommentOID", metadata.Namespaces.DefUri)
            }).ToList();
    }

    private static string? Attribute(XElement element, string name, string? namespaceName = null) =>
        element.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == name && attribute.Name.NamespaceName == (namespaceName ?? ""))?.Value;
}
