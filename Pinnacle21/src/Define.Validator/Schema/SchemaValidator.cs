using System.Diagnostics;
using System.Net;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;
using Pinnacle21.Define.Models;
using Pinnacle21.Define.Validator.Report;
using Pinnacle21.Define.Validator.Resources;

namespace Pinnacle21.Define.Validator.Schema;

public sealed record SchemaResult(bool IsSuccessful, XDocument? Document)
{
    public Exception? Cause { get; init; }
}

public sealed class SchemaValidator(DefineMetadata metadata, string defineFile, IStandard? defaultStandard, MessageTransformer transformer)
{
    public SchemaValidator(DefineMetadata metadata, FileInfo file, IStandard? standard, MessageTransformer transformer) : this(metadata, file.FullName, standard, transformer) { }
    public SchemaResult Validate()
    {
        try
        {
            var resolver = new EmbeddedSchemaResolver();
            var schemas = new XmlSchemaSet { XmlResolver = resolver };
            using (var schemaStream = ResourceManager.OpenResource(metadata.DefineSchemaResourcePath))
            using (var schemaReader = XmlReader.Create(schemaStream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }, EmbeddedSchemaResolver.ResourceUri(metadata.DefineSchemaResourcePath).AbsoluteUri)) schemas.Add(null, schemaReader);
            schemas.Compile();
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, ValidationType = ValidationType.Schema, Schemas = schemas, ValidationFlags = XmlSchemaValidationFlags.ProcessIdentityConstraints | XmlSchemaValidationFlags.ReportValidationWarnings | XmlSchemaValidationFlags.AllowXmlAttributes };
            settings.ValidationEventHandler += (_, args) =>
            {
                if (defaultStandard?.StandardName?.Contains("OTHER", StringComparison.Ordinal) == true) return;
                var exception = args.Exception;
                transformer.Map(MapSchemaRule(exception), args.Message, exception.LineNumber);
            };
            using var reader = XmlReader.Create(defineFile, settings);
            return new SchemaResult(true, XDocument.Load(reader, LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo));
        }
        catch (XmlException exception)
        {
            if (defaultStandard?.StandardName?.Contains("OTHER", StringComparison.Ordinal) != true)
                transformer.Map(exception.Message.Contains("undeclared prefix", StringComparison.OrdinalIgnoreCase) ? "DD0002" : "OD0001", exception.Message, exception.LineNumber);
            return new SchemaResult(false, null);
        }
        catch (Exception exception) when (exception is IOException or XmlSchemaException or UnauthorizedAccessException)
        {
            Trace.TraceError("Failed to validate Define XML against the embedded schema: {0}", exception);
            return new SchemaResult(false, null) { Cause = exception };
        }
    }
    private static string MapSchemaRule(XmlSchemaException exception)
    {
        var message = exception.Message;
        if (exception.SourceSchemaObject is XmlSchemaAttribute attribute)
        {
            var name = attribute.Name ?? attribute.RefName.Name;
            return name switch
            {
                "FileType" => "DD0019", "DefineVersion" => "DD0020", "ExtendedValue" => message.Contains("''", StringComparison.Ordinal) ? "DD0029" : "DD0030",
                "Repeating" => "OD0072", "IsReferenceData" => "OD0073", "Mandatory" => "OD0074", "DisplayFormat" => "OD0019", "lang" => "OD0021",
                "Length" => "OD0013", "CreationDateTime" => "OD0017", "SoftHard" => "DD0044", "SASFieldName" => "DD0048", _ => "DD0003"
            };
        }
        if (message.Contains("duplicate", StringComparison.OrdinalIgnoreCase) || message.Contains("already used", StringComparison.OrdinalIgnoreCase)) return "DD0012";
        if ((message.Contains("undeclared", StringComparison.OrdinalIgnoreCase) || message.Contains("is not declared", StringComparison.OrdinalIgnoreCase)) && message.Contains("attribute", StringComparison.OrdinalIgnoreCase)) return "DD0004";
        if (message.Contains("incomplete", StringComparison.OrdinalIgnoreCase)) return "DD0006";
        if (message.Contains("invalid child", StringComparison.OrdinalIgnoreCase) || message.Contains("cannot contain", StringComparison.OrdinalIgnoreCase)) return "DD0007";
        if (message.Contains("IDREF", StringComparison.OrdinalIgnoreCase)) return "DD0015";
        if (message.Contains("attribute", StringComparison.OrdinalIgnoreCase) || message.Contains("datatype", StringComparison.OrdinalIgnoreCase)) return "DD0003";
        return "DD0001";
    }
    private sealed class EmbeddedSchemaResolver : XmlResolver
    {
        private const string Host = "embedded.define";
        public override ICredentials? Credentials { set { } }
        internal static Uri ResourceUri(string path) => new("https://" + Host + "/" + path.Replace('\\', '/'));
        public override Uri ResolveUri(Uri? baseUri, string? relativeUri)
        {
            var uri = base.ResolveUri(baseUri, relativeUri);
            if (uri.Scheme != "https" || uri.Host != Host) throw new XmlException("External schema locations are not allowed.");
            return uri;
        }
        public override object GetEntity(Uri absoluteUri, string? role, Type? ofObjectToReturn)
        {
            if (absoluteUri.Scheme != "https" || absoluteUri.Host != Host) throw new XmlException("External schema locations are not allowed.");
            var path = Uri.UnescapeDataString(absoluteUri.AbsolutePath.TrimStart('/'));
            using var stream = ResourceManager.OpenResource(path);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
            var document = XDocument.Load(reader);
            XNamespace xs = XmlSchema.Namespace;
            var targetNamespace = (string?)document.Root?.Attribute("targetNamespace");
            foreach (var import in document.Root?.Elements(xs + "import") ?? [])
            {
                var namespaceName = (string?)import.Attribute("namespace");
                if (namespaceName != targetNamespace && namespaceName is "http://www.cdisc.org/ns/odm/v1.3" or "http://www.cdisc.org/ns/odm/v1.2")
                    import.Attribute("schemaLocation")?.Remove();
            }
            var bytes = System.Text.Encoding.UTF8.GetBytes(document.ToString());
            return new MemoryStream(bytes, false);
        }
    }
}
