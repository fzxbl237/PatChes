using System.Globalization;

namespace Pinnacle21.Define;

internal static class JavaText
{
    public static bool IsWhitespace(char c) =>
        c is ' ' or '\t' or '\n' or '\u000B' or '\f' or '\r' or (>= '\u001C' and <= '\u001F')
        || (char.GetUnicodeCategory(c) is UnicodeCategory.SpaceSeparator or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
            && c is not ('\u00A0' or '\u2007' or '\u202F'));

    public static string? TrimToNull(string? value) => Trim(value) is { Length: > 0 } trimmed ? trimmed : null;

    public static string? StripToNull(string? value)
    {
        if (value is null) return null;
        var start = 0;
        var end = value.Length;
        while (start < end && IsWhitespace(value[start])) start++;
        while (end > start && IsWhitespace(value[end - 1])) end--;
        return start == end ? null : value[start..end];
    }

    public static string? Trim(string? value)
    {
        if (value is null) return null;
        var start = 0;
        var end = value.Length;
        while (start < end && value[start] <= ' ') start++;
        while (end > start && value[end - 1] <= ' ') end--;
        return value[start..end];
    }

    public static bool TryParseInteger(string? value, out int result)
    {
        result = 0;
        if (string.IsNullOrEmpty(value)) return false;
        var index = value[0] is '+' or '-' ? 1 : 0;
        if (index == value.Length) return false;
        var negative = value[0] == '-';
        var limit = negative ? int.MinValue : -int.MaxValue;
        var accumulated = 0;
        for (; index < value.Length; index++)
        {
            var character = value[index];
            if (char.GetUnicodeCategory(character) != UnicodeCategory.DecimalDigitNumber) return false;
            var digit = (int)char.GetNumericValue(character);
            if (accumulated < limit / 10) return false;
            accumulated *= 10;
            if (accumulated < limit + digit) return false;
            accumulated -= digit;
        }
        result = negative ? accumulated : -accumulated;
        return true;
    }

    public static bool IsCreatableNumber(string value)
    {
        if (value.Length == 0) return false;
        var start = value[0] is '+' or '-' ? 1 : 0;
        if (start == value.Length) return false;
        if (value.Length > start + 1 && value[start] == '0' && !value.Contains('.'))
        {
            if (value[start + 1] is 'x' or 'X')
            {
                if (value.Length == start + 2) return false;
                for (var index = start + 2; index < value.Length; index++)
                    if (value[index] is not (>= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F')) return false;
                return true;
            }
            if (char.IsDigit(value[start + 1]))
            {
                for (var index = start + 1; index < value.Length; index++)
                    if (value[index] is not (>= '0' and <= '7')) return false;
                return true;
            }
        }

        var hasExponent = false;
        var hasDecimal = false;
        var allowSign = false;
        var foundDigit = false;
        var last = value.Length - 1;
        var position = start;
        while (position < last || position < last + 1 && allowSign && !foundDigit)
        {
            var character = value[position];
            if (character is >= '0' and <= '9') { foundDigit = true; allowSign = false; }
            else if (character == '.')
            {
                if (hasDecimal || hasExponent) return false;
                hasDecimal = true;
            }
            else if (character is 'e' or 'E')
            {
                if (hasExponent || !foundDigit) return false;
                hasExponent = true;
                allowSign = true;
            }
            else if (character is '+' or '-')
            {
                if (!allowSign) return false;
                allowSign = false;
                foundDigit = false;
            }
            else return false;
            position++;
        }
        if (position < value.Length)
        {
            var character = value[position];
            if (character is >= '0' and <= '9') return true;
            if (character is 'e' or 'E') return false;
            if (character == '.') return !hasDecimal && !hasExponent && foundDigit;
            if (!allowSign && character is 'd' or 'D' or 'f' or 'F') return foundDigit;
            if (character is 'l' or 'L') return foundDigit && !hasExponent && !hasDecimal;
            return false;
        }
        return !allowSign && foundDigit;
    }

    public static bool IsBlank(string? value) => value is null || value.All(IsWhitespace);
    public static string DefaultString(string? value) => value ?? "";

    public static bool EqualsIgnoreCase(string? left, string? right)
    {
        if (left is null || right is null) return false;
        return EqualsIgnoreCase(left.AsSpan(), right.AsSpan());
    }

    public static int CompareIgnoreCase(string left, string right)
    {
        for (var index = 0; index < Math.Min(left.Length, right.Length); index++)
        {
            var first = left[index];
            var second = right[index];
            if (first == second) continue;
            first = Upper(first);
            second = Upper(second);
            if (first == second) continue;
            first = Lower(first);
            second = Lower(second);
            if (first != second) return first - second;
        }
        return left.Length - right.Length;
    }

    public static bool ContainsIgnoreCase(string? value, string? other)
    {
        if (value is null || other is null) return false;
        if (other.Length == 0) return true;
        if (other.Length > value.Length) return false;
        var span = value.AsSpan();
        var target = other.AsSpan();
        for (var index = 0; index <= span.Length - target.Length; index++)
            if (EqualsIgnoreCase(span.Slice(index, target.Length), target)) return true;
        return false;
    }

    public static bool EndsWithIgnoreCase(string? value, string suffix) =>
        value is not null && value.Length >= suffix.Length && EqualsIgnoreCase(value.AsSpan(value.Length - suffix.Length), suffix.AsSpan());

    private static bool EqualsIgnoreCase(ReadOnlySpan<char> left, ReadOnlySpan<char> right)
    {
        if (left.Length != right.Length) return false;
        for (var index = 0; index < left.Length; index++)
        {
            var first = left[index];
            var second = right[index];
            if (first == second) continue;
            var upperFirst = Upper(first);
            var upperSecond = Upper(second);
            if (upperFirst == upperSecond) continue;
            if (Lower(upperFirst) == Lower(upperSecond)) continue;
            return false;
        }
        return true;
    }

    private static char Upper(char value) => JavaCase.Map.TryGetValue(value, out var mapped) ? mapped.Upper : char.ToUpperInvariant(value);
    private static char Lower(char value) => JavaCase.Map.TryGetValue(value, out var mapped) ? mapped.Lower : char.ToLowerInvariant(value);
}
