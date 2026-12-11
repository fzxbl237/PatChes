using System;
using System.Collections.Generic;
using System.Linq;

namespace PatChes.Extensions;

public static class EnumerableExtensions
{
    /// <summary>
    /// 标记列表中具有重复键的元素
    /// </summary>
    /// <typeparam name="T">元素类型</typeparam>
    /// <typeparam name="TKey">键类型</typeparam>
    /// <param name="source">源列表</param>
    /// <param name="keySelector">键选择器</param>
    /// <param name="duplicateFlagSetter">重复标记设置器</param>
    /// <param name="keyValidator">键验证器（可选）</param>
    public static void MarkDuplicates<T, TKey>(
        this IEnumerable<T> source,
        Func<T, TKey> keySelector,
        Action<T, bool> duplicateFlagSetter,
        Func<TKey, bool>? keyValidator = null)
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(keySelector);
        ArgumentNullException.ThrowIfNull(duplicateFlagSetter);

        // 创建分组字典
        var groupedItems = source
            .Select(item => new { Item = item, Key = keySelector(item) })
            .Where(x => keyValidator == null || keyValidator(x.Key))
            .GroupBy(x => x.Key)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Item).ToList());

        // 设置重复标志
        foreach (var group in groupedItems)
        {
            bool isDuplicate = group.Value.Count > 1;
            foreach (var item in group.Value)
            {
                duplicateFlagSetter(item, isDuplicate);
            }
        }
    }

    /// <summary>
    /// 同步列表中具有重复键的元素标记（会将无效/空键复位为 false），并返回状态实际发生变化的元素列表。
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
        var counts = new Dictionary<TKey, int>(comparer);
        foreach (var item in items)
        {
            var key = keySelector(item);
            if (keyValidator != null && !keyValidator(key))
                continue;
            counts[key] = counts.TryGetValue(key, out var count) ? count + 1 : 1;
        }

        var changed = new List<T>();
        foreach (var item in items)
        {
            var key = keySelector(item);
            var isDuplicate = (keyValidator == null || keyValidator(key))
                              && counts.TryGetValue(key, out var count)
                              && count > 1;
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