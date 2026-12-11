using Pinnacle21.Define.Models.Arm;

namespace Pinnacle21.Define.Models;

public sealed class Study : MappedBeanModel
{
    private readonly Dictionary<ValueTuple<string?>, ItemGroup> groups = [];
    private readonly OrderedDictionary<ValueTuple<string?>, CodeList> codelists = [];
    private readonly Dictionary<ValueTuple<string?>, Standard> standards = [];
    private readonly Dictionary<ValueTuple<string?>, WhereClause> wheres = [];
    private readonly Dictionary<(string? Dataset, string? Variable), ValueList> lists = [];
    private readonly Dictionary<ValueTuple<string?>, HashSet<string>> identifiedKeys = [];
    private readonly Dictionary<ValueTuple<string?>, Document> documents = [];
    private readonly Dictionary<ValueTuple<string?>, Comment> comments = [];
    private readonly Dictionary<ValueTuple<string?>, Method> methods = [];
    private readonly Dictionary<ValueTuple<string?>, Dictionary> dictionaries = [];
    private readonly Dictionary<ValueTuple<string?>, Rule> rules = [];
    private readonly Dictionary<ValueTuple<string?>, Prototype> prototypes = [];
    private readonly Dictionary<ValueTuple<string?>, ResultDisplay> displays = [];
    private readonly Dictionary<(string? Display, string? Id), AnalysisResult> results = [];
    private readonly Dictionary<(string? Where, string? Dataset, string? Variable, string? Comparator, string? Value), RangeCheck> rangeChecks = [];
    public string? Name { get; set => field = JavaText.Trim(value); }
    public string? Description { get; set => field = JavaText.Trim(value); }
    public string? Protocol { get; set => field = JavaText.Trim(value); }
    public string? StandardName { get; set => field = JavaText.Trim(value); }
    public string? StandardVersion { get; set => field = JavaText.Trim(value); }
    public string? BaseStandardName { get; set => field = JavaText.Trim(value); }
    public string? BaseStandardVersion { get; set => field = JavaText.Trim(value); }
    public string? DefineVersion { get; set; }
    public string? Publisher { get; set => field = JavaText.Trim(value); }
    public string? Language { get; set => field = JavaText.Trim(value); }
    public string? CommentOid { get; set; }
    public string? SdtmCtVersion { get; set => field = JavaText.Trim(value); }
    public string? AdamCtVersion { get; set => field = JavaText.Trim(value); }
    public string? SendCtVersion { get; set => field = JavaText.Trim(value); }
    [Annotations.Terminology]
    public bool IsTerminologyFile { get; set; }
    public DefineMetadata DefineMetadata { get; private set; } = DefineMetadata.V2;
    public Study SetName(string? value) { Name = value; return this; }
    public Study SetDescription(string? value) { Description = value; return this; }
    public Study SetProtocol(string? value) { Protocol = value; return this; }
    public Study SetStandardName(string? value) { StandardName = value; return this; }
    public Study SetStandardVersion(string? value) { StandardVersion = value; return this; }
    public Study SetDefineVersion(string? value) { DefineVersion = value; return this; }
    public Study SetBaseStandardName(string? value) { BaseStandardName = value; return this; }
    public Study SetBaseStandardVersion(string? value) { BaseStandardVersion = value; return this; }
    public Study SetPublisher(string? value) { Publisher = value; return this; }
    public Study SetLanguage(string? value) { Language = value; return this; }
    public Study SetCommentOid(string? value) { CommentOid = value; return this; }
    public Study SetSdtmCtVersion(string? value) { SdtmCtVersion = value; return this; }
    public Study SetAdamCtVersion(string? value) { AdamCtVersion = value; return this; }
    public Study SetSendCtVersion(string? value) { SendCtVersion = value; return this; }
    public Study SetTerminologyFile(bool value) { IsTerminologyFile = value; return this; }
    public PropertyMap Properties { get; } = new();
    public HashSet<string> RoleCodelistOids { get; } = new(StringComparer.Ordinal);
    public string Oid => string.Join('.', new[] { JavaText.IsBlank(Name) ? "" : Name!.Replace(' ', '-'), StandardName, StandardVersion }.Where(value => !JavaText.IsBlank(value)));
    public bool IsAdam => DefineMetadata.SupportsMultipleStandards ? standards.Values.Any(standard => standard.IsImplementationGuide && standard.Name?.Contains("ADAM", StringComparison.OrdinalIgnoreCase) == true)
        : StandardName?.Contains("ADAM", StringComparison.OrdinalIgnoreCase) == true || BaseStandardName?.Contains("ADAM", StringComparison.OrdinalIgnoreCase) == true;
    public Study SetMetadata(DefineMetadata? metadata) { DefineMetadata = metadata ?? DefineMetadata.V2; return this; }
    public ItemGroup? GetItemGroup(string? name) => groups.GetValueOrDefault(new ValueTuple<string?>(name));
    public ItemGroup? GetItemGroupByOid(string? oid)
    {
        foreach (var group in groups.Values)
        {
            if (oid is null) throw new NullReferenceException();
            if (group.Oid == oid) return group;
        }
        return null;
    }
    public void SetItemGroup(ItemGroup group) => groups[new ValueTuple<string?>(group.Name)] = group;
    public void SetItemGroup(string? name, ItemGroup group) { group.Name = name; groups[new ValueTuple<string?>(name)] = group; }
    public bool HasItemGroup(string? name) => groups.ContainsKey(new ValueTuple<string?>(name));
    public List<ItemGroup> GetItemGroups() => groups.Values.ToList();
    public Item? GetItem(string? dataset, string? variable) => GetItemGroup(dataset)?.GetItem(variable);
    public Item? GetItemByOid(string? oid) => oid is null ? null : groups.Values.Select(group => group.GetItemByOid(oid)).Concat(lists.Values.Select(list => list.GetItemByOid(oid))).FirstOrDefault(item => item is not null);
    public bool HasItem(string dataset, string variable) => GetItem(dataset, variable) is not null;
    public List<Item> GetItems() => groups.Values.SelectMany(group => group.GetItems()).Concat(lists.Values.SelectMany(list => list.GetItems())).ToList();
    public CodeList? GetCodeList(string? oid) => codelists.GetValueOrDefault(new ValueTuple<string?>(oid));
    public void SetCodeList(string? oid, CodeList codeList) => codelists[new ValueTuple<string?>(oid)] = codeList;
    public void SetCodeList(CodeList codeList) => SetCodeList(codeList.Oid, codeList);
    public bool HasCodeList(string? oid) => codelists.ContainsKey(new ValueTuple<string?>(oid));
    public void RemoveCodelist(string? oid) => codelists.Remove(new ValueTuple<string?>(oid));
    public List<CodeList> GetCodeLists() => codelists.Values.ToList();
    public Standard? GetStandard(string? oid) => standards.GetValueOrDefault(new ValueTuple<string?>(oid));
    public void SetStandard(string? oid, Standard standard) => standards[new ValueTuple<string?>(oid)] = standard;
    public bool HasStandard(string? oid) => standards.ContainsKey(new ValueTuple<string?>(oid));
    public List<Standard> GetStandards() => standards.Values.ToList();
    public WhereClause? GetWhereClause(string? oid) => wheres.GetValueOrDefault(new ValueTuple<string?>(oid));
    public void SetWhereClause(string? oid, WhereClause where) => wheres[new ValueTuple<string?>(oid)] = where;
    public bool HasWhereClause(string? oid) => wheres.ContainsKey(new ValueTuple<string?>(oid));
    public List<WhereClause> GetWhereClauses() => wheres.Values.ToList();
    public ValueList? GetValueList(string? dataset, string? variable) => lists.GetValueOrDefault((dataset, variable));
    public ValueList? GetValueList(string? oid)
    {
        foreach (var list in lists.Values)
        {
            if (oid is null) throw new NullReferenceException();
            if (list.Oid == oid) return list;
        }
        return null;
    }
    public void SetValueList(string? dataset, string? variable, ValueList list) => lists[(dataset, variable)] = list;
    public List<ValueList> GetValueLists() => lists.Values.ToList();
    public Document? GetDocument(string? oid) => documents.GetValueOrDefault(new ValueTuple<string?>(oid));
    public void SetDocument(string? oid, Document document) => documents[new ValueTuple<string?>(oid)] = document;
    public bool HasDocument(string? oid) => documents.ContainsKey(new ValueTuple<string?>(oid));
    public List<Document> GetDocuments() => documents.Values.ToList();
    public List<Document> GetAnnotatedCrfs() => documents.Values.Where(document => document.Type == DocumentType.AnnotatedCrf).ToList();
    public List<Document> GetSupplementalDocuments() => documents.Values.Where(document => document.Type == DocumentType.Supplemental).ToList();
    public Comment? GetComment(string? oid) => comments.GetValueOrDefault(new ValueTuple<string?>(oid));
    public void SetComment(string? oid, Comment comment) => comments[new ValueTuple<string?>(oid)] = comment;
    public bool HasComment(string? oid) => comments.ContainsKey(new ValueTuple<string?>(oid));
    public List<Comment> GetComments() => comments.Values.ToList();
    public Method? GetMethod(string? oid) => methods.GetValueOrDefault(new ValueTuple<string?>(oid));
    public void SetMethod(string? oid, Method method) => methods[new ValueTuple<string?>(oid)] = method;
    public bool HasMethod(string? oid) => methods.ContainsKey(new ValueTuple<string?>(oid));
    public List<Method> GetMethods() => methods.Values.ToList();
    public Dictionary? GetDictionary(string? oid) => dictionaries.GetValueOrDefault(new ValueTuple<string?>(oid));
    public void SetDictionary(string? oid, Dictionary dictionary) => dictionaries[new ValueTuple<string?>(oid)] = dictionary;
    public bool HasDictionary(string? oid) => dictionaries.ContainsKey(new ValueTuple<string?>(oid));
    public List<Dictionary> GetDictionaries() => dictionaries.Values.ToList();
    public Rule? GetRule(string? id) => rules.GetValueOrDefault(new ValueTuple<string?>(id));
    public void SetRule(Rule rule) => rules[new ValueTuple<string?>(rule.Id)] = rule;
    public List<Rule> GetRules() => rules.Values.ToList();
    public void SetPrototype(Prototype prototype) => prototypes[new ValueTuple<string?>(prototype.ItemGroupOid)] = prototype;
    public List<Prototype> GetPrototypes() => prototypes.Values.ToList();
    public ResultDisplay? GetResultDisplay(string? name) => displays.GetValueOrDefault(new ValueTuple<string?>(name));
    public void SetResultDisplay(string? name, ResultDisplay display) => displays[new ValueTuple<string?>(name)] = display;
    public bool HasResultDisplay(string? name) => displays.ContainsKey(new ValueTuple<string?>(name));
    public List<ResultDisplay> GetResultDisplays() => displays.Values.ToList();
    public AnalysisResult? GetAnalysisResult(string? display, string? id) => results.GetValueOrDefault((display, id));
    public void SetAnalysisResult(string? display, string? id, AnalysisResult result) => results[(display, id)] = result;
    public bool HasAnalysisResult(string? display, string? id) => results.ContainsKey((display, id));
    public List<AnalysisResult> GetAnalysisResults() => results.Values.ToList();
    public RangeCheck? GetRangeCheck(string? where, string? dataset, string? variable, string? comparator, string? value) => rangeChecks.GetValueOrDefault((where, dataset, variable, comparator, value));
    public void SetRangeCheck(string? where, string? dataset, string? variable, string? comparator, string? value, RangeCheck rangeCheck) => rangeChecks[(where, dataset, variable, comparator, value)] = rangeCheck;
    public bool HasRangeCheck(string? where, string? dataset, string? variable, string? comparator, string? value) => rangeChecks.ContainsKey((where, dataset, variable, comparator, value));
    public List<RangeCheck> GetRangeChecks() => rangeChecks.Values.ToList();
    public void RemoveCodelist(CodeList codeList) => RemoveCodelist(codeList.Oid);
    public void AddRoleCodelistOid(string oid) => RoleCodelistOids.Add(oid);
    public bool HasProperties => Properties.Count != 0;
    public void Validate() { }
    public void SetProperty(string? key, string? value) => Properties[key!] = value;
    public string? GetProperty(string? key) => Properties.TryGetValue(key!, out var value) ? value : null;
    public int? GetKeyVariablePosition(string? dataset, string? variable)
    {
        var keys = GetItemGroup(dataset)?.KeyVariables.ToList();
        var index = variable is null ? -1 : keys?.IndexOf(variable) ?? -1;
        if (index < 0) return null;
        if (!identifiedKeys.TryGetValue(new(dataset), out var identified)) identifiedKeys[new(dataset)] = identified = new HashSet<string>();
        identified.Add(variable!);
        return index + 1;
    }

