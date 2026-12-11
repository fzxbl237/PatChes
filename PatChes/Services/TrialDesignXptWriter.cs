using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace PatChes.Services;

public static class TrialDesignXptWriter
{
    private const int HeaderSize = 80;
    private const int NameStringSize = 140;
    private const int MaximumCharacterBytes = 200;
    private const string DatasetLabel = "Trial Summary";
    private static readonly Encoding StrictAscii = Encoding.GetEncoding(
        Encoding.ASCII.CodePage,
        EncoderFallback.ExceptionFallback,
        DecoderFallback.ExceptionFallback);

    private static readonly ColumnDefinition[] ColumnDefinitions =
    [
        new("STUDYID", "Study Identifier"),
        new("DOMAIN", "Domain Abbreviation"),
        new("TSSEQ", "Sequence Number", IsNumeric: true),
        new("TSGRPID", "Group ID"),
        new("TSPARMCD", "Trial Summary Parameter Short Name"),
        new("TSPARM", "Trial Summary Parameter"),
        new("TSVAL", "Parameter Value"),
        new("TSVAL1", "Parameter Value 1"),
        new("TSVAL2", "Parameter Value 2"),
        new("TSVAL3", "Parameter Value 3"),
        new("TSVAL4", "Parameter Value 4"),
        new("TSVAL5", "Parameter Value 5"),
        new("TSVAL6", "Parameter Value 6"),
        new("TSVAL7", "Parameter Value 7"),
        new("TSVAL8", "Parameter Value 8"),
        new("TSVAL9", "Parameter Value 9"),
        new("TSVAL10", "Parameter Value 10"),
        new("TSVALNF", "Parameter Value Null Flavor"),
        new("TSVALCD", "Parameter Value Code"),
        new("TSVCDREF", "Name of the Reference Terminology"),
        new("TSVCDVER", "Version of the Reference Terminology"),
        new("TSSTDTC", "Trial Summary Start Date/Time"),
        new("TSENDTC", "Trial Summary End Date/Time"),
        new("TSDUR", "Trial Summary Duration"),
        new("TSDY", "Study Day"),
        new("VISITNUM", "Visit Number"),
        new("VISIT", "Visit Name"),
        new("EPOCH", "Epoch")
    ];

    private static readonly IReadOnlyDictionary<string, ColumnDefinition> DefinitionsByName =
        ColumnDefinitions.ToDictionary(definition => definition.Name, StringComparer.Ordinal);

    public static byte[] Write(IReadOnlyList<IReadOnlyDictionary<string, string>> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);

        var validatedRows = ValidateRows(rows);
        var columns = GetColumns(validatedRows);
        var widths = GetCharacterWidths(columns, validatedRows);
        var timestamp = DateTime.UtcNow.ToString("ddMMMyy:HH:mm:ss", CultureInfo.InvariantCulture).ToUpperInvariant();

        using var output = new MemoryStream();
        WriteHeader(output, "LIBRARY");
        WriteBlock(output, "SAS     SAS     SASLIB".PadRight(64) + timestamp);
        WriteBlock(output, timestamp);
        WriteHeader(output, "MEMBER");
        WriteHeader(output, "DSCRPTR");
        WriteBlock(output, "SAS     TS      SASDATA".PadRight(64) + timestamp);
        WriteBlock(output, timestamp.PadRight(32) + DatasetLabel);
        WriteHeader(output, "NAMESTR", columns.Count);

        var offset = 0;
        for (var index = 0; index < columns.Count; index++)
        {
            var column = columns[index];
            var length = column.IsNumeric ? 8 : widths[column.Name];
            WriteNameString(output, column, length, offset, index + 1);
            offset += length;
        }

        PadToHeaderBoundary(output);
        WriteHeader(output, "OBS");

        foreach (var row in validatedRows)
        {
            foreach (var column in columns)
            {
                if (column.IsNumeric)
                {
                    output.Write(row.SequenceBytes);
                    continue;
                }

                var value = row.Values.GetValueOrDefault(column.Name) ?? [];
                output.Write(value);
                for (var padding = value.Length; padding < widths[column.Name]; padding++)
                    output.WriteByte((byte)' ');
            }
        }

