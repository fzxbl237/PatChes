using System.Xml;
using System.Xml.Linq;
using System.Xml.XPath;
using System.Xml.Xsl;
using Pinnacle21.Define.Models;

namespace Pinnacle21.Define.Parsers.Xml;

public sealed class XPathEvaluator
{
    private readonly IReadOnlyDictionary<string, string> namespaces;
    private readonly Dictionary<string, List<XObject>> listCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, XObject> nodeCache = new(StringComparer.Ordinal);
    private string prefix = "";
    private XPathEvaluator(XDocument document, IReadOnlyDictionary<string, string>? namespaces) { Document = document; this.namespaces = namespaces ?? new Dictionary<string, string>(); }
    public XDocument Document { get; }
    public XDocument GetDocument() => Document;
    public XElement? RootElement => Document.Root;
    public XElement? GetRootElement() => RootElement;
    public static XPathEvaluator NewInstance(XDocument document) => new(document, null);
    public static XPathEvaluator NewInstance(XDocument document, IReadOnlyDictionary<string, string>? namespaces) => new(document, namespaces);
    public static XPathEvaluator NewInstance(XDocument document, DefineMetadata metadata) => new XPathEvaluator(document, metadata.Namespaces.XPathNamespaces()).SetPrefix(metadata.Namespaces.OdmPrefix);
    public XPathEvaluator SetPrefix(string value) { prefix = value.EndsWith(':') ? value : value + ":"; return this; }
    public List<XElement> SelectElements(string expression, IReadOnlyDictionary<string, string>? variables = null) => SelectElements(Document, expression, variables);
    public List<XElement> SelectElements(XObject? node, string expression, IReadOnlyDictionary<string, string>? variables = null) => SelectNodes(node, expression, variables).OfType<XElement>().ToList();
    public XElement? SelectSingleElement(string expression, IReadOnlyDictionary<string, string>? variables = null) => SelectSingleElement(Document, expression, variables);
    public XElement? SelectSingleElement(XObject? node, string expression, IReadOnlyDictionary<string, string>? variables = null) => SelectSingleNode(node, expression, variables) as XElement;
    public bool HasNodes(string expression, IReadOnlyDictionary<string, string>? variables = null) => HasNodes(Document, expression, variables);
    public bool HasNodes(XObject? node, string expression, IReadOnlyDictionary<string, string>? variables = null) => SelectNodes(node, expression, variables).Count != 0;
    public List<XObject> SelectNodes(string expression, IReadOnlyDictionary<string, string>? variables = null) => SelectNodes(Document, expression, variables);
    public List<XObject> SelectNodes(XObject? node, string expression, IReadOnlyDictionary<string, string>? variables = null)
    {
        var xpath = CreateXPath(node ?? Document, expression, variables);
        if (node is null) return [];
        var key = CacheKey(expression, variables);
        if (ReferenceEquals(node, Document) && listCache.TryGetValue(key, out var cached)) return cached;
        var iterator = Navigator(node).Select(xpath);
        var result = new List<XObject>();
        while (iterator.MoveNext()) if (iterator.Current?.UnderlyingObject is XObject value) result.Add(value);
        if (ReferenceEquals(node, Document)) listCache[key] = result;
        return result;
    }
    public XObject? SelectSingleNode(string expression, IReadOnlyDictionary<string, string>? variables = null) => SelectSingleNode(Document, expression, variables);
    public XObject? SelectSingleNode(XObject? node, string expression, IReadOnlyDictionary<string, string>? variables = null)
    {
        var xpath = CreateXPath(node ?? Document, expression, variables);
        if (node is null) return null;
        var key = CacheKey(expression, variables);
        if (ReferenceEquals(node, Document) && nodeCache.TryGetValue(key, out var cached)) return cached;
        var iterator = Navigator(node).Select(xpath);
        var result = iterator.MoveNext() ? iterator.Current?.UnderlyingObject as XObject : null;
        if (result is not null && ReferenceEquals(node, Document)) nodeCache[key] = result;
        return result;
    }
    public object Evaluate(string expression, IReadOnlyDictionary<string, string>? variables = null) => Navigator(Document).Evaluate(CreateXPath(Document, expression, variables));
    private XPathExpression CreateXPath(XObject node, string expression, IReadOnlyDictionary<string, string>? variables)
    {
        var xpath = Navigator(node).Compile(expression);
        xpath.SetContext(new VariableContext(namespaces, variables, expression));
        return xpath;
    }
    private static XPathNavigator Navigator(XObject node)
    {
        if (node is XAttribute attribute)
        {
            var navigator = attribute.Parent!.CreateNavigator();
            navigator.MoveToAttribute(attribute.Name.LocalName, attribute.Name.NamespaceName);
            return navigator;
        }
        return ((XNode)node).CreateNavigator();
    }
    private static string CacheKey(string expression, IReadOnlyDictionary<string, string>? variables)
    {
        if (variables is null) return expression;
        foreach (var pair in variables)
            if (pair.Value is not null) expression = expression.Replace("$" + pair.Key, pair.Value, StringComparison.Ordinal);
        return expression;
    }
    private sealed class VariableContext : XsltContext
    {
        private readonly IReadOnlyDictionary<string, string>? variables;
        private readonly string expression;
        public VariableContext(IReadOnlyDictionary<string, string> namespaces, IReadOnlyDictionary<string, string>? variables, string expression) : base(new NameTable())
        {
            this.variables = variables; this.expression = expression;
            foreach (var pair in namespaces) if (pair.Key != "xmlns") AddNamespace(pair.Key, pair.Value);
        }
        public override bool Whitespace => true;
        public override bool PreserveWhitespace(XPathNavigator node) => true;
        public override int CompareDocument(string baseUri, string nextBaseUri) => string.CompareOrdinal(baseUri, nextBaseUri);
        public override IXsltContextVariable ResolveVariable(string prefix, string name) => new Variable(variables, name, expression);
        public override IXsltContextFunction ResolveFunction(string prefix, string name, XPathResultType[] argTypes) => throw new XPathException($"Unknown XPath function {name}.");
    }
    private sealed class Variable(IReadOnlyDictionary<string, string>? variables, string name, string expression) : IXsltContextVariable
    {
        public bool IsLocal => false;
        public bool IsParam => true;
        public XPathResultType VariableType => XPathResultType.String;
        public object Evaluate(XsltContext context) => variables is not null && variables.TryGetValue(name, out var value)
            ? value
            : throw new XPathException($"xpath expression {expression} expects unset variable {name}");
    }
}