    public sealed class PropertyMap : IDictionary<string, string?>, IReadOnlyDictionary<string, string?>, System.Collections.IDictionary
    {
        private readonly OrderedDictionary<ValueTuple<string?>, string?> entries = [];
        private ICollection<string>? keys;
        private ICollection<string?>? values;
        public int Count => entries.Count;
        public bool IsReadOnly => false;
        public string? this[string key] { get => entries[new(key)]; set => entries[new(key)] = value; }
        public ICollection<string> Keys => keys ??= new CollectionView<string>(this, () => entries.Keys.Select(key => key.Item1!), key => Remove(key));
        public ICollection<string?> Values => values ??= new CollectionView<string?>(this, () => entries.Values, RemoveValue);
        IEnumerable<string> IReadOnlyDictionary<string, string?>.Keys => Keys;
        IEnumerable<string?> IReadOnlyDictionary<string, string?>.Values => Values;
        public void Add(string key, string? value) => entries.Add(new(key), value);
        public bool ContainsKey(string key) => entries.ContainsKey(new(key));
        public bool Remove(string key) => entries.Remove(new(key));
        public bool TryGetValue(string key, out string? value) => entries.TryGetValue(new(key), out value);
        public void Add(KeyValuePair<string, string?> item) => Add(item.Key, item.Value);
        public void Clear() => entries.Clear();
        public bool Contains(KeyValuePair<string, string?> item) => TryGetValue(item.Key, out var value) && value == item.Value;
        public bool Remove(KeyValuePair<string, string?> item) => Contains(item) && Remove(item.Key);
        public void CopyTo(KeyValuePair<string, string?>[] array, int arrayIndex) => entries.Select(pair => new KeyValuePair<string, string?>(pair.Key.Item1!, pair.Value)).ToArray().CopyTo(array, arrayIndex);
        public IEnumerator<KeyValuePair<string, string?>> GetEnumerator() => entries.Select(pair => new KeyValuePair<string, string?>(pair.Key.Item1!, pair.Value)).GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        bool System.Collections.IDictionary.IsFixedSize => false;
        System.Collections.ICollection System.Collections.IDictionary.Keys => (System.Collections.ICollection)Keys;
        System.Collections.ICollection System.Collections.IDictionary.Values => (System.Collections.ICollection)Values;
        bool System.Collections.ICollection.IsSynchronized => false;
        object System.Collections.ICollection.SyncRoot => this;
        object? System.Collections.IDictionary.this[object key]
        {
            get => key is null || key is string ? TryGetValue((string)key!, out var value) ? value : null : null;
            set => this[Key(key)] = Value(value);
        }
        void System.Collections.IDictionary.Add(object key, object? value) => Add(Key(key), Value(value));
        bool System.Collections.IDictionary.Contains(object key) => (key is null || key is string) && ContainsKey((string)key!);
        void System.Collections.IDictionary.Remove(object key) { if (key is null || key is string) Remove((string)key!); }
        System.Collections.IDictionaryEnumerator System.Collections.IDictionary.GetEnumerator() => new DictionaryEnumerator(GetEnumerator());
        void System.Collections.ICollection.CopyTo(Array array, int index)
        {
            if (array is KeyValuePair<string, string?>[] pairs) { CopyTo(pairs, index); return; }
            this.Select(pair => new System.Collections.DictionaryEntry(pair.Key, pair.Value)).ToArray().CopyTo(array, index);
        }
        private bool RemoveValue(string? value)
        {
            foreach (var pair in entries)
                if (pair.Value == value) return entries.Remove(pair.Key);
            return false;
        }
        private static string Key(object? key) => key is null ? null! : key as string ?? throw new ArgumentException("Key must be a string", nameof(key));
        private static string? Value(object? value) => value is null ? null : value as string ?? throw new ArgumentException("Value must be a string", nameof(value));

