// Adapted from TKCode.Arc's Blocks/AppShell/Sidebar/Sidebar.ItemsSource.cs (MIT).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;

namespace PatChes.Controls.Arc;

/// <summary>AOT-safe data binding for <see cref="Sidebar"/>: <c>ItemsSource</c>, compiled <c>*MemberBinding</c> properties, and <c>TrailingTemplate</c>.</summary>
public partial class Sidebar
{
    public static readonly StyledProperty<IEnumerable?> ItemsSourceProperty =
        AvaloniaProperty.Register<Sidebar, IEnumerable?>(nameof(ItemsSource));

    public static readonly StyledProperty<IDataTemplate?> TrailingTemplateProperty =
        AvaloniaProperty.Register<Sidebar, IDataTemplate?>(nameof(TrailingTemplate));

    public IEnumerable? ItemsSource { get => GetValue(ItemsSourceProperty); set => SetValue(ItemsSourceProperty, value); }
    public IDataTemplate? TrailingTemplate { get => GetValue(TrailingTemplateProperty); set => SetValue(TrailingTemplateProperty, value); }

    private BindingBase? _labelBinding;
    private BindingBase? _keyBinding;
    private BindingBase? _iconBinding;
    private BindingBase? _badgeBinding;
    private BindingBase? _childrenBinding;
    private BindingBase? _isEnabledBinding;
    private BindingBase? _isVisibleBinding;

    [AssignBinding]
    public BindingBase? LabelMemberBinding { get => _labelBinding; set => SetMemberBinding(ref _labelBinding, value); }

    [AssignBinding]
    public BindingBase? KeyMemberBinding { get => _keyBinding; set => SetMemberBinding(ref _keyBinding, value); }

    [AssignBinding]
    public BindingBase? IconMemberBinding { get => _iconBinding; set => SetMemberBinding(ref _iconBinding, value); }

    [AssignBinding]
    public BindingBase? BadgeMemberBinding { get => _badgeBinding; set => SetMemberBinding(ref _badgeBinding, value); }

    [AssignBinding]
    public BindingBase? ChildrenMemberBinding { get => _childrenBinding; set => SetMemberBinding(ref _childrenBinding, value); }

    [AssignBinding]
    public BindingBase? IsEnabledMemberBinding { get => _isEnabledBinding; set => SetMemberBinding(ref _isEnabledBinding, value); }

    [AssignBinding]
    public BindingBase? IsVisibleMemberBinding { get => _isVisibleBinding; set => SetMemberBinding(ref _isVisibleBinding, value); }

    private void SetMemberBinding(ref BindingBase? field, BindingBase? value)
    {
        if (ReferenceEquals(field, value))
        {
            return;
        }
        field = value;
        SyncBound(reset: true);
    }

    private sealed class MemberReader : StyledElement
    {
        public static readonly StyledProperty<string> LabelProperty =
            AvaloniaProperty.Register<MemberReader, string>("Label", string.Empty);

        public static readonly StyledProperty<string?> KeyProperty =
            AvaloniaProperty.Register<MemberReader, string?>("Key");

        public static readonly StyledProperty<object?> IconProperty =
            AvaloniaProperty.Register<MemberReader, object?>("Icon");

        public static readonly StyledProperty<string?> BadgeProperty =
            AvaloniaProperty.Register<MemberReader, string?>("Badge");

        public static readonly StyledProperty<bool> IsEnabledProperty =
            AvaloniaProperty.Register<MemberReader, bool>("IsEnabled", true);

        public static readonly StyledProperty<bool> IsVisibleProperty =
            AvaloniaProperty.Register<MemberReader, bool>("IsVisible", true);

        public static readonly StyledProperty<IEnumerable?> ChildrenProperty =
            AvaloniaProperty.Register<MemberReader, IEnumerable?>("Children");
    }

    private sealed class BoundEntry
    {
        public BoundEntry(SidebarItem item) => Item = item;

        public SidebarItem Item { get; }
        public bool Generated { get; set; }
        public List<IDisposable> Subscriptions { get; } = new();
        public MemberReader? Reader { get; set; }
        public bool HasChildren { get; set; }
        public INotifyCollectionChanged? Watched { get; set; }
        public NotifyCollectionChangedEventHandler? Handler { get; set; }
    }

    private readonly Dictionary<object, BoundEntry> _bound = new(ReferenceEqualityComparer.Instance);
    private SidebarSection? _boundSection;
    private INotifyCollectionChanged? _watchedSource;
    private bool _boundSyncing;

    private void OnBoundSourceChanged(AvaloniaPropertyChangedEventArgs change)
    {
        var p = change.Property;
        if (p == ItemsSourceProperty)
        {
            if (_watchedSource is not null)
            {
                _watchedSource.CollectionChanged -= OnBoundSourceCollectionChanged;
                _watchedSource = null;
            }
            if (change.GetNewValue<IEnumerable?>() is INotifyCollectionChanged notify)
            {
                _watchedSource = notify;
                notify.CollectionChanged += OnBoundSourceCollectionChanged;
            }
            SyncBound(reset: true);
        }
        else if (p == TrailingTemplateProperty)
        {
            SyncBound(reset: true);
        }
    }

