// Adapted from TKCode.Arc's Blocks/AppShell/Sidebar/SidebarItem.cs (MIT).
using System.Windows.Input;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.Metadata;

namespace PatChes.Controls.Arc;

/// <summary>
/// One group of pages in a <see cref="Sidebar"/>: an optional small heading over its <see cref="Items"/>.
/// A collapsible section folds its pages away under the heading; on the icon rail sections are separated by a thin line instead.
/// </summary>
public class SidebarSection : AvaloniaObject
{
    public static readonly StyledProperty<string?> HeaderProperty =
        AvaloniaProperty.Register<SidebarSection, string?>(nameof(Header));

    public static readonly StyledProperty<bool> IsCollapsibleProperty =
        AvaloniaProperty.Register<SidebarSection, bool>(nameof(IsCollapsible));

    public static readonly StyledProperty<bool> IsExpandedProperty =
        AvaloniaProperty.Register<SidebarSection, bool>(nameof(IsExpanded), true, defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<bool> IsVisibleProperty =
        AvaloniaProperty.Register<SidebarSection, bool>(nameof(IsVisible), true);

    public string? Header
    {
        get => GetValue(HeaderProperty);
        set => SetValue(HeaderProperty, value);
    }

    public bool IsCollapsible
    {
        get => GetValue(IsCollapsibleProperty);
        set => SetValue(IsCollapsibleProperty, value);
    }

    public bool IsExpanded
    {
        get => GetValue(IsExpandedProperty);
        set => SetValue(IsExpandedProperty, value);
    }

    public bool IsVisible
    {
        get => GetValue(IsVisibleProperty);
        set => SetValue(IsVisibleProperty, value);
    }

    [Content]
    public AvaloniaList<SidebarItem> Items { get; } = new();

    public override string ToString() => Header ?? nameof(SidebarSection);
}

/// <summary>
/// One page of a <see cref="Sidebar"/>: a row with an icon, a label and an optional count.
/// An item with <see cref="Items"/> is a parent: it opens and closes its child pages instead of being selected (one level of nesting).
/// </summary>
public class SidebarItem : AvaloniaObject
{
    public static readonly StyledProperty<string?> KeyProperty =
        AvaloniaProperty.Register<SidebarItem, string?>(nameof(Key));

    public static readonly StyledProperty<string> LabelProperty =
        AvaloniaProperty.Register<SidebarItem, string>(nameof(Label), string.Empty);

    public static readonly StyledProperty<object?> IconProperty =
        AvaloniaProperty.Register<SidebarItem, object?>(nameof(Icon));

    public static readonly StyledProperty<object?> TrailingIconProperty =
        AvaloniaProperty.Register<SidebarItem, object?>(nameof(TrailingIcon));

    public static readonly StyledProperty<string?> BadgeProperty =
        AvaloniaProperty.Register<SidebarItem, string?>(nameof(Badge));

    public static readonly StyledProperty<bool> IsUnreadProperty =
        AvaloniaProperty.Register<SidebarItem, bool>(nameof(IsUnread));

    public static readonly StyledProperty<bool> IsActionProperty =
        AvaloniaProperty.Register<SidebarItem, bool>(nameof(IsAction));

    public static readonly StyledProperty<bool> IsExpandedProperty =
        AvaloniaProperty.Register<SidebarItem, bool>(nameof(IsExpanded), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<bool> IsEnabledProperty =
        AvaloniaProperty.Register<SidebarItem, bool>(nameof(IsEnabled), true);

    public static readonly StyledProperty<bool> IsVisibleProperty =
        AvaloniaProperty.Register<SidebarItem, bool>(nameof(IsVisible), true);

    public static readonly StyledProperty<ICommand?> CommandProperty =
        AvaloniaProperty.Register<SidebarItem, ICommand?>(nameof(Command));

    public static readonly StyledProperty<object?> CommandParameterProperty =
        AvaloniaProperty.Register<SidebarItem, object?>(nameof(CommandParameter));

    public static readonly StyledProperty<object?> TagProperty =
        AvaloniaProperty.Register<SidebarItem, object?>(nameof(Tag));

    public string? Key { get => GetValue(KeyProperty); set => SetValue(KeyProperty, value); }
    public string Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public object? Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }
    public object? TrailingIcon { get => GetValue(TrailingIconProperty); set => SetValue(TrailingIconProperty, value); }
    public string? Badge { get => GetValue(BadgeProperty); set => SetValue(BadgeProperty, value); }
    public bool IsUnread { get => GetValue(IsUnreadProperty); set => SetValue(IsUnreadProperty, value); }
    public bool IsAction { get => GetValue(IsActionProperty); set => SetValue(IsActionProperty, value); }
    public bool IsExpanded { get => GetValue(IsExpandedProperty); set => SetValue(IsExpandedProperty, value); }
    public bool IsEnabled { get => GetValue(IsEnabledProperty); set => SetValue(IsEnabledProperty, value); }
    public bool IsVisible { get => GetValue(IsVisibleProperty); set => SetValue(IsVisibleProperty, value); }
    public ICommand? Command { get => GetValue(CommandProperty); set => SetValue(CommandProperty, value); }
    public object? CommandParameter { get => GetValue(CommandParameterProperty); set => SetValue(CommandParameterProperty, value); }
    public object? Tag { get => GetValue(TagProperty); set => SetValue(TagProperty, value); }

    [Content]
    public AvaloniaList<SidebarItem> Items { get; } = new();

    public bool HasChildren => Items.Count > 0;

    public override string ToString() => Label;
}

/// <summary>Arguments of <see cref="Sidebar.ItemInvoked"/>.</summary>
public sealed class SidebarItemInvokedEventArgs : RoutedEventArgs
{
    public SidebarItemInvokedEventArgs(RoutedEvent routedEvent, SidebarItem item)
        : base(routedEvent)
    {
        Item = item;
    }

    public SidebarItem Item { get; }
}

/// <summary>Arguments of <see cref="Sidebar.SelectionChanged"/>.</summary>
public sealed class SidebarSelectionChangedEventArgs : RoutedEventArgs
{
    public SidebarSelectionChangedEventArgs(RoutedEvent routedEvent, SidebarItem? oldItem, SidebarItem? newItem)
        : base(routedEvent)
    {
        OldItem = oldItem;
        NewItem = newItem;
        OldKey = oldItem?.Key;
        NewKey = newItem?.Key;
    }

    public SidebarItem? OldItem { get; }
    public SidebarItem? NewItem { get; }
    public string? OldKey { get; }
    public string? NewKey { get; }
}

/// <summary>Where an open <see cref="Sidebar"/> shows its collapse button.</summary>
public enum SidebarCollapseButtonPlacement
{
    Header,
    Filter
}

/// <summary>How a <see cref="Sidebar"/>'s change of width reaches the page next to it.</summary>
public enum SidebarResizeMode
{
    Push,
    Overlay
}
