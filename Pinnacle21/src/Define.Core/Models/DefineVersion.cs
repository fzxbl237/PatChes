namespace Pinnacle21.Define.Models;

public sealed class DefineVersion : IComparable<DefineVersion>
{
    public static readonly IComparer<DefineVersion> Comparer = Comparer<DefineVersion>.Create((left, right) => left.CompareTo(right));
    public static readonly IComparer<DefineVersion> CaseInsensitiveComparer = Comparer<DefineVersion>.Create(CompareIgnoreCase);

    public DefineVersion() : this(0, 0) { }
    public DefineVersion(int major) : this(major, null) { }
    public DefineVersion(int major, string? suffix)
    {
        CheckNonNegative(major, "major");
        Major = major;
        Minor = Build = Revision = -1;
        Suffix = JavaText.Trim(suffix) is { Length: > 0 } trimmed ? trimmed : null;
    }
    public DefineVersion(int major, int minor) : this(major, minor, null) { }
    public DefineVersion(int major, int minor, string? suffix)
    {
        CheckNonNegative(major, "major");
        CheckNonNegative(minor, "minor");
        Major = major;
        Minor = minor;
        Build = Revision = -1;
        Suffix = JavaText.Trim(suffix) is { Length: > 0 } trimmed ? trimmed : null;
    }
    public DefineVersion(int major, int minor, int build) : this(major, minor, build, null) { }
    public DefineVersion(int major, int minor, int build, string? suffix)
    {
        CheckNonNegative(major, "major");
        CheckNonNegative(minor, "minor");
        CheckNonNegative(build, "build");
        Major = major;
        Minor = minor;
        Build = build;
        Revision = -1;
        Suffix = JavaText.Trim(suffix) is { Length: > 0 } trimmed ? trimmed : null;
    }
    public DefineVersion(int major, int minor, int build, int revision) : this(major, minor, build, revision, null) { }
    public DefineVersion(int major, int minor, int build, int revision, string? suffix)
    {
        CheckNonNegative(major, "major");
        CheckNonNegative(minor, "minor");
        CheckNonNegative(build, "build");
        CheckNonNegative(revision, "revision");
        Major = major;
        Minor = minor;
        Build = build;
        Revision = revision;
        Suffix = JavaText.Trim(suffix) is { Length: > 0 } trimmed ? trimmed : null;
    }

    public int Major { get; }
    public int Minor { get; }
    public int Build { get; }
    public int Revision { get; }
    public string? Suffix { get; }

    public static DefineVersion? Parse(string? version) => Parse(version, 0);
    public static DefineVersion? Parse(string? version, int padding)
    {
        if (padding is < 0 or > 4) throw new ArgumentException("Padding must be between 0 and 4.", nameof(padding));
        if (version is null) return null;
        var prefixSuffix = SplitPreserve(version, '-', 2);
        var prefix = prefixSuffix[0];
        var suffix = prefixSuffix.Length == 2 ? prefixSuffix[1] : null;
        var parts = SplitPreserve(prefix, '.');
        var values = parts.Select(ParseInt).Where(part => part >= 0).ToArray();
        if (values.Length != parts.Length) return null;
        if (values.Length < padding)
        {
            var padded = new int[padding];
            Array.Copy(values, padded, values.Length);
            values = padded;
        }
        return values.Length switch
        {
            1 => new DefineVersion(values[0], suffix),
            2 => new DefineVersion(values[0], values[1], suffix),
            3 => new DefineVersion(values[0], values[1], values[2], suffix),
            4 => new DefineVersion(values[0], values[1], values[2], values[3], suffix),
            _ => null
        };
    }

    public DefineVersion AsMajor(bool keepSuffix) => new(Major, keepSuffix ? Suffix : null);
    public DefineVersion AsMinor(bool keepSuffix) => new(Major, Math.Max(0, Minor), keepSuffix ? Suffix : null);
    public DefineVersion AsBuild(bool keepSuffix) => new(Major, Math.Max(0, Minor), Math.Max(0, Build), keepSuffix ? Suffix : null);
    public DefineVersion AsRevision(bool keepSuffix) => new(Major, Math.Max(0, Minor), Math.Max(0, Build), Math.Max(0, Revision), keepSuffix ? Suffix : null);

    public override string ToString()
    {
        var result = string.Join('.', new[] { Major, Minor, Build, Revision }.Where(part => part >= 0));
        return Suffix is null ? result : result + "-" + Suffix;
    }

    public override bool Equals(object? obj) => obj is DefineVersion other && CompareTo(other) == 0;
    public override int GetHashCode() => HashCode.Combine(Major, Minor, Build, Revision, Suffix);
    public int CompareTo(DefineVersion? other)
    {
        if (other is null) throw new NullReferenceException();
        var major = Major.CompareTo(other.Major);
        if (major != 0) return major;
        var minor = CompareUnsigned(Minor, other.Minor);
        if (minor != 0) return minor;
        var build = CompareUnsigned(Build, other.Build);
        if (build != 0) return build;
        var revision = CompareUnsigned(Revision, other.Revision);
        if (revision != 0) return revision;
        if (Suffix is null) return other.Suffix is null ? 0 : 1;
        return other.Suffix is null ? -1 : string.CompareOrdinal(Suffix, other.Suffix);
    }

    private static int CompareIgnoreCase(DefineVersion? left, DefineVersion? right)
    {
        if (left is null || right is null) throw new NullReferenceException();
        var major = left.Major.CompareTo(right.Major);
        if (major != 0) return major;
        var minor = CompareUnsigned(left.Minor, right.Minor);
        if (minor != 0) return minor;
        var build = CompareUnsigned(left.Build, right.Build);
        if (build != 0) return build;
        var revision = CompareUnsigned(left.Revision, right.Revision);
        if (revision != 0) return revision;
        if (left.Suffix is null) return right.Suffix is null ? 0 : 1;
        return right.Suffix is null ? -1 : JavaText.CompareIgnoreCase(left.Suffix, right.Suffix);
    }

    private static int CompareUnsigned(int left, int right) => ((uint)left).CompareTo((uint)right);
    private static int ParseInt(string value) => JavaText.TryParseInteger(value, out var parsed) ? parsed : -1;
    private static void CheckNonNegative(int part, string name)
    {
        if (part < 0) throw new ArgumentException($"The {name} version cannot be negative.");
    }

    private static string[] SplitPreserve(string value, char separator, int? max = null)
    {
        if (value.Length == 0) return [];
        var parts = new List<string>();
        var start = 0;
        for (var index = 0; index < value.Length && (max is null || parts.Count < max.Value - 1); index++)
        {
            if (value[index] != separator) continue;
            parts.Add(value[start..index]);
            start = index + 1;
        }
        parts.Add(value[start..]);
        return parts.ToArray();
    }
}
