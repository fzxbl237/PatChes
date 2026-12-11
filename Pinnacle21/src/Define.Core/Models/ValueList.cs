namespace Pinnacle21.Define.Models;

public sealed class RangeCheck : MappedBeanModel
{
    private readonly List<string> values = [];
    public string? ItemGroupOid { get; set => field = JavaText.Trim(value); }
    public string? ItemOid { get; set => field = JavaText.Trim(value); }
    public string? Comparator { get; set => field = JavaText.Trim(value); }
    public RangeCheck SetItemGroupOid(string? value) { ItemGroupOid = value; return this; }
    public RangeCheck SetItemOid(string? value) { ItemOid = value; return this; }
    public RangeCheck SetComparator(string? value) { Comparator = value; return this; }
    public ISet<string> GetValues() => new ValueSet(values);
    public RangeCheck AddValue(string? value) { var normalized = JavaText.IsBlank(value) ? "" : value!; if (!values.Contains(normalized)) values.Add(normalized); return this; }
    public RangeCheck AddValues(IEnumerable<string?> values) { foreach (var value in values) AddValue(value); return this; }
    public string Value => string.Join(", ", values.Select(value => value.Contains(',') ? "\"" + value + "\"" : value));

    internal sealed class ValueSet(IEnumerable<string> source) : ISet<string>, IReadOnlySet<string>
    {
        private readonly OrderedDictionary<ValueTuple<string?>, byte> entries = new(source.Select(value => new KeyValuePair<ValueTuple<string?>, byte>(new(value), 0)));
        public int Count => entries.Count;
        public bool IsReadOnly => false;
        public bool Add(string value) => entries.TryAdd(new(value), 0);
        void ICollection<string>.Add(string value) => Add(value);
        public bool Remove(string value) => entries.Remove(new(value));
        public bool Contains(string value) => entries.ContainsKey(new(value));
        public void Clear() => entries.Clear();
        public void CopyTo(string[] array, int arrayIndex) => SnapshotValues().CopyTo(array, arrayIndex);
        public IEnumerator<string> GetEnumerator() => entries.Keys.Select(key => key.Item1!).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        public void UnionWith(IEnumerable<string> other) { foreach (var value in other) Add(value); }
        public void IntersectWith(IEnumerable<string> other)
        {
            var retained = new HashSet<string>(other, StringComparer.Ordinal);
            foreach (var value in SnapshotValues()) if (!retained.Contains(value)) Remove(value);
        }
        public void ExceptWith(IEnumerable<string> other)
        {
            foreach (var value in other.ToArray()) Remove(value);
        }
        public void SymmetricExceptWith(IEnumerable<string> other)
        {
            foreach (var value in other.Distinct(StringComparer.Ordinal).ToArray()) if (!Remove(value)) Add(value);
        }
        public bool IsSubsetOf(IEnumerable<string> other) => Snapshot().IsSubsetOf(other);
        public bool IsSupersetOf(IEnumerable<string> other) => Snapshot().IsSupersetOf(other);
        public bool IsProperSubsetOf(IEnumerable<string> other) => Snapshot().IsProperSubsetOf(other);
        public bool IsProperSupersetOf(IEnumerable<string> other) => Snapshot().IsProperSupersetOf(other);
        public bool Overlaps(IEnumerable<string> other) => Snapshot().Overlaps(other);
        public bool SetEquals(IEnumerable<string> other) => Snapshot().SetEquals(other);
        private string[] SnapshotValues() => entries.Keys.Select(key => key.Item1!).ToArray();
        private HashSet<string> Snapshot() => new(SnapshotValues(), StringComparer.Ordinal);
    }
}

public sealed class WhereClause : MappedBeanModel
{
    private readonly List<RangeCheck> checks = [];
    public string? Oid { get; set => field = JavaText.Trim(value); }
    public string? CommentOid { get; set => field = JavaText.Trim(value); }
    public WhereClause SetOid(string? value) { Oid = value; return this; }
    public WhereClause SetCommentOid(string? value) { CommentOid = value; return this; }
    public List<RangeCheck> GetRangeChecks() => checks.ToList();
    public WhereClause Add(RangeCheck check) { checks.Add(check); return this; }
    public int IndexOf(RangeCheck check) => checks.IndexOf(check);
    public RangeCheck GetRangeCheck(int index) => checks[index];
    public bool Remove(RangeCheck check) => checks.Remove(check);
    public RangeCheck Remove(int index) { var value = checks[index]; checks.RemoveAt(index); return value; }
    public override string ToString() => Util.Templates.GenerateWhereClauseString(checks);
}

public sealed class ValueList : MappedBeanModel
{
    private readonly Dictionary<(string? Dataset, string? Variable, string? Where), Item> items = [];
    private readonly Dictionary<ValueTuple<string?>, Item> itemsByOid = [];
    private string? oid;
    public ValueList() { }
    public ValueList(string? datasetName, string? variableName) { oid = (datasetName ?? "null") + "." + (variableName ?? "null"); SourceItemGroupName = datasetName; SourceItemName = variableName; }
    public string? Oid { get => oid; set => oid = JavaText.Trim(value); }
    public string? SourceItemGroupName { get; set; }
    public string? SourceItemName { get; set; }
    public ValueList SetOid(string? value) { Oid = value; return this; }
    public ValueList SetSourceItemGroupName(string? value) { SourceItemGroupName = value; return this; }
    public ValueList SetSourceItemName(string? value) { SourceItemName = value; return this; }
    public ValueList Add(Item item) { items[(SourceItemGroupName, SourceItemName, item.WhereClauseOid)] = item; itemsByOid[new(item.Oid)] = item; return this; }
    public Item? GetItem(string? where) => items.GetValueOrDefault((SourceItemGroupName, SourceItemName, where));
    public bool HasItem(string? where) => items.ContainsKey((SourceItemGroupName, SourceItemName, where));
    public Item? GetItemByOid(string? oid) => itemsByOid.GetValueOrDefault(new(oid));
    public bool HasItemWithOid(string? oid) => itemsByOid.ContainsKey(new(oid));
    public List<Item> GetItems() => items.Values.ToList();
    public override bool Equals(object? obj) => obj is ValueList other && Oid == other.Oid && SourceItemGroupName == other.SourceItemGroupName && SourceItemName == other.SourceItemName && items.Count == other.items.Count && items.All(pair => other.items.TryGetValue(pair.Key, out var item) && ReferenceEquals(item, pair.Value));
    public override int GetHashCode() => HashCode.Combine(Oid, SourceItemGroupName, SourceItemName, items.Aggregate(0, (hash, pair) => hash ^ HashCode.Combine(pair.Key, pair.Value)));
    public override string ToString() => $"ValueList{{oid='{Oid ?? "null"}', sourceItemGroupName='{SourceItemGroupName ?? "null"}', sourceItemName='{SourceItemName ?? "null"}'}}";
}
