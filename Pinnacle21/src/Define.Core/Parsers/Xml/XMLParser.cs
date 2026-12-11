using System.Xml;
using System.Xml.Linq;
using Pinnacle21.Define.Models;
using Pinnacle21.Define.Parsers.Xml.BodyParsers;

namespace Pinnacle21.Define.Parsers.Xml;

public sealed class XMLParser : IStudyParser
{
    private readonly BodyParser parser;
    public XMLParser(string file) : this(Load(file)) { }
    public XMLParser(FileInfo file) : this(file.FullName) { }
    public XMLParser(Stream input) : this(Load(input)) { }
    public XMLParser(TextReader input) : this(Load(input)) { }
    public XMLParser(XDocument document, bool forValidation = false) => parser = BodyParserFactory.NewBodyParser(document, forValidation);
    public Study Parse() => parser.Parse();
    public Study Parse(bool armSupport) => parser.Parse(armSupport);
    public void AddGeneratorListener(IGeneratorListener listener) => parser.AddGeneratorListener(listener);
    private static XmlReaderSettings Settings => new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, CloseInput = false };
    private static XDocument Load(string file) { using var reader = XmlReader.Create(file, Settings); return XDocument.Load(reader, LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo); }
    private static XDocument Load(Stream input) { using var reader = XmlReader.Create(input, Settings); return XDocument.Load(reader, LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo); }
    private static XDocument Load(TextReader input) { using var reader = XmlReader.Create(input, Settings); return XDocument.Load(reader, LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo); }
}
