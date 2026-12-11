namespace Pinnacle21.Define.Parsers.Xml.Util;

public static class ParserUtils
{
    public static string SubstringWithPrefix(string prefix, string? value) => value is null ? "" : prefix is null ? throw new NullReferenceException() : value.StartsWith(prefix, StringComparison.Ordinal) ? value[prefix.Length..] : value;
    public static string XPathLiteral(string? value)
    {
        if (value is null) return "";
        if (!value.Contains('\'')) return "'" + value + "'";
        if (!value.Contains('"')) return "\"" + value + "\"";
        var parts = value.Split('"', StringSplitOptions.None).ToList();
        while (parts.Count > 0 && parts[^1].Length == 0) parts.RemoveAt(parts.Count - 1);
        var builder = new System.Text.StringBuilder("concat(");
        for (var index = 0; index < parts.Count; index++)
        {
            var needComma = index > 0;
            if (parts[index].Length != 0)
            {
                if (index > 0) builder.Append(", ");
                builder.Append('"').Append(parts[index]).Append('"');
                needComma = true;
            }
            if (index < parts.Count - 1)
            {
                if (needComma) builder.Append(", ");
                builder.Append("'\"'");
            }
        }
        if (value.EndsWith('"')) builder.Append(", '\"'");
        builder.Append(')');
        return builder.ToString();
    }
    public static string? AggregatePages(string? pages, string? firstPage, string? lastPage)
    {
        if (!JavaText.IsBlank(pages)) return pages;
        if (!JavaText.IsBlank(firstPage) && !JavaText.IsBlank(lastPage)) return firstPage + " - " + lastPage;
        if (!JavaText.IsBlank(firstPage)) return firstPage;
        var trimmed = JavaText.Trim(lastPage);
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }
}