        private sealed class CollectionView<T>(PropertyMap map, Func<IEnumerable<T>> source, Func<T, bool> remove) : ICollection<T>, System.Collections.ICollection
        {
            public int Count => map.Count;
            public bool IsReadOnly => false;
            bool System.Collections.ICollection.IsSynchronized => false;
            object System.Collections.ICollection.SyncRoot => map;
            void System.Collections.ICollection.CopyTo(Array array, int index) => source().ToArray().CopyTo(array, index);
            public bool Contains(T item) => source().Contains(item);
            public void CopyTo(T[] array, int arrayIndex) => source().ToArray().CopyTo(array, arrayIndex);
            public IEnumerator<T> GetEnumerator() => source().GetEnumerator();
            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
            public void Add(T item) => throw new NotSupportedException();
            public bool Remove(T item) => remove(item);
            public void Clear() => map.Clear();
        }

        private sealed class DictionaryEnumerator(IEnumerator<KeyValuePair<string, string?>> iterator) : System.Collections.IDictionaryEnumerator
        {
            public System.Collections.DictionaryEntry Entry => new(iterator.Current.Key, iterator.Current.Value);
            public object Key => iterator.Current.Key;
            public object? Value => iterator.Current.Value;
            public object Current => Entry;
            public bool MoveNext() => iterator.MoveNext();
            public void Reset() => iterator.Reset();
        }
    }
}

