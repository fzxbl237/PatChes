using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Pinnacle21.Validator.Api.Model;
using Pinnacle21.Validator.Data;

namespace Pinnacle21.Validator.Rules.Expressions;

public sealed class ASTExpressionParser
{
    private enum LookupMode
    {
        Variable,
        Search
    }

    private sealed record Context(IDataRecord Local, IDataRecord? Remote);
    private abstract class Node
    {
        public abstract DataEntry Evaluate(Context context);
        public virtual bool Test(Context context) => Evaluate(context).CompareToAny(0) != 0;
        public virtual IEnumerable<string> Variables => [];
        public virtual IEnumerable<string> RemoteVariables => [];
    }
    private sealed class Literal(DataEntry value) : Node
    {
        public override DataEntry Evaluate(Context context) => value;
    }
    private sealed class Identifier(string name, bool remote, bool alsoLocal = false) : Node
    {
        public override DataEntry Evaluate(Context context) => (remote ? context.Remote ?? throw new EvaluationException("Remote variables require a lookup record.") : context.Local).GetValue(name);
        public override IEnumerable<string> Variables => remote ? (alsoLocal ? [name] : []) : [name];
        public override IEnumerable<string> RemoteVariables => remote ? [name] : [];
    }
    private sealed class FunctionNode(string name, Node[] args, DataEntryFactory factory) : Node
    {
        public override DataEntry Evaluate(Context context) => Functions.Compute(name, args.Select(a => a.Evaluate(context)).ToArray(), context.Local, factory);
        public override IEnumerable<string> Variables => args.SelectMany(a => a.Variables);
        public override IEnumerable<string> RemoteVariables => args.SelectMany(a => a.RemoteVariables);
    }
    private sealed class Logical(Node left, Node? right, string operation, DataEntryFactory factory) : Node
    {
        public override bool Test(Context context) => operation switch
        {
            "!" => !left.Test(context), "&&" => left.Test(context) && right!.Test(context), "||" => left.Test(context) || right!.Test(context), _ => throw new SyntaxException("Invalid boolean operator.")
        };
        public override DataEntry Evaluate(Context context) => factory.Create(Test(context) ? 1 : 0);
        public override IEnumerable<string> Variables => left.Variables.Concat(right?.Variables ?? []);
        public override IEnumerable<string> RemoteVariables => left.RemoteVariables.Concat(right?.RemoteVariables ?? []);
    }
    private sealed class Comparison(Node left, Node right, string operation, double epsilon, DataEntryFactory factory) : Node
    {
        public override bool Test(Context context)
        {
            var lhs = left.Evaluate(context);
            var rhs = right.Evaluate(context);
            var compare = lhs.CompareToAny(rhs, operation is not ("^=" or ".="));
            return operation switch
            {
                "==" or "^=" => compare == 0,
                "!=" or ".=" => compare != 0,
                "<" => compare < 0, ">" => compare > 0, "<=" => compare <= 0, ">=" => compare >= 0,
                "===" => lhs.CreateTextDataEntry().CompareToAny(rhs.CreateTextDataEntry()) == 0,
                "~=" => Regex.IsMatch(lhs.ToString(), @"\A(?:" + rhs + @")\z", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2)),
                "%=" => lhs.IsNumeric && rhs.IsNumeric ? ComparisonUtils.NearlyEqual(lhs.NumericValue!.Value, rhs.NumericValue!.Value, epsilon) : compare == 0,
                _ => throw new SyntaxException($"Unknown comparison {operation}.")
            };
        }
        public override DataEntry Evaluate(Context context) => factory.Create(Test(context) ? 1 : 0);
        public override IEnumerable<string> Variables => left.Variables.Concat(right.Variables);
        public override IEnumerable<string> RemoteVariables => left.RemoteVariables.Concat(right.RemoteVariables);
    }
    private sealed record Token(string Kind, string Text, int Position);
    private readonly Node root;
    private readonly string source;
    private ASTExpressionParser(Node root, string source) { this.root = root; this.source = source; }
    public static ASTExpressionParser CreateFrom(
        string raw,
        ValidationOptions? options = null,
        DataEntryFactory? factory = null,
        bool bareIdentifiersAreRemote = false)
    {
        options ??= new ValidationOptions();
        factory ??= new DataEntryFactory(options);
        var parser = new Parser(raw, options, factory, bareIdentifiersAreRemote, null);
        return new ASTExpressionParser(parser.Parse(), raw);
    }

    public static ASTExpressionParser CreateLookupFrom(
        string raw,
        bool variableSyntax,
        ValidationOptions? options = null,
        DataEntryFactory? factory = null)
    {
        options ??= new ValidationOptions();
        factory ??= new DataEntryFactory(options);
        var parser = new Parser(raw, options, factory, false, variableSyntax ? LookupMode.Variable : LookupMode.Search);
        return new ASTExpressionParser(parser.Parse(), raw);
    }
    public Func<IDataRecord, bool> GetPredicate() => record => root.Test(new Context(record, null));
    public bool Evaluate(IDataRecord local, IDataRecord? remote = null) => root.Test(new Context(local, remote));
    public IReadOnlySet<string> GetVariables() => root.Variables.ToHashSet(StringComparer.OrdinalIgnoreCase);
    public IReadOnlySet<string> GetRemoteVariables() => root.RemoteVariables.ToHashSet(StringComparer.OrdinalIgnoreCase);
    public override string ToString() => source;

    private sealed class Parser
    {
        private readonly List<Token> tokens;
        private readonly DataEntryFactory factory;
        private readonly bool bareIdentifiersAreRemote;
        private readonly LookupMode? lookupMode;
        private readonly double epsilon;
        private int index;
        public Parser(string source, ValidationOptions options, DataEntryFactory factory, bool bareIdentifiersAreRemote, LookupMode? lookupMode)
        {
            tokens = Tokenize(source);
            this.factory = factory;
            this.bareIdentifiersAreRemote = bareIdentifiersAreRemote;
            this.lookupMode = lookupMode;
            epsilon = double.TryParse(options.GetProperty("Engine.FuzzyTolerance"), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0.001;
        }
        private Token Current => tokens[index];
        private bool Take(string text) { if (Current.Text != text) return false; index++; return true; }
        private Token Consume() => tokens[index++];
        private void Require(string text) { if (!Take(text)) throw Error($"Expected '{text}'."); }
        private SyntaxException Error(string message) => new($"{message} Position {Current.Position}.");
        public Node Parse()
        {
            if (Current.Kind == "end") return new Literal(factory.Create(1));
            var node = ParseOr();
            if (Current.Kind != "end") throw Error($"Unexpected token '{Current.Text}'.");
            return node;
        }
        private Node ParseOr()
        {
            var node = ParseAnd();
            while (Take("||")) node = new Logical(node, ParseAnd(), "||", factory);
            return node;
        }
        private Node ParseAnd()
        {
            var node = ParseCondition();
            while (Take("&&")) node = new Logical(node, ParseCondition(), "&&", factory);
            return node;
        }
        private bool parsingLookupLeftValue;
        private Node ParseCondition()
        {
            if (Take("!")) return new Logical(ParseCondition(), null, "!", factory);
            if (Take("(")) { var grouped = ParseOr(); Require(")"); return grouped; }
            parsingLookupLeftValue = lookupMode == LookupMode.Search;
            var lhs = ParseValue();
            if (Current.Kind == "operator" && Current.Text is not ("&&" or "||" or "!"))
            {
                var operation = Consume().Text;
                parsingLookupLeftValue = lookupMode == LookupMode.Variable;
                return new Comparison(lhs, ParseValue(), operation, epsilon, factory);
            }
            if (lhs is not FunctionNode) throw Error("Expected a comparison or boolean function.");
            return lhs;
        }

        private bool IsLookupRemoteIdentifier() =>
            lookupMode == LookupMode.Search && parsingLookupLeftValue;
        private Node ParseValue()
        {
            if (Take(":"))
            {
                if (Current.Kind != "identifier") throw Error("Expected a function name.");
                var name = Consume().Text;
                Require("(");
                var arguments = new List<Node>();
                if (!Take(")"))
                {
                    do { arguments.Add(ParseValue()); } while (Take(","));
                    Require(")");
                }
                Functions.ValidateArguments(name, arguments.Count);
                return new FunctionNode(name, arguments.ToArray(), factory);
            }
            var token = Consume();
            return token.Kind switch
            {
                "literal" or "number" => new Literal(factory.Create(token.Text)),
                "null" => new Literal(DataEntry.NullEntry),
                "identifier" => new Identifier(
                    token.Text,
                    bareIdentifiersAreRemote ||
                    (lookupMode == LookupMode.Search && IsLookupRemoteIdentifier())),
                "remote" => new Identifier(
                    token.Text,
                    lookupMode != LookupMode.Search,
                    lookupMode == LookupMode.Variable),
                _ => throw new SyntaxException($"Expected a value at position {token.Position}.")
            };
        }
    }

    private static List<Token> Tokenize(string source)
    {
        var result = new List<Token>();
        string[] operators = ["===", "==", "!=", ">=", "<=", "^=", ".=", "~=", "%=", "&&", "||", "!", ">", "<"];
        var aliases = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["@and"] = "&&", ["@or"] = "||", ["@ge"] = ">=", ["@gteq"] = ">=", ["@le"] = "<=", ["@lteq"] = "<=", ["@gt"] = ">", ["@lt"] = "<", ["@eqic"] = "^=", ["@neqic"] = ".=", ["@re"] = "~=", ["@feq"] = "%=", ["@seq"] = "==="
        };
        for (var i = 0; i < source.Length;)
        {
            if (char.IsWhiteSpace(source[i])) { i++; continue; }
            var start = i;
            var ch = source[i];
            if (ch is '\'' or '`' or '[')
            {
                var end = ch == '[' ? ']' : ch;
                i++;
                var text = new StringBuilder();
                var closed = false;
                while (i < source.Length)
                {
                    var current = source[i++];
                    if (current == end) { closed = true; break; }
                    if (current == '\\' && i < source.Length)
                    {
                        var escaped = source[i++];
                        if (escaped == end || escaped == '\\') text.Append(escaped);
                        else { text.Append('\\'); text.Append(escaped); }
                    }
                    else text.Append(current);
                }
                if (!closed) throw new SyntaxException($"Unclosed literal/identifier at position {start}.");
                var kind = ch == '[' ? "remote" : ch == '`' ? "identifier" : text.Length == 0 ? "null" : "literal";
                result.Add(new Token(kind, text.ToString(), start));
                continue;
            }
            if (ch == '@')
            {
                i++;
                while (i < source.Length && char.IsLetter(source[i])) i++;
                var alias = source[start..i];
                if (!aliases.TryGetValue(alias, out var operation)) throw new SyntaxException($"Unknown operator {alias}.");
                result.Add(new Token("operator", operation, start));
                continue;
            }
            var op = operators.FirstOrDefault(o => source.AsSpan(i).StartsWith(o, StringComparison.Ordinal));
            if (op is not null) { result.Add(new Token("operator", op, start)); i += op.Length; continue; }
            if (ch is '(' or ')' or ',' or ':') { result.Add(new Token("punctuation", ch.ToString(), start)); i++; continue; }
            if (char.IsAsciiDigit(ch) || ch is '+' or '-' or '.' && i + 1 < source.Length && char.IsAsciiDigit(source[i + 1]))
            {
                i++;
                while (i < source.Length && (char.IsAsciiDigit(source[i]) || source[i] == '.')) i++;
                result.Add(new Token("number", source[start..i], start));
                continue;
            }
            if (char.IsLetter(ch) || ch == '_')
            {
                i++;
                while (i < source.Length && (char.IsLetterOrDigit(source[i]) || source[i] is '_' or ':')) i++;
                var name = source[start..i];
                result.Add(new Token(name == "null" ? "null" : "identifier", name, start));
                continue;
            }
            throw new SyntaxException($"Unexpected character '{ch}' at position {start}.");
        }
        result.Add(new Token("end", "", source.Length));
        return result;
    }
}
