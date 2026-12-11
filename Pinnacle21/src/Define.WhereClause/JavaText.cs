using System.Globalization;
using System.Text;

namespace Pinnacle21.Define;

internal static class JavaText
{
    // Java \b after a word character. Not ASCII \w: letters, decimal digits, '_', and non-spacing marks continue the word.
    internal static readonly string WordBoundary = BuildWordBoundary();

    internal static string AsciiIgnoreCase(string upper)
    {
        var builder = new StringBuilder(upper.Length * 4);
        foreach (var c in upper)
        {
            if (c is >= 'A' and <= 'Z') builder.Append('[').Append(c).Append((char)(c + 32)).Append(']');
            else builder.Append(c);
        }
        return builder.ToString();
    }

    private static string BuildWordBoundary()
    {
        var bmp = new StringBuilder("(?!(?:[");
        var supplemental = new StringBuilder();
        var ranges = JavaWordContinuation.Ranges;
        for (var i = 0; i < ranges.Length; i += 2)
        {
            var start = ranges[i];
            var end = ranges[i + 1];
            if (end <= 0xFFFF) AppendBmp(bmp, start, end);
            else AppendSupplemental(supplemental, start, end);
        }
        bmp.Append(']');
        if (supplemental.Length > 0) bmp.Append('|').Append(supplemental);
        bmp.Append("))");
        return bmp.ToString();
    }

    private static void AppendBmp(StringBuilder builder, int start, int end)
    {
        builder.Append("\\u").Append(start.ToString("X4"));
        if (end != start) builder.Append("-\\u").Append(end.ToString("X4"));
    }

    private static void AppendSupplemental(StringBuilder builder, int start, int end)
    {
        var cursor = start;
        while (cursor <= end)
        {
            var blockEnd = Math.Min(end, cursor | 0x3FF);
            if (builder.Length > 0) builder.Append('|');
            var high = 0xD800 + ((cursor - 0x10000) >> 10);
            var lowStart = 0xDC00 + ((cursor - 0x10000) & 0x3FF);
            var lowEnd = 0xDC00 + ((blockEnd - 0x10000) & 0x3FF);
            builder.Append("\\u").Append(high.ToString("X4"));
            if (lowStart == lowEnd) builder.Append("\\u").Append(lowStart.ToString("X4"));
            else builder.Append("[\\u").Append(lowStart.ToString("X4")).Append("-\\u").Append(lowEnd.ToString("X4")).Append(']');
            cursor = blockEnd + 1;
        }
    }

    public static bool IsWhitespace(char c) =>
        c is ' ' or '\t' or '\n' or '\u000B' or '\f' or '\r' or (>= '\u001C' and <= '\u001F')
        || (char.GetUnicodeCategory(c) is UnicodeCategory.SpaceSeparator or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
            && c is not ('\u00A0' or '\u2007' or '\u202F'));

    public static bool IsBlank(string? value)
    {
        if (string.IsNullOrEmpty(value)) return true;
        foreach (var c in value)
        {
            if (!IsWhitespace(c)) return false;
        }
        return true;
    }

    public static bool ContainsWhitespace(string value)
    {
        foreach (var c in value)
        {
            if (IsWhitespace(c)) return true;
        }
        return false;
    }

    public static string StripEnd(string value)
    {
        var end = value.Length;
        while (end > 0 && IsWhitespace(value[end - 1])) end--;
        return end == value.Length ? value : value[..end];
    }

    public static string? TrimToNull(string? value)
    {
        if (value is null) return null;
        var start = 0;
        var end = value.Length;
        while (start < end && value[start] <= ' ') start++;
        while (end > start && value[end - 1] <= ' ') end--;
        return start == end ? null : value[start..end];
    }

    public static string Trim(string value)
    {
        var start = 0;
        var end = value.Length;
        while (start < end && value[start] <= ' ') start++;
        while (end > start && value[end - 1] <= ' ') end--;
        return value[start..end];
    }

    public static string DefaultString(string? value) => value ?? "";

    public static string Unwrap(string value, char wrap)
    {
        if (value.Length <= 1) return value;
        return value[0] == wrap && value[^1] == wrap ? value[1..^1] : value;
    }

    public static string RepeatReplace(string value, string oldValue, string newValue) =>
        value.Replace(oldValue, newValue, StringComparison.Ordinal);

    public static bool EqualsAny(string value, params string[] candidates) =>
        candidates.Any(candidate => string.Equals(value, candidate, StringComparison.Ordinal));

    public static bool EqualsIgnoreCase(string? left, string? right)
    {
        if (left is null || right is null || left.Length != right.Length) return false;
        for (var index = 0; index < left.Length; index++)
            if (Fold(left[index]) != Fold(right[index])) return false;
        return true;
    }

    public static bool EqualsAnyIgnoreCase(string? value, params string[] candidates) =>
        candidates.Any(candidate => EqualsIgnoreCase(value, candidate));

    private static char Fold(char value) => value switch
    {
        '\u0130' or '\u0131' => 'I',
        '\u212A' => 'K',
        '\u017F' => 'S',
        _ => char.ToUpperInvariant(value)
    };
}
