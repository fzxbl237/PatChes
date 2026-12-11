using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Pinnacle21.Validator.Temporal;

public enum CdiscDateTimePrecision { None = -1, Year, Month, Day, Hour, Minute, Second, Nanosecond }

public sealed class CdiscDateTime : IEquatable<CdiscDateTime>
{
    public const string DateRegex = @"(?<year>-|[0-9]{4})(?:-(?<month>-|(?:0[1-9]|1[0-2]))(?:-(?<day>-|(?:0[1-9]|[12][0-9]|3[01])))?)?";
    public const string TimeRegex = @"(?<hour>-|(?:[01][0-9]|2[0-3]))(?::(?<minute>-|[0-5][0-9])(?::(?<second>-|[0-5][0-9])(?:\.(?<fraction>[0-9]+))?(?:(?<utc>Z)|(?<offsethour>[+-](?:[01][0-9]|2[0-3]))(?::?(?<offsetminute>[0-5][0-9]))?)?)?)?";
    private static readonly Regex DatePattern = new(@"\A" + DateRegex + "(?:T" + TimeRegex + @")?\z", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
    private static readonly Regex TimePattern = new(@"\AT?" + TimeRegex + @"\z", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
    private readonly int?[] components;
    private readonly bool[] provided;

    private CdiscDateTime(int?[] components, bool[] provided, bool utc, TimeSpan? offset)
    {
        this.components = (int?[])components.Clone();
        this.provided = (bool[])provided.Clone();
        IsUtc = utc;
        Offset = offset;
        var start = IsDateProvided ? 0 : 3;
        var precision = CdiscDateTimePrecision.None;
        for (var i = start; i < components.Length && components[i] is not null; i++) precision = (CdiscDateTimePrecision)i;
        Precision = precision;
    }

    public CdiscDateTimePrecision Precision { get; }
    public int? Year => components[0];
    public int? Month => components[1];
    public int? DayOfMonth => components[2];
    public int? Hour => components[3];
    public int? Minute => components[4];
    public int? Second => components[5];
    public int? Nanosecond => components[6];
    public bool IsUtc { get; }
    public TimeSpan? Offset { get; }
    public bool IsDateProvided => provided.Take(3).Any(x => x);
    public bool IsTimeProvided => provided.Skip(3).Take(3).Any(x => x);
    public bool IsIncomplete => provided.Where((x, i) => x && components[i] is null).Any();
    public bool IsProvided(CdiscDateTimePrecision precision) => precision >= 0 && provided[(int)precision];
    public bool IsPresent(CdiscDateTimePrecision precision) => precision >= 0 && components[(int)precision] is not null;
    public bool IsComponentIncomplete(CdiscDateTimePrecision precision) => IsProvided(precision) && !IsPresent(precision);
    public static bool IsValidYear(int value) => value is >= 1900 and < 10000;

    // Parsing accepts structurally valid CDISC components; calendar validity is checked on conversion.
    public static CdiscDateTime? Parse(string? text)
    {
        if (text is null) return null;
        var match = DatePattern.Match(text);
        if (!match.Success) match = TimePattern.Match(text);
        if (!match.Success) return null;
        string[] names = ["year", "month", "day", "hour", "minute", "second", "fraction"];
        var components = new int?[7];
        var provided = new bool[7];
        for (var i = 0; i < names.Length; i++)
        {
            var group = match.Groups[names[i]];
            provided[i] = group.Success;
            if (!group.Success || group.Value == "-") continue;
            var value = group.Value;
            if (i == 6) value = value[..Math.Min(9, value.Length)].PadRight(9, '0');
            components[i] = int.Parse(value, CultureInfo.InvariantCulture);
        }
        if (components[0] is int year && !IsValidYear(year)) return null;
        TimeSpan? offset = null;
        if (match.Groups["offsethour"].Success)
        {
            var hours = int.Parse(match.Groups["offsethour"].Value, CultureInfo.InvariantCulture);
            var minutes = match.Groups["offsetminute"].Success ? int.Parse(match.Groups["offsetminute"].Value, CultureInfo.InvariantCulture) : 0;
            var sign = match.Groups["offsethour"].Value[0] == '-' ? -1 : 1;
            offset = TimeSpan.FromMinutes(sign * (Math.Abs(hours) * 60 + minutes));
        }
        return new CdiscDateTime(components, provided, match.Groups["utc"].Success, offset);
    }

    public DateOnly? ToDateOnly(bool applyDefaults = false, bool allowIncomplete = false)
    {
        if (!IsDateProvided || IsIncomplete && !allowIncomplete) return null;
        if (!applyDefaults && (Year is null || Month is null || DayOfMonth is null)) return null;
        try { return new DateOnly(Year ?? 1, Month ?? 1, DayOfMonth ?? 1); }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    public TimeOnly? ToTimeOnly(bool applyDefaults = false, bool allowIncomplete = false)
    {
        if (!IsTimeProvided || IsIncomplete && !allowIncomplete) return null;
        if (!applyDefaults && (Hour is null || Minute is null || Second is null)) return null;
        try { return new TimeOnly(Hour ?? 0, Minute ?? 0, Second ?? 0).Add(TimeSpan.FromTicks((Nanosecond ?? 0) / 100)); }
        catch (ArgumentOutOfRangeException) { return null; }
    }

    public DateTimeOffset? ToDateTimeOffset(bool applyDefaults = false, bool allowIncomplete = false)
    {
        var date = ToDateOnly(applyDefaults, allowIncomplete);
        if (date is null) return null;
        var time = IsTimeProvided ? ToTimeOnly(applyDefaults, allowIncomplete) : TimeOnly.MinValue;
        if (time is null) return null;
        try { return new DateTimeOffset(date.Value.ToDateTime(time.Value), IsUtc ? TimeSpan.Zero : Offset ?? TimeSpan.Zero); }
        catch (ArgumentException) { return null; }
    }

    public static CdiscDateTime From(DateOnly date) => Parse(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))!;
    public static CdiscDateTime From(TimeOnly time) => Parse(time.ToString("HH:mm:ss.fffffff", CultureInfo.InvariantCulture))!;
    public static CdiscDateTime From(DateTimeOffset date) => Parse(date.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffffzzz", CultureInfo.InvariantCulture))!;

    public override string ToString()
    {
        var result = new StringBuilder();
        for (var i = 0; i < 7; i++)
        {
            if (!provided[i]) continue;
            if (i is 1 or 2) result.Append('-');
            else if (i == 3 && IsDateProvided) result.Append('T');
            else if (i is 4 or 5) result.Append(':');
            else if (i == 6) result.Append('.');
            var value = components[i]?.ToString(i == 0 ? "D4" : i == 6 ? "D9" : "D2", CultureInfo.InvariantCulture) ?? "-";
            result.Append(i == 6 ? value.TrimEnd('0') is { Length: > 0 } fraction ? fraction : "0" : value);
        }
        if (IsUtc) result.Append('Z');
        else if (Offset is TimeSpan offset)
        {
            result.Append(offset < TimeSpan.Zero ? '-' : '+');
            result.Append(((int)Math.Abs(offset.TotalHours)).ToString("D2", CultureInfo.InvariantCulture));
            result.Append(':').Append(Math.Abs(offset.Minutes).ToString("D2", CultureInfo.InvariantCulture));
        }
        return result.ToString();
    }

    public bool Equals(CdiscDateTime? other) => other is not null && components.SequenceEqual(other.components) && provided.SequenceEqual(other.provided) && IsUtc == other.IsUtc && Offset == other.Offset;
    public override bool Equals(object? obj) => obj is CdiscDateTime other && Equals(other);
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(ToString());
}
