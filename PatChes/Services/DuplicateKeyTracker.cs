using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace PatChes.Services;

/// <summary>
/// Incremental O(1) duplicate-key tracker for a single metadata column/composite key.
/// Supports background-thread snapshot construction during <c>Load*Async</c> followed by
/// atomic adoption on the UI thread, and O(1) incremental updates on inline edits, adds,
/// deletes, and dialog replacements without full-table scans or <c>ToUpperInvariant</c> allocations.
/// </summary>
internal sealed class DuplicateKeyTracker<TDto, TKey>
    where TDto : class
    where TKey : notnull
{
    private readonly Func<TDto, TKey> _keySelector;
    private readonly Func<TDto, bool> _flagGetter;
    private readonly Action<TDto, bool> _flagSetter;
    private readonly Func<TKey, bool>? _keyValidator;
    private readonly IEqualityComparer<TKey>? _comparer;

    private Dictionary<TKey, List<TDto>> _buckets;
    private Dictionary<TDto, KeyEntry> _itemKeys;

    public DuplicateKeyTracker(
        Func<TDto, TKey> keySelector,
        Func<TDto, bool> flagGetter,
        Action<TDto, bool> flagSetter,
        Func<TKey, bool>? keyValidator = null,
        IEqualityComparer<TKey>? comparer = null)
    {
        _keySelector = keySelector ?? throw new ArgumentNullException(nameof(keySelector));
        _flagGetter = flagGetter ?? throw new ArgumentNullException(nameof(flagGetter));
        _flagSetter = flagSetter ?? throw new ArgumentNullException(nameof(flagSetter));
        _keyValidator = keyValidator;
        _comparer = comparer;
        _buckets = new Dictionary<TKey, List<TDto>>(comparer);
        _itemKeys = new Dictionary<TDto, KeyEntry>(ReferenceEqualityComparer.Instance);
    }

    internal readonly record struct Snapshot(
        Dictionary<TKey, List<TDto>> Buckets,
        Dictionary<TDto, KeyEntry> ItemKeys);

    internal readonly record struct KeyEntry(TKey Key, bool HasKey);

    /// <summary>
    /// Safe to run on a background thread during <c>Load*Async</c> before items enter UI collections.
    /// Marks every loaded item's initial duplicate flag in O(N) and returns a ready-to-adopt index.
    /// </summary>
    public Snapshot BuildSnapshot(IReadOnlyList<TDto> items)
    {
        var count = items.Count;
        var buckets = new Dictionary<TKey, List<TDto>>(count, _comparer);
        var itemKeys = new Dictionary<TDto, KeyEntry>(count, ReferenceEqualityComparer.Instance);

        for (var i = 0; i < count; i++)
        {
            var item = items[i];
            var entry = ExtractKey(item);
            itemKeys[item] = entry;
            if (!entry.HasKey)
                continue;

            ref var bucket = ref CollectionsMarshal.GetValueRefOrAddDefault(buckets, entry.Key, out var exists);
            if (!exists || bucket is null)
                bucket = [item];
            else
                bucket.Add(item);
        }

        for (var i = 0; i < count; i++)
        {
            var item = items[i];
            var entry = itemKeys[item];
            var isDuplicate = entry.HasKey && buckets[entry.Key].Count > 1;
            if (_flagGetter(item) != isDuplicate)
                _flagSetter(item, isDuplicate);
        }

        return new Snapshot(buckets, itemKeys);
    }

    /// <summary>
    /// Atomically adopts a snapshot built on the background thread once the UI collection is updated.
    /// </summary>
    public void Adopt(Snapshot snapshot)
    {
        _buckets = snapshot.Buckets;
        _itemKeys = snapshot.ItemKeys;
    }

    public List<TDto> SyncAll(IEnumerable<TDto> items)
    {
        var list = items as IReadOnlyList<TDto> ?? [.. items];
        var previousFlags = new Dictionary<TDto, bool>(list.Count, ReferenceEqualityComparer.Instance);
        foreach (var item in list)
            previousFlags[item] = _flagGetter(item);

        var snapshot = BuildSnapshot(list);
        Adopt(snapshot);

        var changed = new List<TDto>();
        foreach (var item in list)
        {
            if (previousFlags[item] != _flagGetter(item))
                changed.Add(item);
        }

        return changed;
    }

    /// <summary>
    /// Updates a single item's key in O(1) and returns all items (the item itself and/or siblings)
    /// whose duplicate flag actually changed.
    /// </summary>
    public List<TDto> Update(TDto item)
    {
        var newEntry = ExtractKey(item);
        if (_itemKeys.TryGetValue(item, out var oldEntry))
        {
            if (oldEntry.HasKey == newEntry.HasKey &&
                (!newEntry.HasKey || KeysEqual(oldEntry.Key, newEntry.Key)))
            {
                return [];
            }

            var changed = new List<TDto>(3);
            if (oldEntry.HasKey)
                RemoveFromBucket(oldEntry.Key, item, changed);

            AddToBucketAndSyncItem(item, newEntry, changed);
            return changed;
        }

        return Add(item);
    }

    public List<TDto> UpdateRange(IEnumerable<TDto> items)
    {
        var originalFlags = new Dictionary<TDto, bool>(ReferenceEqualityComparer.Instance);
        var touched = new HashSet<TDto>(ReferenceEqualityComparer.Instance);

        foreach (var item in items)
        {
            RecordOriginal(item, originalFlags);
            var newEntry = ExtractKey(item);
            if (_itemKeys.TryGetValue(item, out var oldEntry))
            {
                if (oldEntry.HasKey == newEntry.HasKey &&
                    (!newEntry.HasKey || KeysEqual(oldEntry.Key, newEntry.Key)))
                {
                    continue;
                }

                if (oldEntry.HasKey)
                    RemoveFromBucketTracked(oldEntry.Key, item, originalFlags, touched);
            }

            AddToBucketTracked(item, newEntry, originalFlags, touched);
        }

        return CollectNetChanges(originalFlags, touched);
    }

    public List<TDto> Add(TDto item)
    {
        if (_itemKeys.ContainsKey(item))
            return Update(item);

        var changed = new List<TDto>(2);
        AddToBucketAndSyncItem(item, ExtractKey(item), changed);
        return changed;
    }

    public List<TDto> AddRange(IEnumerable<TDto> items)
    {
        var originalFlags = new Dictionary<TDto, bool>(ReferenceEqualityComparer.Instance);
        var touched = new HashSet<TDto>(ReferenceEqualityComparer.Instance);

        foreach (var item in items)
        {
            RecordOriginal(item, originalFlags);
            if (_itemKeys.TryGetValue(item, out var oldEntry) && oldEntry.HasKey)
                RemoveFromBucketTracked(oldEntry.Key, item, originalFlags, touched);
            AddToBucketTracked(item, ExtractKey(item), originalFlags, touched);
        }

        return CollectNetChanges(originalFlags, touched);
    }

    public List<TDto> Remove(TDto item)
    {
        if (!_itemKeys.Remove(item, out var oldEntry))
            return [];

        var changed = new List<TDto>(1);
        if (oldEntry.HasKey)
            RemoveFromBucket(oldEntry.Key, item, changed);

        return changed;
    }

    public List<TDto> RemoveRange(IEnumerable<TDto> items)
    {
        var originalFlags = new Dictionary<TDto, bool>(ReferenceEqualityComparer.Instance);
        var touched = new HashSet<TDto>(ReferenceEqualityComparer.Instance);

        foreach (var item in items)
        {
            if (_itemKeys.Remove(item, out var oldEntry) && oldEntry.HasKey)
                RemoveFromBucketTracked(oldEntry.Key, item, originalFlags, touched);
        }

        return CollectNetChanges(originalFlags, touched);
    }

    /// <summary>
    /// Atomically replaces <paramref name="oldItem"/> with <paramref name="newItem"/> (e.g. after modal edit)
    /// without spuriously marking unchanged siblings when both share the same key.
    /// </summary>
    public List<TDto> Replace(TDto oldItem, TDto newItem)
    {
        if (ReferenceEquals(oldItem, newItem))
            return Update(newItem);

        var originalFlags = new Dictionary<TDto, bool>(ReferenceEqualityComparer.Instance);
        var touched = new HashSet<TDto>(ReferenceEqualityComparer.Instance);

        if (_itemKeys.Remove(oldItem, out var oldEntry) && oldEntry.HasKey)
            RemoveFromBucketTracked(oldEntry.Key, oldItem, originalFlags, touched);

        RecordOriginal(newItem, originalFlags);
        AddToBucketTracked(newItem, ExtractKey(newItem), originalFlags, touched);

        return CollectNetChanges(originalFlags, touched);
    }

    private KeyEntry ExtractKey(TDto item)
    {
        var key = _keySelector(item);
        var hasKey = _keyValidator is null || _keyValidator(key);
        return new KeyEntry(key, hasKey);
    }

    private bool KeysEqual(TKey left, TKey right) =>
        _comparer is not null
            ? _comparer.Equals(left, right)
            : EqualityComparer<TKey>.Default.Equals(left, right);

    private void RemoveFromBucket(TKey key, TDto item, List<TDto> changed)
    {
        if (!_buckets.TryGetValue(key, out var bucket))
            return;

        RemoveReference(bucket, item);
        if (bucket.Count == 0)
        {
            _buckets.Remove(key);
        }
        else if (bucket.Count == 1)
        {
            var sole = bucket[0];
            if (_flagGetter(sole))
            {
                _flagSetter(sole, false);
                changed.Add(sole);
            }
        }
    }

    private void AddToBucketAndSyncItem(TDto item, KeyEntry entry, List<TDto> changed)
    {
        _itemKeys[item] = entry;
        var isDuplicate = false;

        if (entry.HasKey)
        {
            ref var bucket = ref CollectionsMarshal.GetValueRefOrAddDefault(_buckets, entry.Key, out var exists);
            if (!exists || bucket is null)
            {
                bucket = [item];
            }
            else
            {
                bucket.Add(item);
                if (bucket.Count == 2)
                {
                    var existing = bucket[0];
                    if (!_flagGetter(existing))
                    {
                        _flagSetter(existing, true);
                        changed.Add(existing);
                    }
                }
                isDuplicate = bucket.Count > 1;
            }
        }

        if (_flagGetter(item) != isDuplicate)
        {
            _flagSetter(item, isDuplicate);
            changed.Add(item);
        }
    }

    private void RemoveFromBucketTracked(
        TKey key,
        TDto item,
        Dictionary<TDto, bool> originalFlags,
        HashSet<TDto> touched)
    {
        if (!_buckets.TryGetValue(key, out var bucket))
            return;

        RemoveReference(bucket, item);
        if (bucket.Count == 0)
        {
            _buckets.Remove(key);
        }
        else if (bucket.Count == 1)
        {
            var sole = bucket[0];
            RecordOriginal(sole, originalFlags);
            if (_flagGetter(sole))
            {
                _flagSetter(sole, false);
                touched.Add(sole);
            }
        }
    }

    private void AddToBucketTracked(
        TDto item,
        KeyEntry entry,
        Dictionary<TDto, bool> originalFlags,
        HashSet<TDto> touched)
    {
        _itemKeys[item] = entry;
        var isDuplicate = false;

        if (entry.HasKey)
        {
            ref var bucket = ref CollectionsMarshal.GetValueRefOrAddDefault(_buckets, entry.Key, out var exists);
            if (!exists || bucket is null)
            {
                bucket = [item];
            }
            else
            {
                bucket.Add(item);
                if (bucket.Count == 2)
                {
                    var existing = bucket[0];
                    RecordOriginal(existing, originalFlags);
                    if (!_flagGetter(existing))
                    {
                        _flagSetter(existing, true);
                        touched.Add(existing);
                    }
                }
                isDuplicate = bucket.Count > 1;
            }
        }

        if (_flagGetter(item) != isDuplicate)
        {
            _flagSetter(item, isDuplicate);
            touched.Add(item);
        }
    }

    private void RecordOriginal(TDto item, Dictionary<TDto, bool> originalFlags)
    {
        if (!originalFlags.ContainsKey(item))
            originalFlags[item] = _flagGetter(item);
    }

    private List<TDto> CollectNetChanges(Dictionary<TDto, bool> originalFlags, HashSet<TDto> touched)
    {
        if (touched.Count == 0)
            return [];

        var changed = new List<TDto>(touched.Count);
        foreach (var item in touched)
        {
            if (originalFlags[item] != _flagGetter(item))
                changed.Add(item);
        }

        return changed;
    }

    private static void RemoveReference(List<TDto> bucket, TDto item)
    {
        for (var i = 0; i < bucket.Count; i++)
        {
            if (ReferenceEquals(bucket[i], item))
            {
                var last = bucket.Count - 1;
                if (i != last)
                    bucket[i] = bucket[last];
                bucket.RemoveAt(last);
                return;
            }
        }
    }
}
