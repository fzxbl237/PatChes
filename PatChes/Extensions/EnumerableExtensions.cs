using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace PatChes.Extensions;

public static class EnumerableExtensions
{
    /// <summary>
    /// 同步列表中具有重复键的元素标记（会将无效/空键复位为 false），并返回状态实际发生变化的元素列表。
    /// 单次提取键并预分配哈希表容量，避免重复分配与扩容。
    /// </summary>
    public static List<T> SyncDuplicates<T, TKey>(
        this IEnumerable<T> source,
        Func<T, TKey> keySelector,
        Func<T, bool> duplicateFlagGetter,
        Action<T, bool> duplicateFlagSetter,
        Func<TKey, bool>? keyValidator = null,
        IEqualityComparer<TKey>? comparer = null)
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(keySelector);
        ArgumentNullException.ThrowIfNull(duplicateFlagGetter);
        ArgumentNullException.ThrowIfNull(duplicateFlagSetter);

        var items = source as IList<T> ?? source.ToList();
        var itemCount = items.Count;
        if (itemCount == 0)
            return [];

        var keys = new TKey[itemCount];
        var validFlags = new bool[itemCount];
        var counts = new Dictionary<TKey, int>(itemCount, comparer);

        for (var i = 0; i < itemCount; i++)
        {
            var key = keySelector(items[i]);
            if (keyValidator != null && !keyValidator(key))
                continue;

            keys[i] = key;
            validFlags[i] = true;
            CollectionsMarshal.GetValueRefOrAddDefault(counts, key, out _)++;
        }

        var changed = new List<T>();
        for (var i = 0; i < itemCount; i++)
        {
            var item = items[i];
            var isDuplicate = validFlags[i] && counts.TryGetValue(keys[i], out var count) && count > 1;
            if (duplicateFlagGetter(item) != isDuplicate)
            {
                duplicateFlagSetter(item, isDuplicate);
                changed.Add(item);
            }
        }

        return changed;
    }

    public static Dictionary<string, T> ToUniqueDictionary<T>(
        this IEnumerable<T> source,
        Func<T, string?> uniqueSelector)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(uniqueSelector);

        return source
            .Where(item => !string.IsNullOrWhiteSpace(uniqueSelector(item)))
            .GroupBy(item => uniqueSelector(item)!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
    }
}

internal static class DuplicateKeyComparers
{
    public static readonly IEqualityComparer<(string First, string Second)> PairOrdinalIgnoreCase =
        new PairComparer();

    public static readonly IEqualityComparer<(string First, string Second, string Third)> TripleOrdinalIgnoreCase =
        new TripleComparer();

    private sealed class PairComparer : IEqualityComparer<(string First, string Second)>
    {
        public bool Equals((string First, string Second) x, (string First, string Second) y) =>
            StringComparer.OrdinalIgnoreCase.Equals(x.First, y.First) &&
            StringComparer.OrdinalIgnoreCase.Equals(x.Second, y.Second);

        public int GetHashCode((string First, string Second) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.First),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Second));
    }

    private sealed class TripleComparer : IEqualityComparer<(string First, string Second, string Third)>
    {
        public bool Equals((string First, string Second, string Third) x, (string First, string Second, string Third) y) =>
            StringComparer.OrdinalIgnoreCase.Equals(x.First, y.First) &&
            StringComparer.OrdinalIgnoreCase.Equals(x.Second, y.Second) &&
            StringComparer.OrdinalIgnoreCase.Equals(x.Third, y.Third);

        public int GetHashCode((string First, string Second, string Third) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.First),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Second),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Third));
    }
}