        PadToHeaderBoundary(output);
        return output.ToArray();
    }

    private static List<ValidatedRow> ValidateRows(
        IReadOnlyList<IReadOnlyDictionary<string, string>> rows)
    {
        var validatedRows = new List<ValidatedRow>(rows.Count);
        var sequencesByStudy = new Dictionary<string, HashSet<(string Parameter, long Sequence)>>(StringComparer.Ordinal);

        for (var index = 0; index < rows.Count; index++)
        {
            var rowNumber = index + 1;
            var row = rows[index];
            if (row is null)
                throw RowError(rowNumber, "<row>", "must not be null.");

            foreach (var field in row.Keys)
            {
                if (field is null || !DefinitionsByName.ContainsKey(field))
                    throw RowError(rowNumber, field ?? "<null>", "is not a supported uppercase TS field.");
            }

            var encodedValues = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (var field in row.Keys)
            {
                var definition = DefinitionsByName[field];
                if (definition.IsNumeric)
                    continue;

                var value = GetValue(row, field);
                byte[] encoded;
                try
                {
                    encoded = StrictAscii.GetBytes(value);
                }
                catch (EncoderFallbackException exception)
                {
                    throw RowError(rowNumber, field, "must contain English ASCII characters only.", exception);
                }

                if (encoded.Length > MaximumCharacterBytes)
                    throw RowError(rowNumber, field, $"exceeds the {MaximumCharacterBytes}-byte character limit.");
                if (field == "TSPARMCD" && encoded.Length > 8)
                    throw RowError(rowNumber, field, "must be no longer than 8 ASCII bytes.");

                encodedValues.Add(field, encoded);
            }

            var studyId = RequiredText(row, rowNumber, "STUDYID");
            var domain = RequiredText(row, rowNumber, "DOMAIN");
            if (!string.Equals(domain, "TS", StringComparison.Ordinal))
                throw RowError(rowNumber, "DOMAIN", "must equal 'TS'.");

            var sequenceText = RequiredText(row, rowNumber, "TSSEQ");
            if (!long.TryParse(sequenceText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sequence) ||
                sequence is <= 0 or > 9_007_199_254_740_992L)
            {
                throw RowError(rowNumber, "TSSEQ", "must be a positive integer no greater than 9007199254740992.");
            }

            // The TS key is STUDYID + TSPARMCD + TSSEQ. Right-hand spaces are XPORT padding.
            studyId = studyId.TrimEnd(' ');
            var parameter = RequiredText(row, rowNumber, "TSPARMCD").TrimEnd(' ');
            if (!sequencesByStudy.TryGetValue(studyId, out var studySequences))
            {
                studySequences = [];
                sequencesByStudy.Add(studyId, studySequences);
            }
            if (!studySequences.Add((parameter, sequence)))
                throw RowError(rowNumber, "TSSEQ", "duplicates another sequence number for the same STUDYID and TSPARMCD.");
            _ = RequiredText(row, rowNumber, "TSPARM");

            var hasValue = !string.IsNullOrWhiteSpace(GetValue(row, "TSVAL"));
            var hasNullFlavor = !string.IsNullOrWhiteSpace(GetValue(row, "TSVALNF"));
            if (hasValue == hasNullFlavor)
                throw RowError(rowNumber, "TSVAL/TSVALNF", "exactly one of TSVAL or TSVALNF must be populated.");

            var sequenceBytes = EncodeIbmNumber((double)sequence, rowNumber);
            validatedRows.Add(new ValidatedRow(encodedValues, sequenceBytes));
        }

        return validatedRows;
    }

    private static string RequiredText(
        IReadOnlyDictionary<string, string> row,
        int rowNumber,
        string field)
    {
        var value = GetValue(row, field);
        if (string.IsNullOrWhiteSpace(value))
            throw RowError(rowNumber, field, "is required and must not be blank.");
        return value;
    }

    private static string GetValue(IReadOnlyDictionary<string, string> row, string field)
    {
        return row.TryGetValue(field, out var value) ? value ?? string.Empty : string.Empty;
    }

    private static List<ColumnDefinition> GetColumns(IReadOnlyList<ValidatedRow> rows)
    {
        var included = new HashSet<string>(StringComparer.Ordinal)
        {
            "STUDYID", "DOMAIN", "TSSEQ", "TSPARMCD", "TSPARM", "TSVAL"
        };
        foreach (var row in rows)
        {
            foreach (var field in row.Values.Keys)
                included.Add(field);
        }

        return ColumnDefinitions.Where(column => included.Contains(column.Name)).ToList();
    }

    private static Dictionary<string, int> GetCharacterWidths(
        IReadOnlyList<ColumnDefinition> columns,
        IReadOnlyList<ValidatedRow> rows)
    {
        var widths = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var column in columns.Where(column => !column.IsNumeric))
        {
            widths.Add(column.Name, Math.Max(1, rows.Count == 0
                ? 0
                : rows.Max(row => row.Values.GetValueOrDefault(column.Name)?.Length ?? 0)));
        }
        return widths;
    }

    private static byte[] EncodeIbmNumber(double value, int rowNumber)
    {
        var exponent = (int)Math.Floor(Math.Log(value, 16)) + 1;
        var mantissa = Math.ScaleB(value, 56 - (4 * exponent));
        while (mantissa >= 72057594037927936d)
        {
            exponent++;
            mantissa = Math.ScaleB(mantissa, -4);
        }
        while (mantissa < 4503599627370496d)
        {
            exponent--;
            mantissa = Math.ScaleB(mantissa, 4);
        }

        var exponentByte = exponent + 64;
        if (exponentByte is < 0 or > 127 || !double.IsFinite(mantissa) || mantissa < 0)
            throw RowError(rowNumber, "TSSEQ", "is outside the representable SAS XPORT numeric range.");

        var fraction = (ulong)Math.Round(mantissa, MidpointRounding.ToEven);
        if (fraction >= 72057594037927936UL)
        {
            exponentByte++;
            fraction >>= 4;
        }
        if (exponentByte is < 0 or > 127 || fraction == 0)
            throw RowError(rowNumber, "TSSEQ", "is outside the representable SAS XPORT numeric range.");

        var bytes = new byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, ((ulong)exponentByte << 56) | fraction);
        return bytes;
    }

    private static void WriteNameString(
        Stream output,
        ColumnDefinition column,
        int length,
        int offset,
        int order)
    {
        var definition = new byte[NameStringSize];
        BinaryPrimitives.WriteInt16BigEndian(definition, column.IsNumeric ? (short)1 : (short)2);
        BinaryPrimitives.WriteInt16BigEndian(definition.AsSpan(4), checked((short)length));
        BinaryPrimitives.WriteInt16BigEndian(definition.AsSpan(6), checked((short)order));
        WriteAscii(column.Name, definition.AsSpan(8, 8));
        WriteAscii(column.Label, definition.AsSpan(16, 40));
        definition.AsSpan(56, 8).Fill((byte)' ');
        definition.AsSpan(72, 8).Fill((byte)' ');
        BinaryPrimitives.WriteInt32BigEndian(definition.AsSpan(84), offset);
        output.Write(definition);
    }

    private static void WriteHeader(Stream output, string name, int? variableCount = null)
    {
        var header = new byte[HeaderSize];
        Array.Fill(header, (byte)' ');
        WriteAscii("HEADER RECORD*******", header.AsSpan(0, 20));
        WriteAscii(name.PadRight(8), header.AsSpan(20, 8));
        WriteAscii("HEADER RECORD!!!!!!!", header.AsSpan(28, 20));
        header.AsSpan(48, 30).Fill((byte)'0');
        if (name == "MEMBER")
        {
            WriteAscii("160", header.AsSpan(65, 3));
            WriteAscii("140", header.AsSpan(75, 3));
        }
        if (variableCount is not null)
            WriteAscii(variableCount.Value.ToString("D4", CultureInfo.InvariantCulture), header.AsSpan(54, 4));
        output.Write(header);
    }

    private static void WriteBlock(Stream output, string text)
    {
        var bytes = StrictAscii.GetBytes(text);
        if (bytes.Length > HeaderSize)
            throw new InvalidOperationException("SAS XPORT header block exceeds 80 bytes.");

        output.Write(bytes);
        for (var padding = bytes.Length; padding < HeaderSize; padding++)
            output.WriteByte((byte)' ');
    }

    private static void WriteAscii(string text, Span<byte> destination)
    {
        var bytes = StrictAscii.GetBytes(text);
        if (bytes.Length > destination.Length)
            throw new InvalidOperationException($"SAS XPORT metadata value '{text}' exceeds its fixed-width field.");
        bytes.CopyTo(destination);
        destination[bytes.Length..].Fill((byte)' ');
    }

    private static void PadToHeaderBoundary(Stream output)
    {
        while (output.Position % HeaderSize != 0)
            output.WriteByte((byte)' ');
    }

    private static ArgumentException RowError(
        int rowNumber,
        string field,
        string message,
        Exception? innerException = null)
    {
        return new ArgumentException($"Row {rowNumber}, field {field}: {message}", "rows", innerException);
    }

    private sealed record ColumnDefinition(string Name, string Label, bool IsNumeric = false);
    private sealed record ValidatedRow(IReadOnlyDictionary<string, byte[]> Values, byte[] SequenceBytes);
}