    private void OnBoundSourceCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => SyncBound(reset: false);

    private void SyncBound(bool reset)
    {
        if (_boundSyncing)
        {
            return;
        }
        _boundSyncing = true;
        try
        {
            if (reset)
            {
                foreach (var entry in _bound.Values)
                {
                    ReleaseEntry(entry);
                }
                _bound.Clear();
            }
            var source = ItemsSource;
            if (source is null)
            {
                if (_boundSection is not null)
                {
                    Sections.Remove(_boundSection);
                    _boundSection = null;
                }
                return;
            }
            if (_boundSection is null)
            {
                _boundSection = new SidebarSection();
                Sections.Insert(0, _boundSection);
            }
            var live = new HashSet<object>(ReferenceEqualityComparer.Instance);
            SyncList(_boundSection.Items, source, live);
            foreach (var key in _bound.Keys.Where(k => !live.Contains(k)).ToList())
            {
                ReleaseEntry(_bound[key]);
                _bound.Remove(key);
            }
        }
        finally
        {
            _boundSyncing = false;
        }
    }

    private void SyncList(AvaloniaList<SidebarItem> target, IEnumerable data, HashSet<object> live)
    {
        var desired = new List<SidebarItem>();
        foreach (var obj in data)
        {
            if (obj is null || !live.Add(obj))
            {
                continue;
            }
            desired.Add(Resolve(obj, live));
        }
        if (target.Count == desired.Count)
        {
            var same = true;
            for (var i = 0; i < desired.Count; i++)
            {
                if (!ReferenceEquals(target[i], desired[i]))
                {
                    same = false;
                    break;
                }
            }
            if (same)
            {
                return;
            }
        }
        target.Clear();
        target.AddRange(desired);
    }

    private SidebarItem Resolve(object data, HashSet<object> live)
    {
        if (!_bound.TryGetValue(data, out var entry))
        {
            var item = data as SidebarItem ?? new SidebarItem { Tag = data };
            entry = new BoundEntry(item) { Generated = !ReferenceEquals(item, data) };
            _bound[data] = entry;
            if (entry.Generated)
            {
                var reader = new MemberReader { DataContext = data };
                entry.Reader = reader;
                BindMember(entry, _labelBinding, MemberReader.LabelProperty, SidebarItem.LabelProperty);
                BindMember(entry, _keyBinding, MemberReader.KeyProperty, SidebarItem.KeyProperty);
                BindMember(entry, _iconBinding, MemberReader.IconProperty, SidebarItem.IconProperty);
                BindMember(entry, _badgeBinding, MemberReader.BadgeProperty, SidebarItem.BadgeProperty);
                BindMember(entry, _isEnabledBinding, MemberReader.IsEnabledProperty, SidebarItem.IsEnabledProperty);
                BindMember(entry, _isVisibleBinding, MemberReader.IsVisibleProperty, SidebarItem.IsVisibleProperty);
                if (_childrenBinding is { } childrenBinding)
                {
                    entry.HasChildren = true;
                    entry.Subscriptions.Add(reader.Bind(MemberReader.ChildrenProperty, childrenBinding));
                    reader.PropertyChanged += (_, e) =>
                    {
                        if (e.Property == MemberReader.ChildrenProperty)
                        {
                            WatchChildren(entry);
                            SyncBound(reset: false);
                        }
                    };
                    WatchChildren(entry);
                }
            }
            if (TrailingTemplate is { } template && item.TrailingIcon is null && template.Match(data) &&
                template.Build(data) is { } trailing)
            {
                trailing.DataContext = data;
                item.TrailingIcon = trailing;
            }
        }
        if (entry.Generated && ChildrenOf(entry) is { } children)
        {
            SyncList(entry.Item.Items, children, live);
        }
        return entry.Item;
    }

    private static void BindMember<T>(BoundEntry entry, BindingBase? binding, StyledProperty<T> source, StyledProperty<T> target)
    {
        if (binding is null || entry.Reader is not { } reader)
        {
            return;
        }
        entry.Subscriptions.Add(reader.Bind(source, binding));
        entry.Subscriptions.Add(entry.Item.Bind(target, reader.GetObservable(source)));
    }

    private static IEnumerable? ChildrenOf(BoundEntry entry) =>
        entry.HasChildren ? entry.Reader?.GetValue(MemberReader.ChildrenProperty) : null;

    private void WatchChildren(BoundEntry entry)
    {
        if (entry.Watched is not null && entry.Handler is not null)
        {
            entry.Watched.CollectionChanged -= entry.Handler;
        }
        entry.Watched = ChildrenOf(entry) as INotifyCollectionChanged;
        if (entry.Watched is not null)
        {
            entry.Handler = (_, _) => SyncBound(reset: false);
            entry.Watched.CollectionChanged += entry.Handler;
        }
    }

    private static void ReleaseEntry(BoundEntry entry)
    {
        if (entry.Watched is not null && entry.Handler is not null)
        {
            entry.Watched.CollectionChanged -= entry.Handler;
        }
        foreach (var subscription in entry.Subscriptions)
        {
            subscription.Dispose();
        }
        entry.Subscriptions.Clear();
    }
}
