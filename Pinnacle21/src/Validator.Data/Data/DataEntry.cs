using System.Globalization;
using System.Text.RegularExpressions;
using Pinnacle21.Validator.Api.Model;
using Pinnacle21.Validator.Temporal;

namespace Pinnacle21.Validator.Data;

public enum DataType { Date, DateTime, Duration, Float, Integer, Text, Time, Null }

public sealed class DataEntry : IComparable<DataEntry>, IEquatable<DataEntry>
{
    public static readonly DataEntry NullEntry = new(DataType.Null, null, "", null);
    private readonly string text;
    internal DataEntry(DataType type, object? value, string text, CdiscDateTime? temporal)
    {
        DataType = type;
        Value = value;
        this.text = text;
        TemporalValue = temporal;
    }
    public DataType DataType { get; }
    public object? Value { get; }
    public decimal? NumericValue => Value is decimal number ? number : null;
    public CdiscDateTime? TemporalValue { get; }
    public bool HasValue => DataType != DataType.Null;
    public bool IsNumeric => DataType is DataType.Integer or DataType.Float;
    public bool IsDate => DataType is DataType.Date or DataType.DateTime;
    private int SortOrder => !HasValue ? 1 : IsNumeric ? 2 : IsDate ? 3 : 4;

    public int CompareToAny(object? value, bool caseSensitive = true)
    {
        var rhs = value as DataEntry ?? new DataEntryFactory().Create(value);
        if (!HasValue || !rhs.HasValue) return HasValue.CompareTo(rhs.HasValue);
        if (IsNumeric && rhs.IsNumeric) return NumericValue!.Value.CompareTo(rhs.NumericValue!.Value);
        var comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var lhsDate = IsDate || DataType == DataType.Integer && text.Length == 4;
        var rhsDate = rhs.IsDate || rhs.DataType == DataType.Integer && rhs.text.Length == 4;
        if (lhsDate && rhsDate && (text.StartsWith(rhs.text, StringComparison.Ordinal) || rhs.text.StartsWith(text, StringComparison.Ordinal))) return 0;
        return string.Compare(text, rhs.text, comparison);
    }

    public int CompareTo(DataEntry? other)
    {
        if (other is null) return 1;
        if (SortOrder != other.SortOrder) return SortOrder.CompareTo(other.SortOrder);
        if (!HasValue) return 0;
        return IsNumeric ? NumericValue!.Value.CompareTo(other.NumericValue!.Value) : string.CompareOrdinal(text, other.text);
    }
    public DataEntry CreateTextDataEntry(Func<string, string>? mapper = null) => !HasValue ? this : new(DataType.Text, mapper?.Invoke(text) ?? text, mapper?.Invoke(text) ?? text, null);
    public bool Equals(DataEntry? other) => other is not null && CompareTo(other) == 0;
    public override bool Equals(object? obj) => obj is DataEntry other && Equals(other);
    public override int GetHashCode() => !HasValue ? 0 : IsNumeric ? NumericValue!.Value.GetHashCode() : HashCode.Combine(SortOrder, StringComparer.Ordinal.GetHashCode(text));
    public override string ToString() => text;
}

public sealed class DataEntryFactory
{
    private static readonly Regex Numeric = new(@"\A[+-]?(?:[0-9]+(?:\.[0-9]+)?|\.[0-9]+)\z", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
    public DataEntryFactory(ValidationOptions? options = null)
    {
        DecimalCount = int.TryParse(options?.GetProperty("Engine.RoundingDigits"), out var count) ? count : 8;
        if (DecimalCount is < 2 or > 28) throw new ArgumentOutOfRangeException(nameof(options), "Engine.RoundingDigits must be between 2 and 28 for System.Decimal.");
    }
    public int DecimalCount { get; }
    public int ComparisonDigits => DecimalCount - 2;

    public DataEntry Create(object? value)
    {
        if (value is null) return DataEntry.NullEntry;
        if (value is DataEntry entry) return entry;
        if (value is string text) return CreateString(text);
        if (value is CdiscDateTime temporal) return CreateString(temporal.ToString());
        if (value is DateOnly date) return CreateString(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        if (value is DateTimeOffset timestamp) return CreateString(timestamp.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffffzzz", CultureInfo.InvariantCulture));
        if (value is sbyte or byte or short or ushort or int or uint or long or ulong or decimal or float or double)
        {
            decimal number;
            try { number = Convert.ToDecimal(value, CultureInfo.InvariantCulture); }
            catch (OverflowException ex) { throw new ArgumentOutOfRangeException(nameof(value), value, ex.Message); }
            var floating = decimal.Truncate(number) != number;
            var original = value is double or float ? decimal.Round(number, DecimalCount, MidpointRounding.ToEven) : number;
            var display = original.ToString("0.############################", CultureInfo.InvariantCulture);
            return new DataEntry(floating ? DataType.Float : DataType.Integer, floating ? decimal.Round(number, ComparisonDigits, MidpointRounding.AwayFromZero) : number, display, null);
        }
        throw new ArgumentException($"Cannot create a DataEntry from {value.GetType().FullName}.", nameof(value));
    }

    private DataEntry CreateString(string text)
    {
        text = text.TrimEnd(' ');
        if (text.Length == 0) return DataEntry.NullEntry;
        if (Numeric.IsMatch(text))
        {
            if (!decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number))
                throw new ArgumentOutOfRangeException(nameof(text), text, "Numeric value exceeds System.Decimal precision/range.");
            var floating = text.Contains('.');
            return new DataEntry(floating ? DataType.Float : DataType.Integer, floating ? decimal.Round(number, ComparisonDigits, MidpointRounding.AwayFromZero) : number, text, null);
        }
        var date = text[0] is >= '0' and <= '9' or '-' or '+' or '.' ? CdiscDateTime.Parse(text) : null;
        return new DataEntry(date is null ? DataType.Text : DataType.DateTime, text, text, date);
    }
}
