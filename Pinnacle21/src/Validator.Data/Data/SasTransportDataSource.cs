using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Pinnacle21.Validator.Api.Model;

namespace Pinnacle21.Validator.Data;

public sealed class SasTransportDataSource : AbstractDataSource
{
    private sealed record Variable(string Name, int Type, int Length, string Label, string Format, int FormatLength, int Offset);
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
    private readonly Stream stream;
    private readonly Func<Stream> openStream;
    private readonly List<Variable> variables = [];
    private int recordSize;
    private long observationStart;
    private int? observationCount;
    private bool v8;
    private bool disposed;
    public SasTransportDataSource(SourceOptions options, DataEntryFactory factory)
        : this(options, factory, () => OpenFile(options.Source)) { }

    /// <param name="openStream">Opens a fresh readable, seekable stream for each reader. The reader owns the stream.</param>
    public SasTransportDataSource(SourceOptions options, DataEntryFactory factory, Func<Stream> openStream)
        : base(options, factory)
    {
        ArgumentNullException.ThrowIfNull(openStream);
        this.openStream = openStream;
        stream = openStream();
        try
        {
            if (!stream.CanRead || !stream.CanSeek)
                throw new ArgumentException("A readable, seekable stream is required.", nameof(openStream));
            Details.SetProperty("FileSize", stream.Length);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static FileStream OpenFile(string path)
    {
        if (!File.Exists(path)) throw new InvalidDataException(InvalidDataCode.MissingSource);
        return File.OpenRead(path);
    }
    private static string HeaderName(ReadOnlySpan<byte> header) => header.Length >= 48 ? Encoding.ASCII.GetString(header.Slice(20, 8)).Trim() : "";
    private byte[] ReadExact(int size)
    {
        var bytes = new byte[size];
        ReadExact(bytes.AsSpan());
        return bytes;
    }
    private void ReadExact(Span<byte> bytes)
    {
        try { stream.ReadExactly(bytes); }
        catch (EndOfStreamException ex) { throw new InvalidDataException(InvalidDataCode.CannotParseSource, "Truncated SAS transport file.", ex); }
    }
    private string Decode(ReadOnlySpan<byte> bytes)
    {
        if (Options.Charset is not null) return Options.Charset.GetString(bytes);
        try { return StrictUtf8.GetString(bytes); }
        catch (DecoderFallbackException) { return Encoding.Latin1.GetString(bytes); }
    }
    public override bool Test()
    {
        if (disposed) return false;
        var previous = stream.Position;
        try
        {
            stream.Position = 0;
            var header = ReadExact(80);
            return Encoding.ASCII.GetString(header, 0, 20) == "HEADER RECORD*******" && HeaderName(header) is "LIBRARY" or "LIBV8";
        }
        catch (InvalidDataException) { return false; }
        finally { stream.Position = previous; }
    }
    protected override void ParseVariables()
    {
        stream.Position = 0;
        var library = ReadExact(80);
        v8 = HeaderName(library) == "LIBV8";
        if (HeaderName(library) is not ("LIBRARY" or "LIBV8")) throw new InvalidDataException(InvalidDataCode.CannotParseSource, "Invalid library header.");
        var descriptor = 0;
        byte[] header;
        while (true)
        {
            header = ReadExact(80);
            var name = HeaderName(header);
            if (name is "DSCRPTR" or "DSCPTV8") { descriptor = 2; continue; }
            if (descriptor > 0)
            {
                if (descriptor == 1)
                {
                    var label = Decode(header.AsSpan(32, 40)).Trim();
                    Details.SetProperty("Label", label);
                    Details.SetProperty("DatasetLabel", label);
                }
                descriptor--;
                continue;
            }
            if (name is "NAMESTR" or "NAMSTV8") break;
        }
        if (!int.TryParse(Encoding.ASCII.GetString(header, 54, 4).Trim(), out var count) || count <= 0) throw new InvalidDataException(InvalidDataCode.NoVariables);
        for (var i = 0; i < count; i++)
        {
            var bytes = ReadExact(140);
            var type = BinaryPrimitives.ReadInt16BigEndian(bytes);
            var length = BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(4));
            var name = Decode(bytes.AsSpan(v8 ? 88 : 8, v8 ? 32 : 8)).Trim();
            if (name.Length == 0 && v8) name = Decode(bytes.AsSpan(8, 8)).Trim();
            var label = Decode(bytes.AsSpan(16, 40)).Trim();
            var format = Decode(bytes.AsSpan(56, 8)).Trim();
            var formatLength = BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(64));
            var offset = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(84));
            if (length <= 0 || type is not (1 or 2) || type == 1 && length > 8 || offset < 0) throw new InvalidDataException(InvalidDataCode.CannotParseSource, "Invalid NAMESTR definition.");
            int variableEnd;
            try { variableEnd = checked(offset + length); }
            catch (OverflowException ex) { throw new InvalidDataException(InvalidDataCode.CannotParseSource, "Invalid NAMESTR definition.", ex); }
            variables.Add(new Variable(name, type, length, label, format, formatLength, offset));
            recordSize = Math.Max(recordSize, variableEnd);
        }
        Align();
        header = ReadExact(80);
        var section = HeaderName(header);
        if (v8 && section is "LABELV8" or "LABELV9")
        {
            var formats = section == "LABELV9";
            var extensions = int.Parse(Encoding.ASCII.GetString(header, 48, 32).Trim(), CultureInfo.InvariantCulture);
            for (var i = 0; i < extensions; i++)
            {
                var sizes = ReadExact(formats ? 10 : 6);
                var variableNumber = BinaryPrimitives.ReadInt16BigEndian(sizes) - 1;
                var nameLength = BinaryPrimitives.ReadInt16BigEndian(sizes.AsSpan(2));
                var labelLength = BinaryPrimitives.ReadInt16BigEndian(sizes.AsSpan(4));
                var formatLength = formats ? BinaryPrimitives.ReadInt16BigEndian(sizes.AsSpan(6)) : 0;
                var informatLength = formats ? BinaryPrimitives.ReadInt16BigEndian(sizes.AsSpan(8)) : 0;
                if (variableNumber < 0 || variableNumber >= variables.Count || new[] { nameLength, labelLength, formatLength, informatLength }.Any(x => x < 0)) throw new InvalidDataException(InvalidDataCode.CannotParseSource);
                var data = ReadExact(nameLength + labelLength + formatLength + informatLength);
                variables[variableNumber] = variables[variableNumber] with
                {
                    Name = Decode(data.AsSpan(0, nameLength)).Trim(), Label = Decode(data.AsSpan(nameLength, labelLength)).Trim(),
                    Format = formats ? Decode(data.AsSpan(nameLength + labelLength, formatLength)).Trim() : variables[variableNumber].Format
                };
            }
            Align();
            header = ReadExact(80);
        }
        if (HeaderName(header) is not ("OBS" or "OBSV8")) throw new InvalidDataException(InvalidDataCode.CannotParseSource, "Missing observation header.");
        observationStart = stream.Position;
        foreach (var variable in variables) Metadata.Add(variable.Name, variable.Type == 1 ? "Num" : "Char", variable.Length, variable.Label, variable.Format, variable.Format + (variable.FormatLength == 0 ? "" : variable.FormatLength.ToString(CultureInfo.InvariantCulture)));
    }
    private void Align()
    {
        var remaining = (80 - stream.Position % 80) % 80;
        if (remaining > 0) ReadExact((int)remaining);
    }
    protected override IReadOnlyList<IDataRecord> ParseRecords(int count)
    {
        var result = new List<IDataRecord>(count);
        byte[]? bytes = null;
        Span<byte> padding = stackalloc byte[80];
        while (result.Count < count)
        {
            var remaining = stream.Length - stream.Position;
            if (remaining == 0) { MarkComplete(); break; }
            if (remaining <= 80)
            {
                var previous = stream.Position;
                var end = padding[..(int)remaining];
                ReadExact(end);
                if (!end.ContainsAnyExcept((byte)32)) { MarkComplete(); break; }
                stream.Position = previous;
            }
            if (remaining < recordSize) throw new InvalidDataException(InvalidDataCode.CannotParseSource, "Truncated observation.");
            bytes ??= new byte[recordSize];
            ReadExact(bytes.AsSpan());
            result.Add(NewRecord(DecodeValues(bytes)));
        }
        return result;
    }
    public int GetObservationCount()
    {
        if (disposed) throw new ObjectDisposedException(nameof(SasTransportDataSource));
        if (observationCount is { } cached) return cached;
        GetVariables();
        // ParseRecords treats a suffix as padding only when it is all spaces AND at most
        // 80 bytes long. Even an entirely blank final block can start inside a real row.
        var length = stream.Length - observationStart;
        if (length < 0) throw new InvalidDataException(InvalidDataCode.CannotParseSource, "Truncated observation.");
        Span<byte> tail = stackalloc byte[(int)Math.Min(length, 80L)];
        var previous = stream.Position;
        try
        {
            stream.Position = stream.Length - tail.Length;
            ReadExact(tail);
        }
        finally { stream.Position = previous; }
        var required = length - tail.Length + (tail.LastIndexOfAnyExcept((byte)32) + 1);
        var rows = required / recordSize + (required % recordSize == 0 ? 0 : 1);
        if (rows > length / recordSize)
            throw new InvalidDataException(InvalidDataCode.CannotParseSource, "Truncated observation.");
        observationCount = checked((int)rows);
        return observationCount.Value;
    }
    /// <summary>Reads one zero-based observation without validating a potentially truncated later row.</summary>
    public IDataRecord? ReadRecordAt(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ObjectDisposedException.ThrowIf(disposed, this);
        GetVariables();
        var offset = checked(observationStart + (long)index * recordSize);
        var remaining = stream.Length - offset;
        if (remaining < recordSize)
        {
            // Distinguish EOF/padding from a truncated observation at or before the requested row.
            GetObservationCount();
            return null;
        }

        var previous = stream.Position;
        try
        {
            stream.Position = offset;
            // Like ParseRecords, only treat an all-space suffix of at most 80 bytes as padding.
            var bytes = ReadExact(remaining <= 80 ? (int)remaining : recordSize);
            if (remaining <= 80 && !bytes.AsSpan().ContainsAnyExcept((byte)32)) return null;
            return DecodeRecordAt(index, bytes.AsSpan(0, recordSize));
        }
        finally { stream.Position = previous; }
    }
    /// <summary>Reads a zero-based range without advancing the sequential cursor or RecordCount.</summary>
    public IReadOnlyList<IDataRecord> ReadRecordsAt(int start, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        var total = GetObservationCount();
        if (count == 0 || start >= total) return [];

        var readCount = Math.Min(count, total - start);
        var previous = stream.Position;
        try
        {
            stream.Position = checked(observationStart + (long)start * recordSize);
            var result = new List<IDataRecord>(readCount);
            var bytes = new byte[recordSize];
            for (var index = 0; index < readCount; index++)
            {
                ReadExact(bytes.AsSpan());
                result.Add(DecodeRecordAt(start + index, bytes));
            }
            return result;
        }
        finally { stream.Position = previous; }
    }
    private IDataRecord DecodeRecordAt(int index, ReadOnlySpan<byte> bytes)
    {
        var physicalRecord = checked(index + 1);
        var details = new DataDetails(physicalRecord) { PhysicalRecord = physicalRecord };
        return new DataRecordImpl(details, Details, DecodeValues(bytes));
    }
    private Dictionary<string, DataEntry> DecodeValues(ReadOnlySpan<byte> bytes)
    {
        var values = new Dictionary<string, DataEntry>(variables.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var variable in variables)
        {
            var cell = bytes.Slice(variable.Offset, variable.Length);
            values.Add(variable.Name, variable.Type == 2 ? Factory.Create(Decode(cell)) : Factory.Create(DecodeIbmNumber(cell, Factory.DecimalCount)));
        }
        return values;
    }
    public static double? DecodeIbmNumber(ReadOnlySpan<byte> bytes, int roundingDigits = 8)
    {
        if (bytes.Length is < 1 or > 8) throw new ArgumentOutOfRangeException(nameof(bytes));
        Span<byte> cell = stackalloc byte[8];
        cell.Clear();
        bytes.CopyTo(cell);
        var fraction = BinaryPrimitives.ReadUInt64BigEndian(cell) & 0x00FFFFFFFFFFFFFFUL;
        if (fraction == 0 && (cell[0] is (byte)'.' or (byte)'_' || cell[0] is >= (byte)'A' and <= (byte)'Z')) return null;
        if (fraction == 0) return 0;
        var value = (cell[0] >= 128 ? -1 : 1) * (fraction / 72057594037927936d) * Math.Pow(16, (cell[0] & 0x7f) - 64);
        return Math.Round(value, roundingDigits, MidpointRounding.AwayFromZero);
    }
    public override IDataSource Replicate() => new SasTransportDataSource(Options, Factory, openStream);
    public override void Dispose() { if (!disposed) { stream.Dispose(); disposed = true; } }
}
