using System.Text;
using Pinnacle21.Validator.Api.Model;

namespace Pinnacle21.Validator.Data;

public sealed class DelimitedDataSource : AbstractDataSource
{
    private readonly char delimiter;
    private readonly char qualifier;
    private readonly bool hasHeader;
    private StreamReader? reader;
    private string[]? buffer;
    private int[] indexes = [];

    public DelimitedDataSource(SourceOptions options, DataEntryFactory factory) : base(options, factory)
    {
        if (!File.Exists(options.Source)) throw new InvalidDataException(InvalidDataCode.MissingSource, $"Missing source {options.Source}.");
        delimiter = options.GetProperty("Delimiter", "|")[0];
        qualifier = options.GetProperty("Qualifier", "\"")[0];
        hasHeader = !options.HasProperty("Header", "false");
        Details.SetProperty("FileSize", new FileInfo(options.Source).Length);
        Open();
    }
    private void Open()
    {
        reader?.Dispose();
        reader = new StreamReader(Options.Source, Options.Charset ?? Encoding.UTF8, true);
        var skip = int.TryParse(Options.GetProperty("SkipLines"), out var value) ? Math.Max(0, value) : 0;
        for (var i = 0; i < skip; i++) reader.ReadLine();
    }
    public override bool Test()
    {
        try
        {
            using var duplicate = new DelimitedDataSource(Options, Factory);
            var first = duplicate.ReadRow();
            var second = duplicate.ReadRow();
            return first is not null && (second is null || second.Length == first.Length);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException) { return false; }
    }
    protected override void ParseVariables()
    {
        var row = ReadRow() ?? throw new InvalidDataException(InvalidDataCode.NoVariables);
        if (!hasHeader)
        {
            buffer = row;
            indexes = Enumerable.Range(0, row.Length).ToArray();
            foreach (var i in indexes) Metadata.Add($"V{i + 1}");
            return;
        }
        var physical = new List<int>();
        for (var i = 0; i < row.Length; i++)
        {
            var name = row[i].Replace("\uFEFF", "", StringComparison.Ordinal).Trim();
            if (name.Length == 0) continue;
            Metadata.Add(name);
            physical.Add(i);
        }
        indexes = physical.ToArray();
    }
    protected override IReadOnlyList<IDataRecord> ParseRecords(int count)
    {
        var result = new List<IDataRecord>(count);
        var variables = GetVariables();
        while (result.Count < count)
        {
            var row = buffer ?? ReadRow();
            buffer = null;
            if (row is null) { MarkComplete(); break; }
            if (indexes.Any(i => i >= row.Length)) throw new InvalidDataException(InvalidDataCode.CannotParseSource, $"Row {RecordCount + 1} has too few columns.");
            var values = new Dictionary<string, DataEntry>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < variables.Count; i++) values.Add(variables[i], Factory.Create(row[indexes[i]]));
            result.Add(NewRecord(values));
        }
        return result;
    }
    private string[]? ReadRow()
    {
        if (reader is null) return null;
        var fields = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        var consumed = false;
        while (true)
        {
            var next = reader.Read();
            if (next < 0)
            {
                if (quoted) throw new InvalidDataException(InvalidDataCode.CannotParseSource, "Unclosed quoted field.");
                if (!consumed) return null;
                fields.Add(field.ToString());
                return fields.ToArray();
            }
            consumed = true;
            var ch = (char)next;
            if (qualifier != '\0' && ch == qualifier)
            {
                if (quoted && reader.Peek() == qualifier) { reader.Read(); field.Append(qualifier); }
                else if (quoted || field.Length == 0) quoted = !quoted;
                else field.Append(ch);
            }
            else if (!quoted && ch == delimiter) { fields.Add(field.ToString()); field.Clear(); }
            else if (!quoted && ch is '\r' or '\n')
            {
                if (ch == '\r' && reader.Peek() == '\n') reader.Read();
                fields.Add(field.ToString());
                return fields.ToArray();
            }
            else field.Append(ch);
        }
    }
    public override IDataSource Replicate() => new DelimitedDataSource(Options, Factory);
    public override void Dispose() { reader?.Dispose(); reader = null; }
}
