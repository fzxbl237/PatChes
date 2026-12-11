using System.Xml;
using System.Xml.Linq;
using Pinnacle21.Define.Models;

namespace Pinnacle21.Define.Validator.Resources;

public static class ResourceManager
{
    public static XDocument GetOdmMetadata(DefineMetadata metadata) => ParseFile($"validation/data/ODM Metadata {metadata.OdmMetadataVersion}.xml");
    public static XDocument GetDefineMetadata(DefineMetadata metadata) => ParseFile($"validation/data/Define Metadata {metadata.DefineMetadataVersion}.xml");
    internal static Stream OpenResource(string path) => typeof(ResourceManager).Assembly.GetManifestResourceStream(path.Replace('\\', '/')) ?? throw new FileNotFoundException("Embedded validation resource was not found.", path);
    private static XDocument ParseFile(string path)
    {
        using var stream = OpenResource(path);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        return XDocument.Load(reader);
    }
}
